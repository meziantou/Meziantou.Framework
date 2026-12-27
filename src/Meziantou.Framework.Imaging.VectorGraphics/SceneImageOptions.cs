using Meziantou.Framework.Imaging.Typography;
using Meziantou.Framework.VectorGraphics;

namespace Meziantou.Framework.Imaging.VectorGraphics;

/// <summary>The options of <see cref="SceneImageRenderer"/>.</summary>
public sealed class SceneImageOptions
{
    private double _scale = 1;

    /// <summary>Gets or sets the number of pixels per unit of the drawing: 2 draws a drawing of 640 by 400 as an image of 1280 by 800, for high-density screens. The default is 1.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a positive finite number.</exception>
    public double Scale
    {
        get => _scale;
        set
        {
            if (!(value > 0) || !double.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The scale must be a positive finite number.");

            _scale = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of threads that draw the image of <c>ToImage</c>, the calling thread included. The
    /// default is 1: only the calling thread. Use -1 for as many threads as there are processors
    /// (<see cref="Environment.ProcessorCount"/>). The pixels are the same for all the values.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the shapes, the images, the groups and the effects that cover at least 131,072 pixels are shared between threads:
    /// a usual chart or diagram does not gain anything. The image keeps the value in its configuration
    /// (<see cref="ImageConfiguration.MaxDegreeOfParallelism"/>), so the operations on it use the threads too.
    /// </para>
    /// <para>
    /// The value does not apply to <c>DrawScene</c>, which draws with the threads of the image of the canvas. It is ignored on
    /// the browser (WebAssembly), where the drawings stay on the calling thread.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0 or less than -1.</exception>
    public int MaxDegreeOfParallelism
    {
        get => ImageConfiguration.MaxDegreeOfParallelism;
        set => ImageConfiguration = new ImageConfiguration { MaxDegreeOfParallelism = value };
    }

    /// <summary>The configuration that holds, and validates, <see cref="MaxDegreeOfParallelism"/>.</summary>
    internal ImageConfiguration ImageConfiguration { get; private set; } = ImageConfiguration.Default;

    /// <summary>
    /// Gets or sets the fonts of the texts, or <see langword="null"/> to use <see cref="Font"/>, <see cref="BoldFont"/>,
    /// <see cref="ItalicFont"/> and <see cref="BoldItalicFont"/>. The layout measures the texts with them, and each text is
    /// drawn with the face of its family (<see cref="SceneFont.Family"/>). The fonts of a scene (<see cref="Scene.Fonts"/>)
    /// take precedence over them.
    /// </summary>
    public SceneFontCollection? Fonts { get; set; }

    /// <summary>Gets or sets the font of the regular texts, or <see langword="null"/> for <see cref="SceneFonts.Sans"/>. The layout measures the texts with it.</summary>
    public Font? Font { get; set; }

    /// <summary>Gets or sets the font of the bold texts (the titles), or <see langword="null"/> for <see cref="SceneFonts.SansBold"/> when <see cref="Font"/> is not set, and <see cref="Font"/> otherwise.</summary>
    public Font? BoldFont { get; set; }

    /// <summary>Gets or sets the font of the italic texts, or <see langword="null"/> for <see cref="SceneFonts.SansItalic"/> when <see cref="Font"/> is not set, and <see cref="Font"/> otherwise.</summary>
    public Font? ItalicFont { get; set; }

    /// <summary>
    /// Gets or sets the font of the bold italic texts, or <see langword="null"/> for <see cref="SceneFonts.SansBoldItalic"/>
    /// when <see cref="Font"/> is not set, and otherwise <see cref="BoldFont"/>, then <see cref="ItalicFont"/>, then <see cref="Font"/>.
    /// </summary>
    public Font? BoldItalicFont { get; set; }

    /// <summary>
    /// Gets or sets the action to call when an image of the scene (<see cref="SceneImage"/>) cannot be decoded, with the error,
    /// or <see langword="null"/> for none. The image is not drawn, and the rest of the scene is. The action is called each
    /// time the image is drawn.
    /// </summary>
    public Action<SceneImage, ImageException>? ImageDecodingFailed { get; set; }

    internal Font GetFont(SceneFont font)
    {
        return (font.IsBold, font.Italic) switch
        {
            (false, false) => Font ?? SceneFonts.Sans,
            (true, false) => BoldFont ?? (Font is null ? SceneFonts.SansBold : Font),
            (false, true) => ItalicFont ?? (Font is null ? SceneFonts.SansItalic : Font),
            _ => BoldItalicFont ?? (Font is null ? SceneFonts.SansBoldItalic : BoldFont ?? ItalicFont ?? Font),
        };
    }
}
