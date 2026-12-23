using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// The implementation of WebGPU that runs the commands of the devices (see <see cref="Dom.BrowsingContextOptions.WebGpuBackend"/>).
/// The validation of the API is shared by all the backends: a backend receives only valid commands.
/// </summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/"/>
public abstract class WebGpuBackend
{
    private protected WebGpuBackend()
    {
    }

    /// <summary>
    /// Gets the default backend: a software implementation that runs the shaders with an interpreter and rasterizes on the
    /// CPU, with the default options of <see cref="SoftwareWebGpuBackend"/>.
    /// </summary>
    public static WebGpuBackend Software { get; } = new SoftwareWebGpuBackend();

    /// <summary>Returns an adapter for the options of <c>requestAdapter()</c>, or null when no adapter matches.</summary>
    internal abstract GpuBackendAdapter? RequestAdapter(GpuRequestAdapterOptions options);
}

/// <summary>The description of an adapter (https://gpuweb.github.io/gpuweb/#gpuadapterinfo).</summary>
internal sealed record GpuBackendAdapterInfo(string Vendor, string Architecture, string Device, string Description, bool IsFallbackAdapter);

/// <summary>A physical adapter of a backend (https://gpuweb.github.io/gpuweb/#adapter).</summary>
internal abstract class GpuBackendAdapter
{
    /// <summary>The features the adapter supports.</summary>
    public abstract IReadOnlyList<GpuFeatureName> Features { get; }

    /// <summary>The best limits the adapter supports, in the order of <see cref="GpuLimit"/>.</summary>
    public abstract ulong[] Limits { get; }

    public abstract GpuBackendAdapterInfo Info { get; }

    /// <summary>Creates a device with the features and the limits it was requested with.</summary>
    public abstract GpuBackendDevice CreateDevice(IReadOnlySet<GpuFeatureName> features, ulong[] limits);
}

/// <summary>
/// A device of a backend (https://gpuweb.github.io/gpuweb/#device): it allocates the memory of the resources and runs the
/// commands. The creation of a resource returns null when the memory cannot be allocated (an out-of-memory error).
/// </summary>
internal abstract class GpuBackendDevice
{
    public abstract GpuBackendBuffer? CreateBuffer(ulong size);

    public abstract GpuBackendTexture? CreateTexture(GpuTextureFormat format, GpuTextureDimension dimension, uint width, uint height, uint depthOrArrayLayers, uint mipLevelCount, uint sampleCount);

    public abstract GpuBackendQuerySet? CreateQuerySet(GpuQueryType type, uint count);

    /// <summary>Runs the commands of a valid command buffer; throws a <see cref="GpuBackendDeviceLostException"/> when the device is lost.</summary>
    /// <param name="commands">The commands.</param>
    /// <param name="checkInterrupt">Throws when the commands must stop. The backend calls it periodically, on the thread that called the method.</param>
    public abstract void Execute(IReadOnlyList<GpuCommand> commands, Action checkInterrupt);

    /// <summary>Writes data in a texture (<c>writeTexture()</c>, <c>copyExternalImageToTexture()</c>), in the layout of a buffer.</summary>
    public abstract void WriteTexture(GpuTextureCopyRegion destination, ReadOnlySpan<byte> data, GpuTexelLayout layout, GpuExtent size);

    /// <summary>Reads the texels of a texture in the layout of a buffer (the presentation of a canvas).</summary>
    public abstract void ReadTexture(GpuTextureCopyRegion source, Span<byte> data, GpuTexelLayout layout, GpuExtent size);

    /// <summary>Releases the memory of the device: it is lost.</summary>
    public abstract void Destroy();
}

/// <summary>The exception a backend throws when running the commands loses the device (e.g. a shader runs too long).</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal signal of the backends")]
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Internal signal of the backends")]
internal class GpuBackendDeviceLostException(string message) : Exception(message);

/// <summary>The memory of a buffer.</summary>
internal abstract class GpuBackendBuffer
{
    public abstract void Read(ulong offset, Span<byte> destination);

    public abstract void Write(ulong offset, ReadOnlySpan<byte> source);

    /// <summary>Releases the memory of the buffer (<c>destroy()</c>).</summary>
    public abstract void Release();
}

/// <summary>The memory of a texture.</summary>
internal abstract class GpuBackendTexture
{
    public abstract void Release();
}

/// <summary>The memory of a query set.</summary>
internal abstract class GpuBackendQuerySet
{
    public abstract void Release();
}
