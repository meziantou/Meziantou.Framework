namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// A WebGPU backend that runs on the CPU: the shaders run in an interpreter, and the primitives are rasterized in software.
/// It works on every platform (including the browser and native AOT), and its results do not depend on the GPU of the machine.
/// </summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/"/>
public sealed class SoftwareWebGpuBackend : WebGpuBackend
{
    private readonly Lock _memoryLock = new();
    private long _allocated;

    /// <summary>
    /// Gets the maximum number of bytes of the resources (the buffers, the textures and the query sets) of all the devices
    /// that the backend creates. A larger allocation is an out-of-memory error. The resources count until they are destroyed,
    /// or until the garbage collector collects their device. The default is 4 GiB.
    /// </summary>
    public long MemoryBudget { get; init; } = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets the maximum work of a command buffer, in shader statements: a command buffer that does more work is stopped, and
    /// its device is lost (as a GPU watchdog would do). A statement with a large expression counts as several ones, and the
    /// invocations, the commands, the copies, the clears, the vertices, the primitives and the rows of pixels they cover count
    /// too. The budget does not bound the time: the commands also stop when the script that submits them reaches its timeout or
    /// is canceled. The default is 1 billion.
    /// </summary>
    public long ShaderStepBudget { get; init; } = 1_000_000_000;

    /// <summary>Gets the maximum number of threads that run the shaders of a command, or -1 for the number of processors. The default is -1.</summary>
    public int MaxDegreeOfParallelism { get; init; } = -1;

    internal override GpuBackendAdapter? RequestAdapter(GpuRequestAdapterOptions options) => new SoftwareGpuAdapter(this);

    /// <summary>Reserves bytes of the budget shared by the devices: a page cannot multiply the budget by creating many devices.</summary>
    internal bool ReserveMemory(long size)
    {
        lock (_memoryLock)
        {
            if (size < 0 || size > MemoryBudget - _allocated)
                return false;

            _allocated += size;
            return true;
        }
    }

    internal void ReleaseMemory(long size)
    {
        lock (_memoryLock)
        {
            _allocated -= size;
        }
    }
}

internal sealed class SoftwareGpuAdapter(SoftwareWebGpuBackend backend) : GpuBackendAdapter
{
    private static readonly GpuFeatureName[] SupportedFeatures =
    [
        GpuFeatureName.CoreFeaturesAndLimits,
        GpuFeatureName.DepthClipControl,
        GpuFeatureName.Depth32floatStencil8,
        GpuFeatureName.TextureCompressionBc,
        GpuFeatureName.TextureCompressionBcSliced3d,
        GpuFeatureName.TextureCompressionEtc2,
        GpuFeatureName.TextureCompressionAstc,
        GpuFeatureName.TextureCompressionAstcSliced3d,
        GpuFeatureName.TimestampQuery,
        GpuFeatureName.IndirectFirstInstance,
        GpuFeatureName.ShaderF16,
        GpuFeatureName.Rg11b10ufloatRenderable,
        GpuFeatureName.Bgra8unormStorage,
        GpuFeatureName.Float32Filterable,
        GpuFeatureName.Float32Blendable,
        GpuFeatureName.ClipDistances,
        GpuFeatureName.DualSourceBlending,
        GpuFeatureName.TextureFormatsTier1,
        GpuFeatureName.TextureFormatsTier2,
        GpuFeatureName.PrimitiveIndex,
        GpuFeatureName.TextureComponentSwizzle,
        GpuFeatureName.TextureCompressionUnaligned,
        GpuFeatureName.AtomicVec2uMinMax,
        GpuFeatureName.Subgroups,
        GpuFeatureName.SubgroupSizeControl,
    ];

    public override IReadOnlyList<GpuFeatureName> Features => SupportedFeatures;

    public override ulong[] Limits { get; } = CreateLimits();

    private static ulong[] CreateLimits()
    {
        ulong[] limits = [.. GpuLimits.Defaults];

        // The renderer has no tile memory: 8 color attachments of 8 bytes per sample fit, as on most GPUs
        limits[(int)GpuLimit.MaxColorAttachmentBytesPerSample] = 64;
        return limits;
    }

    public override GpuBackendAdapterInfo Info { get; } = new("meziantou", "software", "", "Meziantou.Framework.WebPlatform software renderer", IsFallbackAdapter: true);

    public override GpuBackendDevice CreateDevice(IReadOnlySet<GpuFeatureName> features, ulong[] limits) => new SoftwareGpuDevice(backend);
}
