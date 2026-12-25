using System.Runtime.InteropServices;
using System.Buffers.Binary;
using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// An opcode list of a DNG raw image (DNG specification 1.7.1, chapter 7): a big-endian count, then each opcode (its ID,
/// the DNG version that defined it, its flags, the length of its parameters and the parameters), applied in order.
/// </summary>
/// <remarks>
/// <para>
/// Implemented: WarpRectilinear (1), FixVignetteRadial (3), FixBadPixelsConstant (4), FixBadPixelsList (5), MapTable (7),
/// MapPolynomial (8), GainMap (9), DeltaPerRow (10), DeltaPerColumn (11), ScalePerRow (12) and ScalePerColumn (13). The
/// other opcodes (WarpFisheye, TrimBounds, WarpRectilinear2, and the IDs of later versions) are skipped when the file marks
/// them optional, as the specification allows, and leniently; they are an <see cref="UnsupportedImageFeatureException"/>
/// otherwise.
/// </para>
/// <para>
/// The specification leaves several choices to the reader; this one makes them so:
/// </para>
/// <list type="bullet">
/// <item><description>The opcodes of list 1 see the stored integer values divided by 65,535 (the logical range of the list),
/// and the results are rounded back to integers; lists 2 and 3 work on the linear values. Every result is clipped to the
/// logical range of its list after each opcode, except the stored values of floating-point samples, which have
/// none.</description></item>
/// <item><description>The positions of a warp and of a vignette correction are continuous coordinates: the image goes from
/// (0, 0) to (width, height), the center of a pixel is half a pixel from its corner, and the optical center is (cx * width,
/// cy * height), which is how the DNG SDK reads them (measured: FixVignetteRadial within 1E-6).</description></item>
/// <item><description>A warp resamples its plane bilinearly, the samples outside the image being those of its nearest edge.</description></item>
/// <item><description>A bad pixel is replaced by the mean of the good pixels of its color among its neighbors two pixels away
/// in the four directions, and, for a green pixel, the four pixels next to it diagonally (none: it is left unchanged).</description></item>
/// <item><description>MapTable of lists 2 and 3 maps a value through the entry of its 16-bit encoding (the value times 65,535, rounded), divided by 65,535.</description></item>
/// <item><description>The gain map is sampled at the center of each pixel, (row + 0.5) / height and (column + 0.5) / width of the image the list modifies.</description></item>
/// </list>
/// <para>
/// The opcodes are applied to the bands of rows of the pipeline (<see cref="AddTo"/>), and to a whole image only when they
/// need it. Each opcode may process the whole image again. The cameras write a few opcodes per list, so what the opcodes of a kind
/// process beyond <see cref="FreePasses"/> times the image is charged to the <see cref="WorkBudget"/> of the input.
/// </para>
/// </remarks>
internal sealed class DngOpcodeList
{
    private const int WarpRectilinearId = 1;
    private const int WarpFisheyeId = 2;
    private const int FixVignetteRadialId = 3;
    private const int FixBadPixelsConstantId = 4;
    private const int FixBadPixelsListId = 5;
    private const int TrimBoundsId = 6;
    private const int MapTableId = 7;
    private const int MapPolynomialId = 8;
    private const int GainMapId = 9;
    private const int DeltaPerRowId = 10;
    private const int DeltaPerColumnId = 11;
    private const int ScalePerRowId = 12;
    private const int ScalePerColumnId = 13;
    private const int WarpRectilinear2Id = 14;
    private const int MaxOpcodeId = WarpRectilinear2Id;

    // The largest number of opcodes of a list, and of rectangles of a FixBadPixelsList opcode
    private const int MaxOpcodes = 1024;

    // How many times the opcodes of a kind may process every sample of the image before their work is charged: a warp or a
    // vignette correction of the image, a gain map per plane or per color of the mosaic, one list of bad pixels...
    private const int FreePasses = 2;

    private readonly List<Opcode> _opcodes;

    private DngOpcodeList(int number, List<Opcode> opcodes)
    {
        Number = number;
        _opcodes = opcodes;
    }

    /// <summary>Gets the number of the list (1, 2 or 3).</summary>
    public int Number { get; }

    /// <summary>Gets the IDs of the opcodes that are applied, in order.</summary>
    public IEnumerable<int> OpcodeIds => _opcodes.Select(opcode => opcode.Id);

    /// <summary>Gets the IDs of the opcodes that are skipped (optional ones the reader does not implement, or any of them leniently).</summary>
    public IReadOnlyList<int> SkippedOpcodeIds { get; private set; } = [];

    /// <summary>Parses an opcode list.</summary>
    /// <param name="data">The bytes of the tag.</param>
    /// <param name="number">The number of the list (1, 2 or 3).</param>
    /// <param name="isLenient">Whether the opcodes that are not implemented are skipped even when they are not optional.</param>
    /// <returns>The list.</returns>
    /// <exception cref="InvalidImageContentException">The list is malformed.</exception>
    /// <exception cref="UnsupportedImageFeatureException">A required opcode is not implemented (strict decoding).</exception>
    public static DngOpcodeList Parse(ReadOnlySpan<byte> data, int number, bool isLenient)
    {
        var name = "OpcodeList" + number.ToString(CultureInfo.InvariantCulture);
        if (data.Length < 4)
            throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The {name} of the DNG file has {data.Length} bytes; it starts with a count of 4 bytes."));

        var count = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (count > MaxOpcodes)
            throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The {name} of the DNG file declares {count} opcodes; at most {MaxOpcodes} are read."));

        var opcodes = new List<Opcode>();
        var skipped = new List<int>();
        var position = 4;
        for (var i = 0; i < count; i++)
        {
            if (data.Length - position < 16)
                throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The {name} of the DNG file ends in the header of its opcode {i}."));

            var id = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            var version = data.Slice(position + 4, 4);
            var flags = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 8)..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 12)..]);
            position += 16;
            if (length > (uint)(data.Length - position))
                throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The parameters of the opcode {i} ({id}) of the {name} of the DNG file run past the end of the list."));

            var parameters = data.Slice(position, (int)length);
            position += (int)length;
            var isOptional = (flags & 1) != 0;

            // An opcode of a later version of the specification is not understood
            var isKnown = DngFormat.CompareVersions(version, DngFormat.SupportedVersion) <= 0 && id is WarpRectilinearId or FixVignetteRadialId or FixBadPixelsConstantId or FixBadPixelsListId or MapTableId or MapPolynomialId or GainMapId or DeltaPerRowId or DeltaPerColumnId or ScalePerRowId or ScalePerColumnId;
            if (!isKnown)
            {
                if (!isOptional && !isLenient)
                    throw DngFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The {name} of the DNG file has the required opcode {GetName(id)} ({id}, version {DngFormat.FormatVersion(version)}), which is not supported."), "Opcode: " + GetName(id));

                skipped.Add((int)id);
                continue;
            }

            opcodes.Add(ParseOpcode((int)id, parameters, name));
        }

        if (position != data.Length)
            throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The {name} of the DNG file has {data.Length - position} bytes after its last opcode."));

        return new DngOpcodeList(number, opcodes) { SkippedOpcodeIds = skipped };
    }

    /// <summary>Gets the name of an opcode ID, for messages.</summary>
    public static string GetName(uint id) => id switch
    {
        WarpRectilinearId => "WarpRectilinear",
        WarpFisheyeId => "WarpFisheye",
        FixVignetteRadialId => "FixVignetteRadial",
        FixBadPixelsConstantId => "FixBadPixelsConstant",
        FixBadPixelsListId => "FixBadPixelsList",
        TrimBoundsId => "TrimBounds",
        MapTableId => "MapTable",
        MapPolynomialId => "MapPolynomial",
        GainMapId => "GainMap",
        DeltaPerRowId => "DeltaPerRow",
        DeltaPerColumnId => "DeltaPerColumn",
        ScalePerRowId => "ScalePerRow",
        ScalePerColumnId => "ScalePerColumn",
        WarpRectilinear2Id => "WarpRectilinear2",
        _ => string.Create(CultureInfo.InvariantCulture, $"opcode {id}"),
    };

    /// <summary>
    /// Adds the opcodes to a stage of the pipeline. An opcode that computes a sample from itself only is applied to the bands
    /// of rows of the stage, and a warp is a stage of its own. The repair of bad pixels, which looks for them in the whole
    /// image, and several warps, need the whole image.
    /// </summary>
    /// <param name="source">The stage the list modifies, which the result owns.</param>
    /// <param name="values">What the samples are: the logical range of the list and the rounding after each opcode.</param>
    /// <param name="context">The operation context.</param>
    /// <param name="chargeWork">Whether the work of the opcodes is charged: <see langword="false"/> when the same rows are computed again.</param>
    /// <returns>The modified stage.</returns>
    public DngRowSource AddTo(DngRowSource source, DngSampleValues values, ImageCodecContext context, bool chargeWork = true)
    {
        if (_opcodes.Exists(static opcode => opcode is FixBadPixels) || _opcodes.Count(static opcode => opcode is WarpRectilinear) > 1)
        {
            var image = source.ToImage();
            try
            {
                Apply(image, values, context, chargeWork);
                return new DngImageSource(context, image, ownsImage: true);
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }

        var works = new OpcodeWork?[MaxOpcodeId + 1];
        for (var i = 0; i < _opcodes.Count; i++)
        {
            var opcode = _opcodes[i];
            var work = GetWork(works, opcode, source.Width, source.Height, source.Planes, chargeWork ? context.Tracker.Work : null);
            if (opcode is WarpRectilinear warp)
            {
                source = new WarpSource(source, warp, values, work, context);
            }
            else
            {
                source.AddPass(new Pass(opcode, values, work, clipsEverySample: i == 0));
            }
        }

        return source;
    }

    /// <summary>Applies the opcodes to a whole image.</summary>
    /// <param name="image">The image the list modifies.</param>
    /// <param name="values">What the samples of the image are: the logical range of the list and the rounding after each opcode.</param>
    /// <param name="context">The operation context.</param>
    /// <param name="chargeWork">Whether the work of the opcodes is charged.</param>
    public void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, bool chargeWork = true)
    {
        var works = new OpcodeWork?[MaxOpcodeId + 1];
        for (var i = 0; i < _opcodes.Count; i++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var opcode = _opcodes[i];
            var work = GetWork(works, opcode, image.Width, image.Height, image.Planes, chargeWork ? context.Tracker.Work : null);
            new Pass(opcode, values, work, clipsEverySample: i == 0).Apply(image, context);
        }
    }

    /// <summary>Gets the work of the opcodes of the kind of an opcode, whose free part is the one of the whole image.</summary>
    private static OpcodeWork GetWork(OpcodeWork?[] works, Opcode opcode, int width, int height, int planes, WorkBudget? budget)
        => works[opcode.Id] ??= new OpcodeWork(budget, (long)width * height * planes * opcode.UnitsPerSample * FreePasses);

    /// <summary>
    /// Clips a result to the logical range of the list; stored integers stay integers. A value the opcode cannot compute
    /// (its parameters overflow, as a polynomial whose huge terms cancel out) is 0. Stored floating-point values have no range.
    /// </summary>
    private static float ClipToRange(float sample, DngSampleValues values)
    {
        if (values == DngSampleValues.StoredFloats)
            return sample;

        var value = float.IsNaN(sample) ? 0f : Math.Clamp(sample, 0f, 1f);
        return values == DngSampleValues.StoredIntegers ? (float)(Math.Round(value * 65535.0, MidpointRounding.AwayFromZero) / 65535.0) : value;
    }

    private static Opcode ParseOpcode(int id, ReadOnlySpan<byte> parameters, string list)
    {
        var reader = new ParameterReader(parameters, id, list);
        Opcode opcode = id switch
        {
            WarpRectilinearId => WarpRectilinear.Read(ref reader),
            FixVignetteRadialId => FixVignetteRadial.Read(ref reader),
            FixBadPixelsConstantId => FixBadPixels.ReadConstant(ref reader),
            FixBadPixelsListId => FixBadPixels.ReadList(ref reader),
            MapTableId => MapTable.Read(ref reader),
            MapPolynomialId => MapPolynomial.Read(ref reader),
            GainMapId => GainMap.Read(ref reader),
            _ => PerLine.Read(ref reader, isRow: id is DeltaPerRowId or ScalePerRowId, isScale: id is ScalePerRowId or ScalePerColumnId),
        };

        reader.EnsureEnd();
        return opcode;
    }

    private abstract class Opcode(int id)
    {
        public int Id { get; } = id;

        /// <summary>Gets the cost of a sample, in units of <see cref="WorkBudget"/>.</summary>
        public abstract int UnitsPerSample { get; }

        /// <summary>Applies the opcode to the rows that are held and clips the values it writes to the range of the list (<see cref="ClipToRange"/>).</summary>
        public abstract void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work);
    }

    /// <summary>The application of an opcode to an image or to some of its rows.</summary>
    private sealed class Pass(Opcode opcode, DngSampleValues values, OpcodeWork work, bool clipsEverySample) : DngOpcodePass
    {
        public override void Apply(DngPlanes rows, ImageCodecContext context)
        {
            opcode.Apply(rows, values, context, work);

            // The values are clipped to the logical range of the list after each opcode. An opcode clips the ones it writes:
            // the others are clipped once, after the first one
            if (!clipsEverySample || values == DngSampleValues.StoredFloats)
                return;

            for (var y = rows.FirstRow; y < rows.EndRow; y++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                foreach (ref var sample in rows.GetRow(y))
                {
                    sample = ClipToRange(sample, values);
                }
            }
        }
    }

    /// <summary>
    /// The work of the opcodes of one kind in a list: what is beyond the free units is charged to the budget of the input,
    /// or to none when the work was already charged.
    /// </summary>
    private sealed class OpcodeWork(WorkBudget? budget, long freeUnits)
    {
        private long _remaining = freeUnits;

        /// <summary>Charges work before it is done.</summary>
        /// <exception cref="ImageResourceLimitException">The opcodes process the image too many times.</exception>
        public void Charge(long units)
        {
            var free = Math.Min(units, _remaining);
            _remaining -= free;
            if (units > free)
            {
                budget?.Charge(units - free);
            }
        }
    }

    /// <summary>The area, planes and pitches of the opcodes that modify part of an image.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Area(int Top, int Left, int Bottom, int Right, int Plane, int Planes, int RowPitch, int ColumnPitch)
    {
        public static Area Read(ref ParameterReader reader)
        {
            var area = new Area(reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadInt());
            if (area.Top > area.Bottom || area.Left > area.Right || area.Planes < 1 || area.RowPitch < 1 || area.ColumnPitch < 1)
                throw reader.Invalid("declares an empty or reversed area, no plane, or a pitch of 0");

            return area;
        }

        /// <summary>Gets the part of the area inside the rows of an image that are held: the first row is one the pitch selects.</summary>
        public (int Top, int Left, int Bottom, int Right, int PlaneEnd) Clip(DngPlanes image)
        {
            var top = (long)Top;
            if (top < image.FirstRow)
            {
                top += (image.FirstRow - top + RowPitch - 1) / RowPitch * RowPitch;
            }

            return ((int)Math.Min(top, image.EndRow), Left, Math.Min(Bottom, image.EndRow), Math.Min(Right, image.Width), Math.Min(Plane + Planes, image.Planes));
        }

        /// <summary>Gets the number of rows (or columns) of the area the pitch selects.</summary>
        public static int CountLines(int start, int end, int pitch) => end <= start ? 0 : ((end - start - 1) / pitch) + 1;
    }

    /// <summary>A reader of the big-endian parameters of an opcode.</summary>
    private ref struct ParameterReader(ReadOnlySpan<byte> data, int id, string list)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public readonly int Remaining => _data.Length - _position;

        public int ReadInt()
        {
            var value = ReadUInt();
            if (value > int.MaxValue)
                throw Invalid("has a parameter that is too large");

            return (int)value;
        }

        public uint ReadUInt()
        {
            Ensure(4);
            var value = BinaryPrimitives.ReadUInt32BigEndian(_data[_position..]);
            _position += 4;
            return value;
        }

        public double ReadDouble()
        {
            Ensure(8);
            var value = BinaryPrimitives.ReadDoubleBigEndian(_data[_position..]);
            _position += 8;
            if (!double.IsFinite(value))
                throw Invalid("has a parameter that is not a finite number");

            return value;
        }

        public float ReadFloat()
        {
            Ensure(4);
            var value = BinaryPrimitives.ReadSingleBigEndian(_data[_position..]);
            _position += 4;
            if (!float.IsFinite(value))
                throw Invalid("has a parameter that is not a finite number");

            return value;
        }

        public ushort ReadShort()
        {
            Ensure(2);
            var value = BinaryPrimitives.ReadUInt16BigEndian(_data[_position..]);
            _position += 2;
            return value;
        }

        /// <summary>Checks that a count of elements of <paramref name="size"/> bytes fits in the remaining parameters.</summary>
        public void EnsureCount(long count, int size)
        {
            // Divided rather than multiplied: a count read from the file times the size can overflow (fuzz regression)
            if (count < 0 || count > Remaining / size)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"declares {count} values, more than its parameters hold"));
        }

        public readonly void EnsureEnd()
        {
            if (_position != _data.Length)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"has {_data.Length - _position} bytes of parameters after its last one"));
        }

        public readonly InvalidImageContentException Invalid(string problem)
            => DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The opcode {GetName((uint)id)} of the {list} of the DNG file {problem}."));

        private readonly void Ensure(int length)
        {
            if (Remaining < length)
                throw Invalid("has truncated parameters");
        }
    }

    private sealed class WarpRectilinear(double[][] coefficients, double centerX, double centerY) : Opcode(WarpRectilinearId)
    {
        public override int UnitsPerSample => 16;

        public static WarpRectilinear Read(ref ParameterReader reader)
        {
            var count = reader.ReadInt();
            if (count is < 1 or > 4)
                throw reader.Invalid(string.Create(CultureInfo.InvariantCulture, $"declares {count} coefficient sets; 1 to 4 are expected"));

            reader.EnsureCount((count * 6L) + 2, 8);
            var sets = new double[count][];
            for (var i = 0; i < count; i++)
            {
                sets[i] = [reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble()];
            }

            return new WarpRectilinear(sets, reader.ReadDouble(), reader.ReadDouble());
        }

        public override void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
        {
            CheckPlanes(image.Planes);
            using var source = DngPlanes.Create(context, image.Width, image.Height, image.Planes);
            image.Samples.CopyTo(source.Samples);
            Resample(source, image, values, context, work);
        }

        /// <summary>Checks that the opcode applies to an image.</summary>
        /// <exception cref="InvalidImageContentException">The number of coefficient sets is not 1 or the number of planes.</exception>
        public void CheckPlanes(int planes)
        {
            if (coefficients.Length != 1 && coefficients.Length != planes)
                throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The opcode WarpRectilinear of the DNG file has {coefficients.Length} coefficient sets for an image of {planes} planes."));
        }

        /// <summary>Computes rows of the warped image from the rows of the image that <see cref="GetSourceRows"/> gives.</summary>
        public void Resample(DngPlanes source, DngPlanes destination, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
        {
            work.Charge((long)destination.Samples.Length * UnitsPerSample);
            var (cx, cy, m) = GetCenter(destination.Width, destination.Height, centerX, centerY);
            var planes = destination.Planes;
            ReadOnlySpan<float> samples = source.Samples;
            for (var y = destination.FirstRow; y < destination.EndRow; y++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var row = destination.GetRow(y);
                for (var x = 0; x < destination.Width; x++)
                {
                    var dx = (x + 0.5 - cx) / m;
                    var dy = (y + 0.5 - cy) / m;
                    var r2 = (dx * dx) + (dy * dy);
                    for (var plane = 0; plane < planes; plane++)
                    {
                        var k = coefficients[coefficients.Length == 1 ? 0 : plane];
                        var f = k[0] + (k[1] * r2) + (k[2] * r2 * r2) + (k[3] * r2 * r2 * r2);
                        var tx = (k[4] * 2 * dx * dy) + (k[5] * (r2 + (2 * dx * dx)));
                        var ty = (k[5] * 2 * dx * dy) + (k[4] * (r2 + (2 * dy * dy)));
                        var sourceX = cx + (m * ((f * dx) + tx));
                        var sourceY = cy + (m * ((f * dy) + ty));
                        row[(x * planes) + plane] = ClipToRange((float)SampleBilinear(source, samples, sourceX - 0.5, sourceY - 0.5, plane), values);
                    }
                }
            }
        }

        /// <summary>
        /// Gets the rows of the image that hold every sample <see cref="Resample"/> reads for some rows, by interval
        /// arithmetic on parts of the rows: a little more than the ones it reads, and all of them when the bounds overflow.
        /// </summary>
        public (int First, int End) GetSourceRows(int width, int height, int first, int end)
        {
            const int Parts = 32;
            var (cx, cy, m) = GetCenter(width, height, centerX, centerY);
            var dy = new Interval((first + 0.5 - cy) / m, (end - 0.5 - cy) / m);
            var low = double.PositiveInfinity;
            var high = double.NegativeInfinity;
            for (var part = 0; part < Parts; part++)
            {
                var left = (int)((long)width * part / Parts);
                var right = (int)((long)width * (part + 1) / Parts);
                if (left == right)
                    continue;

                var dx = new Interval((left + 0.5 - cx) / m, (right - 0.5 - cx) / m);
                var r2 = dx.Square() + dy.Square();
                foreach (var k in coefficients)
                {
                    var f = new Interval(k[0], k[0]) + (r2 * k[1]) + (r2 * r2 * k[2]) + (r2 * r2 * r2 * k[3]);
                    var ty = (dx * dy * (k[5] * 2)) + ((r2 + (dy.Square() * 2)) * k[4]);
                    var position = ((f * dy) + ty) * m;

                    // The rounding errors of the position, of the terms that may cancel each other out, and of the bounds
                    var magnitude = Math.Abs(cy) + (m * (((Math.Abs(k[0]) + (Math.Abs(k[1]) * r2.High) + (Math.Abs(k[2]) * r2.High * r2.High) + (Math.Abs(k[3]) * r2.High * r2.High * r2.High)) * dy.Magnitude) + (3 * (Math.Abs(k[4]) + Math.Abs(k[5])) * r2.High)));
                    var margin = 1 + (magnitude * 1e-12);
                    low = Math.Min(low, cy + position.Low - margin);
                    high = Math.Max(high, cy + position.High + margin);
                }
            }

            if (!double.IsFinite(low) || !double.IsFinite(high))
                return (0, height);

            var firstRow = (int)Math.Clamp(Math.Floor(low), 0, height - 1);
            return (firstRow, (int)Math.Clamp(Math.Ceiling(high) + 1, firstRow + 1, height));
        }
    }

    /// <summary>The numbers from <paramref name="Low"/> to <paramref name="High"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Interval(double Low, double High)
    {
        public double Magnitude => Math.Max(Math.Abs(Low), Math.Abs(High));

        public static Interval operator +(Interval left, Interval right) => new(left.Low + right.Low, left.High + right.High);

        public static Interval operator *(Interval left, double right) => right >= 0 ? new(left.Low * right, left.High * right) : new(left.High * right, left.Low * right);

        public static Interval operator *(Interval left, Interval right)
        {
            var (a, b, c, d) = (left.Low * right.Low, left.Low * right.High, left.High * right.Low, left.High * right.High);
            return new(Math.Min(Math.Min(a, b), Math.Min(c, d)), Math.Max(Math.Max(a, b), Math.Max(c, d)));
        }

        public Interval Square()
        {
            var magnitude = Magnitude;
            var smallest = Low <= 0 && High >= 0 ? 0 : Math.Min(Math.Abs(Low), Math.Abs(High));
            return new(smallest * smallest, magnitude * magnitude);
        }
    }

    /// <summary>The stage that warps the image of another one: it keeps the rows of that image that its next rows are computed from.</summary>
    private sealed class WarpSource : DngRowSource
    {
        private readonly DngRowSource _source;
        private readonly WarpRectilinear _warp;
        private readonly DngSampleValues _values;
        private readonly OpcodeWork _work;

        // The rows of the source that each band needs, the first one being also the first one that the bands after it need
        private readonly (int First, int End)[] _bands;

        public WarpSource(DngRowSource source, WarpRectilinear warp, DngSampleValues values, OpcodeWork work, ImageCodecContext context)
            : base(context, source.Width, source.Height, source.Planes)
        {
            warp.CheckPlanes(source.Planes);
            _source = source;
            _warp = warp;
            _values = values;
            _work = work;
            _bands = new (int, int)[(Height + BandRows - 1) / BandRows];
            var next = Height;
            for (var i = _bands.Length - 1; i >= 0; i--)
            {
                var (first, end) = warp.GetSourceRows(Width, Height, i * BandRows, Math.Min((i + 1) * BandRows, Height));
                next = Math.Min(next, first);
                _bands[i] = (next, end);
                source.Reserve(end - next);
            }
        }

        protected override void Compute(DngPlanes rows)
        {
            var (first, end) = _bands[rows.FirstRow / BandRows];
            _warp.Resample(_source.GetRows(first, end), rows, _values, Context, _work);
            if (rows.EndRow == Height)
            {
                _source.Complete();
            }
        }

        protected override void Dispose(bool disposing)
        {
            _source.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class FixVignetteRadial(double[] k, double centerX, double centerY) : Opcode(FixVignetteRadialId)
    {
        public override int UnitsPerSample => 3;

        public static FixVignetteRadial Read(ref ParameterReader reader)
        {
            double[] k = [reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble()];
            return new FixVignetteRadial(k, reader.ReadDouble(), reader.ReadDouble());
        }

        public override void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
        {
            work.Charge((long)image.Samples.Length * UnitsPerSample);
            var (cx, cy, m) = GetCenter(image.Width, image.Height, centerX, centerY);
            for (var y = image.FirstRow; y < image.EndRow; y++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var row = image.GetRow(y);
                for (var x = 0; x < image.Width; x++)
                {
                    var r2 = (((x + 0.5 - cx) * (x + 0.5 - cx)) + ((y + 0.5 - cy) * (y + 0.5 - cy))) / (m * m);
                    var gain = 1 + (r2 * (k[0] + (r2 * (k[1] + (r2 * (k[2] + (r2 * (k[3] + (r2 * k[4])))))))));
                    for (var plane = 0; plane < image.Planes; plane++)
                    {
                        row[(x * image.Planes) + plane] = ClipToRange((float)(gain * row[(x * image.Planes) + plane]), values);
                    }
                }
            }
        }
    }

    private sealed class FixBadPixels(uint? constant, int bayerPhase, (int Row, int Column)[] points, Rectangle[] rectangles, int id) : Opcode(id)
    {
        private const int UnitsPerRepair = 10;

        // A sample compared with the constant or marked, and repaired
        public override int UnitsPerSample => 2 + UnitsPerRepair;

        public static FixBadPixels ReadConstant(ref ParameterReader reader)
        {
            var constant = reader.ReadUInt();
            var phase = ReadPhase(ref reader);
            return new FixBadPixels(constant, phase, [], [], FixBadPixelsConstantId);
        }

        public static FixBadPixels ReadList(ref ParameterReader reader)
        {
            var phase = ReadPhase(ref reader);
            var pointCount = reader.ReadInt();
            var rectangleCount = reader.ReadInt();
            if (rectangleCount > MaxOpcodes)
                throw reader.Invalid(string.Create(CultureInfo.InvariantCulture, $"declares {rectangleCount} rectangles; at most {MaxOpcodes} are read"));

            reader.EnsureCount((pointCount * 2L) + (rectangleCount * 4L), 4);
            var points = new (int, int)[pointCount];
            for (var i = 0; i < points.Length; i++)
            {
                points[i] = (reader.ReadInt(), reader.ReadInt());
            }

            var rectangles = new Rectangle[rectangleCount];
            for (var i = 0; i < rectangles.Length; i++)
            {
                var (top, left, bottom, right) = (reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadInt());
                if (bottom < top || right < left)
                    throw reader.Invalid("declares a reversed rectangle");

                rectangles[i] = Rectangle.FromLTRB(left, top, right, bottom);
            }

            return new FixBadPixels(constant: null, phase, points, rectangles, FixBadPixelsListId);
        }

        public override void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
        {
            if (image.Planes != 1)
                throw DngFormat.Invalid("The opcode FixBadPixels of the DNG file applies to an image of a Bayer pattern, which has one plane.");

            // The bad pixels, marked first in a bit mask charged to the scope so that a bad pixel is never the neighbor
            // another one is repaired from: a repair reads good pixels only, so it is written in place
            var width = image.Width;
            var height = image.Height;
            var pixels = (long)width * height;

            // The mask is cleared and searched whole, 64 pixels in about one unit
            work.Charge((constant is null ? 0 : pixels * 2) + (pixels / 64) + points.Length);
            using var buffer = context.Scope.Rent((int)(((long)width * height + 7) / 8), AllocationKind.DecoderState, clear: true);
            var mask = buffer.Span;
            long marks = 0;
            if (constant is { } value)
            {
                var marked = values == DngSampleValues.StoredFloats ? value : (float)(value / 65535.0);
                for (var y = 0; y < height; y++)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    var row = image.GetRow(y);
                    for (var x = 0; x < width; x++)
                    {
                        if (row[x] == marked)
                        {
                            Mark(mask, x, y);
                        }
                    }
                }
            }

            foreach (var (row, column) in points)
            {
                if (row < height && column < width)
                {
                    Mark(mask, column, row);
                }
            }

            // The rectangles of a row, by their left side: a pixel that several rectangles cover is marked once
            var visible = rectangles
                .Where(rectangle => rectangle.Left < width && rectangle.Top < height && rectangle.Right > rectangle.Left && rectangle.Bottom > rectangle.Top)
                .OrderBy(rectangle => rectangle.Left)
                .ToArray();
            if (visible.Length > 0)
            {
                var top = visible.Min(rectangle => rectangle.Top);
                var bottom = Math.Min(visible.Max(rectangle => rectangle.Bottom), height);
                var covered = visible.Sum(rectangle => (long)(Math.Min(rectangle.Bottom, height) - rectangle.Top) * (Math.Min(rectangle.Right, width) - rectangle.Left));
                work.Charge(((long)(bottom - top) * visible.Length) + (2 * Math.Min(covered, pixels)));
                for (var y = top; y < bottom; y++)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    var marked = 0;
                    foreach (var rectangle in visible)
                    {
                        if (y < rectangle.Top || y >= rectangle.Bottom)
                            continue;

                        var right = Math.Min(rectangle.Right, width);
                        for (var x = Math.Max(rectangle.Left, marked); x < right; x++)
                        {
                            Mark(mask, x, y);
                        }

                        marked = Math.Max(marked, right);
                    }
                }
            }

            if (marks == 0)
                return;

            // A pixel marked twice is counted twice, never beyond the pixels of the image
            work.Charge(Math.Min(marks, pixels) * UnitsPerRepair);
            var lastRow = -1;
            for (var i = mask.IndexOfAnyExcept((byte)0); i >= 0;)
            {
                for (int bits = mask[i]; bits != 0; bits &= bits - 1)
                {
                    var (row, column) = Math.DivRem(((long)i * 8) + BitOperations.TrailingZeroCount(bits), width);
                    var (x, y) = ((int)column, (int)row);
                    if (y != lastRow)
                    {
                        context.CancellationToken.ThrowIfCancellationRequested();
                        lastRow = y;
                    }

                    var sum = 0.0;
                    var count = 0;
                    AddNeighbor(mask, x - 2, y);
                    AddNeighbor(mask, x + 2, y);
                    AddNeighbor(mask, x, y - 2);
                    AddNeighbor(mask, x, y + 2);
                    if (IsGreen(x, y))
                    {
                        AddNeighbor(mask, x - 1, y - 1);
                        AddNeighbor(mask, x + 1, y - 1);
                        AddNeighbor(mask, x - 1, y + 1);
                        AddNeighbor(mask, x + 1, y + 1);
                    }

                    if (count > 0)
                    {
                        image[x, y, 0] = ClipToRange((float)(sum / count), values);
                    }

                    void AddNeighbor(ReadOnlySpan<byte> mask, int nx, int ny)
                    {
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height || IsMarked(mask, nx, ny))
                            return;

                        sum += image[nx, ny, 0];
                        count++;
                    }
                }

                var next = mask[(i + 1)..].IndexOfAnyExcept((byte)0);
                i = next < 0 ? -1 : i + 1 + next;
            }

            void Mark(Span<byte> mask, int x, int y)
            {
                var index = ((long)y * width) + x;
                mask[(int)(index >> 3)] |= (byte)(1 << (int)(index & 7));
                marks++;
            }

            bool IsMarked(ReadOnlySpan<byte> mask, int x, int y)
            {
                var index = ((long)y * width) + x;
                return (mask[(int)(index >> 3)] & (1 << (int)(index & 7))) != 0;
            }
        }

        private static int ReadPhase(ref ParameterReader reader)
        {
            var phase = reader.ReadInt();
            if (phase > 3)
                throw reader.Invalid(string.Create(CultureInfo.InvariantCulture, $"declares the Bayer phase {phase}; 0 to 3 are expected"));

            return phase;
        }

        // Phases 0 and 3 start a row with red or blue, 1 and 2 with green
        private bool IsGreen(int x, int y) => ((x + y) % 2 == 0) == (bayerPhase is 1 or 2);
    }

    private sealed class MapTable(Area area, ushort[] table) : Opcode(MapTableId)
    {
        public override int UnitsPerSample => 5;

        public static MapTable Read(ref ParameterReader reader)
        {
            var area = Area.Read(ref reader);
            var size = reader.ReadInt();
            if (size is < 1 or > 65536)
                throw reader.Invalid(string.Create(CultureInfo.InvariantCulture, $"declares a table of {size} entries; 1 to 65,536 are expected"));

            reader.EnsureCount(size, 2);
            var table = new ushort[size];
            for (var i = 0; i < table.Length; i++)
            {
                table[i] = reader.ReadShort();
            }

            return new MapTable(area, table);
        }

        public override void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
            => ForEachSample(image, area, values, UnitsPerSample, work, (_, _, _, value) =>
            {
                var index = (int)Math.Clamp(Math.Round(value * 65535.0, MidpointRounding.AwayFromZero), 0, table.Length - 1);
                return table[index] / 65535.0;
            }, context.CancellationToken);
    }

    private sealed class MapPolynomial(Area area, double[] coefficients) : Opcode(MapPolynomialId)
    {
        public override int UnitsPerSample => 6;

        public static MapPolynomial Read(ref ParameterReader reader)
        {
            var area = Area.Read(ref reader);
            var degree = reader.ReadInt();
            if (degree > 8)
                throw reader.Invalid(string.Create(CultureInfo.InvariantCulture, $"declares a polynomial of degree {degree}; at most 8 is allowed"));

            reader.EnsureCount(degree + 1, 8);
            var coefficients = new double[degree + 1];
            for (var i = 0; i < coefficients.Length; i++)
            {
                coefficients[i] = reader.ReadDouble();
            }

            return new MapPolynomial(area, coefficients);
        }

        public override void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
            => ForEachSample(image, area, values, UnitsPerSample, work, (_, _, _, value) =>
            {
                // Horner's method, from the coefficient of the highest degree
                var result = 0.0;
                for (var i = coefficients.Length - 1; i >= 0; i--)
                {
                    result = (result * value) + coefficients[i];
                }

                return result;
            }, context.CancellationToken);
    }

    private sealed class GainMap(Area area, int pointsV, int pointsH, double spacingV, double spacingH, double originV, double originH, int mapPlanes, float[] gains) : Opcode(GainMapId)
    {
        public override int UnitsPerSample => 8;

        public static GainMap Read(ref ParameterReader reader)
        {
            var area = Area.Read(ref reader);
            var pointsV = reader.ReadInt();
            var pointsH = reader.ReadInt();
            var spacingV = reader.ReadDouble();
            var spacingH = reader.ReadDouble();
            var originV = reader.ReadDouble();
            var originH = reader.ReadDouble();
            var mapPlanes = reader.ReadInt();
            if (pointsV < 1 || pointsH < 1 || mapPlanes < 1 || !(spacingV > 0) || !(spacingH > 0))
                throw reader.Invalid("declares an empty gain map or a spacing that is not positive");

            // The product of the three counts can be larger than a long: it is then more than the parameters hold
            var points = (long)pointsV * pointsH;
            var count = points > long.MaxValue / mapPlanes ? long.MaxValue : points * mapPlanes;
            reader.EnsureCount(count, 4);
            var gains = new float[count];
            for (var i = 0; i < gains.Length; i++)
            {
                gains[i] = reader.ReadFloat();
            }

            return new GainMap(area, pointsV, pointsH, spacingV, spacingH, originV, originH, mapPlanes, gains);
        }

        public override void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
            => ForEachSample(image, area, values, UnitsPerSample, work, (x, y, plane, value) =>
            {
                var mapPlane = Math.Min(plane - area.Plane, mapPlanes - 1);
                var row = Math.Clamp(((((y + 0.5) / image.Height) - originV) / spacingV), 0, pointsV - 1);
                var column = Math.Clamp(((((x + 0.5) / image.Width) - originH) / spacingH), 0, pointsH - 1);
                var row0 = (int)Math.Floor(row);
                var column0 = (int)Math.Floor(column);
                var row1 = Math.Min(row0 + 1, pointsV - 1);
                var column1 = Math.Min(column0 + 1, pointsH - 1);
                var fy = row - row0;
                var fx = column - column0;
                var top = (Gain(row0, column0) * (1 - fx)) + (Gain(row0, column1) * fx);
                var bottom = (Gain(row1, column0) * (1 - fx)) + (Gain(row1, column1) * fx);
                return value * ((top * (1 - fy)) + (bottom * fy));

                double Gain(int r, int c) => gains[(((r * pointsH) + c) * mapPlanes) + mapPlane];
            }, context.CancellationToken);
    }

    private sealed class PerLine(Area area, float[] lineValues, bool isRow, bool isScale, int id) : Opcode(id)
    {
        public override int UnitsPerSample => 4;

        public static PerLine Read(ref ParameterReader reader, bool isRow, bool isScale)
        {
            var area = Area.Read(ref reader);
            var count = reader.ReadInt();
            reader.EnsureCount(count, 4);
            var values = new float[count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = reader.ReadFloat();
            }

            var expected = isRow ? Area.CountLines(area.Top, area.Bottom, area.RowPitch) : Area.CountLines(area.Left, area.Right, area.ColumnPitch);
            if (count != expected)
                throw reader.Invalid(string.Create(CultureInfo.InvariantCulture, $"declares {count} values for the {expected} {(isRow ? "rows" : "columns")} of its area"));

            return new PerLine(area, values, isRow, isScale, isRow ? (isScale ? ScalePerRowId : DeltaPerRowId) : (isScale ? ScalePerColumnId : DeltaPerColumnId));
        }

        public override void Apply(DngPlanes image, DngSampleValues values, ImageCodecContext context, OpcodeWork work)
            => ForEachSample(image, area, values, UnitsPerSample, work, (x, y, _, value) =>
            {
                var line = isRow ? (y - area.Top) / area.RowPitch : (x - area.Left) / area.ColumnPitch;
                return isScale ? value * lineValues[line] : value + lineValues[line];
            }, context.CancellationToken);
    }

    /// <summary>Applies a function to the samples of the area of an opcode, of the planes it selects, every pitch.</summary>
    private static void ForEachSample(DngPlanes image, Area area, DngSampleValues values, int unitsPerSample, OpcodeWork work, Func<int, int, int, double, double> map, CancellationToken cancellationToken)
    {
        var (top, left, bottom, right, planeEnd) = area.Clip(image);
        if (planeEnd <= area.Plane)
            return;

        // The area starts inside the image or after its end: its first row and column are the first ones the pitches select
        var rows = Area.CountLines(top, bottom, area.RowPitch);
        var columns = Area.CountLines(left, right, area.ColumnPitch);
        work.Charge((long)rows * columns * (planeEnd - area.Plane) * unitsPerSample);
        for (var i = 0; i < rows; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var y = top + (i * area.RowPitch);
            var row = image.GetRow(y);
            for (var j = 0; j < columns; j++)
            {
                var x = left + (j * area.ColumnPitch);
                for (var plane = area.Plane; plane < planeEnd; plane++)
                {
                    var index = (x * image.Planes) + plane;
                    row[index] = ClipToRange((float)map(x, y, plane, row[index]), values);
                }
            }
        }
    }

    /// <summary>
    /// Gets the optical center of a warp or a vignette correction and the distance from it to the farthest point of the
    /// image, in the continuous coordinates of the image: its rectangle goes from (0, 0) to (width, height), and the center
    /// of the pixel (x, y) is (x + 0.5, y + 0.5) (as the DNG SDK reads the "pixel coordinates" of the bounds).
    /// </summary>
    private static (double X, double Y, double Distance) GetCenter(int width, int height, double normalizedX, double normalizedY)
    {
        var cx = normalizedX * width;
        var cy = normalizedY * height;
        var mx = Math.Max(Math.Abs(cx), Math.Abs(width - cx));
        var my = Math.Max(Math.Abs(cy), Math.Abs(height - cy));
        var m = Math.Sqrt((mx * mx) + (my * my));
        return (cx, cy, m > 0 ? m : 1);
    }

    /// <summary>Samples a plane bilinearly; the positions outside the image take the samples of its nearest edge.</summary>
    private static double SampleBilinear(DngPlanes image, ReadOnlySpan<float> samples, double x, double y, int plane)
    {
        x = Math.Clamp(x, 0, image.Width - 1);
        y = Math.Clamp(y, 0, image.Height - 1);
        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var x1 = Math.Min(x0 + 1, image.Width - 1);
        var y1 = Math.Min(y0 + 1, image.Height - 1);
        var fx = x - x0;
        var fy = y - y0;
        var topRow = (((y0 - image.FirstRow) * image.Width) * image.Planes) + plane;
        var bottomRow = (((y1 - image.FirstRow) * image.Width) * image.Planes) + plane;
        var top = (samples[topRow + (x0 * image.Planes)] * (1 - fx)) + (samples[topRow + (x1 * image.Planes)] * fx);
        var bottom = (samples[bottomRow + (x0 * image.Planes)] * (1 - fx)) + (samples[bottomRow + (x1 * image.Planes)] * fx);
        return (top * (1 - fy)) + (bottom * fy);
    }
}
