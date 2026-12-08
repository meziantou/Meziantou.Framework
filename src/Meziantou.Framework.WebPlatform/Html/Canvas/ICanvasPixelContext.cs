namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A rendering context of a canvas that draws into a buffer of its own and presents it as the bitmap of the canvas: the
/// drawing buffer of a WebGL context (https://registry.khronos.org/webgl/specs/latest/1.0/#2.2), the current texture of a
/// WebGPU context (https://gpuweb.github.io/gpuweb/#canvas-rendering).
/// </summary>
internal interface ICanvasPixelContext
{
    /// <summary>Whether the presented pixels are opaque (the canvas does not blend with what is painted behind it).</summary>
    bool IsOpaque { get; }

    /// <summary>How the colors brighter than the white are serialized and displayed.</summary>
    CanvasToneMappingMode ToneMapping { get; }

    /// <summary>
    /// Returns the pixels the canvas shows (a copy of the image data of the canvas): the pixels drawn since the last
    /// presentation, else the presented ones. They are not premultiplied. The buffer is not presented.
    /// </summary>
    BitmapPixels GetBitmap();

    /// <summary>Presents the buffer: returns its pixels (as <see cref="GetBitmap"/>) and starts a new frame.</summary>
    BitmapPixels Present();

    /// <summary>The bitmap of the canvas was resized: the buffer is replaced by one of the new size.</summary>
    void OnCanvasResized();
}
