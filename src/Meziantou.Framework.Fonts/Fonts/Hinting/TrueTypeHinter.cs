using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// Hints the TrueType outlines of a font at a size with the instructions of the font: runs the font program and the
/// control value program once, then the instructions of each glyph.
/// </summary>
/// <remarks>
/// <para>
/// OpenType specification, "Instructing TrueType Glyphs": the points of a glyph are scaled to 26.6 pixels, the phantom
/// points (the origin, the advance, the top and the bottom of the glyph) are added after them and rounded to the
/// grid, then the instructions of the glyph move the points. A composite glyph hints each of its components with its
/// own instructions, places them (an offset can be rounded to the grid), then runs its own instructions on all the
/// points. The hinted advance is the distance between the two first phantom points.
/// </para>
/// <para>
/// Every glyph starts from the state the control value program left: the control values, the storage area and the
/// twilight zone are restored after its instructions run, so the hinted outline of a glyph does not depend on the
/// glyphs hinted before it. Only the range of the entries the instructions changed is restored, and charged to the
/// budget of the glyph.
/// </para>
/// <para>
/// An instance of a variable font is hinted from its own points and control values: the deltas of the <c>gvar</c>
/// table move the points of each glyph, the offsets of the components and the phantom points (the advance follows the
/// <c>HVAR</c> table when the font has one), and the deltas of the <c>cvar</c> table move the control values
/// (<see cref="CvarTable"/>). As with FreeType, a point or a control value of an instance is scaled from its position
/// rounded to 1/64 of a font unit, then rounded to 1/64 of a pixel; the position in font units the instructions
/// measure original distances with is rounded to a whole unit, as are the offsets of the components. GETVARIATION
/// reports the normalized coordinates of the instance.
/// </para>
/// <para>
/// The instance is not thread-safe: a hinter is used by one operation at a time.
/// </para>
/// </remarks>
internal sealed class TrueTypeHinter : IDisposable
{
    /// <summary>The number of phantom points after the points of a glyph.</summary>
    public const int PhantomPointCount = 4;

    /// <summary>The greatest number of pixels per font unit the instructions are run at. A coordinate of 32,767 units is then less than half the largest 26.6 number.</summary>
    private const int MaxPixelsPerUnit = 256;

    private readonly FontFace _face;
    private readonly FontAllocator _allocator;
    private readonly TrueTypeInterpreter _interpreter;
    private readonly GraphicsState _glyphState;
    private readonly int _scale;

    // The control values, the storage area and the twilight zone as the control value program left them.
    private FontBuffer? _savedControlValues;
    private FontBuffer? _savedStorage;
    private FontBuffer? _savedTwilight;

    // The points of the glyph being assembled, with their contours: components are hinted one after the other into it.
    private FontBuffer? _points;
    private int _pointCapacity;
    private int _pointCount;
    private FontBuffer? _contours;
    private int _contourCapacity;
    private int _contourCount;

    private TrueTypeHinter(FontFace face, FontAllocator allocator, TrueTypeInterpreter interpreter, int pixelsPerEm, int scale, GraphicsState glyphState)
    {
        _face = face;
        _allocator = allocator;
        _interpreter = interpreter;
        PixelsPerEm = pixelsPerEm;
        _scale = scale;
        _glyphState = glyphState;
    }

    /// <summary>Gets the size the outlines are hinted for, in pixels per em.</summary>
    public int PixelsPerEm { get; }

    /// <summary>Gets a value indicating whether the instructions of the glyphs are run: the control value program can turn them off.</summary>
    public bool RunsGlyphPrograms => (_glyphState.InstructControl & 1) == 0;

    /// <summary>Gets a value indicating whether a font has TrueType instructions this hinter can run: a font program or a control value program.</summary>
    public static bool CanHint(FontFace face)
    {
        if (face.Outlines != FontOutlineKind.TrueType)
            return false;

        if (!face.TryFindTable(FontTags.Maxp, out _, out var maxpLength) || maxpLength < 32)
            return false;

        return face.TryFindTable(FontTags.Fpgm, out _, out var fpgm) && fpgm > 0
            || face.TryFindTable(FontTags.Prep, out _, out var prep) && prep > 0;
    }

    /// <summary>
    /// Creates a hinter for a size, or returns <see langword="null"/> when the font program or the control value
    /// program breaks a rule of the specification, or when the scale of the size is not a 16.16 fixed-point number: the
    /// font is then drawn without its instructions.
    /// </summary>
    /// <param name="face">A face for which <see cref="CanHint"/> is <see langword="true"/>.</param>
    /// <param name="size">The size, in pixels per em.</param>
    /// <param name="allocator">The storage of the interpreter.</param>
    /// <exception cref="InvalidFontException">The <c>cvar</c> table of a variable font is malformed.</exception>
    /// <exception cref="FontResourceLimitException">A program exceeds the complexity limit, or the storage exceeds the allocation limit.</exception>
    public static TrueTypeHinter? Create(FontFace face, double size, FontAllocator allocator)
    {
        // The scale from font units to 26.6 pixels is a 16.16 number, below 32,768: a pixel is far smaller than the
        // precision of the outline of a font drawn larger.
        if (size > MaxPixelsPerUnit * face.UnitsPerEm)
            return null;

        var bytes = face.Data.RawBytes;
        face.TryFindTable(FontTags.Maxp, out var maxpOffset, out _);
        var maxp = bytes.AsSpan(maxpOffset, 32);
        var cvtCount = face.TryFindTable(FontTags.Cvt, out var cvtOffset, out var cvtLength) ? cvtLength / 2 : 0;

        // A font can ask for the size to be a whole number of pixels (bit 3 of the flags of 'head').
        var pixelsPerEm = (int)Math.Round(size, MidpointRounding.AwayFromZero);
        var size26Dot6 = (face.HeadFlags & 8) != 0 ? pixelsPerEm * 64L : (long)Math.Round(size * 64, MidpointRounding.AwayFromZero);
        var scale = (int)(((size26Dot6 << 16) + (face.UnitsPerEm / 2)) / face.UnitsPerEm);

        var interpreter = new TrueTypeInterpreter(bytes, allocator, maxp, cvtCount, face.Axes.Length);
        TrueTypeHinter? hinter = null;
        try
        {
            interpreter.PixelsPerEm = pixelsPerEm;
            interpreter.Scale = scale;
            var limits = face.Data.Limits;
            SetControlValues(face, interpreter, bytes.AsSpan(cvtOffset, cvtLength), allocator, limits);
            try
            {
                if (face.TryFindTable(FontTags.Fpgm, out var fpgmOffset, out var fpgmLength) && fpgmLength > 0)
                {
                    var budget = new GlyphBudget(limits);
                    interpreter.RunFontProgram(fpgmOffset, fpgmLength, ref budget);
                }

                if (face.TryFindTable(FontTags.Prep, out var prepOffset, out var prepLength) && prepLength > 0)
                {
                    var budget = new GlyphBudget(limits);
                    interpreter.RunControlValueProgram(prepOffset, prepLength, ref budget);
                }
            }
            catch (HintingException)
            {
                interpreter.Dispose();
                return null;
            }

            // The control value program can ask for the glyphs to start from the default state.
            var state = interpreter.State;
            if ((state.InstructControl & 2) != 0)
            {
                var instructControl = state.InstructControl;
                state = GraphicsState.Default;
                state.InstructControl = instructControl;
            }

            hinter = new TrueTypeHinter(face, allocator, interpreter, pixelsPerEm, scale, state);
            hinter.SaveState();
            return hinter;
        }
        catch
        {
            if (hinter is not null)
            {
                hinter.Dispose();
            }
            else
            {
                interpreter.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// Sets the control values, scaled: those of the <c>cvt </c> table, moved for an instance of a variable font by the
    /// deltas of its <c>cvar</c> table.
    /// </summary>
    private static void SetControlValues(FontFace face, TrueTypeInterpreter interpreter, ReadOnlySpan<byte> cvt, FontAllocator allocator, FontResourceLimits limits)
    {
        var controlValues = interpreter.ControlValues;
        var instance = face.Instance;
        if (instance is not null)
        {
            interpreter.Coordinates = instance.Coordinates.ToArray();
        }

        if (instance is null || !face.TryFindTable(FontTags.Cvar, out var cvarOffset, out var cvarLength) || controlValues.IsEmpty)
        {
            for (var i = 0; i < controlValues.Length; i++)
            {
                controlValues[i] = interpreter.ScaleFontUnits(FontBinary.Int16(cvt, i * 2));
            }

            return;
        }

        using var buffer = allocator.Rent<double>(controlValues.Length);
        var sums = AsSpan<double>(buffer)[..controlValues.Length];
        sums.Clear();
        var budget = new GlyphBudget(limits);
        CvarTable.AddDeltas(face.Data.RawBytes.AsSpan(cvarOffset, cvarLength), face.Axes.Length, instance.Coordinates, sums, ref budget);
        for (var i = 0; i < controlValues.Length; i++)
        {
            controlValues[i] = ScaleFraction(FontBinary.Int16(cvt, i * 2) + sums[i], interpreter.Scale);
        }
    }

    /// <summary>Rounds a number to the nearest integer, halves upward.</summary>
    private static int RoundHalfUp(double value) => (int)Math.Clamp(Math.Floor(value + 0.5), -64 * FontErrors.MaxCoordinate, 64 * FontErrors.MaxCoordinate);

    /// <summary>Scales a fraction of font units to 26.6 pixels: from the value rounded to 1/64 of a unit.</summary>
    private static int ScaleFraction(double value, int scale) => (int)((TrueTypeInterpreter.MultiplyFixed(RoundHalfUp(value * 64), scale) + 32) >> 6);

    /// <summary>Gets the hinted points of the glyph that was hinted last.</summary>
    public ReadOnlySpan<HintPoint> Points => _points is null ? default : unsafe(MemoryMarshal.Cast<byte, HintPoint>(_points.Span))[.._pointCount];

    /// <summary>Gets the index of the last point of each contour of the glyph that was hinted last.</summary>
    public ReadOnlySpan<int> Contours => _contours is null ? default : unsafe(MemoryMarshal.Cast<byte, int>(_contours.Span))[.._contourCount];

    /// <summary>Gets the horizontal position of the origin of the glyph that was hinted last, in 26.6 pixels.</summary>
    public int OriginX { get; private set; }

    /// <summary>Gets the hinted advance of the glyph that was hinted last, in 26.6 pixels: a whole number of pixels.</summary>
    public int Advance { get; private set; }

    /// <summary>Hints a glyph: <see cref="Points"/>, <see cref="Contours"/>, <see cref="OriginX"/> and <see cref="Advance"/> then describe it.</summary>
    /// <returns><see langword="false"/> when the instructions of the glyph break a rule of the specification: the glyph is then to be drawn without hinting.</returns>
    /// <exception cref="InvalidFontException">The data of the glyph is malformed.</exception>
    /// <exception cref="FontResourceLimitException">The glyph exceeds the complexity limit or the allocation limit.</exception>
    public bool TryHint(int glyphId, GlyphScratch scratch, ref GlyphBudget budget)
    {
        _pointCount = 0;
        _contourCount = 0;
        try
        {
            Load(_face.CreateGlyfContext(), glyphId, scratch, ref budget, depth: 0, out var phantoms);
            OriginX = phantoms.Origin.X;
            Advance = RoundToGrid(phantoms.Advance.X - phantoms.Origin.X);
            return true;
        }
        catch (HintingException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _interpreter.Dispose();
        _savedControlValues?.Dispose();
        _savedControlValues = null;
        _savedStorage?.Dispose();
        _savedStorage = null;
        _savedTwilight?.Dispose();
        _savedTwilight = null;
        _points?.Dispose();
        _points = null;
        _contours?.Dispose();
        _contours = null;
    }

    private static int RoundToGrid(int value) => value >= 0 ? (value + 32) & -64 : -((-value + 32) & -64);

    private void SaveState()
    {
        _savedControlValues = Save<int>(_interpreter.ControlValues);
        _savedStorage = Save<int>(_interpreter.Storage);
        _savedTwilight = Save<HintPoint>(_interpreter.TwilightPoints);

        FontBuffer Save<T>(ReadOnlySpan<T> values)
            where T : unmanaged
        {
            var buffer = _allocator.Rent<T>(values.Length);
            values.CopyTo(AsSpan<T>(buffer));
            return buffer;
        }

        _interpreter.ForgetChanges();
    }

    /// <summary>
    /// Runs the instructions of a glyph, then restores the state the control value program left: only the entries the
    /// instructions changed are copied back, and they are charged to the budget, as the work of the glyph.
    /// </summary>
    private void RunGlyphProgram(int start, int length, bool hasUnscaledPositions, ref GlyphBudget budget)
    {
        _interpreter.HasUnscaledPositions = hasUnscaledPositions;
        try
        {
            _interpreter.RunGlyphProgram(start, length, _glyphState, ref budget);
            budget.Charge(_interpreter.ChangedStateSize);
        }
        finally
        {
            var controlValues = _interpreter.ControlValues;
            var storage = _interpreter.Storage;
            var twilight = _interpreter.TwilightPoints;
            _interpreter.RestoreChangedState(
                AsSpan<int>(_savedControlValues!)[..controlValues.Length],
                AsSpan<int>(_savedStorage!)[..storage.Length],
                AsSpan<HintPoint>(_savedTwilight!)[..twilight.Length]);
        }
    }

    private static Span<T> AsSpan<T>(FontBuffer buffer)
        where T : unmanaged
    {
        // Only the types of the saved state, whose every bit pattern is valid, are read back from the bytes.
        Debug.Assert(typeof(T) == typeof(int) || typeof(T) == typeof(HintPoint) || typeof(T) == typeof(double));
        return unsafe(MemoryMarshal.Cast<byte, T>(buffer.Span));
    }

    private Span<HintPoint> PointStorage => _points is null ? default : unsafe(MemoryMarshal.Cast<byte, HintPoint>(_points.Span));

    private Span<int> ContourStorage => _contours is null ? default : unsafe(MemoryMarshal.Cast<byte, int>(_contours.Span));

    private int AddPoints(int count)
    {
        var start = _pointCount;
        var required = start + count;
        if (required > _pointCapacity)
        {
            var capacity = Math.Max(required, Math.Max(64, _pointCapacity * 2));
            var buffer = _allocator.Rent<HintPoint>(capacity);
            if (_points is not null)
            {
                _points.Span.CopyTo(buffer.Span);
                FontBufferDebug.PoisonMovedStorage(_points);
                _points.Dispose();
            }

            _points = buffer;
            _pointCapacity = capacity;
        }

        _pointCount = required;
        return start;
    }

    private void AddContour(int end)
    {
        if (_contourCount == _contourCapacity)
        {
            var capacity = Math.Max(16, _contourCapacity * 2);
            var buffer = _allocator.Rent<int>(capacity);
            if (_contours is not null)
            {
                _contours.Span.CopyTo(buffer.Span);
                FontBufferDebug.PoisonMovedStorage(_contours);
                _contours.Dispose();
            }

            _contours = buffer;
            _contourCapacity = capacity;
        }

        ContourStorage[_contourCount++] = end;
    }

    /// <summary>Loads and hints a glyph, appending its points and its contours after those already assembled.</summary>
    private void Load(in GlyfContext context, int glyphId, GlyphScratch scratch, ref GlyphBudget budget, int depth, out PhantomPoints phantoms)
    {
        var glyphOffset = GlyfOutlineReader.GetGlyphOffset(context, glyphId, out var glyphLength);
        var data = context.Glyf.Slice(glyphOffset, glyphLength);
        GlyfOutlineReader.GetMetrics(context, glyphId, out var advance, out var leftSideBearing);
        var contourCount = data.Length >= 10 ? FontBinary.Int16(data, 0) : 0;
        var xMin = data.Length >= 10 ? FontBinary.Int16(data, 2) : 0;
        var yMax = data.Length >= 10 ? FontBinary.Int16(data, 8) : 0;
        var metrics = new GlyphMetrics(glyphId, xMin - leftSideBearing, advance, yMax);
        if (data.IsEmpty)
        {
            Span<double> sums = stackalloc double[2 * PhantomPointCount];
            sums.Clear();
            context.Variations?.AddDeltas(context.Gvar, glyphId, context.Coordinates, PhantomPointCount, 0, sums[..PhantomPointCount], sums[PhantomPointCount..], contours: default, work: default, ref budget);
            phantoms = CreatePhantomPoints(metrics, sums[..PhantomPointCount], sums[PhantomPointCount..]);
            return;
        }

        if (contourCount >= 0)
        {
            LoadSimple(context, data, contourCount, _face.GlyfOffset + glyphOffset, metrics, scratch, ref budget, out phantoms);
            return;
        }

        if (depth >= GlyfOutlineReader.MaxCompositeDepth)
            throw FontErrors.InvalidTable(FontTags.Glyf, "has composite glyphs nested too deeply, or that refer to each other.");

        LoadComposite(context, data, _face.GlyfOffset + glyphOffset, metrics, scratch, ref budget, depth, out phantoms);
    }

    /// <summary>
    /// Creates the phantom points of a glyph, moved by their deltas in an instance of a variable font: its origin, its
    /// advance (which the <c>HVAR</c> table gives when the font has one), its top and its bottom.
    /// </summary>
    /// <param name="metrics">The glyph and its metrics in the default instance.</param>
    /// <param name="deltaX">The horizontal deltas of the four phantom points; empty in the default instance.</param>
    /// <param name="deltaY">The vertical deltas of the four phantom points; empty in the default instance.</param>
    private PhantomPoints CreatePhantomPoints(in GlyphMetrics metrics, ReadOnlySpan<double> deltaX, ReadOnlySpan<double> deltaY)
    {
        var glyphId = metrics.GlyphId;
        var origin = metrics.Origin;
        var advance = metrics.Advance;
        var intOrigin = (int)origin;
        var yMax = metrics.YMax;
        int top;
        int advanceHeight;
        if (_face.HasVerticalMetrics)
        {
            top = yMax + _face.GetTopSideBearing(glyphId);
            advanceHeight = _face.VariesVerticalMetrics ? _face.GetAdvanceHeight(glyphId) : _face.GetDefaultAdvanceHeight(glyphId);
        }
        else
        {
            top = _face.HorizontalAscender;
            advanceHeight = _face.HorizontalAscender - _face.HorizontalDescender;
        }

        if (deltaX.IsEmpty)
        {
            return new PhantomPoints
            {
                Origin = CreatePoint(intOrigin, 0),
                Advance = CreatePoint(intOrigin + advance, 0),
                Top = CreatePoint(intOrigin, top),
                Bottom = CreatePoint(intOrigin, top - advanceHeight),
            };
        }

        var variedOrigin = origin + deltaX[0];
        var advanceX = _face.VariesAdvancesWithOutlines ? origin + advance + deltaX[1] : variedOrigin + _face.GetAdvanceWidth(glyphId);
        // The advance height of the instance is the one of VVAR when the font has it: the delta of gvar is not added to
        // it again, as with the advance of HVAR. Without vertical metrics, the top and the advance height are the
        // ascender and the descender, which MVAR may have moved already.
        double topY;
        double bottomY;
        if (!_face.VariesVerticalMetrics)
        {
            topY = top + deltaY[2];
            bottomY = top - advanceHeight + deltaY[3];
        }
        else if (_face.HasVerticalMetrics)
        {
            topY = top + deltaY[2];
            bottomY = topY - advanceHeight;
        }
        else
        {
            topY = top;
            bottomY = top - advanceHeight;
        }
        return new PhantomPoints
        {
            Origin = CreateVariedPoint(variedOrigin, deltaY[0]),
            Advance = CreateVariedPoint(advanceX, deltaY[1]),
            Top = CreateVariedPoint(origin + deltaX[2], topY),
            Bottom = CreateVariedPoint(origin + deltaX[3], bottomY),
        };
    }

    /// <summary>
    /// Creates a point of an instance of a variable font, whose position is a fraction of font units: it is scaled from
    /// that position rounded to 1/64 of a unit, and its position in font units, which the instructions measure original
    /// distances with, is rounded to a whole unit (halves upward).
    /// </summary>
    private HintPoint CreateVariedPoint(double x, double y)
    {
        var point = new HintPoint
        {
            UnscaledX = RoundHalfUp(x),
            UnscaledY = RoundHalfUp(y),
            OriginalX = ScaleFraction(x, _scale),
            OriginalY = ScaleFraction(y, _scale),
        };

        point.X = point.OriginalX;
        point.Y = point.OriginalY;
        return point;
    }

    private HintPoint CreatePoint(int x, int y)
    {
        var point = new HintPoint
        {
            UnscaledX = x,
            UnscaledY = y,
            OriginalX = TrueTypeInterpreter.MultiplyFixed(x, _scale),
            OriginalY = TrueTypeInterpreter.MultiplyFixed(y, _scale),
        };

        point.X = point.OriginalX;
        point.Y = point.OriginalY;
        return point;
    }

    private void LoadSimple(in GlyfContext context, ReadOnlySpan<byte> data, int contourCount, int dataOffset, in GlyphMetrics metrics, GlyphScratch scratch, ref GlyphBudget budget, out PhantomPoints phantoms)
    {
        scratch.Reset();
        GlyfOutlineReader.CollectSimple(data, contourCount, scratch, ref budget, out var instructionOffset, out var instructionLength);
        var source = scratch.Points;
        var count = source.Length;
        Span<double> sumX = default;
        Span<double> sumY = default;
        if (context.Variations is { } variations)
        {
            // In an instance, the points and the phantom points move by their deltas. The sums stay in the work
            // storage of the scratch until the points are in the zone: the next simple glyph resets the scratch.
            var total = count + PhantomPointCount;
            var workStart = scratch.RentWork((2L * total) + (3L * count));
            var work = scratch.Work[workStart..];
            sumX = work[..total];
            sumY = work.Slice(total, total);
            variations.AddDeltas(context.Gvar, metrics.GlyphId, context.Coordinates, total, 0, sumX, sumY, source, work[(2 * total)..], ref budget);
            phantoms = CreatePhantomPoints(metrics, sumX[count..], sumY[count..]);
        }
        else
        {
            phantoms = CreatePhantomPoints(metrics, default, default);
        }

        // The zone of the glyph: its points, scaled, then the phantom points, rounded to the grid.
        _interpreter.PrepareGlyphZone(count + PhantomPointCount, contourCount);
        var zone = _interpreter.GlyphPoints;
        var contours = _interpreter.ContourEnds;
        var contour = 0;
        for (var i = 0; i < count; i++)
        {
            if (sumX.IsEmpty)
            {
                zone[i] = CreatePoint((int)source[i].X, (int)source[i].Y);
            }
            else
            {
                zone[i] = CreateVariedPoint(source[i].X + sumX[i], source[i].Y + sumY[i]);
            }

            if ((source[i].Flags & GlyphPoint.OnCurve) != 0)
            {
                zone[i].Flags = HintPoint.OnCurve;
            }

            if ((source[i].Flags & GlyphPoint.EndOfContour) != 0)
            {
                contours[contour++] = i;
            }
        }

        RoundPhantomPoints(ref phantoms);
        phantoms.CopyTo(zone[count..]);

        if (instructionLength > 0 && RunsGlyphPrograms)
        {
            RunGlyphProgram(dataOffset + instructionOffset, instructionLength, hasUnscaledPositions: true, ref budget);
        }

        // The hinted points join the glyph being assembled.
        var first = AddPoints(count);
        zone[..count].CopyTo(PointStorage[first..]);
        foreach (var end in contours)
        {
            AddContour(first + end);
        }

        phantoms = PhantomPoints.From(zone[count..]);
    }

    private static void RoundPhantomPoints(ref PhantomPoints phantoms)
    {
        // Only where they are is rounded: where they were stays where the font puts them. Halves are rounded upward
        // (an origin half a pixel left of zero goes to zero), as by FreeType: it shows in the instances of a variable
        // font, whose origins move.
        phantoms.Origin.X = RoundPhantom(phantoms.Origin.OriginalX);
        phantoms.Advance.X = RoundPhantom(phantoms.Advance.OriginalX);
        phantoms.Top.Y = RoundPhantom(phantoms.Top.OriginalY);
        phantoms.Bottom.Y = RoundPhantom(phantoms.Bottom.OriginalY);

        static int RoundPhantom(int value) => (value + 32) & -64;
    }

    private void LoadComposite(in GlyfContext context, ReadOnlySpan<byte> data, int dataOffset, in GlyphMetrics metrics, GlyphScratch scratch, ref GlyphBudget budget, int depth, out PhantomPoints phantoms)
    {
        // In an instance, the offset of each component and the phantom points have deltas: one point per component.
        // They are rounded, and kept in storage of their own: the components use the scratch.
        FontBuffer? deltas = null;
        var componentCount = 0;
        if (context.Variations is { } variations)
        {
            for (var record = 10; ;)
            {
                budget.Charge(1);
                var flags = FontBinary.UInt16(data, record);
                record += GlyfOutlineReader.GetComponentLength(flags);
                componentCount++;
                if ((flags & GlyfOutlineReader.MoreComponents) == 0)
                    break;
            }

            var total = componentCount + PhantomPointCount;
            var workStart = scratch.RentWork(2L * total);
            var work = scratch.Work.Slice(workStart, 2 * total);
            work.Clear();
            variations.AddDeltas(context.Gvar, metrics.GlyphId, context.Coordinates, total, 0, work[..total], work[total..], contours: default, work: default, ref budget);
            phantoms = CreatePhantomPoints(metrics, work[componentCount..total], work[(total + componentCount)..]);
            deltas = _allocator.Rent<int>(2 * componentCount);
            var rounded = AsSpan<int>(deltas);
            for (var i = 0; i < componentCount; i++)
            {
                rounded[i] = RoundHalfUp(work[i]);
                rounded[componentCount + i] = RoundHalfUp(work[total + i]);
            }

            scratch.ReturnWork(workStart);
        }
        else
        {
            phantoms = CreatePhantomPoints(metrics, default, default);
        }

        try
        {
            LoadComponents(context, data, dataOffset, deltas, componentCount, scratch, ref budget, depth, ref phantoms);
        }
        finally
        {
            deltas?.Dispose();
        }
    }

    private void LoadComponents(in GlyfContext context, ReadOnlySpan<byte> data, int dataOffset, FontBuffer? deltas, int componentCount, GlyphScratch scratch, ref GlyphBudget budget, int depth, ref PhantomPoints phantoms)
    {
        var glyphStart = _pointCount;
        var contourStart = _contourCount;
        var position = 10;
        var hasInstructions = false;
        var componentNumber = 0;
        RoundPhantomPoints(ref phantoms);
        while (true)
        {
            budget.Charge(1);
            var flags = FontBinary.UInt16(data, position);
            var component = FontBinary.UInt16(data, position + 2);
            position += 4;
            if (component >= context.GlyphCount)
                throw FontErrors.InvalidTable(FontTags.Glyf, $"has a composite glyph that refers to the glyph {component}, which the font does not have.");

            int argument1;
            int argument2;
            var isOffset = (flags & GlyfOutlineReader.ArgumentsAreXYValues) != 0;
            if ((flags & GlyfOutlineReader.ArgumentsAreWords) != 0)
            {
                argument1 = isOffset ? FontBinary.Int16(data, position) : FontBinary.UInt16(data, position);
                argument2 = isOffset ? FontBinary.Int16(data, position + 2) : FontBinary.UInt16(data, position + 2);
                position += 4;
            }
            else
            {
                argument1 = isOffset ? FontBinary.Int8(data, position) : FontBinary.UInt8(data, position);
                argument2 = isOffset ? FontBinary.Int8(data, position + 1) : FontBinary.UInt8(data, position + 1);
                position += 2;
            }

            // The transformation, in 2.14: x' = a x + c y, y' = b x + d y.
            int a = 0x4000, b = 0, c = 0, d = 0x4000;
            if ((flags & GlyfOutlineReader.HasScale) != 0)
            {
                a = d = FontBinary.Int16(data, position);
                position += 2;
            }
            else if ((flags & GlyfOutlineReader.HasXAndYScale) != 0)
            {
                a = FontBinary.Int16(data, position);
                d = FontBinary.Int16(data, position + 2);
                position += 4;
            }
            else if ((flags & GlyfOutlineReader.HasTwoByTwo) != 0)
            {
                a = FontBinary.Int16(data, position);
                b = FontBinary.Int16(data, position + 2);
                c = FontBinary.Int16(data, position + 4);
                d = FontBinary.Int16(data, position + 6);
                position += 8;
            }

            var componentStart = _pointCount;
            Load(context, component, scratch, ref budget, depth + 1, out var componentPhantoms);
            // The points of a component are moved again at every level of nesting: each move is charged.
            var points = PointStorage;
            var isTransformed = a != 0x4000 || b != 0 || c != 0 || d != 0x4000;
            if (isTransformed)
            {
                budget.Charge(_pointCount - componentStart);
                for (var i = componentStart; i < _pointCount; i++)
                {
                    Transform(ref points[i], a, b, c, d);
                }
            }

            int offsetX;
            int offsetY;
            int unscaledX;
            int unscaledY;
            if (isOffset)
            {
                unscaledX = argument1;
                unscaledY = argument2;
                if (deltas is not null)
                {
                    var rounded = AsSpan<int>(deltas);
                    unscaledX += rounded[componentNumber];
                    unscaledY += rounded[componentCount + componentNumber];
                }

                if (isTransformed && (flags & GlyfOutlineReader.ScaledComponentOffset) != 0 && (flags & GlyfOutlineReader.UnscaledComponentOffset) == 0)
                {
                    (unscaledX, unscaledY) = (Fix14(unscaledX, a) + Fix14(unscaledY, c), Fix14(unscaledX, b) + Fix14(unscaledY, d));
                }

                offsetX = TrueTypeInterpreter.MultiplyFixed(unscaledX, _scale);
                offsetY = TrueTypeInterpreter.MultiplyFixed(unscaledY, _scale);
                // Only the vertical offset is rounded, as by the version 40 interpreter of FreeType: rounding the
                // horizontal one moves the components of a ligature apart at small sizes. Nothing is rounded when
                // the control value program turned the instructions off. Halves are rounded upward.
                if ((flags & GlyfOutlineReader.RoundXYToGrid) != 0 && RunsGlyphPrograms)
                {
                    offsetY = (offsetY + 32) & -64;
                }
            }
            else
            {
                // A point of the component is moved onto a point of the glyph assembled so far, where both are hinted.
                var parentIndex = glyphStart + argument1;
                var componentIndex = componentStart + argument2;
                if (parentIndex >= componentStart || componentIndex >= _pointCount)
                    throw FontErrors.InvalidTable(FontTags.Glyf, "has a composite glyph that matches a point that does not exist.");

                offsetX = points[parentIndex].X - points[componentIndex].X;
                offsetY = points[parentIndex].Y - points[componentIndex].Y;
                unscaledX = points[parentIndex].UnscaledX - points[componentIndex].UnscaledX;
                unscaledY = points[parentIndex].UnscaledY - points[componentIndex].UnscaledY;
            }

            budget.Charge(_pointCount - componentStart);
            for (var i = componentStart; i < _pointCount; i++)
            {
                ref var point = ref points[i];
                point.X = Add(point.X, offsetX);
                point.Y = Add(point.Y, offsetY);
                point.OriginalX = Add(point.OriginalX, offsetX);
                point.OriginalY = Add(point.OriginalY, offsetY);
                point.UnscaledX += unscaledX;
                point.UnscaledY += unscaledY;
            }

            if ((flags & GlyfOutlineReader.UseMyMetrics) != 0)
            {
                phantoms = componentPhantoms;
            }

            hasInstructions |= (flags & GlyfOutlineReader.WeHaveInstructions) != 0;
            componentNumber++;
            if ((flags & GlyfOutlineReader.MoreComponents) == 0)
                break;
        }

        if (!hasInstructions || !RunsGlyphPrograms)
            return;

        var instructionLength = FontBinary.UInt16(data, position);
        if (instructionLength == 0)
            return;

        if (position + 2 + instructionLength > data.Length)
            throw FontErrors.InvalidTable(FontTags.Glyf, "has a composite glyph whose instructions are truncated.");

        // The instructions of the composite glyph move the points of all its components: where the components put
        // them is their original position.
        var count = _pointCount - glyphStart;
        var contourCount = _contourCount - contourStart;
        budget.Charge(count);
        _interpreter.PrepareGlyphZone(count + PhantomPointCount, contourCount);
        var zone = _interpreter.GlyphPoints;
        var source = PointStorage.Slice(glyphStart, count);
        for (var i = 0; i < count; i++)
        {
            zone[i] = source[i];
            zone[i].OriginalX = zone[i].UnscaledX = zone[i].X;
            zone[i].OriginalY = zone[i].UnscaledY = zone[i].Y;
            zone[i].Flags &= HintPoint.OnCurve;
        }

        var contours = _interpreter.ContourEnds;
        var assembled = ContourStorage.Slice(contourStart, contourCount);
        for (var i = 0; i < contourCount; i++)
        {
            contours[i] = assembled[i] - glyphStart;
        }

        phantoms.CopyTo(zone[count..]);
        RunGlyphProgram(dataOffset + position + 2, instructionLength, hasUnscaledPositions: false, ref budget);
        zone[..count].CopyTo(source);
        phantoms = PhantomPoints.From(zone[count..]);
    }

    /// <summary>Adds two numbers of pixels: a point of components nested in components stays in the range of the 26.6 numbers.</summary>
    private static int Add(int a, int b) => (int)Math.Clamp((long)a + b, int.MinValue / 2, int.MaxValue / 2);

    private static int Fix14(int value, int factor) => (int)(((long)value * factor + 0x2000) >> 14);

    private static void Transform(ref HintPoint point, int a, int b, int c, int d)
    {
        (point.X, point.Y) = (Fix14(point.X, a) + Fix14(point.Y, c), Fix14(point.X, b) + Fix14(point.Y, d));
        (point.OriginalX, point.OriginalY) = (Fix14(point.OriginalX, a) + Fix14(point.OriginalY, c), Fix14(point.OriginalX, b) + Fix14(point.OriginalY, d));
        (point.UnscaledX, point.UnscaledY) = (Fix14(point.UnscaledX, a) + Fix14(point.UnscaledY, c), Fix14(point.UnscaledX, b) + Fix14(point.UnscaledY, d));
    }

    /// <summary>A glyph and its metrics in the default instance, in font units: the origin, the advance and the top of its bounding box.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct GlyphMetrics(int GlyphId, double Origin, int Advance, int YMax);

    /// <summary>The four phantom points of a glyph.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct PhantomPoints
    {
        public HintPoint Origin;
        public HintPoint Advance;
        public HintPoint Top;
        public HintPoint Bottom;

        public static PhantomPoints From(ReadOnlySpan<HintPoint> points) => new() { Origin = points[0], Advance = points[1], Top = points[2], Bottom = points[3] };

        public readonly void CopyTo(Span<HintPoint> points)
        {
            points[0] = Origin;
            points[1] = Advance;
            points[2] = Top;
            points[3] = Bottom;
        }
    }
}
