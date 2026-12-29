using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Svg;

/// <summary>
/// What is computed from the path data of a shape and does not depend on where the shape is drawn. The element keeps it as long
/// as its path data is the same list, so everything that draws or references the element shares it (its instances in use
/// elements, the clip paths, the texts on the path, ...). The values must not be changed.
/// </summary>
internal sealed class SvgSharedGeometry(List<SvgPathCommand> commands)
{
    private DisplayPath? _nonZeroPath;
    private DisplayPath? _evenOddPath;
    private SvgPathGeometry? _pathGeometry;
    private SvgBoundingBox.Box? _fillBox;
    private bool _hasFillBox;
    private SvgAffine _transform;
    private SvgPathGeometry? _transformedPathGeometry;

    /// <summary>The path data.</summary>
    public List<SvgPathCommand> Commands { get; } = commands;

    /// <summary>The distance along the path.</summary>
    public SvgPathGeometry PathGeometry => _pathGeometry ??= new SvgPathGeometry(Commands);

    /// <summary>The bounding box of the fill, or null when the path is empty.</summary>
    public SvgBoundingBox.Box? FillBox
    {
        get
        {
            if (!_hasFillBox)
            {
                _fillBox = SvgBoundingBox.GetFillBox(Commands);
                _hasFillBox = true;
            }

            return _fillBox;
        }
    }

    /// <summary>
    /// Returns the geometry of a shape. Only the elements whose path data has any length keep it (path, polyline and polygon):
    /// the path data of the other shapes has a few commands, and depends on the viewport.
    /// </summary>
    public static SvgSharedGeometry Get(Element element, SvgOutermostViewport? viewport = null)
    {
        var commands = SvgShapeGeometry.GetPath(element, viewport);
        return element is SvgPathElement or SvgPolylineElement or SvgPolygonElement ? ((SvgGeometryElement)element).GetSharedGeometry(commands) : new SvgSharedGeometry(commands);
    }

    /// <summary>Returns the path to draw.</summary>
    public DisplayPath GetDisplayPath(FillRule fillRule)
    {
        ref var path = ref fillRule == FillRule.EvenOdd ? ref _evenOddPath : ref _nonZeroPath;
        return path ??= DisplayPath.FromSvg(Commands, fillRule);
    }

    /// <summary>Returns the distance along the path transformed by a matrix. The last result is kept: the references to a shape have the same transform.</summary>
    public SvgPathGeometry GetPathGeometry(SvgAffine transform)
    {
        if (transform.IsIdentity)
            return PathGeometry;

        if (_transformedPathGeometry is null || transform != _transform)
        {
            _transformedPathGeometry = new SvgPathGeometry(TransformPath(SvgPathData.Normalize(Commands), transform));
            _transform = transform;
        }

        return _transformedPathGeometry;
    }

    /// <summary>Transforms normalized path data (M, L, C and Z commands, whose transformed control points give the transformed curves).</summary>
    private static List<SvgPathCommand> TransformPath(List<SvgPathCommand> commands, SvgAffine transform)
    {
        var result = new List<SvgPathCommand>(commands.Count);
        foreach (var command in commands)
        {
            var values = new float[command.Values.Length];
            for (var i = 0; i + 1 < values.Length; i += 2)
            {
                var point = transform.Apply(command.Values[i], command.Values[i + 1]);
                values[i] = (float)point.X;
                values[i + 1] = (float)point.Y;
            }

            result.Add(new SvgPathCommand(command.Type, values));
        }

        return result;
    }
}
