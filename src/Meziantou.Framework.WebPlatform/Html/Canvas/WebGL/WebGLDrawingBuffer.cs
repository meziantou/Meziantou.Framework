using System.Numerics;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The drawing buffer of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#THE_DRAWING_BUFFER): the
/// default framebuffer, whose color buffer is presented as the bitmap of the canvas. Its depth and stencil buffers exist when
/// the context attributes ask for them.
/// </summary>
internal sealed class WebGLDrawingBuffer
{
    private readonly WebGLContextAttributes _attributes;
    private WebGLFormat _colorFormat;
    private BitmapPixels? _presented;
    private bool _drawnSincePresentation;
    private bool _clearPending;
    private bool _fixedSize;

    public WebGLDrawingBuffer(WebGLContextAttributes attributes)
    {
        _attributes = attributes;
        _colorFormat = WebGLFormats.Get(attributes.Alpha ? RGBA8 : RGB8)!;
        Color = new WebGLImage(0, 0, 1, _colorFormat, UNSIGNED_BYTE);
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public WebGLImage Color { get; private set; }

    public WebGLImage? Depth { get; private set; }

    public WebGLImage? Stencil { get; private set; }

    /// <summary>Resizes the drawing buffer (cleared); returns whether its size changed.</summary>
    public bool Resize(int width, int height)
    {
        if (_fixedSize)
            return false;

        return Allocate(width, height);
    }

    /// <summary>Replaces the drawing buffer by one of the given format and size (<c>drawingBufferStorage</c>).</summary>
    public void SetStorage(WebGLFormat format, int width, int height)
    {
        _colorFormat = format;
        _fixedSize = true;
        Allocate(width, height, force: true);
    }

    /// <summary>Replaces the drawing buffer by the one of a new context (after the context is restored).</summary>
    public void Reset(int width, int height)
    {
        _colorFormat = WebGLFormats.Get(_attributes.Alpha ? RGBA8 : RGB8)!;
        _fixedSize = false;
        Allocate(width, height, force: true);
    }

    private bool Allocate(int width, int height, bool force = false)
    {
        // A drawing buffer larger than the implementation supports is scaled down, keeping its aspect ratio
        if ((long)width * height > WebGLLimits.MaxDrawingBufferPixels || width > WebGLLimits.MaxViewportDimension || height > WebGLLimits.MaxViewportDimension)
        {
            var scale = Math.Min(Math.Sqrt(WebGLLimits.MaxDrawingBufferPixels / ((double)width * height)), Math.Min(WebGLLimits.MaxViewportDimension / (double)width, WebGLLimits.MaxViewportDimension / (double)height));
            width = Math.Max(1, (int)(width * scale));
            height = Math.Max(1, (int)(height * scale));
        }

        var changed = width != Width || height != Height;
        if (!changed && !force && Width != 0)
        {
            // https://registry.khronos.org/webgl/specs/latest/1.0/#2.2: setting the size of the canvas clears the drawing buffer
            Clear();
            return false;
        }

        Width = width;
        Height = height;
        Color = new WebGLImage(width, height, 1, _colorFormat, UNSIGNED_BYTE);
        Depth = _attributes.Depth ? new WebGLImage(width, height, 1, WebGLFormats.Get(DEPTH_COMPONENT24)!, UNSIGNED_INT) : null;
        Stencil = _attributes.Stencil ? new WebGLImage(width, height, 1, WebGLFormats.Get(STENCIL_INDEX8)!, UNSIGNED_BYTE) : null;
        InitializeDepth();
        _presented = null;
        _drawnSincePresentation = true;
        _clearPending = false;
        return true;
    }

    /// <summary>Clears the buffers to their initial values: transparent black (opaque black without alpha), depth 1, stencil 0.</summary>
    private void Clear()
    {
        Color = new WebGLImage(Width, Height, 1, _colorFormat, UNSIGNED_BYTE);
        Depth = Depth is null ? null : new WebGLImage(Width, Height, 1, Depth.Format, Depth.Type);
        Stencil = Stencil is null ? null : new WebGLImage(Width, Height, 1, Stencil.Format, Stencil.Type);
        InitializeDepth();
        _drawnSincePresentation = true;
    }

    /// <summary>The depth buffer starts at the far plane (1).</summary>
    public void InitializeDepth()
    {
        if (Depth is not { } depth)
            return;

        for (var y = 0; y < depth.Height; y++)
        {
            for (var x = 0; x < depth.Width; x++)
            {
                depth.SetDepth(x, y, 0, 1);
            }
        }
    }

    /// <summary>The drawing buffer was drawn since the last presentation.</summary>
    public void MarkDrawn() => _drawnSincePresentation = true;

    /// <summary>Clears the drawing buffer before a call when it was presented and is not preserved.</summary>
    public void ClearIfPresented(bool preserve)
    {
        if (!_clearPending)
            return;

        _clearPending = false;
        if (!preserve)
        {
            Clear();
            _drawnSincePresentation = false;
        }
    }

    /// <summary>Returns the pixels of the drawing buffer to present, and marks it presented.</summary>
    public BitmapPixels Present(bool premultipliedAlpha)
    {
        if (_drawnSincePresentation || _presented is null)
        {
            _presented = ReadPixels(premultipliedAlpha);
            _drawnSincePresentation = false;
            _clearPending = true;
        }

        return _presented;
    }

    /// <summary>Returns the pixels of the drawing buffer: the pixels drawn since the last presentation, else the presented ones.</summary>
    public BitmapPixels GetSnapshot(bool premultipliedAlpha)
    {
        if (!_drawnSincePresentation && _presented is not null)
            return _presented;

        return ReadPixels(premultipliedAlpha);
    }

    /// <summary>Converts the color buffer to the pixels of a bitmap, top row first and not premultiplied.</summary>
    private BitmapPixels ReadPixels(bool premultipliedAlpha)
    {
        var rgba = new byte[(long)Width * Height * 4];
        var hasAlpha = _attributes.Alpha;
        for (var y = 0; y < Height; y++)
        {
            // The rows of the drawing buffer start at the bottom
            var row = (Height - 1 - y) * Width * 4;
            for (var x = 0; x < Width; x++)
            {
                var color = Vector4.Clamp(Color.GetColor(x, y, 0), Vector4.Zero, Vector4.One);
                var alpha = hasAlpha ? color.W : 1;
                if (hasAlpha && premultipliedAlpha)
                {
                    color = alpha > 0 ? new Vector4(Math.Min(1, color.X / alpha), Math.Min(1, color.Y / alpha), Math.Min(1, color.Z / alpha), alpha) : Vector4.Zero;
                }

                var i = row + (x * 4);
                rgba[i] = ToByte(color.X);
                rgba[i + 1] = ToByte(color.Y);
                rgba[i + 2] = ToByte(color.Z);
                rgba[i + 3] = ToByte(alpha);
            }
        }

        return new BitmapPixels(Width, Height, rgba);
    }

    internal static byte ToByte(float value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);
}
