using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging;

// Internal entry point of the inpainting of ImageProcessingExtensions, called after argument validation
public abstract partial class Image
{
    /// <summary>Fills the pixels of a mask of every displayed frame and the poster, transactionally (<see cref="Inpainter"/>).</summary>
    internal void InpaintCore(PixelMask mask, InpaintingOptions options, CancellationToken cancellationToken)
    {
        const string Operation = "inpaint the image";
        Owner.EnsureCanModify(Operation);
        var count = mask.Count;
        if (count == (long)_size.Width * _size.Height)
            throw new ArgumentException("The mask holds every pixel of the image: there is nothing to fill it from.", nameof(mask));

        cancellationToken.ThrowIfCancellationRequested();
        if (count == 0)
            return;

        using var inpainter = new Inpainter(Owner.Scope, mask, options.Radius);
        ReplaceGeometry(_size, normalizeOrientation: false, Operation, new InpaintingFiller(inpainter, PixelFormat), cancellationToken);
    }

    /// <summary>Fills the mask of each frame; the pixels do not move, so a cursor hotspot stays where it is.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct InpaintingFiller(Inpainter inpainter, PixelFormat format) : IGeometryFiller
    {
        public bool TryMapPoint(Point source, out Point destination)
        {
            destination = source;
            return true;
        }

        public void Prepare(AllocationScope scope)
        {
        }

        public void Fill(ImageFrame frame, scoped in PixelLease source, scoped in PixelLease destination, CancellationToken cancellationToken)
            => inpainter.Apply(source, destination, format, cancellationToken);
    }
}
