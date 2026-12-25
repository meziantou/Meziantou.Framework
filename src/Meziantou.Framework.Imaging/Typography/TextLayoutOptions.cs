namespace Meziantou.Framework.Imaging.Typography;

/// <summary>How a text is laid out: the box it must fit, how its lines are broken and aligned.</summary>
/// <remarks>The options are immutable; <see cref="Default"/> lays out a text of any width on one line per paragraph.</remarks>
public sealed class TextLayoutOptions
{
    /// <summary>Gets the default options: no maximum size, lines aligned at their start.</summary>
    public static TextLayoutOptions Default { get; } = new();

    /// <summary>
    /// Gets the width lines are wrapped at and aligned in, in pixels; <see cref="double.PositiveInfinity"/> (the
    /// default) for no limit: lines are then only broken at the line breaks of the text, and aligned in the width of the
    /// widest one. In a vertical layout (<see cref="WritingMode"/>), it is the width the lines must fit, as
    /// <see cref="MaxHeight"/> is in a horizontal one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or is not a number.</exception>
    public double MaxWidth
    {
        get;
        init
        {
            ValidateExtent(value);
            field = value;
        }
    } = double.PositiveInfinity;

    /// <summary>
    /// Gets the height the lines must fit, in pixels; <see cref="double.PositiveInfinity"/> (the default) for no limit.
    /// The lines that do not fit are not part of the layout, except the first one. In a vertical layout
    /// (<see cref="WritingMode"/>), it is the height lines are wrapped at and aligned in, as <see cref="MaxWidth"/> is
    /// in a horizontal one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or is not a number.</exception>
    public double MaxHeight
    {
        get;
        init
        {
            ValidateExtent(value);
            field = value;
        }
    } = double.PositiveInfinity;

    /// <summary>Gets the largest number of lines; <see cref="int.MaxValue"/> (the default) for no limit. The lines after are not part of the layout.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int MaxLines
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = int.MaxValue;

    /// <summary>Gets whether a line that is wider than <see cref="MaxWidth"/> continues on the next line. <see cref="TextWrapping.Wrap"/> by default.</summary>
    public TextWrapping Wrapping
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextWrapping.NoWrap, nameof(value));
            field = value;
        }
    }

    /// <summary>Gets where a line can be broken inside a word. <see cref="TextWordBreak.Normal"/> by default.</summary>
    public TextWordBreak WordBreak
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextWordBreak.KeepAll, nameof(value));
            field = value;
        }
    }

    /// <summary>Gets how strict the line breaking rules of Chinese and Japanese text are. <see cref="TextLineBreak.Normal"/> by default.</summary>
    public TextLineBreak LineBreak
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextLineBreak.Anywhere, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets the words of the languages that are written without spaces between words (Thai, Lao, Khmer, Burmese), or
    /// <see langword="null"/> (the default) for the word lists of ICU.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The Unicode line breaking algorithm leaves the text of these scripts to a dictionary. By default, a line of such
    /// text can end before each of its words, as the line break iterator of ICU finds them: the words of a run of the
    /// letters of one of these scripts are those of the dictionary break engines of ICU and of its word lists
    /// (<see cref="IcuDictionaryBreakEngine"/>, in Meziantou.Framework.Unicode.Dictionaries). The other scripts that
    /// are written without spaces, such as Tai Tham, are only broken at a space, or anywhere when
    /// <see cref="OverflowWrap"/> allows it.
    /// </para>
    /// <para>
    /// A dictionary replaces the word lists of ICU: a line can then end before each word the dictionary finds, as
    /// <see cref="LineBreakDictionary"/> specifies, and a dictionary without words, such as
    /// <c>LineBreakDictionary.Parse("")</c>, only breaks such text at a space. A dictionary can hold the words of
    /// several languages. With <see cref="TextWordBreak.BreakAll"/> or <see cref="TextLineBreak.Anywhere"/>, a line
    /// already breaks between any two letters.
    /// </para>
    /// </remarks>
    public LineBreakDictionary? LineBreakDictionary { get; init; }

    /// <summary>Gets what happens to a word that is wider than <see cref="MaxWidth"/>. <see cref="TextOverflowWrap.Normal"/> by default.</summary>
    public TextOverflowWrap OverflowWrap
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextOverflowWrap.Anywhere, nameof(value));
            field = value;
        }
    }

    /// <summary>Gets whether words are hyphenated at the end of a line. <see cref="TextHyphenation.Manual"/> by default.</summary>
    public TextHyphenation Hyphenation
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextHyphenation.Automatic, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets the text drawn at the end of a line that ends inside a hyphenated word, or <see langword="null"/> (the
    /// default) for the hyphen (U+2010) when a font of the style has it and the hyphen-minus (U+002D) otherwise.
    /// </summary>
    /// <remarks>It is drawn with the font of the word, or else with the first font of the style that has it. It is not a part of the text: <see cref="TextLayout.HitTest"/> never gives it.</remarks>
    /// <exception cref="ArgumentException">The value is longer than 16 characters.</exception>
    public string? HyphenCharacter
    {
        get;
        init
        {
            if (value is { Length: > MaxInsertedTextLength })
                throw new ArgumentException("The hyphen is at most 16 characters.", nameof(value));

            field = value;
        }
    }

    /// <summary>Gets how the lines are placed in the width of the layout. <see cref="TextAlignment.Start"/> by default.</summary>
    public TextAlignment Alignment
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextAlignment.Justify, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets where a justified line (<see cref="TextAlignment.Justify"/>) takes the room it is stretched by: the spaces
    /// between words (<see cref="TextJustification.InterWord"/>, the default), or also between the characters of
    /// Chinese, Japanese, Korean and Thai text, or between every two characters. It is not used with another alignment.
    /// </summary>
    public TextJustification Justification
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextJustification.InterCharacter, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets how the places where wrapped lines end are chosen: as each line is filled (<see cref="TextLineBreakStrategy.Greedy"/>,
    /// the default), or for the whole paragraph at once (<see cref="TextLineBreakStrategy.Optimal"/>). It is not used
    /// when lines are not wrapped.
    /// </summary>
    public TextLineBreakStrategy LineBreakStrategy
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextLineBreakStrategy.Optimal, nameof(value));
            field = value;
        }
    }

    /// <summary>Gets the base direction of the paragraphs. <see cref="TextDirection.Auto"/> by default.</summary>
    public TextDirection Direction
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextDirection.RightToLeft, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets the direction of the lines: horizontal (the default), or vertical with lines that follow each other to
    /// the left or to the right.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In a vertical layout, what is said of the width of a line is said of its height, and the other way around:
    /// <see cref="MaxHeight"/> is the length lines are wrapped at and aligned in, <see cref="MaxWidth"/> is the room
    /// the lines must fit, <see cref="LineHeight"/> is the width of a line, <see cref="Alignment"/> places a line
    /// from its top, and <see cref="FirstLineIndent"/> moves the indented lines of a paragraph down.
    /// <see cref="Orientation"/> says which characters are upright.
    /// </para>
    /// <para>
    /// A vertical line has a central baseline, in the middle of its width: upright characters are centered on it
    /// (with the vertical metrics of their font: <c>vhea</c>, <c>vmtx</c>, <c>VORG</c>, and the vertical forms of the
    /// <c>vert</c> feature), and the text that is on its side has the middle of its font on it: the middle of the
    /// ideographic em box the <c>BASE</c> table of the font gives for its script, or of its ascent and its descent.
    /// With <see cref="TextOrientation.Sideways"/>, the line is a horizontal line turned a quarter of a turn
    /// clockwise, and its baseline is the one of its text.
    /// </para>
    /// <para>
    /// The features a style turns on for one direction apply to the other one where the font has their counterpart:
    /// <c>kern</c>, <c>palt</c>, <c>halt</c>, <c>chws</c> and <c>hkna</c> are applied to upright text as
    /// <c>vkrn</c>, <c>vpal</c>, <c>vhal</c>, <c>vchw</c> and <c>vkna</c>, and the vertical ones to the text that is
    /// on its side as the horizontal ones. The text that is on its side has the forms its font has for that
    /// (<c>vrtr</c>). A style that turns <c>vrt2</c> on uses the rotated glyphs of the font instead: the characters
    /// the font has a rotated glyph for are set upright with that glyph, in the place of the vertical forms, and
    /// the others are turned.
    /// </para>
    /// </remarks>
    public TextWritingMode WritingMode
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextWritingMode.VerticalLeftToRight, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets how the characters of a vertical line are set: each one as the Unicode Standard says (the default), all
    /// upright, or all on their side. It is not used in a horizontal layout.
    /// </summary>
    /// <remarks>
    /// With <see cref="TextOrientation.Mixed"/>, a character the standard sets upright with another glyph than in a
    /// horizontal line (a small kana, an ideographic comma) is upright, and one it sets on its side unless the font
    /// has a vertical form for it (a bracket, a long vowel mark) is upright when the font has that form, and on its
    /// side otherwise. Upright text is laid out from the top, whatever its script: among right-to-left text, it
    /// keeps the order of the text.
    /// </remarks>
    public TextOrientation Orientation
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextOrientation.Sideways, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets the length of the runs of digits that are set horizontally in the room of one upright character of a
    /// vertical line (tate-chu-yoko): 0 (the default) for none, or 2, 3 or 4.
    /// </summary>
    /// <remarks>
    /// A run of ASCII digits (0 to 9) that is not longer than this, between two characters that are not digits and in
    /// one span, is set as the text of a style that is combined upright (<see cref="TextStyle.IsCombinedUpright"/>):
    /// the date 2026 or the number 12 in a column of Japanese text. Longer numbers are on their side, as other text
    /// is. It is the <c>digits</c> value of the <c>text-combine-upright</c> property of CSS. It is not used in a
    /// horizontal layout, nor with <see cref="TextOrientation.Sideways"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 0, 2, 3 or 4.</exception>
    public int CombineUprightDigits
    {
        get;
        init
        {
            if (value is not (0 or 2 or 3 or 4))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The length of the combined digits is 0, 2, 3 or 4.");

            field = value;
        }
    }

    /// <summary>
    /// Gets the height of each line, in pixels, or <see langword="null"/> (the default) for the height the fonts of the
    /// line ask for: the largest ascent, descent and line gap of the fonts used on it.
    /// </summary>
    /// <remarks>The glyphs of a line of a fixed height are centered in it: what the height adds to or takes from the height of the fonts is split above and below.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a positive number up to 1048576.</exception>
    public double? LineHeight
    {
        get;
        init
        {
            if (value is { } height && !(height > 0 && height <= 1048576))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The height of a line is a positive number of pixels, up to 1048576.");

            field = value;
        }
    }

    /// <summary>Gets the distance between two tabulation stops, in spaces of the font of the tabulation. 8 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not from 1 to 1024.</exception>
    public int TabSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            field = value;
        }
    } = 8;

    /// <summary>
    /// Gets the tabulation stops of the lines, by increasing position, or an empty list (the default) for stops every
    /// <see cref="TabSize"/> spaces only.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tabulation goes to the first stop after the text before it on its line, and places the text after it at that
    /// stop as the stop says (<see cref="TextTabAlignment"/>): its start, its end, its middle or its decimal separator.
    /// When that text is too wide for its alignment, it starts where the tabulation is: a tabulation never moves back.
    /// After the last stop, the tabulations go to the stops every <see cref="TabSize"/> spaces, as without stops.
    /// </para>
    /// <para>
    /// The positions are measured from where the text of the line starts, after its indent, in pixels; in a text fitted
    /// to a box (<see cref="TextLayout.CreateToFit(string, TextStyle, double, double, TextLayoutOptions?, double)"/>), they are scaled with
    /// the text. A line is measured with its stops when it is wrapped: an aligned text counts in the width of the line
    /// where its stop puts it.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The positions do not increase, a stop is the default value, or there are more than 256 stops.</exception>
    public IReadOnlyList<TextTabStop> TabStops
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Count > MaxTabStops)
                throw new ArgumentException("There are at most 256 tabulation stops.", nameof(value));

            var stops = new TextTabStop[value.Count];
            for (var i = 0; i < stops.Length; i++)
            {
                stops[i] = value[i];
                if (!(stops[i].Position > (i == 0 ? 0 : stops[i - 1].Position)))
                    throw new ArgumentException("The positions of the tabulation stops are positive and increasing.", nameof(value));
            }

            field = new System.Collections.ObjectModel.ReadOnlyCollection<TextTabStop>(stops);
            TabStopArray = stops;
        }
    } = System.Collections.ObjectModel.ReadOnlyCollection<TextTabStop>.Empty;

    /// <summary>Gets the stops of <see cref="TabStops"/>.</summary>
    internal TextTabStop[] TabStopArray { get; private init; } = [];

    /// <summary>Gets what replaces the text that does not fit the layout. <see cref="TextTrimming.None"/> by default.</summary>
    /// <remarks>The spaces that end a text do not make it too wide: they hang beyond the width.</remarks>
    public TextTrimming Trimming
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextTrimming.Word, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets the text that ends a trimmed line, or <see langword="null"/> (the default) for the horizontal ellipsis
    /// (U+2026) when a font of the style has it and three periods otherwise.
    /// </summary>
    /// <remarks>
    /// It is drawn with the font of the text before it, or else with the first font of the style that has it, and ends the
    /// line in the direction of the paragraph: on its left in a right-to-left paragraph. It is not a part of the text:
    /// <see cref="TextLayout.HitTest"/> never gives it.
    /// </remarks>
    /// <exception cref="ArgumentException">The value is longer than 16 characters.</exception>
    public string? Ellipsis
    {
        get;
        init
        {
            if (value is { Length: > MaxInsertedTextLength })
                throw new ArgumentException("The ellipsis is at most 16 characters.", nameof(value));

            field = value;
        }
    }

    /// <summary>Gets the space before the first line of each paragraph, in pixels; negative for a hanging indent. 0 by default.</summary>
    /// <remarks>
    /// <para>
    /// A positive value indents the first line of each paragraph from the side the paragraph starts from, and leaves
    /// the other lines at the edge. A negative value is a hanging indent, as <c>text-indent: hanging</c> in CSS:
    /// the first line starts at the edge, and the lines after it are indented by the magnitude of the value. In both
    /// cases, every line stays in the box of the layout: the indent counts in the width that is left for the line it
    /// applies to, and in the width of the layout when lines are not wrapped at <see cref="MaxWidth"/>.
    /// </para>
    /// <para>
    /// The indent is on the left of a left-to-right paragraph, on the right of a right-to-left one, and at the top of
    /// a vertical line. <see cref="TextAlignment.Center"/> and <see cref="TextAlignment.End"/> align an indented line
    /// in the room the indent leaves.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite, or its magnitude exceeds 1048576.</exception>
    public double FirstLineIndent
    {
        get;
        init
        {
            if (!(Math.Abs(value) <= 1048576))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The indent is a finite number of pixels, up to 1048576 in magnitude.");

            field = value;
        }
    }

    /// <summary>
    /// Gets how the outlines of the glyphs are fitted to the pixel grid. <see cref="TextHinting.None"/> by default:
    /// the outlines are scaled exactly and the glyphs are placed at fractions of a pixel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Hinting makes small text (9 to 16 pixels) sharper: the horizontal edges of the glyphs (the baseline, the
    /// x-height, the horizontal stems), and with <see cref="TextHinting.Full"/> the vertical ones, fall on whole
    /// pixels. The baseline of each glyph is then on a whole pixel of the layout, and with <see cref="TextHinting.Full"/>
    /// the advances are whole pixels too and each glyph starts on a whole pixel: what the layout measures is what it
    /// draws.
    /// </para>
    /// <para>
    /// The grid is the pixel grid of the layout: draw it at a whole-pixel origin, without a transform that scales or
    /// rotates the canvas, for the edges to fall on the pixels of the image.
    /// </para>
    /// <para>
    /// In a vertical layout (<see cref="WritingMode"/>), the outline of a glyph is fitted in its own orientation. An
    /// upright glyph keeps its axes: with <see cref="TextHinting.Light"/>, its origin is on a whole pixel down the
    /// column. A glyph on its side, such as a Latin letter of a mixed line, is fitted across the column: its
    /// baseline is on a whole pixel along the x axis of the image, and its position down the column does not change.
    /// With <see cref="TextHinting.Full"/>, each glyph starts on a whole pixel along both axes and advances by a whole
    /// number of pixels down the column: the advance of an upright glyph, which the instructions do not hint, is
    /// rounded.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a member of <see cref="TextHinting"/>.</exception>
    public TextHinting Hinting
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextHinting.Full, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets how the glyphs are antialiased when the layout is filled at a point: with one coverage per pixel
    /// (<see cref="TextSubpixelRendering.None"/>, the default), or with one per color of the pixel, for the order of the
    /// stripes of red, green and blue of the screen the image is shown on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Subpixel rendering triples the horizontal resolution of the text on an LCD screen whose pixels are made of
    /// three vertical stripes, as ClearType and FreeType do: the glyphs are rasterized at three times the width of the
    /// image, the coverage of each third of a pixel is filtered with the five weights of the default LCD filter of
    /// FreeType (8, 77, 86, 77 and 8 over 256), which keeps colored fringes faint, and each color of a pixel is
    /// composited with the coverage of its stripe. The fringes show on other screens, when the image is scaled, and
    /// on screens whose stripes are in the other order: use it for images shown at their size on a known screen.
    /// </para>
    /// <para>
    /// A text is drawn with subpixel rendering when it is filled at a point
    /// (<see cref="Drawing.DrawingCanvas.FillText(Drawing.Brush, TextLayout, PointD)"/>), with antialiasing, with a
    /// <see cref="Drawing.SolidBrush"/> (also for the styles that have their own brush) whose compositing is
    /// <see cref="Drawing.CompositeMode.SourceOver"/> and blending <see cref="Drawing.BlendMode.Normal"/>, outside
    /// a <see cref="Drawing.CompositingSpace.LinearSrgb"/> compositing space, on an image of <see cref="PixelFormat.Rgba32"/>, <see cref="PixelFormat.Bgra32"/>,
    /// <see cref="PixelFormat.Rgb24"/>, <see cref="PixelFormat.Rgba64"/> or <see cref="PixelFormat.Rgb48"/>, and when
    /// the text has no glyph drawn with the colors of its font, no background, no outline and no synthetic bold.
    /// Otherwise, and along a path, it is drawn with grayscale antialiasing. The transformation and the clip of the
    /// canvas apply. A pixel that is not opaque gets the mean of the three coverages: colored fringes over transparent
    /// pixels would show on any background.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a member of <see cref="TextSubpixelRendering"/>.</exception>
    public TextSubpixelRendering SubpixelRendering
    {
        get;
        init
        {
            ValidateEnum((int)value, (int)TextSubpixelRendering.Bgr, nameof(value));
            field = value;
        }
    }

    /// <summary>The longest hyphen or ellipsis.</summary>
    internal const int MaxInsertedTextLength = 16;

    /// <summary>The most tabulation stops.</summary>
    internal const int MaxTabStops = 256;

    private static void ValidateExtent(double value)
    {
        if (!(value >= 0))
            throw new ArgumentOutOfRangeException(nameof(value), value, "A size is a positive number of pixels, or infinity.");
    }

    private static void ValidateEnum(int value, int maximum, string name)
    {
        // Not Enum.IsDefined: it allocates, and the values of these enumerations are consecutive from 0.
        if ((uint)value > (uint)maximum)
            throw new ArgumentOutOfRangeException(name, value, "The value is not a member of the enumeration.");
    }
}
