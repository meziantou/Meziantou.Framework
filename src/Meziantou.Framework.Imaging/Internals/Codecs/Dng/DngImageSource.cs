namespace Meziantou.Framework.Imaging.Internals;

/// <summary>A stage of the DNG pipeline whose image is already computed, whole.</summary>
internal sealed class DngImageSource : DngRowSource
{
    private readonly DngPlanes _image;
    private bool _ownsImage;

    /// <summary>Creates the source of an image.</summary>
    /// <param name="context">The operation context.</param>
    /// <param name="image">The image.</param>
    /// <param name="ownsImage">Whether the image is disposed with the source; its owner may otherwise read it several times.</param>
    public DngImageSource(ImageCodecContext context, DngPlanes image, bool ownsImage)
        : base(context, image.Width, image.Height, image.Planes)
    {
        _image = image;
        _ownsImage = ownsImage;
    }

    /// <summary>Modifies the image.</summary>
    public override void AddPass(DngOpcodePass pass) => pass.Apply(_image, Context);

    public override DngPlanes GetRows(int first, int end) => _image;

    /// <summary>Gives the image to the caller, which modifies and disposes it.</summary>
    public override DngPlanes ToImage()
    {
        if (!_ownsImage)
            throw new InvalidOperationException("The source does not own its image.");

        _ownsImage = false;
        return _image;
    }

    protected override void Compute(DngPlanes rows) => throw new NotSupportedException("The image is already computed.");

    protected override void Dispose(bool disposing)
    {
        if (_ownsImage)
        {
            _image.Dispose();
        }

        base.Dispose(disposing);
    }
}
