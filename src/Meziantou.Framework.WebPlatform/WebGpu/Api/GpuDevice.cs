using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// A device: creates the resources, the pipelines and the command encoders, and reports the errors of their validation
/// (error scopes and <c>uncapturederror</c> event).
/// </summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpudevice"/>
[IdlInterface("GPUDevice", "https://gpuweb.github.io/gpuweb/#gpudevice")]
public sealed class GpuDevice : EventTarget
{
    private readonly Gpu _gpu;
    private readonly List<ErrorScope> _errorScopes = [];
    private readonly TaskCompletionSource<GpuDeviceLostInfo> _lost = new();
    private const int MinPruneThreshold = 64;

    private readonly List<WeakReference<GpuBuffer>> _buffers = [];
    private int _buffersPruneThreshold = MinPruneThreshold;

    internal GpuDevice(Gpu gpu, GpuBackendDevice backend, GpuSupportedFeatures features, GpuSupportedLimits limits, GpuAdapterInfo adapterInfo, GpuDeviceDescriptor descriptor)
    {
        _gpu = gpu;
        Backend = backend;
        Features = features;
        Limits = limits;
        AdapterInfo = adapterInfo;
        Label = descriptor.Label;
        Queue = new GpuQueue(this, descriptor.DefaultQueue.Label);
        PromiseSlots.Register(_lost.Task);
        PromiseSlots.MarkAsHandled(_lost.Task);
    }

    internal GlobalScope Global => _gpu.Global;

    internal override GlobalScope? RelevantGlobal => _gpu.Global;

    internal GpuBackendDevice Backend { get; }

    /// <summary>Whether the device is lost: the operations are no-ops, and no error is reported.</summary>
    internal bool IsLost { get; private set; }

    internal IReadOnlySet<GpuFeatureName> EnabledFeatures => Features.Features;

    /// <summary>Gets or sets the label of the device.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuobjectbase-label"/>
    [IdlMember("label", "https://gpuweb.github.io/gpuweb/#dom-gpuobjectbase-label")]
    public string Label { get; set; }

    /// <summary>Gets the features of the device: the required features of its descriptor.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-features"/>
    [IdlMember("features", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-features")]
    public GpuSupportedFeatures Features { get; }

    /// <summary>Gets the limits of the device.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-limits"/>
    [IdlMember("limits", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-limits")]
    public GpuSupportedLimits Limits { get; }

    /// <summary>Gets the description of the adapter of the device.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-adapterinfo"/>
    [IdlMember("adapterInfo", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-adapterinfo")]
    public GpuAdapterInfo AdapterInfo { get; }

    /// <summary>Gets the queue of the device.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-queue"/>
    [IdlMember("queue", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-queue")]
    public GpuQueue Queue { get; }

    /// <summary>Gets a task completed when the device is lost (e.g. by <see cref="Destroy"/>).</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-lost"/>
    [IdlMember("lost", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-lost")]
    public Task<GpuDeviceLostInfo> Lost => _lost.Task;

    /// <summary>Gets or sets the event handler of the <c>uncapturederror</c> event (<see cref="GpuUncapturedErrorEvent"/>).</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-onuncapturederror"/>
    [IdlMember("onuncapturederror", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-onuncapturederror")]
    public Action<Event>? OnUncapturedError
    {
        get => GetEventHandler("uncapturederror");
        set => SetEventHandler("uncapturederror", value);
    }

    /// <summary>Destroys the device: it is lost, and its buffers are unmapped.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-destroy"/>
    [IdlMember("destroy", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-destroy")]
    public void Destroy() => Lose(GpuDeviceLostReason.Destroyed, "The device was destroyed.");

    /// <summary>Creates a buffer.</summary>
    /// <param name="descriptor">The size and the usages of the buffer.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbuffer"/>
    [IdlMember("createBuffer", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbuffer")]
    public GpuBuffer CreateBuffer(GpuBufferDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var buffer = GpuBuffer.Create(this, descriptor);

        // The references of the collected buffers are removed when the list doubles (not by every call: the cost stays linear)
        if (_buffers.Count >= _buffersPruneThreshold)
        {
            _buffers.RemoveAll(static reference => !reference.TryGetTarget(out _));
            _buffersPruneThreshold = Math.Max(MinPruneThreshold, _buffers.Count * 2);
        }

        _buffers.Add(new WeakReference<GpuBuffer>(buffer));
        return buffer;
    }

    /// <summary>Creates a texture.</summary>
    /// <param name="descriptor">The size, the format and the usages of the texture.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createtexture"/>
    [IdlMember("createTexture", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createtexture")]
    public GpuTexture CreateTexture(GpuTextureDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuTexture.Create(this, descriptor);
    }

    /// <summary>Creates a sampler.</summary>
    /// <param name="descriptor">The filtering and the addressing of the sampler.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createsampler"/>
    [IdlMember("createSampler", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createsampler")]
    public GpuSampler CreateSampler(GpuSamplerDescriptor? descriptor = null) => GpuSampler.Create(this, descriptor ?? new GpuSamplerDescriptor());

    /// <summary>Creates an external texture: a snapshot of the current frame of a video.</summary>
    /// <param name="descriptor">The video or the video frame.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-importexternaltexture"/>
    [IdlMember("importExternalTexture", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-importexternaltexture")]
    public GpuExternalTexture ImportExternalTexture(GpuExternalTextureDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuExternalTexture.Create(this, descriptor);
    }

    /// <summary>Creates a bind group layout.</summary>
    /// <param name="descriptor">The entries of the layout.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbindgrouplayout"/>
    [IdlMember("createBindGroupLayout", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbindgrouplayout")]
    public GpuBindGroupLayout CreateBindGroupLayout(GpuBindGroupLayoutDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuBindGroupLayout.Create(this, descriptor);
    }

    /// <summary>Creates a pipeline layout.</summary>
    /// <param name="descriptor">The bind group layouts of the pipeline layout.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createpipelinelayout"/>
    [IdlMember("createPipelineLayout", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createpipelinelayout")]
    public GpuPipelineLayout CreatePipelineLayout(GpuPipelineLayoutDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuPipelineLayout.Create(this, descriptor);
    }

    /// <summary>Creates a bind group.</summary>
    /// <param name="descriptor">The layout and the resources of the bind group.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbindgroup"/>
    [IdlMember("createBindGroup", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createbindgroup")]
    public GpuBindGroup CreateBindGroup(GpuBindGroupDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuBindGroup.Create(this, descriptor);
    }

    /// <summary>Creates a shader module: compiles WGSL code.</summary>
    /// <param name="descriptor">The WGSL code of the module.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createshadermodule"/>
    [IdlMember("createShaderModule", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createshadermodule")]
    public GpuShaderModule CreateShaderModule(GpuShaderModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuShaderModule.Create(this, descriptor);
    }

    /// <summary>Creates a compute pipeline.</summary>
    /// <param name="descriptor">The layout and the compute shader of the pipeline.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createcomputepipeline"/>
    [IdlMember("createComputePipeline", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createcomputepipeline")]
    public GpuComputePipeline CreateComputePipeline(GpuComputePipelineDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var (pipeline, error) = GpuComputePipeline.Create(this, descriptor);
        if (error is not null)
        {
            GenerateError(error);
        }

        return pipeline;
    }

    /// <summary>Creates a render pipeline.</summary>
    /// <param name="descriptor">The layout, the shaders and the fixed-function state of the pipeline.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderpipeline"/>
    [IdlMember("createRenderPipeline", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderpipeline")]
    public GpuRenderPipeline CreateRenderPipeline(GpuRenderPipelineDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var (pipeline, error) = GpuRenderPipeline.Create(this, descriptor);
        if (error is not null)
        {
            GenerateError(error);
        }

        return pipeline;
    }

    /// <summary>Creates a compute pipeline. The task is rejected with a <see cref="GpuPipelineError"/> when the descriptor is invalid.</summary>
    /// <param name="descriptor">The layout and the compute shader of the pipeline.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createcomputepipelineasync"/>
    [IdlMember("createComputePipelineAsync", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createcomputepipelineasync")]
    public Task<GpuComputePipeline> CreateComputePipelineAsync(GpuComputePipelineDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var (pipeline, error) = GpuComputePipeline.Create(this, descriptor);
        return CompletePipeline(pipeline, error);
    }

    /// <summary>Creates a render pipeline. The task is rejected with a <see cref="GpuPipelineError"/> when the descriptor is invalid.</summary>
    /// <param name="descriptor">The layout, the shaders and the fixed-function state of the pipeline.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderpipelineasync"/>
    [IdlMember("createRenderPipelineAsync", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderpipelineasync")]
    public Task<GpuRenderPipeline> CreateRenderPipelineAsync(GpuRenderPipelineDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var (pipeline, error) = GpuRenderPipeline.Create(this, descriptor);
        return CompletePipeline(pipeline, error);
    }

    /// <summary>Creates a command encoder.</summary>
    /// <param name="descriptor">The label of the encoder.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createcommandencoder"/>
    [IdlMember("createCommandEncoder", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createcommandencoder")]
    public GpuCommandEncoder CreateCommandEncoder(GpuCommandEncoderDescriptor? descriptor = null) => new(this, descriptor?.Label);

    /// <summary>Creates a render bundle encoder.</summary>
    /// <param name="descriptor">The formats of the attachments of the passes that execute the bundle.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderbundleencoder"/>
    [IdlMember("createRenderBundleEncoder", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createrenderbundleencoder")]
    public GpuRenderBundleEncoder CreateRenderBundleEncoder(GpuRenderBundleEncoderDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuRenderBundleEncoder.Create(this, descriptor);
    }

    /// <summary>Creates a query set.</summary>
    /// <param name="descriptor">The type and the number of queries.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-createqueryset"/>
    [IdlMember("createQuerySet", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-createqueryset")]
    public GpuQuerySet CreateQuerySet(GpuQuerySetDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return GpuQuerySet.Create(this, descriptor);
    }

    /// <summary>Pushes an error scope: it captures the next errors of its type, until <see cref="PopErrorScope"/>.</summary>
    /// <param name="filter">The type of the errors.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-pusherrorscope"/>
    [IdlMember("pushErrorScope", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-pusherrorscope")]
    public void PushErrorScope(GpuErrorFilter filter) => _errorScopes.Add(new ErrorScope(filter));

    /// <summary>Pops the last error scope. The result is the first error it captured, or null.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevice-poperrorscope"/>
    [IdlMember("popErrorScope", "https://gpuweb.github.io/gpuweb/#dom-gpudevice-poperrorscope")]
    public Task<GpuError?> PopErrorScope()
    {
        var result = new TaskCompletionSource<GpuError?>();

        // A lost device reports no error: the promise is resolved with null, and the stack is unchanged
        if (IsLost)
        {
            Global.QueueGlobalTask(() => result.TrySetResult(null));
            return result.Task;
        }

        if (_errorScopes.Count == 0)
        {
            Global.QueueGlobalTask(() => result.TrySetException(new DomException("There is no error scope to pop.", "OperationError")));
            return result.Task;
        }

        var scope = _errorScopes[^1];
        _errorScopes.RemoveAt(_errorScopes.Count - 1);
        Global.QueueGlobalTask(() => result.TrySetResult(scope.Error));
        return result.Task;
    }

    /// <summary>Reports an error (https://gpuweb.github.io/gpuweb/#abstract-opdef-dispatch-error): a lost device reports no error.</summary>
    internal void GenerateError(GpuError error)
    {
        if (IsLost)
            return;

        for (var i = _errorScopes.Count - 1; i >= 0; i--)
        {
            var scope = _errorScopes[i];
            if (scope.Filter == error.Filter)
            {
                scope.Error ??= error;
                return;
            }
        }

        Global.QueueGlobalTask(() =>
        {
            if (!IsLost)
            {
                FireEvent(new GpuUncapturedErrorEvent("uncapturederror", new GpuUncapturedErrorEventInit { Error = error, Cancelable = true }));
            }
        });
    }

    internal void ValidationError(string message) => GenerateError(new GpuValidationError(message));

    internal void OutOfMemoryError(string message) => GenerateError(new GpuOutOfMemoryError(message));

    internal ulong Limit(GpuLimit limit) => Limits[limit];

    internal bool HasFeature(GpuFeatureName feature) => EnabledFeatures.Contains(feature);

    /// <summary>Loses the device (https://gpuweb.github.io/gpuweb/#lose-the-device): its buffers are unmapped, and <see cref="Lost"/> is resolved.</summary>
    internal void Lose(GpuDeviceLostReason reason, string message)
    {
        if (IsLost)
            return;

        foreach (var reference in _buffers)
        {
            if (reference.TryGetTarget(out var buffer))
            {
                buffer.OnDeviceLost();
            }
        }

        _buffers.Clear();
        IsLost = true;
        Backend.Destroy();
        var info = new GpuDeviceLostInfo(reason, message);
        Global.QueueGlobalTask(() => _lost.TrySetResult(info));
    }

    private Task<T> CompletePipeline<T>(T pipeline, GpuError? error)
    {
        var result = new TaskCompletionSource<T>();
        Global.QueueGlobalTask(() =>
        {
            if (error is null)
            {
                result.TrySetResult(pipeline);
                return;
            }

            // A lost device creates an invalid pipeline without error. The device was lost after the creation: the task
            // that resolves the lost promise is already queued, so the pipeline resolves after it, as the creation of a
            // pipeline takes longer than the loss of a device in the browsers
            if (IsLost)
            {
                Global.QueueGlobalTask(() => result.TrySetResult(pipeline));
                return;
            }

            var reason = error is GpuValidationError ? GpuPipelineErrorReason.Validation : GpuPipelineErrorReason.Internal;
            result.TrySetException(new GpuPipelineError(error.Message, new GpuPipelineErrorInit { Reason = reason }));
        });
        return result.Task;
    }

    private sealed class ErrorScope(GpuErrorFilter filter)
    {
        public GpuErrorFilter Filter { get; } = filter;

        public GpuError? Error { get; set; }
    }
}
