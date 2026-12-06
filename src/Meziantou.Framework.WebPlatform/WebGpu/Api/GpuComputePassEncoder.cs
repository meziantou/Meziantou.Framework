namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A compute pass encoder: records the dispatches of a compute pass.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucomputepassencoder"/>
[IdlInterface("GPUComputePassEncoder", "https://gpuweb.github.io/gpuweb/#gpucomputepassencoder")]
public sealed class GpuComputePassEncoder : GpuBindingCommandsMixin
{
    private readonly GpuCommandEncoder _encoder;
    private readonly List<GpuDispatchCommand> _dispatches = [];
    private GpuComputePipeline? _pipeline;
    private GpuComputePassTimestampWrites? _timestampWrites;

    private GpuComputePassEncoder(GpuCommandEncoder encoder, string? label)
        : base(encoder.Device, label)
    {
        _encoder = encoder;
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpucommandencoder-begincomputepass
    internal static GpuComputePassEncoder Begin(GpuCommandEncoder encoder, GpuComputePassDescriptor descriptor)
    {
        var pass = new GpuComputePassEncoder(encoder, descriptor.Label);
        if (!encoder.ValidateState())
        {
            pass.Invalidate();
            pass.State = GpuEncoderState.Ended;
            return pass;
        }

        encoder.State = GpuEncoderState.Locked;
        if (descriptor.TimestampWrites is { } timestampWrites)
        {
            if (pass.Check(GpuRenderPassEncoder.ValidateTimestampWrites(encoder.Device, timestampWrites.QuerySet, timestampWrites.BeginningOfPassWriteIndex, timestampWrites.EndOfPassWriteIndex)))
            {
                pass._timestampWrites = timestampWrites;
                pass.Resources.Add(timestampWrites.QuerySet);
            }
        }

        return pass;
    }

    /// <summary>Sets the pipeline of the next dispatches.</summary>
    /// <param name="pipeline">The compute pipeline.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-setpipeline"/>
    [IdlMember("setPipeline", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-setpipeline")]
    public void SetPipeline(GpuComputePipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        if (!ValidateState())
            return;

        if (Check(pipeline.IsValidToUseWith(Device) ? null : $"{pipeline.Describe()} is invalid."))
        {
            _pipeline = pipeline;
        }
    }

    /// <summary>Dispatches workgroups.</summary>
    /// <param name="workgroupCountX">The number of workgroups in X.</param>
    /// <param name="workgroupCountY">The number of workgroups in Y.</param>
    /// <param name="workgroupCountZ">The number of workgroups in Z.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-dispatchworkgroups"/>
    [IdlMember("dispatchWorkgroups", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-dispatchworkgroups")]
    public void DispatchWorkgroups(uint workgroupCountX, uint workgroupCountY = 1, uint workgroupCountZ = 1)
    {
        if (!ValidateState())
            return;

        var max = Device.Limit(GpuLimit.MaxComputeWorkgroupsPerDimension);
        if (!Check(ValidateDispatch() ?? (workgroupCountX > max || workgroupCountY > max || workgroupCountZ > max ? "The number of workgroups exceeds the maxComputeWorkgroupsPerDimension limit." : null)))
            return;

        if (!Check(_pipeline!.LinearIndicesOverflow(workgroupCountX, workgroupCountY, workgroupCountZ) ? "The workgroup_index or global_invocation_index built-in value of the dispatch exceeds the range of a u32." : null))
            return;

        _dispatches.Add(new GpuDispatchCommand(_pipeline!, SnapshotBindGroups(_pipeline!), Immediates, workgroupCountX, workgroupCountY, workgroupCountZ, null, 0));
    }

    /// <summary>Dispatches workgroups whose counts are read from a buffer.</summary>
    /// <param name="indirectBuffer">The buffer, with the INDIRECT usage.</param>
    /// <param name="indirectOffset">The offset of the three 32-bit counts in the buffer, a multiple of 4.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-dispatchworkgroupsindirect"/>
    [IdlMember("dispatchWorkgroupsIndirect", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-dispatchworkgroupsindirect")]
    public void DispatchWorkgroupsIndirect(GpuBuffer indirectBuffer, ulong indirectOffset)
    {
        ArgumentNullException.ThrowIfNull(indirectBuffer);
        if (!ValidateState())
            return;

        if (!Check(ValidateDispatch(indirectBuffer) ?? GpuRenderCommandsMixin.ValidateIndirectBuffer(Device, indirectBuffer, indirectOffset, 12)))
            return;

        Resources.Add(indirectBuffer);
        _dispatches.Add(new GpuDispatchCommand(_pipeline!, SnapshotBindGroups(_pipeline!), Immediates, 0, 0, 0, indirectBuffer, indirectOffset));
    }

    private string? ValidateDispatch(GpuBuffer? indirectBuffer = null)
    {
        if (_pipeline is null)
            return "No pipeline is set.";

        if (ValidateBindGroups(_pipeline) is { } error)
            return error;

        if (ValidateImmediates(_pipeline) is { } immediateError)
            return immediateError;

        var scope = new GpuUsageScope();
        AddBindGroupUsages(scope, _pipeline);
        if (indirectBuffer is not null)
        {
            scope.Add(indirectBuffer, GpuInternalUsage.Input);
        }

        return scope.Validate();
    }

    /// <summary>Ends the pass: its commands are added to the command encoder.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-end"/>
    [IdlMember("end", "https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-end")]
    public void End()
    {
        if (State == GpuEncoderState.Ended)
        {
            Device.ValidationError($"{Describe()} is already ended.");
            return;
        }

        State = GpuEncoderState.Ended;
        if (_encoder.State != GpuEncoderState.Locked)
            return;

        if (HasOpenDebugGroups)
        {
            InvalidateWith("The debug groups of the pass are not all popped.");
        }

        var command = new GpuComputePassCommand(_dispatches, _timestampWrites?.QuerySet, _timestampWrites?.BeginningOfPassWriteIndex, _timestampWrites?.EndOfPassWriteIndex);
        _encoder.OnPassEnded(command, Resources);
        if (!IsValid)
        {
            _encoder.InvalidateWith(FirstError ?? $"{Describe()} is invalid.");
        }
    }
}
