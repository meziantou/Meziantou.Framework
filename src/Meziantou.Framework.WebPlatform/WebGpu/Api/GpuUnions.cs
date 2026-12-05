#pragma warning disable MA0048 // File name must match type name: the unions of WebGPU
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A color: a sequence of 4 numbers (red, green, blue, alpha) or a <see cref="GpuColorDict"/> (<c>(sequence&lt;double&gt; or GPUColorDict)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#typedefdef-gpucolor"/>
[IdlInterface("(sequence<double> or GPUColorDict)", "https://gpuweb.github.io/gpuweb/#typedefdef-gpucolor")]
public readonly struct GpuColor : IUnionValue, IEquatable<GpuColor>
{
    private GpuColor(object value) => Value = value;

    /// <summary>Gets the value: an array of <see cref="double"/> or a <see cref="GpuColorDict"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a sequence of numbers to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuColor(double[] value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a sequence of numbers.</summary>
    [NotInIdl]
    public static GpuColor FromSequence(double[] value) => value;

    /// <summary>Converts a dictionary to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuColor(GpuColorDict value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a dictionary.</summary>
    [NotInIdl]
    public static GpuColor FromDictionary(GpuColorDict value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuColor other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuColor other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuColor left, GpuColor right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuColor left, GpuColor right) => !left.Equals(right);
}

/// <summary>A 2D origin: a sequence of up to 2 coordinates (x, y) or a <see cref="GpuOrigin2DDict"/> (<c>(sequence&lt;GPUIntegerCoordinate&gt; or GPUOrigin2DDict)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#typedefdef-gpuorigin2d"/>
[IdlInterface("(sequence<GPUIntegerCoordinate> or GPUOrigin2DDict)", "https://gpuweb.github.io/gpuweb/#typedefdef-gpuorigin2d")]
public readonly struct GpuOrigin2D : IUnionValue, IEquatable<GpuOrigin2D>
{
    private GpuOrigin2D(object value) => Value = value;

    /// <summary>Gets the value: an array of <see cref="uint"/> or a <see cref="GpuOrigin2DDict"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a sequence of coordinates to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuOrigin2D(uint[] value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a sequence of coordinates.</summary>
    [NotInIdl]
    public static GpuOrigin2D FromSequence(uint[] value) => value;

    /// <summary>Converts a dictionary to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuOrigin2D(GpuOrigin2DDict value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a dictionary.</summary>
    [NotInIdl]
    public static GpuOrigin2D FromDictionary(GpuOrigin2DDict value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuOrigin2D other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuOrigin2D other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuOrigin2D left, GpuOrigin2D right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuOrigin2D left, GpuOrigin2D right) => !left.Equals(right);
}

/// <summary>A 3D origin: a sequence of up to 3 coordinates (x, y, z) or a <see cref="GpuOrigin3DDict"/> (<c>(sequence&lt;GPUIntegerCoordinate&gt; or GPUOrigin3DDict)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#typedefdef-gpuorigin3d"/>
[IdlInterface("(sequence<GPUIntegerCoordinate> or GPUOrigin3DDict)", "https://gpuweb.github.io/gpuweb/#typedefdef-gpuorigin3d")]
public readonly struct GpuOrigin3D : IUnionValue, IEquatable<GpuOrigin3D>
{
    private GpuOrigin3D(object value) => Value = value;

    /// <summary>Gets the value: an array of <see cref="uint"/> or a <see cref="GpuOrigin3DDict"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a sequence of coordinates to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuOrigin3D(uint[] value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a sequence of coordinates.</summary>
    [NotInIdl]
    public static GpuOrigin3D FromSequence(uint[] value) => value;

    /// <summary>Converts a dictionary to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuOrigin3D(GpuOrigin3DDict value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a dictionary.</summary>
    [NotInIdl]
    public static GpuOrigin3D FromDictionary(GpuOrigin3DDict value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuOrigin3D other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuOrigin3D other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuOrigin3D left, GpuOrigin3D right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuOrigin3D left, GpuOrigin3D right) => !left.Equals(right);
}

/// <summary>A 3D extent: a sequence of 1 to 3 sizes (width, height, depth or array layers) or a <see cref="GpuExtent3DDict"/> (<c>(sequence&lt;GPUIntegerCoordinate&gt; or GPUExtent3DDict)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#typedefdef-gpuextent3d"/>
[IdlInterface("(sequence<GPUIntegerCoordinate> or GPUExtent3DDict)", "https://gpuweb.github.io/gpuweb/#typedefdef-gpuextent3d")]
public readonly struct GpuExtent3D : IUnionValue, IEquatable<GpuExtent3D>
{
    private GpuExtent3D(object value) => Value = value;

    /// <summary>Gets the value: an array of <see cref="uint"/> or a <see cref="GpuExtent3DDict"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a sequence of sizes to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuExtent3D(uint[] value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a sequence of sizes.</summary>
    [NotInIdl]
    public static GpuExtent3D FromSequence(uint[] value) => value;

    /// <summary>Converts a dictionary to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuExtent3D(GpuExtent3DDict value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a dictionary.</summary>
    [NotInIdl]
    public static GpuExtent3D FromDictionary(GpuExtent3DDict value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuExtent3D other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuExtent3D other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuExtent3D left, GpuExtent3D right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuExtent3D left, GpuExtent3D right) => !left.Equals(right);
}

/// <summary>A resource bound to a bind group (<c>(GPUSampler or GPUTexture or GPUTextureView or GPUBuffer or GPUBufferBinding or GPUExternalTexture)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#typedefdef-gpubindingresource"/>
[IdlInterface("(GPUSampler or GPUTexture or GPUTextureView or GPUBuffer or GPUBufferBinding or GPUExternalTexture)", "https://gpuweb.github.io/gpuweb/#typedefdef-gpubindingresource")]
public readonly struct GpuBindingResource : IUnionValue, IEquatable<GpuBindingResource>
{
    private GpuBindingResource(object value) => Value = value;

    /// <summary>Gets the value: <see cref="GpuSampler"/>, <see cref="GpuTexture"/>, <see cref="GpuTextureView"/>, <see cref="GpuBuffer"/>, <see cref="GpuBufferBinding"/>, <see cref="GpuExternalTexture"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a sampler to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuBindingResource(GpuSampler value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a sampler.</summary>
    [NotInIdl]
    public static GpuBindingResource FromSampler(GpuSampler value) => value;

    /// <summary>Converts a texture (its default view) to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuBindingResource(GpuTexture value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a texture (its default view).</summary>
    [NotInIdl]
    public static GpuBindingResource FromTexture(GpuTexture value) => value;

    /// <summary>Converts a texture view to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuBindingResource(GpuTextureView value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a texture view.</summary>
    [NotInIdl]
    public static GpuBindingResource FromTextureView(GpuTextureView value) => value;

    /// <summary>Converts a buffer (all of it) to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuBindingResource(GpuBuffer value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a buffer (all of it).</summary>
    [NotInIdl]
    public static GpuBindingResource FromBuffer(GpuBuffer value) => value;

    /// <summary>Converts a range of a buffer to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuBindingResource(GpuBufferBinding value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a range of a buffer.</summary>
    [NotInIdl]
    public static GpuBindingResource FromBufferBinding(GpuBufferBinding value) => value;

    /// <summary>Converts an external texture to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuBindingResource(GpuExternalTexture value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding an external texture.</summary>
    [NotInIdl]
    public static GpuBindingResource FromExternalTexture(GpuExternalTexture value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuBindingResource other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuBindingResource other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuBindingResource left, GpuBindingResource right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuBindingResource left, GpuBindingResource right) => !left.Equals(right);
}

/// <summary>An image copied to a texture by <c>GPUQueue.copyExternalImageToTexture()</c> (<c>(ImageBitmap or ImageData or HTMLImageElement or HTMLVideoElement or VideoFrame or HTMLCanvasElement or OffscreenCanvas)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#typedefdef-gpucopyexternalimagesource"/>
[IdlInterface("(ImageBitmap or ImageData or HTMLImageElement or HTMLVideoElement or VideoFrame or HTMLCanvasElement or OffscreenCanvas)", "https://gpuweb.github.io/gpuweb/#typedefdef-gpucopyexternalimagesource")]
public readonly struct GpuCopyExternalImageSource : IUnionValue, IEquatable<GpuCopyExternalImageSource>
{
    private GpuCopyExternalImageSource(object value) => Value = value;

    /// <summary>Gets the value: <see cref="ImageBitmap"/>, <see cref="ImageData"/>, <see cref="HtmlImageElement"/>, <see cref="HtmlVideoElement"/>, <see cref="VideoFrame"/>, <see cref="HtmlCanvasElement"/>, <see cref="OffscreenCanvas"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts an image bitmap to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuCopyExternalImageSource(ImageBitmap value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding an image bitmap.</summary>
    [NotInIdl]
    public static GpuCopyExternalImageSource FromImageBitmap(ImageBitmap value) => value;

    /// <summary>Converts image data to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuCopyExternalImageSource(ImageData value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding image data.</summary>
    [NotInIdl]
    public static GpuCopyExternalImageSource FromImageData(ImageData value) => value;

    /// <summary>Converts an img element to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuCopyExternalImageSource(HtmlImageElement value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding an img element.</summary>
    [NotInIdl]
    public static GpuCopyExternalImageSource FromImageElement(HtmlImageElement value) => value;

    /// <summary>Converts a video element to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuCopyExternalImageSource(HtmlVideoElement value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a video element.</summary>
    [NotInIdl]
    public static GpuCopyExternalImageSource FromVideoElement(HtmlVideoElement value) => value;

    /// <summary>Converts a video frame to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuCopyExternalImageSource(VideoFrame value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a video frame.</summary>
    [NotInIdl]
    public static GpuCopyExternalImageSource FromVideoFrame(VideoFrame value) => value;

    /// <summary>Converts a canvas element to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuCopyExternalImageSource(HtmlCanvasElement value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a canvas element.</summary>
    [NotInIdl]
    public static GpuCopyExternalImageSource FromCanvasElement(HtmlCanvasElement value) => value;

    /// <summary>Converts an offscreen canvas to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuCopyExternalImageSource(OffscreenCanvas value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding an offscreen canvas.</summary>
    [NotInIdl]
    public static GpuCopyExternalImageSource FromOffscreenCanvas(OffscreenCanvas value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuCopyExternalImageSource other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuCopyExternalImageSource other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuCopyExternalImageSource left, GpuCopyExternalImageSource right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuCopyExternalImageSource left, GpuCopyExternalImageSource right) => !left.Equals(right);
}

/// <summary>A texture (its default view) or a texture view (<c>(GPUTexture or GPUTextureView)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-view"/>
[IdlInterface("(GPUTexture or GPUTextureView)", "https://gpuweb.github.io/gpuweb/#dom-gpurenderpasscolorattachment-view")]
public readonly struct GpuTextureOrTextureView : IUnionValue, IEquatable<GpuTextureOrTextureView>
{
    private GpuTextureOrTextureView(object value) => Value = value;

    /// <summary>Gets the value: <see cref="GpuTexture"/>, <see cref="GpuTextureView"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a texture to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuTextureOrTextureView(GpuTexture value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a texture.</summary>
    [NotInIdl]
    public static GpuTextureOrTextureView FromTexture(GpuTexture value) => value;

    /// <summary>Converts a texture view to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuTextureOrTextureView(GpuTextureView value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a texture view.</summary>
    [NotInIdl]
    public static GpuTextureOrTextureView FromTextureView(GpuTextureView value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuTextureOrTextureView other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuTextureOrTextureView other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuTextureOrTextureView left, GpuTextureOrTextureView right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuTextureOrTextureView left, GpuTextureOrTextureView right) => !left.Equals(right);
}

/// <summary>The layout of a pipeline: a pipeline layout, or <c>"auto"</c> (<c>(GPUPipelineLayout or GPUAutoLayoutMode)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelinedescriptorbase-layout"/>
[IdlInterface("(GPUPipelineLayout or GPUAutoLayoutMode)", "https://gpuweb.github.io/gpuweb/#dom-gpupipelinedescriptorbase-layout")]
public readonly struct GpuPipelineLayoutOrAutoLayoutMode : IUnionValue, IEquatable<GpuPipelineLayoutOrAutoLayoutMode>
{
    private GpuPipelineLayoutOrAutoLayoutMode(object value) => Value = value;

    /// <summary>Gets the value: <see cref="GpuPipelineLayout"/>, <see cref="GpuAutoLayoutMode"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a pipeline layout to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuPipelineLayoutOrAutoLayoutMode(GpuPipelineLayout value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a pipeline layout.</summary>
    [NotInIdl]
    public static GpuPipelineLayoutOrAutoLayoutMode FromPipelineLayout(GpuPipelineLayout value) => value;

    /// <summary>Converts the automatic layout to a union value.</summary>
    [NotInIdl]
    public static implicit operator GpuPipelineLayoutOrAutoLayoutMode(GpuAutoLayoutMode value) => new(value);

    /// <summary>Creates a union value holding the automatic layout.</summary>
    [NotInIdl]
    public static GpuPipelineLayoutOrAutoLayoutMode FromAutoLayoutMode(GpuAutoLayoutMode value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(GpuPipelineLayoutOrAutoLayoutMode other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is GpuPipelineLayoutOrAutoLayoutMode other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(GpuPipelineLayoutOrAutoLayoutMode left, GpuPipelineLayoutOrAutoLayoutMode right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(GpuPipelineLayoutOrAutoLayoutMode left, GpuPipelineLayoutOrAutoLayoutMode right) => !left.Equals(right);
}

/// <summary>The source of an external texture: a video element or a video frame (<c>(HTMLVideoElement or VideoFrame)</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuexternaltexturedescriptor-source"/>
[IdlInterface("(HTMLVideoElement or VideoFrame)", "https://gpuweb.github.io/gpuweb/#dom-gpuexternaltexturedescriptor-source")]
public readonly struct HtmlVideoElementOrVideoFrame : IUnionValue, IEquatable<HtmlVideoElementOrVideoFrame>
{
    private HtmlVideoElementOrVideoFrame(object value) => Value = value;

    /// <summary>Gets the value: <see cref="HtmlVideoElement"/>, <see cref="VideoFrame"/>.</summary>
    [NotInIdl]
    public object Value { get; }

    /// <summary>Converts a video element to a union value.</summary>
    [NotInIdl]
    public static implicit operator HtmlVideoElementOrVideoFrame(HtmlVideoElement value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a video element.</summary>
    [NotInIdl]
    public static HtmlVideoElementOrVideoFrame FromVideoElement(HtmlVideoElement value) => value;

    /// <summary>Converts a video frame to a union value.</summary>
    [NotInIdl]
    public static implicit operator HtmlVideoElementOrVideoFrame(VideoFrame value) => new(value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Creates a union value holding a video frame.</summary>
    [NotInIdl]
    public static HtmlVideoElementOrVideoFrame FromVideoFrame(VideoFrame value) => value;

    /// <inheritdoc/>
    [NotInIdl]
    public bool Equals(HtmlVideoElementOrVideoFrame other) => Equals(Value, other.Value);

    /// <inheritdoc/>
    [NotInIdl]
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is HtmlVideoElementOrVideoFrame other && Equals(other);

    /// <inheritdoc/>
    [NotInIdl]
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    [NotInIdl]
    public override string? ToString() => Value?.ToString();

    /// <summary>Returns whether the two union values hold equal values.</summary>
    [NotInIdl]
    public static bool operator ==(HtmlVideoElementOrVideoFrame left, HtmlVideoElementOrVideoFrame right) => left.Equals(right);

    /// <summary>Returns whether the two union values hold different values.</summary>
    [NotInIdl]
    public static bool operator !=(HtmlVideoElementOrVideoFrame left, HtmlVideoElementOrVideoFrame right) => !left.Equals(right);
}
