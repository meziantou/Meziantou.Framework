using Meziantou.Framework.Internals;

namespace Meziantou.Framework;

/// <summary>
/// Represents an Iconify icon: the content of an SVG image and its view box.
/// </summary>
/// <remarks>
/// The rotation and the flips of the icon, and of its aliases, are already applied to <see cref="Body"/> and to the view box.
/// </remarks>
public sealed class IconifyIcon
{
    private readonly string _body;
    private readonly string? _transform;
    private readonly bool _isAlias;
    private string? _svg;

    /// <summary>Initializes a new instance of the <see cref="IconifyIcon"/> class.</summary>
    /// <param name="prefix">The prefix of the icon set, such as <c>mdi</c>.</param>
    /// <param name="name">The name of the icon in the icon set, such as <c>account-circle</c>.</param>
    /// <param name="body">The content of the <c>svg</c> element.</param>
    /// <param name="left">The left coordinate of the view box.</param>
    /// <param name="top">The top coordinate of the view box.</param>
    /// <param name="width">The width of the view box.</param>
    /// <param name="height">The height of the view box.</param>
    /// <param name="isHidden"><see langword="true"/> when the icon set keeps the icon for backward compatibility only.</param>
    public IconifyIcon(string prefix, string name, string body, double left, double top, double width, double height, bool isHidden = false)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(body);

        Prefix = prefix;
        Name = name;
        _body = body;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        IsHidden = isHidden;
    }

    internal IconifyIcon(string prefix, IconifyIconData data)
    {
        Prefix = prefix;
        Name = data.Name;
        Left = data.Left;
        Top = data.Top;
        Width = data.Width;
        Height = data.Height;
        IsHidden = data.Hidden;

        // An alias takes a few bytes in a file, and its parent can have a large body: the text of the alias is created each time it is read,
        // so that the memory used by an icon set is limited by the size of its file
        _isAlias = data.IsAlias;
        _body = _isAlias ? data.Body : data.CreateTransformedBody();
        _transform = _isAlias ? data.Transform : null;
    }

    /// <summary>Gets the prefix of the icon set, such as <c>mdi</c>.</summary>
    public string Prefix { get; }

    /// <summary>Gets the name of the icon in the icon set, such as <c>account-circle</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the content of the <c>svg</c> element (paths, shapes, groups), without the <c>svg</c> element itself.</summary>
    /// <remarks>
    /// <para>
    /// The value is the markup of the icon set, which is not sanitized: it can contain scripts. See <see cref="Svg"/> before you write it in a page.
    /// </para>
    /// <para>
    /// For an alias of an icon set loaded at run time, the value can be created each time the property is read.
    /// </para>
    /// </remarks>
    public string Body => IconifySvgBuilder.BuildBody(_body, _transform);

    /// <summary>Gets the left coordinate of the view box.</summary>
    public double Left { get; }

    /// <summary>Gets the top coordinate of the view box.</summary>
    public double Top { get; }

    /// <summary>Gets the width of the view box.</summary>
    public double Width { get; }

    /// <summary>Gets the height of the view box.</summary>
    public double Height { get; }

    /// <summary>Gets a value indicating whether the icon set keeps the icon for backward compatibility only.</summary>
    public bool IsHidden { get; }

    /// <summary>
    /// Gets the SVG image of the icon. Its <c>width</c> and <c>height</c> attributes are the size of the view box.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The value contains the markup of the icon set, which is not sanitized: a <c>script</c> element, an <c>onload</c> attribute, or HTML after a <c>&lt;/svg&gt;</c>
    /// runs in the page that contains it. Only write the icons of an icon set that you trust in a page. For the other ones, such as the files that users provide,
    /// sanitize the SVG first, or show it as an image: the browsers do not run the scripts of the source of an <c>img</c> element.
    /// </para>
    /// <para>
    /// For an alias of an icon set loaded at run time, the value is created each time the property is read.
    /// </para>
    /// </remarks>
    public string Svg => _isAlias ? BuildSvg() : _svg ??= BuildSvg();

    /// <summary>Returns the SVG image of the icon.</summary>
    /// <returns>The value of <see cref="Svg"/>.</returns>
    public override string ToString() => Svg;

    private string BuildSvg() => IconifySvgBuilder.BuildSvg(_body, _transform, Left, Top, Width, Height);
}
