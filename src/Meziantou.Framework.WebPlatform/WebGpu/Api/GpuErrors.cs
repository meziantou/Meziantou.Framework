#pragma warning disable MA0048 // File name must match type name: the errors of WebGPU
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The base of the objects created by a device (the <c>GPUObjectBase</c> mixin).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuobjectbase"/>
[IdlInterface("GPUObjectBase", "https://gpuweb.github.io/gpuweb/#gpuobjectbase")]
public abstract class GpuObjectBase
{
    private protected GpuObjectBase(GpuDevice device, string? label)
    {
        Device = device;
        Label = label ?? "";
    }

    internal GpuDevice Device { get; }

    /// <summary>
    /// Whether the object is valid (https://gpuweb.github.io/gpuweb/#abstract-opdef-valid): an object created with an invalid
    /// descriptor, or by a lost device, is invalid, and its use is an error.
    /// </summary>
    internal bool IsValid { get; private protected set; } = true;

    /// <summary>Gets or sets the label of the object, used in the messages of the errors.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuobjectbase-label"/>
    [IdlMember("label", "https://gpuweb.github.io/gpuweb/#dom-gpuobjectbase-label")]
    public string Label { get; set; }

    /// <summary>Whether the object is valid to use with the device (https://gpuweb.github.io/gpuweb/#abstract-opdef-valid-to-use-with).</summary>
    internal bool IsValidToUseWith(GpuDevice device) => IsValid && Device == device;

    internal void Invalidate() => IsValid = false;

    /// <summary>The name of the object in the messages of the errors.</summary>
    internal string Describe() => Label.Length == 0 ? $"[{GetType().Name.Replace("Gpu", "GPU", StringComparison.Ordinal)}]" : $"[{GetType().Name.Replace("Gpu", "GPU", StringComparison.Ordinal)} \"{Label}\"]";
}

/// <summary>An error of a device, reported by an error scope or by the <c>uncapturederror</c> event.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuerror"/>
[IdlInterface("GPUError", "https://gpuweb.github.io/gpuweb/#gpuerror")]
public abstract class GpuError
{
    private protected GpuError(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Message = message;
    }

    /// <summary>Gets the message of the error.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuerror-message"/>
    [IdlMember("message", "https://gpuweb.github.io/gpuweb/#dom-gpuerror-message")]
    public string Message { get; }

    internal abstract GpuErrorFilter Filter { get; }
}

/// <summary>A validation error: an operation was called with invalid arguments or in an invalid state.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuvalidationerror"/>
[IdlInterface("GPUValidationError", "https://gpuweb.github.io/gpuweb/#gpuvalidationerror")]
public sealed class GpuValidationError : GpuError
{
    /// <summary>Creates an error.</summary>
    /// <param name="message">The message of the error.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuvalidationerror-gpuvalidationerror"/>
    [IdlMember("constructor", "https://gpuweb.github.io/gpuweb/#dom-gpuvalidationerror-gpuvalidationerror")]
    public GpuValidationError(string message)
        : base(message)
    {
    }

    internal override GpuErrorFilter Filter => GpuErrorFilter.Validation;
}

/// <summary>An out-of-memory error: the memory of a resource could not be allocated.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuoutofmemoryerror"/>
[IdlInterface("GPUOutOfMemoryError", "https://gpuweb.github.io/gpuweb/#gpuoutofmemoryerror")]
public sealed class GpuOutOfMemoryError : GpuError
{
    /// <summary>Creates an error.</summary>
    /// <param name="message">The message of the error.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuoutofmemoryerror-gpuoutofmemoryerror"/>
    [IdlMember("constructor", "https://gpuweb.github.io/gpuweb/#dom-gpuoutofmemoryerror-gpuoutofmemoryerror")]
    public GpuOutOfMemoryError(string message)
        : base(message)
    {
    }

    internal override GpuErrorFilter Filter => GpuErrorFilter.OutOfMemory;
}

/// <summary>An internal error: an operation failed although it was valid (e.g. a limit of the implementation).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuinternalerror"/>
[IdlInterface("GPUInternalError", "https://gpuweb.github.io/gpuweb/#gpuinternalerror")]
public sealed class GpuInternalError : GpuError
{
    /// <summary>Creates an error.</summary>
    /// <param name="message">The message of the error.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuinternalerror-gpuinternalerror"/>
    [IdlMember("constructor", "https://gpuweb.github.io/gpuweb/#dom-gpuinternalerror-gpuinternalerror")]
    public GpuInternalError(string message)
        : base(message)
    {
    }

    internal override GpuErrorFilter Filter => GpuErrorFilter.Internal;
}

/// <summary>The initialization dictionary of a <see cref="GpuUncapturedErrorEvent"/>.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpuuncapturederroreventinit"/>
[IdlInterface("GPUUncapturedErrorEventInit", "https://gpuweb.github.io/gpuweb/#dictdef-gpuuncapturederroreventinit")]
public sealed class GpuUncapturedErrorEventInit : EventInit
{
    /// <summary>Gets the error.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuuncapturederroreventinit-error"/>
    [IdlMember("error", "https://gpuweb.github.io/gpuweb/#dom-gpuuncapturederroreventinit-error")]
    public required GpuError Error { get; init; }
}

/// <summary>The <c>uncapturederror</c> event of a device: an error that no error scope captured.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuuncapturederrorevent"/>
[IdlInterface("GPUUncapturedErrorEvent", "https://gpuweb.github.io/gpuweb/#gpuuncapturederrorevent")]
public sealed class GpuUncapturedErrorEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <param name="type">The type of the event.</param>
    /// <param name="gpuUncapturedErrorEventInitDict">The initialization dictionary, with the error.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuuncapturederrorevent-gpuuncapturederrorevent"/>
    [IdlMember("constructor", "https://gpuweb.github.io/gpuweb/#dom-gpuuncapturederrorevent-gpuuncapturederrorevent")]
    public GpuUncapturedErrorEvent(string type, GpuUncapturedErrorEventInit gpuUncapturedErrorEventInitDict)
        : base(type, gpuUncapturedErrorEventInitDict)
    {
        ArgumentNullException.ThrowIfNull(gpuUncapturedErrorEventInitDict);
        Error = gpuUncapturedErrorEventInitDict.Error;
    }

    /// <summary>Gets the error.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuuncapturederrorevent-error"/>
    [IdlMember("error", "https://gpuweb.github.io/gpuweb/#dom-gpuuncapturederrorevent-error")]
    public GpuError Error { get; }
}

/// <summary>Why a device was lost.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpudevicelostinfo"/>
[IdlInterface("GPUDeviceLostInfo", "https://gpuweb.github.io/gpuweb/#gpudevicelostinfo")]
public sealed class GpuDeviceLostInfo
{
    internal GpuDeviceLostInfo(GpuDeviceLostReason reason, string message)
    {
        Reason = reason;
        Message = message;
    }

    /// <summary>Gets the reason: <c>destroyed</c> when the device was destroyed by <c>destroy()</c>.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevicelostinfo-reason"/>
    [IdlMember("reason", "https://gpuweb.github.io/gpuweb/#dom-gpudevicelostinfo-reason")]
    public GpuDeviceLostReason Reason { get; }

    /// <summary>Gets the message.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpudevicelostinfo-message"/>
    [IdlMember("message", "https://gpuweb.github.io/gpuweb/#dom-gpudevicelostinfo-message")]
    public string Message { get; }
}

/// <summary>The initialization dictionary of a <see cref="GpuPipelineError"/>.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#dictdef-gpupipelineerrorinit"/>
[IdlInterface("GPUPipelineErrorInit", "https://gpuweb.github.io/gpuweb/#dictdef-gpupipelineerrorinit")]
public sealed class GpuPipelineErrorInit
{
    /// <summary>Gets the reason of the error.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelineerrorinit-reason"/>
    [IdlMember("reason", "https://gpuweb.github.io/gpuweb/#dom-gpupipelineerrorinit-reason")]
    public required GpuPipelineErrorReason Reason { get; init; }
}

/// <summary>The rejection of <c>createComputePipelineAsync()</c> and <c>createRenderPipelineAsync()</c>.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpupipelineerror"/>
[IdlInterface("GPUPipelineError", "https://gpuweb.github.io/gpuweb/#gpupipelineerror")]
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "The constructor of the IDL takes the reason of the error")]
public sealed class GpuPipelineError : DomException
{
    /// <summary>Creates an error.</summary>
    /// <param name="message">The message of the error.</param>
    /// <param name="options">The reason of the error.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelineerror-constructor"/>
    [IdlMember("constructor", "https://gpuweb.github.io/gpuweb/#dom-gpupipelineerror-constructor")]
    public GpuPipelineError(string message, GpuPipelineErrorInit options)
        : base(message ?? "", "GPUPipelineError")
    {
        ArgumentNullException.ThrowIfNull(options);
        Reason = options.Reason;
    }

    /// <summary>Gets the reason of the error.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpupipelineerror-reason"/>
    [IdlMember("reason", "https://gpuweb.github.io/gpuweb/#dom-gpupipelineerror-reason")]
    public GpuPipelineErrorReason Reason { get; }
}
