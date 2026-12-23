namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The bounds of the last drawable element whose fragments are mapped to the root (see <see cref="CanvasDrawables.GetBounds"/>),
/// for a loop over the fragments of a box: an instance must not outlive the loop (the bounds change with the scroll positions).
/// </summary>
internal sealed class CanvasDrawableBounds
{
    private ContainerBox? _box;
    private PhysicalRect _bounds;

    public PhysicalRect Get(ContainerBox box)
    {
        if (!ReferenceEquals(_box, box))
        {
            _bounds = CanvasDrawables.GetBounds(box);
            _box = box;
        }

        return _bounds;
    }
}
