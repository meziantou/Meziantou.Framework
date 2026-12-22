namespace Meziantou.Framework.Fonts;

/// <summary>The metrics of one character of an AFM file: a line of its <c>StartCharMetrics</c> section (Adobe Technical Note #5004, section 8).</summary>
public sealed class AfmCharacterMetrics
{
    // A file can have millions of characters, most of them with a horizontal width and a box only: the metrics few
    // characters have are in an object of their own, and so is the box, which some characters do not have.
    private readonly double _widthX;
    private readonly BoxHolder? _boundingBox;
    private readonly RareMetrics? _rare;
    private readonly bool _hasWidth;

    internal AfmCharacterMetrics(int code, string? name, AfmVector? width, AfmVector? verticalWidth, AfmVector? vVector, AfmBox? boundingBox, AfmLigature[] ligatures)
    {
        Code = code;
        Name = name;
        _hasWidth = width.HasValue;
        _widthX = width?.X ?? 0;
        _boundingBox = boundingBox is { } box ? new BoxHolder(box) : null;
        var widthY = width?.Y ?? 0;

        // The bits of the ordinate are compared: -0 is kept.
        if (BitConverter.DoubleToInt64Bits(widthY) != 0 || verticalWidth is not null || vVector is not null || ligatures.Length > 0)
        {
            _rare = new RareMetrics(widthY, verticalWidth, vVector, ligatures);
        }
    }

    /// <summary>Gets the code of the character in the default encoding of the font (<c>C</c> or <c>CH</c>), or −1 when the character is not encoded. In a CID-keyed font, it is the CID.</summary>
    public int Code { get; }

    /// <summary>Gets the PostScript name of the character (<c>N</c>).</summary>
    public string? Name { get; }

    /// <summary>Gets the width vector of the character for writing direction 0 (<c>WX</c>, <c>WY</c>, <c>W</c> and their <c>W0</c> forms).</summary>
    /// <remarks>When the file gives no width for the character, the <see cref="AfmWritingDirection.CharWidth"/> of the direction applies: see <see cref="AfmFontMetrics.GetWidth(AfmCharacterMetrics)"/>.</remarks>
    public AfmVector? Width => _hasWidth ? new AfmVector(_widthX, _rare?.WidthY ?? 0) : null;

    /// <summary>Gets the width vector of the character for writing direction 1 (<c>W1X</c>, <c>W1Y</c> and <c>W1</c>).</summary>
    public AfmVector? VerticalWidth => _rare?.VerticalWidth;

    /// <summary>Gets the vector from the origin of writing direction 0 to the origin of writing direction 1 (<c>VV</c>).</summary>
    public AfmVector? VVector => _rare?.VVector;

    /// <summary>Gets the bounding box of the character (<c>B</c>): all zeros for a character that makes no marks.</summary>
    public AfmBox? BoundingBox => _boundingBox?.Value;

    /// <summary>Gets the ligatures that start with the character (<c>L</c>), in the order of the file.</summary>
    public IReadOnlyList<AfmLigature> Ligatures => _rare?.Ligatures ?? [];

    private sealed class BoxHolder(AfmBox value)
    {
        public AfmBox Value { get; } = value;
    }

    private sealed class RareMetrics(double widthY, AfmVector? verticalWidth, AfmVector? vVector, AfmLigature[] ligatures)
    {
        public double WidthY { get; } = widthY;

        public AfmVector? VerticalWidth { get; } = verticalWidth;

        public AfmVector? VVector { get; } = vVector;

        public AfmLigature[] Ligatures { get; } = ligatures;
    }
}
