using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Redaction;
using Meziantou.Framework.Pdf.Structure;
using Meziantou.Framework.Pdf.Text;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>
/// Rewrites content streams operator by operator: it follows the graphics and text states (ISO 32000-2, 8.4 and 9.3), the
/// glyphs each text operator shows, the images and the forms the content paints, and lets a subclass replace operators.
/// The content is written again only when an operator changes. A form whose content changes is replaced by a copy on the
/// page (copy-on-write), unless the editor changes the forms in place, so that the other pages that paint it keep it.
/// </summary>
internal abstract class ContentEditor
{
    private const int MaxFormDepth = 16;

    private static readonly PdfName SoftMaskGroup = PdfName.Create("G");

    // The work of a page, as for the text extraction: four bytes of content, an operator or a glyph
    private const long MaxOperations = 200_000_000;

    private readonly HashSet<PdfStream> _activeForms = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStream, InPlaceEdit> _editedInPlace = new(ReferenceEqualityComparer.Instance);
    private readonly FormCopyCache _formCopies = new();
    private readonly ContentMemoryBudget _memory;
    private long _operations;
    private int _pageOperation = -1;

    /// <summary>Gets the index of the operator of the content of the page being run: the <c>Do</c> of the form that paints the current content (as <see cref="PdfImageOccurrence.OperationIndex"/> and <see cref="PdfTextGlyph.OperationIndex"/>), or -1 outside a page.</summary>
    protected int PageOperation => _pageOperation;

    /// <param name="document">The document.</param>
    /// <param name="structureContent">The forms and the images that the edit replaces, when several editors change the pages. The caller completes it once the pages are edited.</param>
    protected ContentEditor(PdfDocument document, StructureContentBatch? structureContent = null)
    {
        Document = document;
        _memory = ContentMemoryBudget.Create(document);
        StructureContent = structureContent ?? new StructureContentBatch(document);
    }

    public PdfDocument Document { get; }

    /// <summary>Gets the forms and the images that the edit replaces, which the structure tree must not keep in the file.</summary>
    public StructureContentBatch StructureContent { get; }

    /// <summary>Gets a value indicating whether the forms are changed in place rather than copied: the change applies to every place that paints them.</summary>
    protected virtual bool EditsFormsInPlace => false;

    /// <summary>Gets the page being edited, or <see langword="null"/> for a content stream that is not a page.</summary>
    protected PdfPage? CurrentPage { get; private set; }

    /// <summary>Edits the content of a page.</summary>
    /// <returns>Whether the content changed.</returns>
    public bool EditPage(PdfPage page)
    {
        // The fonts a document that is being built embeds are written when it is saved: their widths are needed now
        Document.WriteEmbeddedFonts();
        CurrentPage = page;
        _pageOperation = -1;
        var run = new EditRun(this, page.Resources, new EditState { Ctm = PdfMatrix.Identity }, depth: 0);
        try
        {
            run.Execute(page.GetContentData());
            if (!run.Changed)
                return false;

            page.ReplaceContent(run.Build());
            return true;
        }
        finally
        {
            run.ReleaseMemory();
            CurrentPage = null;
        }
    }

    /// <summary>Edits a content stream that is not the content of a page (a form, a pattern, a glyph of a Type 3 font, an appearance) in place.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="resources">The resources of the content: its own, or those it inherits.</param>
    /// <param name="matrix">The transformation matrix at the start of the content.</param>
    /// <param name="type3Font">The font whose glyph the content is: it has the resources of its glyphs. Otherwise <see langword="null"/>.</param>
    /// <returns>Whether the content changed.</returns>
    public bool EditStream(PdfStream stream, PdfDictionary? resources, PdfMatrix matrix, PdfDictionary? type3Font = null) => EditStream(stream, resources, new EditState { Ctm = matrix }, depth: 1, out _, type3Font);

    /// <summary>Edits a form in place, with the state of the content that paints it.</summary>
    /// <param name="stream">The form.</param>
    /// <param name="resources">The resources of the form: its own, or those it inherits.</param>
    /// <param name="state">The state the form starts with.</param>
    /// <param name="depth">The depth of the form in the forms that paint it.</param>
    /// <param name="original">
    /// The content of the form before it was edited, when the form was already edited in place with inherited color spaces
    /// that this painting changes: the caller edits a copy of it. Otherwise <see langword="null"/>.
    /// </param>
    /// <param name="type3Font">The font whose glyph the content is, or <see langword="null"/>.</param>
    /// <returns>Whether the content changed.</returns>
    private bool EditStream(PdfStream stream, PdfDictionary? resources, EditState state, int depth, out byte[]? original, PdfDictionary? type3Font = null)
    {
        original = null;
        if (_editedInPlace.TryGetValue(stream, out var edit))
        {
            if (edit.UsesInheritedState && (!IsSameColorSpace(edit.State.FillColorSpace, state.FillColorSpace) || !IsSameColorSpace(edit.State.StrokeColorSpace, state.StrokeColorSpace)))
            {
                original = edit.Original;
            }

            return false;
        }

        byte[] data;
        try
        {
            data = stream.GetDecodedData();
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
        {
            return false;
        }

        _activeForms.Add(stream);
        var run = new EditRun(this, resources, state, depth);
        try
        {
            run.Execute(data);
            _editedInPlace.Add(stream, new InPlaceEdit(data, state, run.UsesInheritedState));
            if (!run.Changed)
                return false;

            var content = run.Build();
            if (content.ChangesResources)
            {
                content.ApplyTo(CopyResources(type3Font ?? stream.Dictionary, resources), keepsReplaced: type3Font is not null);
            }

            stream.SetData(content.Data);
            return true;
        }
        finally
        {
            run.ReleaseMemory();
            _activeForms.Remove(stream);
        }
    }

    private static bool IsSameColorSpace(PdfObject a, PdfObject b)
        => ReferenceEquals(a, b) || (a is PdfName nameA && b is PdfName nameB && nameA == nameB) || ReferenceEquals(PdfReference.ResolveIfReference(a), PdfReference.ResolveIfReference(b));

    /// <summary>
    /// Gives a content resources that can be changed: a copy of its own, which other contents can share, or of those of the
    /// content that paints it.
    /// </summary>
    /// <param name="owner">The dictionary of the form, or of the font of the glyph.</param>
    /// <param name="inherited">The resources of the content that paints it.</param>
    private static PdfDictionary CopyResources(PdfDictionary owner, PdfDictionary? inherited)
    {
        var copy = (owner.Get<PdfDictionary>(PdfNames.Resources) ?? inherited)?.CloneShallow() ?? new PdfDictionary();
        owner[PdfNames.Resources] = copy;
        return copy;
    }

    /// <summary>Gets the decoder of a font. Reading a font that was not read before is work.</summary>
    private PdfFontDecoder GetFont(PdfDictionary font)
    {
        var decoder = Document.TextDecoders.Get(font, out var weight);
        Charge(weight);
        return decoder;
    }

    protected void Charge(long count)
    {
        _operations += count;
        if (_operations > MaxOperations)
            throw new PdfResourceLimitException($"The content runs more than {MaxOperations} operators and glyphs");
    }

    /// <summary>Replaces a text operator, once its glyphs are known.</summary>
    /// <returns>Whether the operator was replaced: the editor wrote what replaces it.</returns>
    protected virtual bool OnShowText(EditRun run, TextShow show) => false;

    /// <summary>Replaces the painting of an image: an image XObject (<c>Do</c>) or an inline image (<c>BI</c>).</summary>
    /// <returns>Whether the operator was replaced.</returns>
    protected virtual bool OnPaintImage(EditRun run, ImagePaint image) => false;

    /// <summary>
    /// Replaces another operator: a color operator, a shading (<c>sh</c>), a marked-content operator... The state the
    /// operator sets is already applied to <see cref="EditRun.State"/> when it is a color operator.
    /// </summary>
    /// <returns>Whether the operator was replaced.</returns>
    protected virtual bool OnOperator(EditRun run, string name, List<PdfObject> operands) => false;

    /// <summary>Indicates whether a glyph has an outline, which clips in the clipping modes of the text. Called only for the operators that show text in these modes.</summary>
    protected virtual bool HasOutline(EditState state, uint code) => true;

    /// <summary>Called before a form is edited, with the matrix it is painted with.</summary>
    /// <returns>Whether the form can change: <see langword="false"/> keeps it as it is, without reading it.</returns>
    protected virtual bool ShouldEditForm(PdfStream form, PdfMatrix matrix) => true;

    internal static PdfMatrix ReadMatrix(PdfArray? array) => array is { Count: 6 }
        ? new PdfMatrix(array.GetNumber(0), array.GetNumber(1), array.GetNumber(2), array.GetNumber(3), array.GetNumber(4), array.GetNumber(5))
        : PdfMatrix.Identity;

    /// <summary>A form edited in place: its content before the edit, the state it started with, and whether the edit depends on the color spaces it inherits.</summary>
    private sealed record InPlaceEdit(byte[] Original, EditState State, bool UsesInheritedState);

    /// <summary>The graphics and text states the editor follows.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal struct EditState()
    {
        public PdfMatrix Ctm { get; set; } = PdfMatrix.Identity;

        public PdfMatrix TextMatrix { get; set; } = PdfMatrix.Identity;

        public PdfMatrix LineMatrix { get; set; } = PdfMatrix.Identity;

        public double CharacterSpacing { get; set; }

        public double WordSpacing { get; set; }

        public double HorizontalScaling { get; set; } = 1;

        public double Leading { get; set; }

        public double Rise { get; set; }

        public double FontSize { get; set; } = 1;

        public PdfFontDecoder? Font { get; set; }

        public PdfDictionary? FontDictionary { get; set; }

        public PdfName? FontName { get; set; }

        public int TextRenderingMode { get; set; }

        /// <summary>Gets or sets the color space of the nonstroking operators: a name or an array, <c>DeviceGray</c> at first.</summary>
        public PdfObject FillColorSpace { get; set; } = PdfNames.DeviceGray;

        /// <summary>Gets or sets the color space of the stroking operators.</summary>
        public PdfObject StrokeColorSpace { get; set; } = PdfNames.DeviceGray;

        /// <summary>Gets or sets a value indicating whether the nonstroking color space is that of the content that paints the form: the form has not set it.</summary>
        public bool FillColorSpaceInherited { get; set; }

        /// <summary>Gets or sets a value indicating whether the stroking color space is that of the content that paints the form.</summary>
        public bool StrokeColorSpaceInherited { get; set; }

        /// <summary>Gets the state a form starts with: this state, whose color spaces the form inherits (8.10.1).</summary>
        public readonly EditState ForForm(PdfMatrix matrix) => this with { Ctm = matrix, FillColorSpaceInherited = true, StrokeColorSpaceInherited = true };
    }

    /// <summary>A glyph a text operator shows.</summary>
    /// <param name="Item">The index of the string in the array of a <c>TJ</c> operator, or 0.</param>
    /// <param name="Start">The position of the code in the bytes of the string.</param>
    /// <param name="Length">The length of the code.</param>
    /// <param name="Code">The code, as <see cref="PdfFontDecoder.ReadCode"/> reads it.</param>
    /// <param name="Origin">The origin of the glyph, in the default user space of the page.</param>
    /// <param name="AdvanceX">The horizontal displacement of the glyph in unscaled text space, the spacing and the horizontal scaling included.</param>
    /// <param name="AdvanceY">The vertical displacement of the glyph.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct EditGlyph(int Item, int Start, int Length, uint Code, PdfPoint Origin, double AdvanceX, double AdvanceY);

    /// <summary>A text operator, with the state before it and its glyphs.</summary>
    internal sealed class TextShow(string name, PdfObject[] operands, EditState before, List<EditGlyph> glyphs)
    {
        public string Name { get; } = name;

        public PdfObject[] Operands { get; } = operands;

        /// <summary>Gets the state at the start of the text: after the line move of <c>'</c> and <c>"</c>.</summary>
        public EditState Before { get; } = before;

        public List<EditGlyph> Glyphs { get; } = glyphs;

        /// <summary>Gets the strings of the operator: the items of its array, or its string.</summary>
        public PdfString? GetString(int item) => Operands[^1] switch
        {
            PdfArray array => item < array.Count ? array.GetResolved(item) as PdfString : null,
            PdfString text => text,
            _ => null,
        };
    }

    /// <summary>The painting of an image.</summary>
    internal sealed class ImagePaint(PdfName? name, PdfStream? stream, PdfDictionary dictionary, PdfMatrix ctm, PdfObject[] operands, ReadOnlyMemory<byte> inlineData)
    {
        /// <summary>Gets the name of the XObject, or <see langword="null"/> for an inline image.</summary>
        public PdfName? Name { get; } = name;

        /// <summary>Gets the stream of the XObject, or <see langword="null"/> for an inline image.</summary>
        public PdfStream? Stream { get; } = stream;

        /// <summary>Gets the dictionary of the image; for an inline image, with its abbreviations expanded.</summary>
        public PdfDictionary Dictionary { get; } = dictionary;

        /// <summary>Gets the transformation matrix that maps the unit square to the image, in the default user space of the page.</summary>
        public PdfMatrix Ctm { get; } = ctm;

        public PdfObject[] Operands { get; } = operands;

        public ReadOnlyMemory<byte> InlineData { get; } = inlineData;

        public bool IsInline => Stream is null;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ContentOp(string Name, PdfObject[] Operands, ReadOnlyMemory<byte> InlineData = default);

    /// <summary>The edition of one content stream.</summary>
    internal sealed class EditRun
    {

        private readonly ContentEditor _owner;
        private readonly int _depth;
        private readonly List<ContentOp> _ops = [];
        private long _memory;
        private readonly Stack<EditState> _states = new();

        // The marked-content sequences that are open, and whether each has a replacement text (14.9.4)
        private readonly Stack<bool> _markedContent = new();
        private int _replacementTextDepth;
        private readonly List<(PdfName Category, PdfName Name, PdfObject Value)> _added = [];
        private readonly HashSet<(PdfName Category, PdfName Name)> _replaced = [];
        private EditState _state;
        private int _nextName = 1;

        // The text object lost glyphs shown in a clipping mode (9.3.6)
        private bool _lostClippingGlyphs;

        // The names given to the copies of the forms: a copy painted several times has one
        private readonly Dictionary<PdfReference, PdfName> _copyNames = [];

        public EditRun(ContentEditor owner, PdfDictionary? resources, EditState state, int depth)
        {
            _owner = owner;
            Resources = resources;
            _depth = depth;
            _state = state;
        }

        public PdfDictionary? Resources { get; }

        public ref EditState State => ref _state;

        public bool Changed { get; private set; }

        /// <summary>Gets a value indicating whether the content is in a marked-content sequence with a replacement text (<c>/ActualText</c>), in this content or in the content that paints it.</summary>
        public bool InReplacementText => _replacementTextDepth > 0 || InheritsReplacementText;

        /// <summary>Gets or sets a value indicating whether the content that paints this form is in a sequence with a replacement text.</summary>
        public bool InheritsReplacementText { get; set; }

        /// <summary>Gets or sets a value indicating whether an edit depends on the color spaces the content inherits from the content that paints it.</summary>
        public bool UsesInheritedState { get; set; }

        /// <summary>Gets or sets a value indicating whether the text object has a glyph with an outline shown in a clipping mode.</summary>
        public bool HasClippingGlyph { get; set; }

        public void MarkChanged() => Changed = true;

        /// <summary>Takes into account a glyph that the original operator shows in a clipping mode.</summary>
        /// <param name="state">The state the glyph is shown with.</param>
        /// <param name="code">The code of the glyph.</param>
        /// <param name="isRemoved">Whether the edit removes the glyph.</param>
        public void AddClippingGlyph(EditState state, uint code, bool isRemoved)
        {
            if (isRemoved)
            {
                _lostClippingGlyphs = _lostClippingGlyphs || _owner.HasOutline(state, code);
            }
            else
            {
                HasClippingGlyph = HasClippingGlyph || _owner.HasOutline(state, code);
            }
        }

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
                if (_depth == 0)
                {
                    _owner._pageOperation++;
                }

                Process(name, operands);
            }
        }

        /// <summary>Gives back the memory of the operations, once the content is built.</summary>
        public void ReleaseMemory()
        {
            _owner._memory.Release(_memory);
            _memory = 0;
        }

        public void Emit(string name, params PdfObject[] operands) => _ops.Add(new ContentOp(name, operands));

        public void EmitInlineImage(PdfDictionary dictionary, ReadOnlyMemory<byte> data) => _ops.Add(new ContentOp("BI", [dictionary], data));

        /// <summary>Adds a resource to the content, under a name it does not use yet.</summary>
        public PdfName AddResource(PdfName category, PdfObject value)
        {
            var existing = Resources?.Get<PdfDictionary>(category);
            while (true)
            {
                var name = PdfName.Create("Ed" + _nextName.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _nextName++;
                if (existing is null || !existing.ContainsKey(name))
                {
                    _added.Add((category, name, value));
                    return name;
                }
            }
        }

        /// <summary>Writes the part of <c>'</c> and <c>"</c> that moves to the next line, without their text.</summary>
        public void EmitLineMove(TextShow show)
        {
            if (show.Name == "\"")
            {
                Emit("Tw", show.Operands[0]);
                Emit("Tc", show.Operands[1]);
            }

            if (show.Name is "'" or "\"")
            {
                Emit("T*");
            }
        }

        public void EmitOriginal(string name, PdfObject[] operands) => _ops.Add(new ContentOp(name, operands));

        private void Process(string name, List<PdfObject> operands)
        {
            switch (name)
            {
                case "BMC" or "BDC":
                    var hasReplacementText = name == "BDC" && operands.Count >= 2 && GetProperties(operands[^1])?.ContainsKey(PdfNames.ActualText) == true;
                    _markedContent.Push(hasReplacementText);
                    if (hasReplacementText)
                    {
                        _replacementTextDepth++;
                    }

                    break;
                case "EMC" when _markedContent.TryPop(out var hadReplacementText):
                    if (hadReplacementText)
                    {
                        _replacementTextDepth--;
                    }

                    break;
                case "q":
                    _states.Push(_state);
                    break;
                case "Q":
                    if (_states.Count > 0)
                    {
                        _state = _states.Pop();
                    }

                    break;
                case "cm" when operands.Count >= 6:
                    _state.Ctm = ReadOperandMatrix(operands) * _state.Ctm;
                    break;
                case "gs" when operands.Count >= 1 && operands[^1] is PdfName stateName:
                    ApplyExtGState(stateName);
                    break;
                case "BT":
                    _state.TextMatrix = PdfMatrix.Identity;
                    _state.LineMatrix = PdfMatrix.Identity;
                    break;
                case "ET":
                    _ops.Add(new ContentOp(name, [.. operands]));
                    if (_lostClippingGlyphs && !HasClippingGlyph)
                    {
                        // Readers do not clip to a text object without a glyph that has an outline (9.3.6): it would show
                        // what was hidden around its glyphs
                        Emit("re", PdfInteger.Get(0), PdfInteger.Get(0), PdfInteger.Get(0), PdfInteger.Get(0));
                        Emit("W");
                        Emit("n");
                    }

                    _lostClippingGlyphs = false;
                    HasClippingGlyph = false;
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
                    _state.FontDictionary = _state.FontName is { } fontName ? Resources?.Get<PdfDictionary>(PdfNames.Font)?.Get<PdfDictionary>(fontName) : null;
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
                    _state.TextMatrix = ReadOperandMatrix(operands);
                    _state.LineMatrix = _state.TextMatrix;
                    break;
                case "T*":
                    MoveText(0, -_state.Leading);
                    break;
                case "cs" when operands.Count >= 1:
                    _state.FillColorSpace = operands[^1];
                    _state.FillColorSpaceInherited = false;
                    break;
                case "CS" when operands.Count >= 1:
                    _state.StrokeColorSpace = operands[^1];
                    _state.StrokeColorSpaceInherited = false;
                    break;
                case "g":
                    _state.FillColorSpace = PdfNames.DeviceGray;
                    _state.FillColorSpaceInherited = false;
                    break;
                case "G":
                    _state.StrokeColorSpace = PdfNames.DeviceGray;
                    _state.StrokeColorSpaceInherited = false;
                    break;
                case "rg":
                    _state.FillColorSpace = PdfNames.DeviceRGB;
                    _state.FillColorSpaceInherited = false;
                    break;
                case "RG":
                    _state.StrokeColorSpace = PdfNames.DeviceRGB;
                    _state.StrokeColorSpaceInherited = false;
                    break;
                case "k":
                    _state.FillColorSpace = PdfNames.DeviceCMYK;
                    _state.FillColorSpaceInherited = false;
                    break;
                case "K":
                    _state.StrokeColorSpace = PdfNames.DeviceCMYK;
                    _state.StrokeColorSpaceInherited = false;
                    break;
                case "Tj" or "'" when operands.Count >= 1 && operands[^1] is PdfString:
                case "\"" when operands.Count >= 3 && operands[^1] is PdfString:
                case "TJ" when operands.Count >= 1 && operands[^1] is PdfArray:
                    ShowText(name, operands);
                    return;
                case "Do" when operands.Count >= 1 && operands[^1] is PdfName xobjectName:
                    PaintXObject(xobjectName, operands);
                    return;
                case "BI" when operands.Count == 2 && operands[0] is PdfDictionary inline && operands[1] is PdfString data:
                    var image = new ImagePaint(null, null, PdfImageOccurrence.ExpandInlineDictionary(inline), _state.Ctm, [inline], data.Bytes);
                    if (_owner.OnPaintImage(this, image))
                    {
                        Changed = true;
                    }
                    else
                    {
                        _ops.Add(new ContentOp("BI", [inline], data.Bytes));
                    }

                    return;
            }

            if (_owner.OnOperator(this, name, operands))
            {
                Changed = true;
                return;
            }

            _ops.Add(new ContentOp(name, [.. operands]));
        }

        private void ApplyExtGState(PdfName name)
        {
            if (Resources?.Get<PdfDictionary>(PdfNames.ExtGState)?.Get<PdfDictionary>(name) is not { } state)
                return;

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
            _state.LineMatrix = PdfMatrix.CreateTranslation(x, y) * _state.LineMatrix;
            _state.TextMatrix = _state.LineMatrix;
        }

        private void ShowText(string name, List<PdfObject> operands)
        {
            PdfObject[] original = [.. operands];
            if (name == "\"")
            {
                _state.WordSpacing = Number(operands, 0);
                _state.CharacterSpacing = Number(operands, 1);
            }

            if (name is "'" or "\"")
            {
                MoveText(0, -_state.Leading);
            }

            var font = _state.Font;
            if (font is null)
            {
                HasClippingGlyph |= _state.TextRenderingMode >= 4;
                _ops.Add(new ContentOp(name, original));
                return;
            }

            var before = _state;
            var glyphs = new List<EditGlyph>();
            if (operands[^1] is PdfArray array)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    _owner.Charge(1);
                    switch (array.GetResolved(i))
                    {
                        case PdfString text:
                            ShowString(font, text, i, glyphs);
                            break;
                        case PdfNumber adjustment:
                            var offset = -adjustment.DoubleValue / 1000 * _state.FontSize;
                            _state.TextMatrix = (font.IsVertical ? PdfMatrix.CreateTranslation(0, offset) : PdfMatrix.CreateTranslation(offset * _state.HorizontalScaling, 0)) * _state.TextMatrix;
                            break;
                    }
                }
            }
            else
            {
                ShowString(font, (PdfString)operands[^1], 0, glyphs);
            }

            var after = _state;
            var show = new TextShow(name, original, before, glyphs);
            if (_owner.OnShowText(this, show))
            {
                Changed = true;

                // The text that follows starts where the original text ended, whatever the editor wrote
                _state = after;
                return;
            }

            for (var i = 0; before.TextRenderingMode >= 4 && i < glyphs.Count && !HasClippingGlyph; i++)
            {
                AddClippingGlyph(before, glyphs[i].Code, isRemoved: false);
            }

            _ops.Add(new ContentOp(name, original));
        }

        private void ShowString(PdfFontDecoder font, PdfString text, int item, List<EditGlyph> glyphs)
        {
            var bytes = text.Bytes.Span;
            var matrix = _state.TextMatrix * _state.Ctm;
            var vertical = font.IsVertical;
            var x = 0d;
            var y = 0d;
            var position = 0;
            while (position < bytes.Length)
            {
                _owner.Charge(1);
                var (code, length) = font.ReadCode(bytes[position..]);
                length = Math.Clamp(length, 1, bytes.Length - position);
                var spacing = _state.CharacterSpacing + (length == 1 && code == 32 ? _state.WordSpacing : 0);
                double advanceX;
                double advanceY;
                if (vertical)
                {
                    var (verticalAdvance, _, _) = font.GetVerticalMetrics(code);
                    advanceX = 0;
                    advanceY = (verticalAdvance * _state.FontSize) + spacing;
                }
                else
                {
                    advanceX = ((font.GetWidth(code) * _state.FontSize) + spacing) * _state.HorizontalScaling;
                    advanceY = 0;
                }

                var (startX, startY) = matrix.Transform(x, y + _state.Rise);
                glyphs.Add(new EditGlyph(item, position, length, code, new PdfPoint(startX, startY), advanceX, advanceY));
                x += advanceX;
                y += advanceY;
                position += length;
            }

            _state.TextMatrix = PdfMatrix.CreateTranslation(x, y) * _state.TextMatrix;
        }

        private void PaintXObject(PdfName name, List<PdfObject> operands)
        {
            PdfObject[] original = [.. operands];
            if (Resources?.Get<PdfDictionary>(PdfNames.XObject)?.GetResolved(name) is not PdfStream stream)
            {
                _ops.Add(new ContentOp("Do", original));
                return;
            }

            var subtype = stream.Dictionary.GetName(PdfNames.Subtype);
            if (subtype == PdfNames.Image)
            {
                if (_owner.OnPaintImage(this, new ImagePaint(name, stream, stream.Dictionary, _state.Ctm, original, default)))
                {
                    Changed = true;
                    _replaced.Add((PdfNames.XObject, name));
                }
                else
                {
                    _ops.Add(new ContentOp("Do", original));
                }

                return;
            }

            if (subtype == PdfNames.Form)
            {
                PaintForm(name, stream, original);
                return;
            }

            _ops.Add(new ContentOp("Do", original));
        }

        private void PaintForm(PdfName name, PdfStream form, PdfObject[] operands)
        {
            var matrix = ReadMatrix(form.Dictionary.Get<PdfArray>(PdfNames.Matrix)) * _state.Ctm;
            if (_owner._activeForms.Contains(form) || !_owner.ShouldEditForm(form, matrix))
            {
                _ops.Add(new ContentOp("Do", operands));
                return;
            }

            if (_depth >= MaxFormDepth)
                throw new PdfResourceLimitException($"The forms of the content are nested more than {MaxFormDepth} levels deep");

            var ownResources = form.Dictionary.Get<PdfDictionary>(PdfNames.Resources);
            var formResources = ownResources ?? Resources;
            byte[]? data = null;
            if (_owner.EditsFormsInPlace)
            {
                if (_owner.EditStream(form, formResources, _state.ForForm(matrix), _depth + 1, out data))
                {
                    Changed = true;
                }

                // A form edited in place with other inherited color spaces is edited again, in a copy, from its original content
                if (data is null)
                {
                    _ops.Add(new ContentOp("Do", operands));
                    return;
                }
            }

            if (data is null)
            {
                try
                {
                    data = form.GetDecodedData();
                }
                catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException)
                {
                    _ops.Add(new ContentOp("Do", operands));
                    return;
                }
            }

            RedactedContent? content = null;
            _owner.Charge(ContentRedactor.FormCost);
            _owner._activeForms.Add(form);

            // A form starts with the graphics state of the content that paints it, its text state included (8.10.1)
            var run = new EditRun(_owner, formResources, _state.ForForm(matrix), _depth + 1) { InheritsReplacementText = InReplacementText };
            try
            {
                run.Execute(data);
                if (run.Changed)
                {
                    content = run.Build();
                }
            }
            finally
            {
                run.ReleaseMemory();
                _owner._activeForms.Remove(form);
            }

            if (content is null)
            {
                _ops.Add(new ContentOp("Do", operands));
                return;
            }

            // A copy of the form: the form can be painted elsewhere, where it does not change
            if (!_owner._formCopies.TryGet(form, formResources, content, out var reference))
            {
                _owner.Charge(ContentRedactor.FormCopyCost + (content.Data.Length / 4) + (formResources?.Get<PdfDictionary>(PdfNames.XObject)?.Count ?? 0));
                var dictionary = form.Dictionary.CloneShallow();
                var resources = formResources?.CloneShallow() ?? new PdfDictionary();
                content.ApplyTo(resources);
                dictionary[PdfNames.Resources] = resources;
                var copy = new PdfStream(dictionary);
                copy.SetData(content.Data);
                reference = _owner.Document.Objects.Add(copy);
                _owner._formCopies.Add(form, formResources, content, reference);
                _owner.StructureContent.AddReplacement(form, reference);
            }

            if (!_copyNames.TryGetValue(reference, out var newName))
            {
                newName = AddResource(PdfNames.XObject, reference);
                _copyNames.Add(reference, newName);
            }

            _replaced.Add((PdfNames.XObject, name));
            _ops.Add(new ContentOp("Do", [.. operands.SkipLast(1), newName]));
            Changed = true;
        }

        /// <summary>Gets the properties of a marked-content sequence: inline, or a name of the resources.</summary>
        private PdfDictionary? GetProperties(PdfObject value) => PdfReference.ResolveIfReference(value) switch
        {
            PdfDictionary dictionary => dictionary,
            PdfName name => Resources?.Get<PdfDictionary>(PdfNames.Properties)?.GetResolved(name) as PdfDictionary,
            _ => null,
        };

        public RedactedContent Build()
        {
            var writer = new PdfByteWriter(4096);
            var used = new HashSet<(PdfName Category, PdfName Name)>();
            var unknownUse = false;
            foreach (var op in _ops)
            {
                ContentStreamWriter.Write(writer, op.Name, op.Operands, op.InlineData.Span);
                if (op.Name == "Do" && op.Operands is [.., PdfName xobject])
                {
                    used.Add((PdfNames.XObject, xobject));
                }
            }

            // A resource the content stops using is removed only when nothing else of the content can use it: a form, the
            // glyphs of a Type 3 font or the group of a soft mask without resources of their own use those of the content
            if (Resources?.Get<PdfDictionary>(PdfNames.XObject) is { } xobjects)
            {
                foreach (var (_, value) in xobjects)
                {
                    if (PdfReference.ResolveIfReference(value) is PdfStream { } stream && stream.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Form && stream.Dictionary.Get<PdfDictionary>(PdfNames.Resources) is null)
                    {
                        unknownUse = true;
                    }
                }
            }

            if (Resources?.Get<PdfDictionary>(PdfNames.Font) is { } fonts)
            {
                foreach (var (_, value) in fonts)
                {
                    if (PdfReference.ResolveIfReference(value) is PdfDictionary font && font.GetName(PdfNames.Subtype) == PdfNames.Type3 && font.Get<PdfDictionary>(PdfNames.Resources) is null)
                    {
                        unknownUse = true;
                    }
                }
            }

            if (Resources?.Get<PdfDictionary>(PdfNames.ExtGState) is { } states)
            {
                foreach (var (_, value) in states)
                {
                    if (PdfReference.ResolveIfReference(value) is PdfDictionary state && state.GetResolved(PdfNames.SMask) is PdfDictionary softMask && softMask.GetResolved(SoftMaskGroup) is PdfStream group && group.Dictionary.Get<PdfDictionary>(PdfNames.Resources) is null)
                    {
                        unknownUse = true;
                    }
                }
            }

            return new RedactedContent(writer.ToArray(), _added, unknownUse ? null : _replaced, used);
        }

        private static PdfMatrix ReadOperandMatrix(List<PdfObject> operands)
        {
            var start = operands.Count - 6;
            return new PdfMatrix(Number(operands, start), Number(operands, start + 1), Number(operands, start + 2), Number(operands, start + 3), Number(operands, start + 4), Number(operands, start + 5));
        }

        private static double Number(List<PdfObject> operands, int index) => index >= 0 && index < operands.Count && operands[index] is PdfNumber number ? number.DoubleValue : 0;
    }
}
