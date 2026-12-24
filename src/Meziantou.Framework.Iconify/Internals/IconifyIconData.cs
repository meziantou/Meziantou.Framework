namespace Meziantou.Framework.Internals;

/// <summary>An icon whose aliases are resolved. The view box is the one of the transformed icon.</summary>
internal sealed class IconifyIconData
{
    public IconifyIconData(string name, string body, string? transform, double left, double top, double width, double height, bool hidden, bool isAlias)
    {
        Name = name;
        Body = body;
        Transform = transform;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Hidden = hidden;
        IsAlias = isAlias;
    }

    public string Name { get; }

    /// <summary>
    /// The body of the file, without the transformations. The aliases of an icon share the instance, so a file cannot use much more memory than its size:
    /// a small alias would otherwise copy the whole body of its parent.
    /// </summary>
    public string Body { get; }

    /// <summary>The value of the <c>transform</c> attribute to apply to the body, or <see langword="null"/> when there is none.</summary>
    public string? Transform { get; }

    public double Left { get; }
    public double Top { get; }
    public double Width { get; }
    public double Height { get; }
    public bool Hidden { get; }
    public bool IsAlias { get; }

    /// <summary>Creates the body with the transformations.</summary>
    public string CreateTransformedBody() => IconifySvgBuilder.BuildBody(Body, Transform);
}
