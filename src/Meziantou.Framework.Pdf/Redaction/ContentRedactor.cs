using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Graphics;
using Meziantou.Framework.Pdf.Rendering.Images;
using Meziantou.Framework.Pdf.Text;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Redaction;

/// <summary>
/// Rewrites a content stream without what it paints in the areas of a redaction: the glyphs whose box or painted outline touches an area,
/// the subpaths that lie inside one (the paths that cross one are clipped), the pixels of the images under them, and the
/// same in the forms it paints, which are replaced by redacted copies. A form whose bounding box touches no area paints
/// nothing in the areas, but the text extraction reads its text wherever it is, and its images are found: only its glyphs
/// whose box touches an area are removed, and the pixels of its images. The replacement texts of the marked-content
/// sequences that lose content are removed with it.
/// </summary>
internal sealed class ContentRedactor : IDisposable
{
    private const int MaxFormDepth = 16;

    // The forms whose bounding box touches no area: as deep as the images are found
    private const int MaxClippedFormDepth = 32;

    // The work of a page, as for the text extraction: four bytes of content, an operator or a glyph
    private const long MaxOperations = 200_000_000;

    // The operators a form costs besides its content: a form of a few bytes can paint many others
    internal const int FormCost = 400;

    // The operators a copy of a form costs, besides its content and its XObjects: a new object, its dictionaries and its data
    internal const int FormCopyCost = 2_000;

    // How far from its place, in points, the clip that cuts an area out of what is painted can be
    private const double MaxClipError = 0.01;

    // The precision of the coordinates that a matrix computes. A number has 16 digits, and the readers multiply the matrix with
    // others of their own, each with its rounding
    internal const double CoordinatePrecision = 1e-12;

    // The precision of a sum of two numbers written with six decimals
    private const double WrittenPrecision = 1e-6;

    private static readonly PdfName MarkedContentAssociatedFiles = PdfName.Create("MCAF");

    // The entries of a form that its copies keep: what paints it and gives its place in the document. The others describe its
    // content for the applications: its name, the private data of the producer, the metadata, the files it was made from, the
    // page of another file or the OPI image it stands for
    private static readonly HashSet<PdfName> FormKeys =
    [
        PdfNames.Type, PdfNames.Subtype, PdfNames.BBox, PdfNames.Matrix, PdfNames.Resources,
        PdfName.Create("FormType"), PdfName.Create("Group"), PdfName.Create("OC"), PdfName.Create("StructParent"), PdfName.Create("StructParents"),
        PdfName.Create("Measure"), PdfName.Create("PtData"),
    ];

    // The entries of the property list of a sequence that lost content which stay: its structure element, its language, and the
    // kind and the place of an artifact (14.8.2.2)
    private static readonly HashSet<PdfName> PropertyKeys = [PdfName.Create("MCID"), PdfNames.Type, PdfNames.Subtype, PdfNames.BBox, PdfName.Create("Lang"), PdfName.Create("Attached")];

    // The operators of the contents (annex A), except the texts, the inline images and the marked content, which have operands of their own
    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal)
    {
        "b", "B", "b*", "B*", "BT", "BX", "c", "cm", "CS", "cs", "d", "d0", "d1", "Do", "EMC", "ET", "EX", "f", "F", "f*", "G", "g", "gs", "h", "i", "j", "J", "K", "k",
        "l", "m", "M", "n", "q", "Q", "re", "RG", "rg", "ri", "s", "S", "SC", "sc", "SCN", "scn", "sh", "T*", "Tc", "Td", "TD", "Tf", "TL", "Tm", "Tr", "Ts", "Tw", "Tz",
        "v", "w", "W", "W*", "y",
    };

    private readonly PdfDocument _document;

    // The areas the glyphs are chosen with, and those the paths, the shadings and the images lose: the same, except for the
    // redaction of a text, whose areas are made smaller to keep the glyphs around it
    private readonly PdfRectangle[] _textAreas;
    private readonly PdfRectangle[] _graphicsAreas;
    private readonly PdfRectangle _world;
    private readonly PdfRedactionResult _result;
    private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);
    private readonly RenderCache _renderCache;
    private readonly PaintedGlyphBounds _glyphBounds;
    // The decoded data of the forms, null when it cannot be decoded: a form can be painted many times
    private readonly Dictionary<PdfStream, byte[]?> _formData = new(ReferenceEqualityComparer.Instance);
    // The contents of the copies of the forms, and their resources: the copies are completed once all that is removed is known
    private readonly List<(RedactedContent Content, PdfDictionary Resources)> _copies = [];
    private readonly FormCopyCache _formCopies = new();

    // The property lists of the sequences that lost content, and their copies without what tells the content
    private readonly Dictionary<PdfDictionary, PdfDictionary> _properties = new(ReferenceEqualityComparer.Instance);

    // The redacted images: an image painted again with the same matrix loses the same pixels. The color spaces an image names
    // are those of the resources
    private readonly Dictionary<(PdfStream Image, PdfMatrix Matrix, PdfDictionary? Resources), (ImageRedactionKind Kind, PdfReference? Image)> _images = [];
    // The forms and the images that lost content, and one of the copies that replace each one: null when nothing replaces it
    private readonly Dictionary<PdfStream, PdfReference?> _replacements = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfStream> _decodedImages = new(ReferenceEqualityComparer.Instance);
    // The operators that clip out each area, and the matrix they were written for: the paths of a content often have the same.
    // Nothing can be clipped out with the default matrix, which has no inverse
    private readonly ContentOp[]?[] _exclusionClips;
    private PdfMatrix _exclusionClipMatrix;
    private PdfMatrix _exclusionClipInverse;
    private ExclusionClipSpace _exclusionClipSpace;
    // The areas the path being painted touches
    private readonly bool[] _touchedAreas;
    private readonly ContentMemoryBudget _memory;
    private long _operations;

    /// <param name="document">The document of the page.</param>
    /// <param name="textAreas">The areas whose glyphs are removed.</param>
    /// <param name="graphicsAreas">The areas whose paths, shadings and pixels are removed.</param>
    /// <param name="world">A rectangle that contains everything the page can show.</param>
    /// <param name="result">What is removed, updated.</param>
    /// <param name="renderCache">The fonts and the images the redaction reads, kept for the other pages of a batch.</param>
    public ContentRedactor(PdfDocument document, PdfRectangle[] textAreas, PdfRectangle[] graphicsAreas, PdfRectangle world, PdfRedactionResult result, RenderCache renderCache)
    {
        _renderCache = renderCache;
        _glyphBounds = new PaintedGlyphBounds(renderCache, Charge);
        renderCache.BeginPage();
        _document = document;
        _memory = ContentMemoryBudget.Create(document);
        _textAreas = textAreas;
        _graphicsAreas = graphicsAreas;
        _exclusionClips = new ContentOp[]?[graphicsAreas.Length];
        _touchedAreas = new bool[graphicsAreas.Length];
        _world = world;
        _result = result;
    }

    /// <summary>Gets the forms and the images that lost content, and one of the copies that replace each one, or <see langword="null"/> when nothing replaces it.</summary>
    public IReadOnlyDictionary<PdfStream, PdfReference?> Replacements => _replacements;

    public void Dispose() => _renderCache.EndPage();

    private void RemoveUnused(PdfStream source) => AddReplacement(source, copy: null);

    private void AddReplacement(PdfStream source, PdfReference? copy)
    {
        if (!_replacements.TryGetValue(source, out var other) || other is null)
        {
            _replacements[source] = copy;
        }
    }

    /// <summary>Redacts a content stream.</summary>
    /// <param name="content">The content.</param>
    /// <param name="resources">The resources of the content.</param>
    /// <param name="matrix">The transformation matrix at the start of the content, to the default user space of the page.</param>
    /// <param name="depth">The number of forms that paint the content.</param>
    /// <returns>The new content, or <see langword="null"/> when nothing of the content is in the areas.</returns>
    public RedactedContent? Redact(ReadOnlyMemory<byte> content, PdfDictionary? resources, PdfMatrix matrix, int depth)
    {
        var run = new ContentRun(this, resources, new GraphicsState { Ctm = matrix }, depth, isClippedOut: false);
        run.Execute(content);
        UnclosedSaveCount = run.UnclosedSaveCount;
        var result = run.Changed || run.HasUnmatchedRestore ? run.Build() : null;
        BalancedData = result?.Data;
        if (!run.Changed)
            return null;

        foreach (var (copyContent, copyResources) in _copies)
        {
            copyContent.ReplaceUnused(copyResources, _result, _properties, keepsXObjects: false, RemoveUnused);
            copyContent.ApplyTo(copyResources);
        }

        result!.ReplaceUnused(resources, _result, _properties, KeepsUnusedXObjects, RemoveUnused);
        return result;
    }

    /// <summary>Gets a value indicating whether the forms and the images that the content does not paint stay in its resources, as something else can use them.</summary>
    public bool KeepsUnusedXObjects { get; init; }

    /// <summary>Gets the number of <c>q</c> operators of the content that no <c>Q</c> ends.</summary>
    public int UnclosedSaveCount { get; private set; }

    /// <summary>Gets the content without its <c>Q</c> operators that end no <c>q</c>, or <see langword="null"/> when it does not change.</summary>
    public byte[]? BalancedData { get; private set; }

    /// <summary>Gets the data of a form, or <see langword="null"/> when it cannot be decoded and the form paints nothing in the areas.</summary>
    private byte[]? GetFormData(PdfStream form, bool isClippedOut)
    {
        if (_formData.TryGetValue(form, out var data) && (data is not null || isClippedOut))
            return data;

        try
        {
            data = form.GetDecodedData();
        }
        catch (Exception ex) when (isClippedOut && ex is (InvalidPdfContentException or UnsupportedPdfFeatureException))
        {
            // The text extraction does not read it either
            data = null;
        }

        _formData[form] = data;
        return data;
    }

    internal static bool Intersects(PdfRectangle box, PdfRectangle area) => box.Left < area.Right && box.Right > area.Left && box.Bottom < area.Top && box.Top > area.Bottom;

    /// <summary>Indicates whether a box that moves along a vector, backward, forward or both, touches an area at some point.</summary>
    internal static bool IntersectsAlong(PdfRectangle box, PdfRectangle area, double x, double y, bool backward, bool forward)
    {
        // The distances where the box touches the area horizontally, then vertically
        var low = backward ? double.NegativeInfinity : 0;
        var high = forward ? double.PositiveInfinity : 0;
        return Restrict(box.Left, box.Right, area.Left, area.Right, x) && Restrict(box.Bottom, box.Top, area.Bottom, area.Top, y);

        bool Restrict(double boxLow, double boxHigh, double areaLow, double areaHigh, double speed)
        {
            if (speed == 0)
                return boxLow < areaHigh && boxHigh > areaLow;

            var first = (areaLow - boxHigh) / speed;
            var last = (areaHigh - boxLow) / speed;
            low = Math.Max(low, Math.Min(first, last));
            high = Math.Min(high, Math.Max(first, last));
            return low < high;
        }
    }

    private static bool IntersectsAny(PdfRectangle box, PdfRectangle[] areas)
    {
        foreach (var area in areas)
        {
            if (Intersects(box, area))
                return true;
        }

        return false;
    }

    private bool IntersectsText(PdfRectangle box) => IntersectsAny(box, _textAreas);

    private bool IntersectsGraphics(PdfRectangle box) => IntersectsAny(box, _graphicsAreas);

    private bool IsInsideOneArea(PdfRectangle box)
    {
        foreach (var area in _graphicsAreas)
        {
            if (box.Left >= area.Left && box.Right <= area.Right && box.Bottom >= area.Bottom && box.Top <= area.Top)
                return true;
        }

        return false;
    }

    /// <summary>Gets the decoder of a font. Reading a font that was not read before is work.</summary>
    private PdfFontDecoder GetFont(PdfDictionary font)
    {
        var decoder = _document.TextDecoders.Get(font, out var weight);
        Charge(weight);
        return decoder;
    }

    private void Charge(long count)
    {
        _operations += count;
        if (_operations > MaxOperations)
            throw new PdfResourceLimitException($"The redaction of the page runs more than {MaxOperations} operators and glyphs");
    }

    /// <summary>Selects the areas a path can paint in: those its subpaths touch, or all of them when the points of one are not all known.</summary>
    private void SelectTouchedAreas(List<Subpath> subpaths, double expansion)
    {
        if (subpaths.Exists(subpath => subpath.HasUnknownPoints || !subpath.HasPoints))
        {
            _touchedAreas.AsSpan().Fill(true);
            return;
        }

        _touchedAreas.AsSpan().Clear();
        foreach (var subpath in subpaths)
        {
            var bounds = subpath.GetBounds(expansion);
            for (var i = 0; i < _graphicsAreas.Length; i++)
            {
                _touchedAreas[i] |= Intersects(bounds, _graphicsAreas[i]);
            }
        }
    }

    /// <summary>Selects the areas a region touches, or all of them when the region is not known.</summary>
    private void SelectTouchedAreas(PdfRectangle? region)
    {
        for (var i = 0; i < _graphicsAreas.Length; i++)
        {
            _touchedAreas[i] = region is not { } bounds || Intersects(bounds, _graphicsAreas[i]);
        }
    }

    /// <summary>Selects the coordinates of the clipping paths that cut the areas out of what is painted with a matrix.</summary>
    /// <returns><see langword="false"/> when no clipping path cuts the areas out: what is painted with the matrix must be removed.</returns>
    private bool TrySelectExclusionClip(PdfMatrix ctm)
    {
        if (!HasSameBits(_exclusionClipMatrix, ctm))
        {
            _exclusionClips.AsSpan().Clear();
            _exclusionClipMatrix = ctm;
            _exclusionClipSpace = GetExclusionClipSpace(ctm, out _exclusionClipInverse);
        }

        return _exclusionClipSpace is not ExclusionClipSpace.None;
    }

    private ExclusionClipSpace GetExclusionClipSpace(PdfMatrix ctm, out PdfMatrix inverse)
    {
        // The matrix is degenerate
        if (!ctm.TryInvert(out inverse))
            return ExclusionClipSpace.None;

        // The largest coordinates of the clip in user space, then of the terms whose sum gives them back in the space of the
        // page. The terms of a matrix that is almost degenerate are huge and cancel each other: only their rounding errors are
        // left. The comparisons are written so that a value that is not a number is rejected too
        var x = Math.Max(Math.Abs(_world.Left), Math.Abs(_world.Right));
        var y = Math.Max(Math.Abs(_world.Bottom), Math.Abs(_world.Top));
        var userX = (Math.Abs(inverse.A) * x) + (Math.Abs(inverse.C) * y) + Math.Abs(inverse.E);
        var userY = (Math.Abs(inverse.B) * x) + (Math.Abs(inverse.D) * y) + Math.Abs(inverse.F);
        var termsX = (Math.Abs(ctm.A) * userX) + (Math.Abs(ctm.C) * userY) + Math.Abs(ctm.E);
        var termsY = (Math.Abs(ctm.B) * userX) + (Math.Abs(ctm.D) * userY) + Math.Abs(ctm.F);
        if (!(Math.Max(termsX, termsY) * CoordinatePrecision <= MaxClipError))
            return ExclusionClipSpace.None;

        // A large scale enlarges the rounding of the numbers written, and a small one needs coordinates that the readers do not
        // draw: they ignore the points, and the path does not clip
        var scale = Math.Max(Math.Abs(ctm.A) + Math.Abs(ctm.C), Math.Abs(ctm.B) + Math.Abs(ctm.D));
        return scale * WrittenPrecision <= MaxClipError && Math.Max(userX, userY) <= ContentRenderer.MaxCoordinate ? ExclusionClipSpace.User : ExclusionClipSpace.Page;
    }

    /// <summary>Indicates whether matrices have the same bits: 0 and -0 are not written the same.</summary>
    private static bool HasSameBits(PdfMatrix left, PdfMatrix right) =>
        HasSameBits(left.A, right.A) && HasSameBits(left.B, right.B) && HasSameBits(left.C, right.C) && HasSameBits(left.D, right.D) && HasSameBits(left.E, right.E) && HasSameBits(left.F, right.F);

    private static bool HasSameBits(double left, double right) => BitConverter.DoubleToInt64Bits(left) == BitConverter.DoubleToInt64Bits(right);

    internal static PdfRectangle Transform(PdfMatrix matrix, PdfRectangle rectangle)
    {
        var (x1, y1) = matrix.Transform(rectangle.Left, rectangle.Bottom);
        var (x2, y2) = matrix.Transform(rectangle.Right, rectangle.Bottom);
        var (x3, y3) = matrix.Transform(rectangle.Left, rectangle.Top);
        var (x4, y4) = matrix.Transform(rectangle.Right, rectangle.Top);
        return new PdfRectangle(Math.Min(Math.Min(x1, x2), Math.Min(x3, x4)), Math.Min(Math.Min(y1, y2), Math.Min(y3, y4)), Math.Max(Math.Max(x1, x2), Math.Max(x3, x4)), Math.Max(Math.Max(y1, y2), Math.Max(y3, y4)));
    }

    private static PdfMatrix ReadMatrix(PdfArray? array) => array is { Count: 6 }
        ? new PdfMatrix(array.GetNumber(0), array.GetNumber(1), array.GetNumber(2), array.GetNumber(3), array.GetNumber(4), array.GetNumber(5))
        : PdfMatrix.Identity;

    /// <summary>The coordinates of the clipping paths that cut the areas out of what is painted.</summary>
    private enum ExclusionClipSpace
    {
        /// <summary>No clipping path cuts the areas out: the matrix is degenerate, or so close to it that the place of the areas is lost.</summary>
        None,

        /// <summary>The current user space.</summary>
        User,

        /// <summary>The default user space of the page: the coordinates in the current one cannot be written, or drawn.</summary>
        Page,
    }

    [StructLayout(LayoutKind.Auto)]
    private struct GraphicsState()
    {
        public PdfMatrix Ctm { get; set; } = PdfMatrix.Identity;

        public PdfMatrix TextMatrix { get; set; } = PdfMatrix.Identity;

        public PdfMatrix LineMatrix { get; set; } = PdfMatrix.Identity;

        // The widths of glyphs shown since the start of the line are not known: the text can be farther than the text matrix
        // says, toward the positive or the negative x of the text space
        public bool CanBeAfter { get; set; }

        public bool CanBeBefore { get; set; }

        // A glyph whose width is not known was removed: nothing can replace its displacement, so the rest of the line is removed
        public bool IsRestOfLineRemoved { get; set; }

        public double CharacterSpacing { get; set; }

        public double WordSpacing { get; set; }

        public double HorizontalScaling { get; set; } = 1;

        public double Leading { get; set; }

        public double Rise { get; set; }

        public double FontSize { get; set; } = 1;

        public PdfFontDecoder? Font { get; set; }

        public PdfDictionary? FontDictionary { get; set; }

        public int TextRenderingMode { get; set; }

        // The name of the font resource, when the font was set by Tf
        public PdfName? FontName { get; set; }

        public double LineWidth { get; set; } = 1;

        public double MiterLimit { get; set; } = 10;

        // A rectangle that contains the current clipping region, in default user space, or null when it is not known
        public PdfRectangle? Clip { get; set; }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ContentOp(string Name, PdfObject[] Operands, ReadOnlyMemory<byte> InlineData = default);

    private sealed class Subpath
    {
        public List<ContentOp> Ops { get; } = [];

        public double StartX { get; init; }

        public double StartY { get; init; }

        /// <summary>Gets a value indicating whether the subpath starts with a segment without a current point, or with a point that cannot be read.</summary>
        public bool HasNoStart { get; init; }

        public double Left { get; private set; } = double.PositiveInfinity;

        public double Bottom { get; private set; } = double.PositiveInfinity;

        public double Right { get; private set; } = double.NegativeInfinity;

        public double Top { get; private set; } = double.NegativeInfinity;

        public bool HasPoints => Left <= Right;

        /// <summary>Gets or sets a value indicating whether the points of an operator cannot be read: readers may paint others.</summary>
        public bool HasUnknownPoints { get; set; }

        /// <summary>Adds a point of user space. The readers do not agree on a point beyond the coordinates they draw: the renderer ignores its operator, so that a clipping path made of it does not clip.</summary>
        public void AddPoint(PdfMatrix matrix, double x, double y)
        {
            HasUnknownPoints |= !(Math.Abs(x) <= ContentRenderer.MaxCoordinate && Math.Abs(y) <= ContentRenderer.MaxCoordinate);
            AddPoint(matrix.Transform(x, y));
        }

        private void AddPoint((double X, double Y) point)
        {
            Left = Math.Min(Left, point.X);
            Right = Math.Max(Right, point.X);
            Bottom = Math.Min(Bottom, point.Y);
            Top = Math.Max(Top, point.Y);
        }

        public PdfRectangle GetBounds(double expansion) => new(Left - expansion, Bottom - expansion, Right + expansion, Top + expansion);
    }

    /// <summary>The redaction of one content stream.</summary>
    private sealed class ContentRun
    {
        private static readonly PdfName Lw = PdfName.Create("LW");
        private static readonly PdfName Ml = PdfName.Create("ML");
        private static readonly PdfName G = PdfName.Create("G");
        private static readonly PdfName E = PdfName.Create("E");

        private readonly ContentRedactor _owner;
        private readonly PdfDictionary? _resources;
        private readonly int _depth;

        // The bounding box of a form that contains the content touches no area: nothing is painted in the areas
        private readonly bool _isClippedOut;
        private readonly List<ContentOp> _ops = [];
        private long _memory;
        private readonly Stack<GraphicsState> _states = new();
        private readonly List<Subpath> _subpaths = [];
        private readonly List<int> _markedContent = [];
        private readonly HashSet<int> _redactedMarkedContent = [];
        private readonly List<(PdfName Category, PdfName Name, PdfObject Value)> _added = [];
        private readonly HashSet<(PdfName Category, PdfName Name)> _replaced = [];
        private GraphicsState _state;
        private Subpath? _current;
        private double _currentX;
        private double _currentY;
        private bool _hasCurrentPoint;

        // A path that no operator painted was removed: the next one is, and the clipping path of one of them becomes empty
        private bool _lostPath;
        private bool _lostPathClips;

        // The path of the new content that no operator painted: some readers add it to the next one, and paint both with the
        // state and the transformation matrix that the painting operator finds. A path that the redaction writes would end it
        private readonly List<Subpath> _unpaintedSubpaths = [];
        private PdfMatrix _unpaintedPathMatrix;
        private bool _unpaintedPathClips;
        private bool _unpaintedPathMoved;
        private string? _pendingClip;
        private int _nextName = 1;

        // The parts of the text being shown, kept for the next text
        private readonly List<TextPiece> _pieces = [];

        // The displacements written after the last glyph kept: the last number of a TJ operator (no operator to remove), or the
        // operators that only move the text. They tell the width of the glyphs removed, and are needed only by a glyph
        // shown before the next operator that sets the position of the
        // text. Each has the number of states saved when it was written: a Q restores the text matrix.
        private readonly List<(int Index, int Count, int Depth)> _trailingDisplacements = [];

        // The text object lost glyphs shown in a clipping mode, and it keeps one that paints: the glyphs are the clipping path
        // of what follows the text object (9.3.6)
        private bool _lostClippingGlyphs;
        private bool _hasClippingGlyph;

        // The names given to the copies: a copy painted several times has one
        private readonly Dictionary<PdfReference, PdfName> _copyNames = [];

        // A form kept as it is that has no resources uses those of the content
        private readonly HashSet<(PdfName Category, PdfName Name)> _usedByForms = [];

        // Something that cannot be read uses the resources of the content: they all stay
        private bool _hasUnknownUse;

        public ContentRun(ContentRedactor owner, PdfDictionary? resources, GraphicsState state, int depth, bool isClippedOut)
        {
            _owner = owner;
            _resources = resources;
            _depth = depth;
            _isClippedOut = isClippedOut;
            _state = state;
        }

        public int UnclosedSaveCount => _states.Count;

        /// <summary>Gets a value indicating whether a <c>Q</c> that ends no <c>q</c> is removed.</summary>
        public bool HasUnmatchedRestore { get; private set; }

        /// <summary>Gets a value indicating whether the content lost something of the areas.</summary>
        public bool Changed { get; private set; }

        /// <summary>
        /// Gets a value indicating whether a form that paints one of the forms that contain it, outside the areas, is
        /// removed. It shows nothing, but it would show the original in a copy of that form, so it matters only when a form
        /// that contains it changes.
        /// </summary>
        public bool HasRecursionRemoved { get; private set; }

        public void Execute(ReadOnlyMemory<byte> content)
        {
            _owner.Charge((content.Length / 4) + 1);
            var reader = new ContentStreamReader(content);
            var operands = new List<PdfObject>();
            while (reader.TryRead(operands, out var name))
            {
                _owner.Charge(1);
                _memory += reader.OperationMemory;
                _owner._memory.Charge(reader.OperationMemory);
                Process(name, operands);
            }

            // A path the content does not paint is kept as it is
            FlushUnpaintedPath();
            DropTrailingDisplacements(depth: 0);
        }

        /// <summary>Gives back the memory of the operations, once the content is built.</summary>
        public void ReleaseMemory()
        {
            _owner._memory.Release(_memory);
            _memory = 0;
        }

        private void Process(string name, List<PdfObject> operands)
        {
            switch (name)
            {
                case "m" or "l" or "c" or "v" or "y" or "h" or "re":
                    AddPathOperator(name, operands);
                    return;
                case "W" or "W*":
                    _pendingClip = name;
                    return;
                case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n":
                    PaintPath(name);
                    return;
            }

            // The operators of the graphics state and of the colors do not end a path: readers paint it with the state
            // the painting operator finds (and with the transformation matrix of each point). They do not change the
            // points of the path, so they are written before it. The other operators end a path that is not painted.
            if (!IsStateOperator(name))
            {
                RemoveUnpaintedPath();
                KeepUnpaintedPath();
            }

            switch (name)
            {
                case "q":
                    _states.Push(_state);
                    break;
                case "Q":
                    // The readers ignore a Q without a q: in the new content, it would end the q written before it
                    if (_states.Count == 0)
                    {
                        HasUnmatchedRestore = true;
                        return;
                    }

                    // The text matrix is restored too
                    DropTrailingDisplacements();
                    _state = _states.Pop();
                    break;
                case "cm" when operands.Count >= 6:
                    _state.Ctm = ReadOperandMatrix(operands) * _state.Ctm;
                    break;
                case "w" when operands.Count >= 1:
                    _state.LineWidth = Number(operands, 0);
                    break;
                case "M" when operands.Count >= 1:
                    _state.MiterLimit = Number(operands, 0);
                    break;
                case "gs" when operands.Count >= 1 && operands[^1] is PdfName stateName:
                    ApplyExtGState(stateName);
                    break;
                case "BT":
                    DropTrailingDisplacements();
                    _state.LineMatrix = PdfMatrix.Identity;
                    StartLine();
                    break;
                case "ET":
                    // The text matrix stays until the next BT: readers show a text outside a text object with it
                    Emit(name, operands);
                    EndTextClip();
                    return;
                case "Tc" when operands.Count >= 1:
                    _state.CharacterSpacing = Number(operands, 0);
                    break;
                case "Tw" when operands.Count >= 1:
                    _state.WordSpacing = Number(operands, 0);
                    break;
                case "Tz" when operands.Count >= 1:
                    _state.HorizontalScaling = Number(operands, 0) / 100;
                    break;
                case "TL" when operands.Count >= 1:
                    _state.Leading = Number(operands, 0);
                    break;
                case "Ts" when operands.Count >= 1:
                    _state.Rise = Number(operands, 0);
                    break;
                case "Tr" when operands.Count >= 1:
                    _state.TextRenderingMode = (int)Number(operands, 0);
                    break;
                case "Tf" when operands.Count >= 2:
                    _state.FontSize = Number(operands, 1);
                    _state.FontName = operands[0] as PdfName;
                    _state.FontDictionary = _state.FontName is { } fontName ? _resources?.Get<PdfDictionary>(PdfNames.Font)?.Get<PdfDictionary>(fontName) : null;
                    _state.Font = _state.FontDictionary is { } font ? _owner.GetFont(font) : null;
                    break;
                case "Td" when operands.Count >= 2:
                    MoveText(Number(operands, 0), Number(operands, 1));
                    break;
                case "TD" when operands.Count >= 2:
                    _state.Leading = -Number(operands, 1);
                    MoveText(Number(operands, 0), Number(operands, 1));
                    break;
                case "Tm" when operands.Count >= 6:
                    DropTrailingDisplacements();
                    _state.LineMatrix = ReadOperandMatrix(operands);
                    StartLine();
                    break;
                case "T*":
                    MoveText(0, -_state.Leading);
                    break;
                case "Tj" or "'" when operands.Count >= 1 && operands[^1] is PdfString:
                case "\"" when operands.Count >= 3 && operands[^1] is PdfString:
                case "TJ" when operands.Count >= 1 && operands[^1] is PdfArray:
                    ShowText(name, operands);
                    return;
                case "sh" when !_isClippedOut:
                    PaintShading(operands);
                    return;
                case "BMC" or "BDC":
                    _markedContent.Add(_ops.Count);
                    break;
                case "EMC":
                    if (_markedContent.Count > 0)
                    {
                        _markedContent.RemoveAt(_markedContent.Count - 1);
                    }

                    break;
                case "Do" when operands.Count >= 1 && operands[^1] is PdfName xobjectName:
                    PaintXObject(xobjectName, operands);
                    return;
                case "BI" when operands.Count == 2 && operands[0] is PdfDictionary inline && operands[1] is PdfString data:
                    PaintInlineImage(inline, data);
                    return;
            }

            Emit(name, operands);
        }

        private static bool IsStateOperator(string name) => name is "w" or "J" or "j" or "M" or "d" or "ri" or "i" or "gs" or "CS" or "cs" or "SC" or "SCN" or "sc" or "scn" or "G" or "g" or "RG" or "rg" or "K" or "k";

        private void Emit(string name, List<PdfObject> operands) => _ops.Add(new ContentOp(name, [.. operands]));

        private void Emit(string name, params PdfObject[] operands) => _ops.Add(new ContentOp(name, operands));

        /// <summary>Marks the marked-content sequences that are open as having lost content: their replacement texts are removed.</summary>
        private void MarkRemoval()
        {
            Changed = true;
            foreach (var index in _markedContent)
            {
                _redactedMarkedContent.Add(index);
            }
        }

        private void ApplyExtGState(PdfName name)
        {
            if (_resources?.Get<PdfDictionary>(PdfNames.ExtGState)?.Get<PdfDictionary>(name) is not { } state)
                return;

            // The group of a soft mask without resources uses those of the content
            if (state.GetResolved(PdfNames.SMask) is PdfDictionary softMask && softMask.GetResolved(G) is PdfStream group && group.Dictionary.Get<PdfDictionary>(PdfNames.Resources) is null)
            {
                _hasUnknownUse = true;
            }

            if (state.GetResolved(Lw) is PdfNumber lineWidth)
            {
                _state.LineWidth = lineWidth.DoubleValue;
            }

            if (state.GetResolved(Ml) is PdfNumber miterLimit)
            {
                _state.MiterLimit = miterLimit.DoubleValue;
            }

            if (ExtGStateFont.TryGet(state, out var fontDictionary, out var size))
            {
                _state.FontDictionary = fontDictionary;
                _state.Font = _owner.GetFont(fontDictionary);
                _state.FontName = null;
                _state.FontSize = size;
            }
        }

        private void MoveText(double x, double y)
        {
            DropTrailingDisplacements();
            _state.LineMatrix = PdfMatrix.CreateTranslation(x, y) * _state.LineMatrix;
            StartLine();
        }

        /// <summary>Moves to the start of the line, whose position does not depend on the glyphs shown before.</summary>
        private void StartLine()
        {
            _state.TextMatrix = _state.LineMatrix;
            _state.CanBeAfter = false;
            _state.CanBeBefore = false;
            _state.IsRestOfLineRemoved = false;
        }

        // Paths

        private void AddPathOperator(string name, List<PdfObject> operands)
        {
            var op = new ContentOp(name, [.. operands]);
            var ctm = _state.Ctm;
            var valid = AllNumbers(operands);
            switch (name)
            {
                case "m":
                    _current = new Subpath { StartX = Number(operands, 0), StartY = Number(operands, 1), HasNoStart = !valid || operands.Count < 2 };
                    _subpaths.Add(_current);
                    _current.Ops.Add(op);
                    _current.HasUnknownPoints = !valid || operands.Count != 2;
                    if (valid && operands.Count >= 2)
                    {
                        _currentX = Number(operands, 0);
                        _currentY = Number(operands, 1);
                        _hasCurrentPoint = true;
                        _current.AddPoint(ctm, _currentX, _currentY);
                    }

                    return;
                case "re":
                    var rectangle = new Subpath { StartX = Number(operands, 0), StartY = Number(operands, 1) };
                    _subpaths.Add(rectangle);
                    rectangle.Ops.Add(op);
                    rectangle.HasUnknownPoints = !valid || operands.Count != 4;
                    if (valid && operands.Count >= 4)
                    {
                        var (x, y, width, height) = (Number(operands, 0), Number(operands, 1), Number(operands, 2), Number(operands, 3));
                        rectangle.AddPoint(ctm, x, y);
                        rectangle.AddPoint(ctm, x + width, y);
                        rectangle.AddPoint(ctm, x, y + height);
                        rectangle.AddPoint(ctm, x + width, y + height);
                        _currentX = x;
                        _currentY = y;
                        _hasCurrentPoint = true;
                    }

                    // The rectangle is a closed subpath: a segment after it starts a new one at its first corner
                    _current = null;
                    return;
            }

            if (_current is null)
            {
                // Some readers start the segment from the end of the path that no operator painted
                _current = new Subpath { StartX = _currentX, StartY = _currentY, HasNoStart = !_hasCurrentPoint, HasUnknownPoints = !_hasCurrentPoint && _unpaintedSubpaths.Count > 0 && name != "h" };
                _current.AddPoint(ctm, _currentX, _currentY);
                _subpaths.Add(_current);
            }

            _current.Ops.Add(op);
            if (name == "h")
            {
                _currentX = _current.StartX;
                _currentY = _current.StartY;
                _current = null;
                return;
            }

            _current.HasUnknownPoints |= !valid || operands.Count != name switch { "l" => 2, "c" => 6, _ => 4 };
            if (!valid)
                return;

            // The control points of a curve contain it (its convex hull)
            for (var i = 0; i + 1 < operands.Count; i += 2)
            {
                _current.AddPoint(ctm, Number(operands, i), Number(operands, i + 1));
            }

            if (operands.Count >= 2)
            {
                _currentX = Number(operands, operands.Count - 2);
                _currentY = Number(operands, operands.Count - 1);
            }
        }

        /// <summary>
        /// Removes a path that touches the areas when an operator ends it before it is painted: some readers keep it, and add
        /// it to the next one. That one is removed too: without the first, it would not paint, nor clip to, the same shape.
        /// </summary>
        private void RemoveUnpaintedPath()
        {
            if (_isClippedOut || (_subpaths.Count == 0 && _pendingClip is null))
                return;

            var expansion = GetStrokeExpansion();
            if (!_lostPath && !_subpaths.Exists(subpath => subpath.HasUnknownPoints || (subpath.HasPoints && _owner.IntersectsGraphics(subpath.GetBounds(expansion)))))
                return;

            _owner._result.RemovedPathCount += _subpaths.Count;
            MarkRemoval();
            Changed = true;
            _lostPath = true;
            _lostPathClips |= _pendingClip is not null;
            ClearPath();
        }

        private void FlushUnpaintedPath()
        {
            if (_subpaths.Count == 0 && _pendingClip is null)
                return;

            foreach (var subpath in _subpaths)
            {
                _ops.AddRange(subpath.Ops);
            }

            if (_pendingClip is not null)
            {
                Emit(_pendingClip);
            }

            ClearPath();
        }

        private void ClearPath()
        {
            _subpaths.Clear();
            _current = null;
            _hasCurrentPoint = false;
            _pendingClip = null;
        }

        private bool HasUnpaintedPath => _unpaintedSubpaths.Count > 0 || _unpaintedPathClips;

        /// <summary>Writes a path that an operator ends before it is painted, and that touches no area where it is.</summary>
        private void KeepUnpaintedPath()
        {
            if (_subpaths.Count > 0)
            {
                _unpaintedPathMoved |= _unpaintedSubpaths.Count > 0 && !HasSameBits(_unpaintedPathMatrix, _state.Ctm);
                _unpaintedPathMatrix = _state.Ctm;
                _unpaintedSubpaths.AddRange(_subpaths);
            }

            _unpaintedPathClips |= _pendingClip is not null;
            FlushUnpaintedPath();
        }

        /// <summary>Indicates whether the path that no operator painted can paint in the areas with the matrix and the pen of the operator that paints it.</summary>
        private bool IsUnpaintedPathInAreas(double expansion)
        {
            return _unpaintedSubpaths.Count > 0
                && (_unpaintedPathMoved || !HasSameBits(_unpaintedPathMatrix, _state.Ctm) || _unpaintedSubpaths.Exists(subpath => subpath.HasPoints && _owner.IntersectsGraphics(subpath.GetBounds(expansion))));
        }

        private void ClearUnpaintedPath()
        {
            _unpaintedSubpaths.Clear();
            _unpaintedPathClips = false;
            _unpaintedPathMoved = false;
        }

        /// <summary>
        /// Ends the path that no operator painted, before the redaction writes a path of its own: the next path is removed, as
        /// it would not paint, nor clip to, the same shape without this one.
        /// </summary>
        private void EndUnpaintedPath()
        {
            if (!HasUnpaintedPath)
                return;

            Emit("n");
            _lostPath = true;
            _lostPathClips |= _unpaintedPathClips;
            ClearUnpaintedPath();
        }

        /// <summary>Removes the path being painted, a part of which was removed before. The clipping path it makes is empty.</summary>
        private void RemoveLostPath()
        {
            EndUnpaintedPath();
            _owner._result.RemovedPathCount += _subpaths.Count;
            if (_lostPathClips || _pendingClip is not null)
            {
                EmitClip([], "W");
            }

            _lostPath = false;
            _lostPathClips = false;
            ClearPath();
        }

        private void PaintPath(string paint)
        {
            if (_lostPath)
            {
                RemoveLostPath();
                return;
            }

            if (_pendingClip is not null)
            {
                IntersectClip();
            }

            if (_isClippedOut)
            {
                EmitPathAsIs(paint);
                return;
            }

            var stroke = paint is "S" or "s" or "B" or "B*" or "b" or "b*";
            var expansion = stroke ? GetStrokeExpansion() : 0;
            var removed = new bool[_subpaths.Count];
            var removedCount = 0;
            var crosses = IsUnpaintedPathInAreas(expansion);
            for (var i = 0; i < _subpaths.Count; i++)
            {
                var subpath = _subpaths[i];
                if (subpath.HasUnknownPoints)
                {
                    // The points that readers paint are not known: an operand that is not a number can be zero, or make them ignore
                    // the operator. The path can paint in all the areas
                    crosses = true;
                    continue;
                }

                if (!subpath.HasPoints)
                    continue;

                var bounds = subpath.GetBounds(expansion);
                if (_owner.IsInsideOneArea(bounds))
                {
                    // The subpath only paints inside the area: removing it changes nothing outside the area, whatever the
                    // fill rule, since the winding number of a point outside its bounding box is zero
                    removed[i] = true;
                    removedCount++;
                }
                else if (_owner.IntersectsGraphics(bounds))
                {
                    crosses = true;
                }
            }

            var clip = crosses && paint != "n";
            if (removedCount == 0 && !clip)
            {
                EmitPathAsIs(paint);
                return;
            }

            // A path that loses subpaths or is clipped loses content: the replacement text of its sequence could tell what
            MarkRemoval();
            if (HasUnpaintedPath)
            {
                RemoveLostPath();
                return;
            }

            _owner._result.RemovedPathCount += removedCount;

            Changed = true;
            var kept = new List<Subpath>(_subpaths.Count - removedCount);
            for (var i = 0; i < _subpaths.Count; i++)
            {
                if (!removed[i])
                {
                    kept.Add(_subpaths[i]);
                }
            }

            // A closing operator closes the last subpath: it is closed explicitly when it is kept, so that the operator
            // does not close another one
            var lastKept = !removed[^1];
            if (paint is "s" or "b" or "b*")
            {
                paint = paint switch { "s" => "S", "b" => "B", _ => "B*" };
                if (lastKept)
                {
                    kept[^1].Ops.Add(new ContentOp("h", []));
                }
            }

            var pendingClip = _pendingClip;
            if (clip && kept.Count > 0 && !_owner.TrySelectExclusionClip(_state.Ctm))
            {
                // The areas cannot be clipped out of the path: it is not painted, but it can still clip what follows
                _owner._result.RemovedPathCount += kept.Count;
                clip = false;
                paint = "n";
            }

            if (clip && kept.Count > 0)
            {
                _owner._result.ClippedPathCount++;
                Emit("q");
                _owner.SelectTouchedAreas(kept, expansion);
                EmitExclusionClip();
                EmitSubpaths(kept);
                Emit(paint);
                Emit("Q");
                if (pendingClip is not null)
                {
                    EmitClip(kept, pendingClip);
                }
            }
            else if (pendingClip is not null)
            {
                EmitClip(kept, pendingClip);
            }
            else if (kept.Count > 0 && paint != "n")
            {
                EmitSubpaths(kept);
                Emit(paint);
            }

            ClearPath();
        }

        private void EmitPathAsIs(string paint)
        {
            FlushUnpaintedPath();
            Emit(paint);
            ClearUnpaintedPath();
        }

        /// <summary>
        /// Intersects the clipping region with the bounds of the path. A path whose points are not all known leaves it as it
        /// is: it must contain what the content paints.
        /// </summary>
        private void IntersectClip()
        {
            if (_subpaths.Count == 0 || _unpaintedSubpaths.Count > 0 || _subpaths.Exists(subpath => subpath.HasUnknownPoints || !subpath.HasPoints))
                return;

            var left = _subpaths.Min(subpath => subpath.Left);
            var bottom = _subpaths.Min(subpath => subpath.Bottom);
            var right = _subpaths.Max(subpath => subpath.Right);
            var top = _subpaths.Max(subpath => subpath.Top);
            if (!double.IsFinite(left) || !double.IsFinite(bottom) || !double.IsFinite(right) || !double.IsFinite(top))
                return;

            // The device pixels the path touches may be painted, so the bounds are a point larger
            (left, bottom, right, top) = (left - 1, bottom - 1, right + 1, top + 1);
            if (_state.Clip is { } clip)
            {
                (left, bottom) = (Math.Max(left, clip.Left), Math.Max(bottom, clip.Bottom));
                (right, top) = (Math.Max(left, Math.Min(right, clip.Right)), Math.Max(bottom, Math.Min(top, clip.Top)));
            }

            _state.Clip = new PdfRectangle(left, bottom, right, top);
        }

        /// <summary>
        /// Paints a shading (<c>sh</c>, ISO 32000-2, 8.7.4.2), which fills the clipping region: the areas are clipped out of
        /// it, unless the region does not touch them.
        /// </summary>
        private void PaintShading(List<PdfObject> operands)
        {
            if (_state.Clip is { } clip && !_owner.IntersectsGraphics(clip))
            {
                Emit("sh", operands);
                return;
            }

            _owner._result.RedactedShadingCount++;
            MarkRemoval();

            // A shading out of which the areas cannot be clipped is removed
            if ((_state.Clip is { } region && _owner.IsInsideOneArea(region)) || !_owner.TrySelectExclusionClip(_state.Ctm))
                return;

            Emit("q");
            _owner.SelectTouchedAreas(_state.Clip);
            EmitExclusionClip();
            Emit("sh", operands);
            Emit("Q");
        }

        /// <summary>
        /// Writes a clipping path. Without subpaths, the clip is empty: the subpaths removed were inside the areas, so the
        /// clipping path only let content inside the areas through, which the redaction removes. The subpaths without a point,
        /// which readers ignore, are not enough to clip.
        /// </summary>
        private void EmitClip(List<Subpath> kept, string clip)
        {
            EndUnpaintedPath();
            if (!kept.Exists(subpath => subpath.HasPoints && !subpath.HasNoStart))
            {
                Emit("re", PdfInteger.Get(0), PdfInteger.Get(0), PdfInteger.Get(0), PdfInteger.Get(0));
            }

            EmitSubpaths(kept);
            Emit(clip);
            Emit("n");
        }

        private void EmitSubpaths(List<Subpath> subpaths)
        {
            foreach (var subpath in subpaths)
            {
                // Without a current point, readers ignore the segments: they would start from the clipping path written before
                if (subpath.HasNoStart)
                    continue;

                // A subpath that started from the current point after a closed subpath starts with its point
                if (subpath.Ops.Count == 0 || subpath.Ops[0].Name is not ("m" or "re"))
                {
                    Emit("m", PdfReal.Get(subpath.StartX), PdfReal.Get(subpath.StartY));
                }

                _ops.AddRange(subpath.Ops);
            }
        }

        /// <summary>
        /// Clips out the areas selected: one clipping path per area, the rectangle of the page with the area as a hole (even-odd
        /// rule), in the space that <see cref="TrySelectExclusionClip"/> selected for the current matrix.
        /// </summary>
        private void EmitExclusionClip()
        {
            EndUnpaintedPath();
            var isInPageSpace = _owner._exclusionClipSpace is ExclusionClipSpace.Page;
            var inverse = isInPageSpace ? PdfMatrix.Identity : _owner._exclusionClipInverse;
            if (isInPageSpace)
            {
                EmitMatrix(_owner._exclusionClipInverse);
            }

            for (var i = 0; i < _owner._touchedAreas.Length; i++)
            {
                if (!_owner._touchedAreas[i])
                    continue;

                // The operands are never changed, so the operators can be in the content several times
                if (_owner._exclusionClips[i] is { } clip)
                {
                    _ops.AddRange(clip);
                    continue;
                }

                var start = _ops.Count;
                EmitRectangle(inverse, _owner._world);
                EmitRectangle(inverse, _owner._graphicsAreas[i]);
                Emit("W*");
                Emit("n");
                _owner._exclusionClips[i] = [.. CollectionsMarshal.AsSpan(_ops)[start..]];
            }

            if (isInPageSpace)
            {
                EmitMatrix(_state.Ctm);
            }
        }

        /// <summary>Writes a matrix with all the digits of its numbers: with six decimals, the inverse of a large scale is 0.</summary>
        private void EmitMatrix(PdfMatrix matrix) => Emit("cm", PdfReal.FromFile(matrix.A), PdfReal.FromFile(matrix.B), PdfReal.FromFile(matrix.C), PdfReal.FromFile(matrix.D), PdfReal.FromFile(matrix.E), PdfReal.FromFile(matrix.F));

        private void EmitRectangle(PdfMatrix inverse, PdfRectangle rectangle)
        {
            var (x1, y1) = inverse.Transform(rectangle.Left, rectangle.Bottom);
            var (x3, y3) = inverse.Transform(rectangle.Right, rectangle.Top);
            if ((inverse.B == 0 && inverse.C == 0) || (inverse.A == 0 && inverse.D == 0))
            {
                Emit("re", PdfReal.Get(x1), PdfReal.Get(y1), PdfReal.Get(x3 - x1), PdfReal.Get(y3 - y1));
                return;
            }

            var (x2, y2) = inverse.Transform(rectangle.Right, rectangle.Bottom);
            var (x4, y4) = inverse.Transform(rectangle.Left, rectangle.Top);
            Emit("m", PdfReal.Get(x1), PdfReal.Get(y1));
            Emit("l", PdfReal.Get(x2), PdfReal.Get(y2));
            Emit("l", PdfReal.Get(x3), PdfReal.Get(y3));
            Emit("l", PdfReal.Get(x4), PdfReal.Get(y4));
            Emit("h");
        }

        /// <summary>
        /// Gets how far a stroke can paint from its path, in default user space: half the line width, times the miter
        /// limit for the joins, scaled by the transformation matrix (an upper bound of its norm), and a point more.
        /// </summary>
        private double GetStrokeExpansion()
        {
            var ctm = _state.Ctm;
            var scale = Math.Sqrt((ctm.A * ctm.A) + (ctm.B * ctm.B)) + Math.Sqrt((ctm.C * ctm.C) + (ctm.D * ctm.D));
            var halfWidth = Math.Abs(_state.LineWidth) / 2 * Math.Max(_state.MiterLimit, 1.5);
            var expansion = (halfWidth * scale) + 1;
            return double.IsFinite(expansion) ? expansion : double.MaxValue / 4;
        }

        // Text

        private void ShowText(string name, List<PdfObject> operands)
        {
            var original = new ContentOp(name, [.. operands]);
            var before = _state;
            if (name == "\"")
            {
                // The first operands, as the renderer and the text extraction read them when there are more than three
                _state.WordSpacing = Number(operands, 0);
                _state.CharacterSpacing = Number(operands, 1);
            }

            if (name is "'" or "\"")
            {
                MoveText(0, -_state.Leading);
            }

            // The glyphs of a Type 3 font without resources use those of the content
            if (_state.FontDictionary is { } fontDictionary && fontDictionary.GetName(PdfNames.Subtype) == PdfNames.Type3 && fontDictionary.Get<PdfDictionary>(PdfNames.Resources) is null)
            {
                _hasUnknownUse = true;
            }

            var font = _state.Font;
            if (font is null && _isClippedOut)
            {
                // Nothing is painted in the areas, and the text extraction ignores a text without a font
                _trailingDisplacements.Clear();
                _ops.Add(original);
                return;
            }

            if (font is null)
            {
                // Without a font, the position of the glyphs is unknown: the text is removed, and the operator still
                // moves to the next line
                MarkRemoval();
                _lostClippingGlyphs |= _state.TextRenderingMode >= 4;
                EmitLineMove(name, operands);
                return;
            }

            var pieces = _pieces;
            pieces.Clear();
            var removedAny = false;
            if (operands[^1] is PdfArray array)
            {
                foreach (var item in array)
                {
                    _owner.Charge(1);
                    switch (item)
                    {
                        case PdfString text:
                            removedAny |= ShowString(font, text, pieces);
                            break;
                        case PdfNumber adjustment:
                            pieces.Add(TextPiece.Adjustment(adjustment.DoubleValue * _state.FontSize));
                            var offset = -adjustment.DoubleValue / 1000 * _state.FontSize;
                            _state.TextMatrix = (font.IsVertical ? PdfMatrix.CreateTranslation(0, offset) : PdfMatrix.CreateTranslation(offset * _state.HorizontalScaling, 0)) * _state.TextMatrix;
                            break;
                    }
                }
            }
            else
            {
                removedAny = ShowString(font, (PdfString)operands[^1], pieces);
            }

            if (!removedAny)
            {
                if (pieces.Exists(piece => piece.Text is { Bytes.Length: > 0 }))
                {
                    _trailingDisplacements.Clear();
                }

                _ops.Add(original);
                return;
            }

            MarkRemoval();
            EmitLineMove(name, operands);
            EmitPieces(pieces, before);
        }

        /// <summary>Writes the part of <c>'</c> and <c>"</c> that moves to the next line, without their text.</summary>
        private void EmitLineMove(string name, List<PdfObject> operands)
        {
            if (name == "\"")
            {
                Emit("Tw", operands[0]);
                Emit("Tc", operands[1]);
            }

            if (name is "'" or "\"")
            {
                Emit("T*");
            }
        }

        /// <summary>
        /// Writes the glyphs kept, with the displacement of the glyphs removed as the numbers of a <c>TJ</c> array (9.4.3),
        /// so that the glyphs kept and the text after them stay in place.
        /// </summary>
        private void EmitPieces(List<TextPiece> pieces, GraphicsState before)
        {
            var lastText = pieces.FindLastIndex(piece => piece.Text is not null);
            if (lastText >= 0)
            {
                _trailingDisplacements.Clear();
            }

            if (before.FontSize != 0)
            {
                var items = new List<PdfObject>();
                var adjustment = 0d;
                foreach (var piece in pieces)
                {
                    if (piece.Text is { } text)
                    {
                        if (adjustment != 0)
                        {
                            items.Add(PdfReal.Get(adjustment));
                            adjustment = 0;
                        }

                        items.Add(text);
                    }
                    else
                    {
                        adjustment += piece.Value / before.FontSize;
                    }
                }

                if (adjustment != 0)
                {
                    items.Add(PdfReal.Get(adjustment));
                    _trailingDisplacements.Add((_ops.Count, 0, _states.Count));
                }

                if (items.Count > 0)
                {
                    Emit("TJ", new PdfArray(items));
                }

                return;
            }

            // A font size of 0: the numbers of a TJ array move nothing, so the displacements are written with a font size of 1
            for (var i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                if (piece.Text is { } text)
                {
                    Emit("Tj", text);
                }
                else if (before.FontName is { } fontName && piece.Value != 0)
                {
                    if (i > lastText)
                    {
                        _trailingDisplacements.Add((_ops.Count, 3, _states.Count));
                    }

                    Emit("Tf", fontName, PdfInteger.Get(1));
                    Emit("TJ", new PdfArray(PdfReal.Get(piece.Value)));
                    Emit("Tf", fontName, PdfInteger.Get(0));
                }
            }
        }

        /// <summary>
        /// Removes the displacements written after the last glyph kept: what follows does not depend on them, and they would
        /// tell the width of the glyphs removed.
        /// </summary>
        private void DropTrailingDisplacements() => DropTrailingDisplacements(_states.Count);

        private void DropTrailingDisplacements(int depth)
        {
            for (var i = _trailingDisplacements.Count - 1; i >= 0; i--)
            {
                var (index, count, writtenDepth) = _trailingDisplacements[i];
                if (writtenDepth < depth)
                    break;

                _trailingDisplacements.RemoveAt(i);
                if (count > 0)
                {
                    // The operators keep their indexes: those without a name are not written
                    CollectionsMarshal.AsSpan(_ops).Slice(index, count).Clear();
                }
                else
                {
                    var array = (PdfArray)_ops[index].Operands[0];
                    _ops[index] = array.Count > 1 ? new ContentOp("TJ", [new PdfArray(array.SkipLast(1))]) : default;
                }
            }
        }

        /// <summary>
        /// Ends the clipping path of a text object. Some readers do not clip to a text object without a glyph that has an
        /// outline (9.3.6), and most of them clip to one that has only blank glyphs, whose clipping path is empty: the text
        /// object that loses all its glyphs of one of these kinds would show what was hidden around them, so the clipping path
        /// becomes empty.
        /// </summary>
        private void EndTextClip()
        {
            if (_lostClippingGlyphs && !_hasClippingGlyph)
            {
                EmitClip([], "W");
            }

            _lostClippingGlyphs = false;
            _hasClippingGlyph = false;
        }

        /// <summary>Indicates whether a glyph shown is a part of the clipping path of its text object: a blank glyph is not. A glyph whose outline is not known is one.</summary>
        private bool IsClippingGlyph(uint code)
        {
            return _state.TextRenderingMode >= 4
                && (_state.FontDictionary is not { } dictionary || !_owner._glyphBounds.TryGet(dictionary, code, _state.LineWidth, _state.MiterLimit, out var bounds) || bounds is not null);
        }

        /// <summary>
        /// Shows the glyphs of a string as the text extraction does (9.4.4), and splits it into the codes kept and the
        /// displacements of the codes removed: a displacement is in thousandths of a unit of text space, times the font
        /// size (it is divided by the font size when written).
        /// </summary>
        /// <returns>Whether a glyph was removed.</returns>
        private bool ShowString(PdfFontDecoder font, PdfString text, List<TextPiece> pieces)
        {
            var bytes = text.Bytes.Span;
            var matrix = _state.TextMatrix * _state.Ctm;
            var vertical = font.IsVertical;
            var (upX, upY) = matrix.TransformVector(0, _state.FontSize);
            var (acrossX, acrossY) = vertical ? matrix.TransformVector(_state.FontSize * _state.HorizontalScaling, 0) : (upX, upY);
            var x = 0d;
            var y = 0d;
            var removedAny = false;
            var keptStart = 0;
            var position = 0;
            while (position < bytes.Length)
            {
                _owner.Charge(1);
                var (code, length) = font.ReadCode(bytes[position..]);
                length = Math.Clamp(length, 1, bytes.Length - position);
                var spacing = _state.CharacterSpacing + (length == 1 && code == 32 ? _state.WordSpacing : 0);
                double advanceX;
                double advanceY;
                double low;
                double high;
                var isWidthKnown = vertical || font.IsWidthKnown(code);
                if (vertical)
                {
                    var (verticalAdvance, originX, _) = font.GetVerticalMetrics(code);
                    advanceX = 0;
                    advanceY = (verticalAdvance * _state.FontSize) + spacing;
                    low = -originX;
                    high = font.GetWidth(code) - originX;
                }
                else
                {
                    // A width that is not known is 0 here: the glyph and what follows are there, or farther
                    advanceX = (((isWidthKnown ? font.GetWidth(code) : 0) * _state.FontSize) + spacing) * _state.HorizontalScaling;
                    advanceY = 0;
                    low = font.Descent;
                    high = font.Ascent;
                    if (!isWidthKnown)
                    {
                        _state.CanBeAfter |= _state.FontSize * _state.HorizontalScaling > 0;
                        _state.CanBeBefore |= _state.FontSize * _state.HorizontalScaling < 0;
                    }
                }

                var (startX, startY) = matrix.Transform(x, y + _state.Rise);
                var (advanceVectorX, advanceVectorY) = matrix.TransformVector(advanceX, advanceY);
                var bounds = TextExtractor.GetBounds(startX, startY, advanceVectorX, advanceVectorY, acrossX, acrossY, low, high);
                if (_state.IsRestOfLineRemoved || CanTouchAreas(bounds) || (!_isClippedOut && IsPaintedInAreas(font, code, x, y)))
                {
                    if (position > keptStart)
                    {
                        pieces.Add(TextPiece.Codes(PdfString.FromBytes(bytes[keptStart..position], text.IsHexadecimal)));
                    }

                    // The number that moves by the displacement of the glyph: -advance * 1000 / (font size * scaling) for
                    // horizontal writing, -advance * 1000 / font size for vertical writing; here times the font size
                    var displacement = vertical ? advanceY : (_state.HorizontalScaling != 0 ? advanceX / _state.HorizontalScaling : 0);
                    pieces.Add(TextPiece.Adjustment(-displacement * 1000));
                    keptStart = position + length;
                    removedAny = true;
                    _owner._result.RemovedGlyphCount++;
                    _lostClippingGlyphs |= _state.TextRenderingMode >= 4;
                    _state.IsRestOfLineRemoved |= !isWidthKnown;
                }
                else
                {
                    _hasClippingGlyph = _hasClippingGlyph || IsClippingGlyph(code);
                }

                x += advanceX;
                y += advanceY;
                position += length;
            }

            if (keptStart < bytes.Length)
            {
                pieces.Add(TextPiece.Codes(keptStart == 0 ? text : PdfString.FromBytes(bytes[keptStart..], text.IsHexadecimal)));
            }

            _state.TextMatrix = PdfMatrix.CreateTranslation(x, y) * _state.TextMatrix;
            return removedAny;
        }

        /// <summary>
        /// Indicates whether a glyph can paint in an area. What a glyph paints does not depend on its displacement, which the
        /// character and word spacings change, and can go beyond its width and the ascent and descent of its font.
        /// </summary>
        /// <param name="font">The decoder of the font.</param>
        /// <param name="code">The code of the glyph.</param>
        /// <param name="x">The displacement of the glyph from the text matrix, in text space.</param>
        /// <param name="y">The displacement of the glyph from the text matrix, in text space.</param>
        private bool IsPaintedInAreas(PdfFontDecoder font, uint code, double x, double y)
        {
            var width = font.IsVertical || font.IsWidthKnown(code) ? font.GetWidth(code) : 0;
            var (_, originX, originY) = font.IsVertical ? font.GetVerticalMetrics(code) : default;

            // The text rendering matrix (9.4.4), without the transformation matrix: the pen strokes the glyph in user space
            var rendering = PdfMatrix.CreateTranslation(-originX, -originY)
                * new PdfMatrix(_state.FontSize * _state.HorizontalScaling, 0, 0, _state.FontSize, x, y + _state.Rise)
                * _state.TextMatrix;
            var stroke = _state.TextRenderingMode is 1 or 2 or 5 or 6;
            var lineWidth = Math.Abs(_state.LineWidth);

            // The box of the width of the glyph: a font that is not embedded can be drawn with another one
            if (Touches(new PdfRectangle(Math.Min(0, width), font.Descent, Math.Max(0, width), font.Ascent), 0))
                return true;

            if (_state.FontDictionary is not { } dictionary)
                return false;

            if (!_owner._glyphBounds.TryGet(dictionary, code, _state.LineWidth, _state.MiterLimit, out var painted))
                return true;

            if (painted is not { } box)
                return false;

            if (Touches(box, 0))
                return true;

            if (!stroke || !Touches(box, Math.Max(lineWidth / 2 * Math.Max(_state.MiterLimit, 1.5), GetHairlineWidth())))
                return false;

            // The miters reach that far only at the sharp corners: the stroke itself tells
            return _owner._glyphBounds.GetStrokeBounds(dictionary, code, rendering, Math.Max(lineWidth, GetHairlineWidth()), _state.MiterLimit) is not { } strokeBounds
                || CanTouchAreas(Transform(_state.Ctm, strokeBounds));

            bool Touches(PdfRectangle rectangle, double expansion)
            {
                var user = Transform(rendering, rectangle);
                return CanTouchAreas(Transform(_state.Ctm, new PdfRectangle(user.Left - expansion, user.Bottom - expansion, user.Right + expansion, user.Top + expansion)));
            }
        }

        /// <summary>Indicates whether a box of the current line, in default user space, touches an area where it is, or farther on the line when its position is not known.</summary>
        private bool CanTouchAreas(PdfRectangle box)
        {
            if (_owner.IntersectsText(box))
                return true;

            if (!_state.CanBeAfter && !_state.CanBeBefore)
                return false;

            var (x, y) = (_state.TextMatrix * _state.Ctm).TransformVector(1, 0);
            foreach (var area in _owner._textAreas)
            {
                if (IntersectsAlong(box, area, x, y, _state.CanBeBefore, _state.CanBeAfter))
                    return true;
            }

            return false;
        }

        /// <summary>Gets the width of the thinnest line, in user space: a line narrower than a pixel is one pixel wide, about a point.</summary>
        private double GetHairlineWidth()
        {
            var scale = Math.Sqrt(Math.Abs((_state.Ctm.A * _state.Ctm.D) - (_state.Ctm.B * _state.Ctm.C)));
            return scale > 0 && double.IsFinite(scale) ? 1 / scale : 0;
        }

        // XObjects and inline images

        private void PaintXObject(PdfName name, List<PdfObject> operands)
        {
            if (_resources?.Get<PdfDictionary>(PdfNames.XObject)?.GetResolved(name) is not PdfStream stream)
            {
                Emit("Do", operands);
                return;
            }

            var subtype = stream.Dictionary.GetName(PdfNames.Subtype);
            if (subtype == PdfNames.Image)
            {
                var bounds = Transform(_state.Ctm, new PdfRectangle(0, 0, 1, 1));
                if (!_owner.IntersectsGraphics(bounds))
                {
                    Emit("Do", operands);
                    return;
                }

                var key = (stream, _state.Ctm, _resources);
                if (!_owner._images.TryGetValue(key, out var image))
                {
                    DecodedImage? decoded;
                    bool lacksData;
                    try
                    {
                        decoded = PdfImageDecoder.Decode(stream, _resources, _owner._renderCache, checkData: true, out lacksData);
                    }
                    catch (PdfException) when (_isClippedOut)
                    {
                        Emit("Do", operands);
                        return;
                    }

                    ThrowIfDataIsMissing(lacksData);

                    // The first copy is in proportion to the image: the ones for other matrices cost a few bytes of content
                    if (!_owner._decodedImages.Add(stream))
                    {
                        ChargePixels(decoded);
                    }

                    image = ImageRedactor.Redact(_owner._document, decoded, stream.Dictionary, _state.Ctm, _owner._graphicsAreas);
                    _owner._images.Add(key, image);
                }

                if (ReplaceImage(name, image, new ContentOp("Do", [.. operands])))
                {
                    _owner._result.AddSource(stream);
                    _owner.AddReplacement(stream, image.Image);
                    _owner._result.AddSource(stream.Dictionary.GetResolved(PdfNames.SMask) as PdfStream);
                }
            }
            else if (subtype == PdfNames.Form)
            {
                PaintForm(name, stream, operands);
            }
            else
            {
                Emit("Do", operands);
            }
        }

        private void PaintForm(PdfName name, PdfStream form, List<PdfObject> operands)
        {
            var matrix = ReadMatrix(form.Dictionary.Get<PdfArray>(PdfNames.Matrix)) * _state.Ctm;
            var ownResources = form.Dictionary.Get<PdfDictionary>(PdfNames.Resources);
            var isClippedOut = _isClippedOut || (PdfRectangle.TryRead(form.Dictionary.Get<PdfArray>(PdfNames.BBox), out var bbox) && !_owner.IntersectsText(Transform(matrix, bbox)) && !_owner.IntersectsGraphics(Transform(matrix, bbox)));
            if (_owner._activeForms.Contains(form))
            {
                // A form that paints itself: the readers stop the recursion, the redaction removes it, with the resource
                // that would keep the original in the file
                _replaced.Add((PdfNames.XObject, name));
                if (isClippedOut)
                {
                    HasRecursionRemoved = true;
                }
                else
                {
                    MarkRemoval();
                }

                return;
            }

            if (_depth >= MaxFormDepth && !isClippedOut)
                throw new PdfResourceLimitException($"The forms of the page are nested more than {MaxFormDepth} levels deep");

            // The text extraction and the search of the images do not read the forms nested deeper, nor those that cannot be decoded
            var data = _depth < MaxClippedFormDepth ? _owner.GetFormData(form, isClippedOut) : null;
            var formResources = ownResources ?? _resources;
            RedactedContent? content = null;
            ContentRun? run = null;
            var isRemoval = false;
            if (data is not null)
            {
                _owner.Charge(FormCost);
                _owner._activeForms.Add(form);
                try
                {
                    // A form starts with the graphics state of the content that paints it, its text state included (8.10.1)
                    run = new ContentRun(_owner, formResources, _state with { Ctm = matrix }, _depth + 1, isClippedOut);
                    run.Execute(data);

                    // The recursion a form loses matters only in a copy of a form that contains it
                    isRemoval = run.Changed;
                    content = run.Changed || (run.HasRecursionRemoved && _depth > 0) ? run.Build() : null;
                }
                finally
                {
                    run?.ReleaseMemory();
                    _owner._activeForms.Remove(form);
                }
            }

            if (content is null)
            {
                if (ownResources is null)
                {
                    AddUses(run);
                }

                Emit("Do", operands);
                return;
            }

            // A copy of the form: the form can be painted elsewhere, outside the areas
            if (!_owner._formCopies.TryGet(form, formResources, content, out var reference))
            {
                _owner.Charge(FormCopyCost + (content.Data.Length / 4) + (formResources?.Get<PdfDictionary>(PdfNames.XObject)?.Count ?? 0));
                var dictionary = new PdfDictionary();
                foreach (var (key, value) in form.Dictionary)
                {
                    if (FormKeys.Contains(key))
                    {
                        dictionary[key] = value;
                    }
                }

                var resources = CloneResources(formResources);
                _owner._copies.Add((content, resources));
                dictionary[PdfNames.Resources] = resources;
                var copy = new PdfStream(dictionary);
                copy.SetData(content.Data);
                reference = _owner._document.Objects.Add(copy);
                _owner._formCopies.Add(form, formResources, content, reference);
            }

            ReplaceXObject(name, reference, operands);
            if (isRemoval)
            {
                _owner._result.AddSource(form);
                _owner.AddReplacement(form, reference);
                MarkRemoval();
            }
            else
            {
                HasRecursionRemoved = true;
            }
        }

        /// <summary>Adds the resources that a form kept as it is uses, with what the redaction of a copy of it would not use.</summary>
        private void AddUses(ContentRun? form)
        {
            if (form is null || form._hasUnknownUse)
            {
                _hasUnknownUse = true;
                return;
            }

            _owner.Charge(form._ops.Count + form._replaced.Count + form._usedByForms.Count);
            foreach (var op in form._ops)
            {
                AddUse(_usedByForms, op);
            }

            _usedByForms.UnionWith(form._replaced);
            _usedByForms.UnionWith(form._usedByForms);
        }

        private static void AddUse(HashSet<(PdfName Category, PdfName Name)> used, ContentOp op)
        {
            if (op.Name == "Do" && op.Operands is [.., PdfName xobject])
            {
                used.Add((PdfNames.XObject, xobject));
            }
            else if (op.Name is "BDC" or "DP" && op.Operands is [_, PdfName properties, ..])
            {
                used.Add((PdfNames.Properties, properties));
            }
        }

        private void PaintInlineImage(PdfDictionary inline, PdfString data)
        {
            var bounds = Transform(_state.Ctm, new PdfRectangle(0, 0, 1, 1));
            var original = new ContentOp("BI", [inline], data.Bytes);
            if (!_owner.IntersectsGraphics(bounds))
            {
                _ops.Add(original);
                return;
            }

            var limits = _owner._document.Reader?.DecodeLimits ?? Filters.PdfDecodeLimits.Default;
            DecodedImage? decoded;
            bool lacksData;
            try
            {
                decoded = PdfImageDecoder.DecodeInline(inline, data.Bytes, _resources, limits, _owner._renderCache, checkData: true, out lacksData);
            }
            catch (PdfException) when (_isClippedOut)
            {
                _ops.Add(original);
                return;
            }

            ThrowIfDataIsMissing(lacksData);
            if (_depth > 0)
            {
                ChargePixels(decoded);
            }

            ReplaceImage(name: null, ImageRedactor.Redact(_owner._document, decoded, PdfImageOccurrence.ExpandInlineDictionary(inline), _state.Ctm, _owner._graphicsAreas), original);
        }

        private void ChargePixels(DecodedImage? image)
        {
            if (image is not null)
            {
                _owner.Charge((long)image.Width * image.Height);
            }
        }

        /// <summary>
        /// Refuses an image that declares many more pixels than its data holds, even when a form clips it out of the areas:
        /// unlike an image that cannot be decoded, the pixels it has are readable, so it is not kept silently.
        /// </summary>
        private static void ThrowIfDataIsMissing(bool lacksData)
        {
            if (lacksData)
                throw new PdfResourceLimitException("An image under a redacted area is too large for its data, which holds less than a quarter of its pixels");
        }

        /// <summary>Replaces an image by a copy without its pixels in the areas, painted as an image XObject.</summary>
        /// <returns>Whether the image lost pixels.</returns>
        private bool ReplaceImage(PdfName? name, (ImageRedactionKind Kind, PdfReference? Image) redacted, ContentOp original)
        {
            var (kind, reference) = redacted;
            switch (kind)
            {
                case ImageRedactionKind.Unchanged:
                    _ops.Add(original);
                    return false;
                case ImageRedactionKind.Removed:
                    _owner._result.RedactedImageCount++;
                    MarkRemoval();
                    if (name is not null)
                    {
                        _replaced.Add((PdfNames.XObject, name));
                    }

                    return true;
                default:
                    _owner._result.RedactedImageCount++;
                    MarkRemoval();
                    ReplaceXObject(name, reference!, original.Name == "Do" ? original.Operands : []);
                    return true;
            }
        }

        private void ReplaceXObject(PdfName? name, PdfReference reference, IEnumerable<PdfObject> operands)
        {
            if (!_copyNames.TryGetValue(reference, out var newName))
            {
                newName = AddResource(PdfNames.XObject, reference);
                _copyNames.Add(reference, newName);
            }

            if (name is not null)
            {
                _replaced.Add((PdfNames.XObject, name));
            }

            // The operands before the name, if any, are kept: they are not valid, and the readers ignore them as before
            _ops.Add(new ContentOp("Do", [.. operands.SkipLast(1), newName]));
        }

        private PdfName AddResource(PdfName category, PdfObject value)
        {
            var existing = _resources?.Get<PdfDictionary>(category);
            while (true)
            {
                var name = CreateNextName();
                if (existing is null || !existing.ContainsKey(name))
                {
                    _added.Add((category, name, value));
                    return name;
                }
            }
        }

        private PdfName CreateNextName()
        {
            var name = PdfName.Create("Rd" + _nextName.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _nextName++;
            return name;
        }

        private static PdfDictionary CloneResources(PdfDictionary? resources)
        {
            var result = new PdfDictionary();
            if (resources is null)
                return result;

            foreach (var (key, value) in resources)
            {
                result[key] = value;
            }

            return result;
        }

        // Output

        public RedactedContent Build()
        {
            RemoveReplacementTexts();
            if (Changed)
            {
                RemoveUnusedOperands();
            }

            RenameAddedResources();
            var writer = new PdfByteWriter(4096);
            var used = new HashSet<(PdfName Category, PdfName Name)>(_usedByForms);
            foreach (var op in _ops)
            {
                // An operator removed
                if (op.Name is null)
                    continue;

                ContentStreamWriter.Write(writer, op.Name, op.Operands, op.InlineData.Span);
                AddUse(used, op);
            }

            return new RedactedContent(writer.ToArray(), _added, _hasUnknownUse ? null : _replaced, used);
        }

        /// <summary>
        /// Gives another name to the resources added whose name the content already uses without a resource of this name: the
        /// content would paint what it did not paint.
        /// </summary>
        private void RenameAddedResources()
        {
            if (_added.Count == 0)
                return;

            _owner.Charge(_ops.Count);
            var addedNames = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            foreach (var (_, name, _) in _added)
            {
                addedNames.Add(name);
            }

            var used = new HashSet<(PdfName Category, PdfName Name)>(_usedByForms);
            foreach (var op in _ops)
            {
                if (op.Name is "Do" or "BDC" or "DP" && !Array.Exists(op.Operands, addedNames.Contains))
                {
                    AddUse(used, op);
                }
            }

            Dictionary<PdfObject, PdfName>? newNames = null;
            for (var i = 0; i < _added.Count; i++)
            {
                var (category, name, value) = _added[i];
                if (!used.Contains((category, name)))
                    continue;

                var existing = _resources?.Get<PdfDictionary>(category);
                PdfName newName;
                do
                {
                    newName = CreateNextName();
                }
                while (used.Contains((category, newName)) || existing?.ContainsKey(newName) is true);

                newNames ??= new Dictionary<PdfObject, PdfName>(ReferenceEqualityComparer.Instance);
                newNames.Add(name, newName);
                _added[i] = (category, newName, value);
            }

            if (newNames is null)
                return;

            for (var i = 0; i < _ops.Count; i++)
            {
                if (_ops[i] is { Name: "Do" or "BDC" or "DP" } op && Array.Exists(op.Operands, newNames.ContainsKey))
                {
                    _ops[i] = op with { Operands = Array.ConvertAll(op.Operands, operand => newNames.TryGetValue(operand, out var newName) ? newName : operand) };
                }
            }
        }

        /// <summary>
        /// Removes what the operators do not use, which the applications can read and nothing shows: the property lists of the
        /// marked-content points (14.6), the operands of the operators that do not exist (7.8.2, BX and EX), and the strings of the
        /// operators that take none. A string is replaced by a null, so that the operands the readers use have the same place.
        /// </summary>
        private void RemoveUnusedOperands()
        {
            _owner.Charge(_ops.Count);
            for (var i = 0; i < _ops.Count; i++)
            {
                var op = _ops[i];
                switch (op.Name)
                {
                    case null or "BI" or "BMC" or "BDC" or "MP":
                        break;

                    case "DP":
                        if (op.Operands is [_, PdfName properties, ..])
                        {
                            _replaced.Add((PdfNames.Properties, properties));
                        }

                        _ops[i] = new ContentOp("MP", op.Operands is [PdfName tag, ..] ? [tag] : []);
                        break;

                    case "Tj" or "TJ" or "'" or "\"":
                        // The readers show the last operand
                        RemoveStrings(i, op.Operands.Length - 1);
                        break;

                    case var name when Operators.Contains(name):
                        RemoveStrings(i, op.Operands.Length);
                        break;

                    default:
                        _ops[i] = op with { Operands = [] };
                        break;
                }
            }

            void RemoveStrings(int index, int count)
            {
                var operands = _ops[index].Operands;
                for (var i = 0; i < count; i++)
                {
                    if (operands[i] is PdfString or PdfDictionary || (operands[i] is PdfArray array && !array.All(item => item is PdfNumber)))
                    {
                        if (ReferenceEquals(operands, _ops[index].Operands))
                        {
                            operands = (PdfObject[])operands.Clone();
                        }

                        operands[i] = PdfNull.Instance;
                    }
                }

                _ops[index] = _ops[index] with { Operands = operands };
            }
        }

        /// <summary>
        /// Removes what describes the content of the marked-content sequences that lost some: their replacement texts, alternate
        /// descriptions and expansions (14.9), their associated files (14.13.5) and the private entries of the applications. An
        /// optional content group is not a description: it keeps its other entries.
        /// </summary>
        private void RemoveReplacementTexts()
        {
            foreach (var index in _redactedMarkedContent)
            {
                var op = _ops[index];
                if (op.Name != "BDC" || op.Operands.Length < 2)
                    continue;

                var operand = op.Operands[1];
                var properties = operand switch
                {
                    PdfDictionary dictionary => dictionary,
                    PdfName name => _resources?.Get<PdfDictionary>(PdfNames.Properties)?.Get<PdfDictionary>(name),
                    _ => null,
                };
                if (properties is null)
                    continue;

                var isOptionalContent = properties.GetName(PdfNames.Type)?.Value is "OCG" or "OCMD";
                if (properties.Keys.All(IsKept))
                    continue;

                if (!_owner._properties.TryGetValue(properties, out var copy))
                {
                    copy = new PdfDictionary();
                    foreach (var (key, value) in properties)
                    {
                        if (IsKept(key))
                        {
                            copy[key] = value;
                        }
                    }

                    _owner._properties.Add(properties, copy);
                }

                bool IsKept(PdfName key) => isOptionalContent ? key != PdfNames.ActualText && key != PdfNames.Alt && key != E && key != MarkedContentAssociatedFiles : PropertyKeys.Contains(key);

                PdfObject replacement = copy;
                if (operand is PdfName propertyName)
                {
                    _replaced.Add((PdfNames.Properties, propertyName));
                    replacement = AddResource(PdfNames.Properties, copy);
                }

                var operands = (PdfObject[])op.Operands.Clone();
                operands[1] = replacement;
                _ops[index] = op with { Operands = operands };
            }
        }

        private static bool AllNumbers(List<PdfObject> operands) => operands.TrueForAll(operand => operand is PdfNumber);

        private static PdfMatrix ReadOperandMatrix(List<PdfObject> operands)
        {
            var start = operands.Count - 6;
            return new PdfMatrix(Number(operands, start), Number(operands, start + 1), Number(operands, start + 2), Number(operands, start + 3), Number(operands, start + 4), Number(operands, start + 5));
        }

        private static double Number(List<PdfObject> operands, int index) => index >= 0 && index < operands.Count && operands[index] is PdfNumber number ? number.DoubleValue : 0;
    }

    /// <summary>A part of a text: codes shown, or a displacement in thousandths of a unit of text space, times the font size.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TextPiece(PdfString? Text, double Value)
    {
        public static TextPiece Codes(PdfString text) => new(text, 0);

        public static TextPiece Adjustment(double value) => new(null, value);
    }
}
