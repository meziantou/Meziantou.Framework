namespace Meziantou.Framework.VectorGraphics;

/// <summary>The options of <see cref="SvgSceneRenderer"/>.</summary>
public sealed class SvgRenderOptions
{
    internal const int DefaultPrecision = 2;

    private int _precision = DefaultPrecision;

    /// <summary>Gets or sets the number of decimals of the coordinates, from 0 to 15. The default is 2.</summary>
    /// <remarks>
    /// The factors of the transforms do not depend on it: they have 9 significant digits. The coordinates inside a group
    /// that scales its children up are rounded before they are scaled: a scene with such small coordinates needs more
    /// decimals.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 0 and 15.</exception>
    public int Precision
    {
        get => _precision;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 15);
            _precision = value;
        }
    }

    /// <summary>
    /// Gets or sets the prefix of the identifiers of the gradients and clip paths. Give each drawing of an HTML page its
    /// own prefix, so the identifiers do not collide. The default is <c>scene</c>.
    /// </summary>
    /// <remarks>As <see cref="SceneElement.Id"/>, it is an ASCII letter, then ASCII letters, digits, hyphens, underscores and periods.</remarks>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The value has other characters: a space or a parenthesis would end the references to the identifiers.</exception>
    public string IdPrefix
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SceneElement.IsValidId(value))
                throw new ArgumentException($"'{value}' is not a valid prefix of identifiers: use an ASCII letter, then ASCII letters, digits, '-', '_' and '.'.", nameof(value));

            field = value;
        }
    } = "scene";

    /// <summary>Gets or sets a value that indicates whether the <c>xmlns</c> attribute is written. Turn it off for SVG inlined in HTML. The default is <see langword="true"/>.</summary>
    public bool IncludeNamespace { get; set; } = true;

    /// <summary>
    /// Gets or sets a value that indicates whether the fonts of the scene (<see cref="Scene.Fonts"/>) are embedded in the
    /// SVG, as <c>@font-face</c> rules, so every viewer draws the texts with the fonts that measured them. Only the faces
    /// that draw a character of a text are embedded, whole; the faces of font collections (<c>.ttc</c>, <c>.otc</c>) are
    /// not embedded. The default is <see langword="false"/>.
    /// </summary>
    public bool EmbedFonts { get; set; }
}
