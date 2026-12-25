using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// The WebGPU context of a canvas (<c>getContext("webgpu")</c>): a device renders to the current texture, which is presented
/// when the canvas is rendered.
/// </summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucanvascontext"/>
[IdlInterface("GPUCanvasContext", "https://gpuweb.github.io/gpuweb/#gpucanvascontext")]
public sealed class GpuCanvasContext : ICanvasPixelContext
{
    private readonly ICanvasHost _host;
    private GpuCanvasConfiguration? _configuration;
    private GpuTextureDescriptor? _textureDescriptor;
    private GpuTexture? _currentTexture;

    // The drawing buffer (https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-drawingbuffer-slot): the texels of the
    // configured format, or the bitmap they were converted to, or null when they are transparent black
    private byte[]? _drawingBuffer;
    private BitmapPixels? _drawingBufferBitmap;
    private int _drawingBufferWidth;
    private int _drawingBufferHeight;

    internal GpuCanvasContext(HtmlCanvasElement canvas)
        : this(canvas, canvas)
    {
    }

    internal GpuCanvasContext(OffscreenCanvas canvas)
        : this(canvas, canvas)
    {
    }

    private GpuCanvasContext(ICanvasHost host, object canvas)
    {
        _host = host;
        Canvas = canvas;
        _drawingBufferWidth = host.BitmapWidth;
        _drawingBufferHeight = host.BitmapHeight;
    }

    /// <summary>Gets the canvas: an <see cref="HtmlCanvasElement"/> or an <see cref="OffscreenCanvas"/>.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-canvas"/>
    [IdlMember("canvas", "https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-canvas")]
    public object Canvas { get; }

    /// <summary>Configures the context: the device, the format and the usage of the textures.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <exception cref="TypeErrorException">The format is not a supported canvas format or requires a feature the device does not enable, or the usage includes <c>TRANSIENT_ATTACHMENT</c>.</exception>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-configure"/>
    [IdlMember("configure", "https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-configure")]
    public void Configure(GpuCanvasConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var device = configuration.Device;
        var descriptor = CreateTextureDescriptor(configuration);
        GpuTexture.RequireFormatFeature(device, configuration.Format);
        foreach (var viewFormat in configuration.ViewFormats)
        {
            GpuTexture.RequireFormatFeature(device, viewFormat);
        }

        if (configuration.Format is not (GpuTextureFormat.Bgra8unorm or GpuTextureFormat.Rgba8unorm or GpuTextureFormat.Rgba16float))
            throw new TypeErrorException($"The format '{configuration.Format.ToIdlString()}' is not a supported canvas format.");

        if ((configuration.Usage & GpuTextureUsage.TransientAttachment) != 0)
            throw new TypeErrorException("The textures of a canvas cannot be transient attachments.");

        ExpireCurrentTexture();
        _configuration = configuration;
        _textureDescriptor = descriptor;
        ReplaceDrawingBuffer();
        if (device.IsLost)
            return;

        var size = new GpuExtent(descriptor.Size.Value is uint[] array ? array[0] : 1, descriptor.Size.Value is uint[] array2 ? array2[1] : 1, 1);
        if (GpuTexture.Validate(device, descriptor, size) is { } error)
        {
            device.ValidationError(error);
        }
    }

    /// <summary>Removes the configuration: the canvas shows transparent black.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-unconfigure"/>
    [IdlMember("unconfigure", "https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-unconfigure")]
    public void Unconfigure()
    {
        _configuration = null;
        _textureDescriptor = null;
        ReplaceDrawingBuffer();
    }

    /// <summary>Returns the configuration, or null when the context is not configured.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-getconfiguration"/>
    [IdlMember("getConfiguration", "https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-getconfiguration")]
    public GpuCanvasConfiguration? GetConfiguration()
    {
        if (_configuration is not { } configuration)
            return null;

        return new GpuCanvasConfiguration
        {
            Device = configuration.Device,
            Format = configuration.Format,
            Usage = configuration.Usage,
            ViewFormats = [.. configuration.ViewFormats],
            ColorSpace = configuration.ColorSpace,
            ToneMapping = new CanvasToneMapping { Mode = configuration.ToneMapping.Mode },
            AlphaMode = configuration.AlphaMode,
        };
    }

    /// <summary>Returns the texture the device renders to for the next frame of the canvas.</summary>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the context is not configured.</exception>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-getcurrenttexture"/>
    [IdlMember("getCurrentTexture", "https://gpuweb.github.io/gpuweb/#dom-gpucanvascontext-getcurrenttexture")]
    public GpuTexture GetCurrentTexture()
    {
        if (_configuration is not { } configuration || _textureDescriptor is not { } descriptor)
            throw new DomException("The context is not configured.", "InvalidStateError");

        if (_currentTexture is not null)
            return _currentTexture;

        // A new frame starts transparent black; the canvas shows the previous frame until then
        ReplaceDrawingBuffer();
        var texture = GpuTexture.Create(configuration.Device, descriptor, this);
        _currentTexture = texture;

        // The automatic expiry task: the texture is valid until the end of the task that got it, as in the browsers
        // (https://gpuweb.github.io/gpuweb/#abstract-opdef-queue-an-automatic-expiry-task)
        configuration.Device.Global.QueueGlobalTask(() =>
        {
            if (_currentTexture == texture)
            {
                ExpireCurrentTexture();
            }
        });

        // The texture of a canvas element expires when the rendering of its document is updated
        if (Canvas is HtmlCanvasElement element && element.NodeDocument.EventLoop is { } eventLoop)
        {
            eventLoop.AddGpuCanvasContext(this);
        }

        return texture;
    }

    /// <summary>The current texture was rendered to: the canvas is presented again.</summary>
    internal void OnTextureChanged() => _host.OnBitmapChanged();

    /// <summary>
    /// A texture of the context is destroyed by <c>destroy()</c>: the content of the current texture is kept in the drawing
    /// buffer, and <see cref="GetCurrentTexture"/> returns the destroyed texture until it expires.
    /// </summary>
    internal void OnTextureDestroyed(GpuTexture texture)
    {
        if (ReferenceEquals(texture, _currentTexture))
        {
            SaveCurrentTexture();
        }
    }

    /// <summary>
    /// The rendering of the document of the canvas is updated (https://gpuweb.github.io/gpuweb/#abstract-opdef-update-the-rendering-of-the-webgpu-canvas):
    /// the current texture expires, and the canvas shows its drawing buffer.
    /// </summary>
    internal void OnRenderingUpdated() => ExpireCurrentTexture();

    /// <summary>
    /// Returns the image of <c>transferToImageBitmap()</c>: the content of the canvas, whose drawing buffer is replaced by
    /// transparent black (https://gpuweb.github.io/gpuweb/#abstract-opdef-replace-the-drawing-buffer).
    /// </summary>
    internal BitmapPixels TransferToImageBitmap()
    {
        var bitmap = GetBitmap();
        ReplaceDrawingBuffer();
        return bitmap;
    }

    private GpuTextureDescriptor CreateTextureDescriptor(GpuCanvasConfiguration configuration) => new()
    {
        Size = new uint[] { (uint)Math.Max(0, _host.BitmapWidth), (uint)Math.Max(0, _host.BitmapHeight), 1 },
        Format = configuration.Format,
        Usage = configuration.Usage,
        ViewFormats = [.. configuration.ViewFormats],
        Label = "",
    };

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-replace-the-drawing-buffer
    private void ReplaceDrawingBuffer()
    {
        ExpireCurrentTexture();
        _drawingBuffer = null;
        _drawingBufferBitmap = null;
        _drawingBufferWidth = _host.BitmapWidth;
        _drawingBufferHeight = _host.BitmapHeight;
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-expire-the-current-texture
    private void ExpireCurrentTexture()
    {
        if (_currentTexture is null)
            return;

        SaveCurrentTexture();
        _currentTexture.DestroyCore();
        _currentTexture = null;
    }

    // The current texture is the drawing buffer: its texels are copied before the texture is destroyed or read
    private void SaveCurrentTexture()
    {
        if (GetReadableTexture() is not { } texture)
            return;

        var data = new byte[(ulong)texture.Width * (ulong)texture.FormatInfo.BlockBytes * texture.Height];
        ReadTexels(texture, data);
        SetDrawingBuffer(data, bitmap: null, (int)texture.Width, (int)texture.Height);
    }

    private GpuTexture? GetReadableTexture()
        => _currentTexture is { IsValid: true, IsDestroyed: false, Storage: not null, Device.IsLost: false } texture ? texture : null;

    private static void ReadTexels(GpuTexture texture, byte[] data)
    {
        var layout = new GpuTexelLayout(0, (ulong)texture.Width * (ulong)texture.FormatInfo.BlockBytes, texture.Height);
        texture.Device.Backend.ReadTexture(new GpuTextureCopyRegion(texture, 0, default, GpuTextureAspect.All), data, layout, new GpuExtent(texture.Width, texture.Height, 1));
    }

    private void SetDrawingBuffer(byte[]? texels, BitmapPixels? bitmap, int width, int height)
    {
        _drawingBuffer = texels;
        _drawingBufferBitmap = bitmap;
        _drawingBufferWidth = width;
        _drawingBufferHeight = height;
    }

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-get-a-copy-of-the-image-contents-of-a-context
    private BitmapPixels GetBitmap()
    {
        var width = Math.Max(0, _host.BitmapWidth);
        var height = Math.Max(0, _host.BitmapHeight);
        if (_configuration is not { } configuration)
            return BitmapPixels.CreateTransparent(width, height);

        var (texels, texelsWidth, texelsHeight) = (_drawingBuffer, _drawingBufferWidth, _drawingBufferHeight);
        if (GetReadableTexture() is { } texture)
        {
            texels = new byte[(ulong)texture.Width * (ulong)texture.FormatInfo.BlockBytes * texture.Height];
            ReadTexels(texture, texels);
            (texelsWidth, texelsHeight) = ((int)texture.Width, (int)texture.Height);
        }
        else if (_drawingBufferBitmap is { } bitmap && bitmap.Width == width && bitmap.Height == height)
        {
            return bitmap;
        }

        if (texels is null || width != texelsWidth || height != texelsHeight)
            return BitmapPixels.CreateTransparent(width, height);

        // The texels are not used anymore: the bitmap replaces them in the drawing buffer
        var rgba = GpuCanvasTexels.CanConvertInPlace(configuration.Format) ? texels : new byte[(long)width * height * 4];
        GpuCanvasTexels.Convert(configuration.Format, opaque: configuration.AlphaMode == GpuCanvasAlphaMode.Opaque, texels, rgba);

        // The pixels keep the color space of the canvas, so the colors out of the sRGB gamut are not clipped
        var colorSpace = configuration.ColorSpace == PredefinedColorSpace.DisplayP3 ? RenderingColorSpace.DisplayP3 : RenderingColorSpace.Srgb;
        var result = new BitmapPixels(width, height, rgba, colorSpace: colorSpace);
        SetDrawingBuffer(texels: null, result, width, height);
        return result;
    }

    bool ICanvasPixelContext.IsOpaque => _configuration?.AlphaMode == GpuCanvasAlphaMode.Opaque;

    CanvasToneMappingMode ICanvasPixelContext.ToneMapping => _configuration?.ToneMapping.Mode ?? CanvasToneMappingMode.Standard;

    BitmapPixels ICanvasPixelContext.GetBitmap() => GetBitmap();

    // The frame is presented: the current texture expires (its content stays in the drawing buffer, which the canvas shows
    // until the next frame), and the next one starts transparent black
    BitmapPixels ICanvasPixelContext.Present()
    {
        var bitmap = GetBitmap();
        if (_currentTexture is not null)
        {
            _currentTexture.DestroyCore();
            _currentTexture = null;
        }

        return bitmap;
    }

    void ICanvasPixelContext.OnCanvasResized()
    {
        ReplaceDrawingBuffer();
        if (_configuration is { } configuration)
        {
            _textureDescriptor = CreateTextureDescriptor(configuration);
        }

        _host.OnBitmapChanged();
    }
}
