#pragma warning disable MA0048 // File name must match type name: the shader modules and their compilation messages
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A shader module: compiled WGSL code, whose entry points are used by the pipelines.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpushadermodule"/>
[IdlInterface("GPUShaderModule", "https://gpuweb.github.io/gpuweb/#gpushadermodule")]
public sealed class GpuShaderModule : GpuObjectBase
{
    private GpuShaderModule(GpuDevice device, string? label, WgslModule module)
        : base(device, label)
    {
        Module = module;
    }

    internal WgslModule Module { get; }

    /// <summary>Returns the messages of the compilation of the module.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushadermodule-getcompilationinfo"/>
    [IdlMember("getCompilationInfo", "https://gpuweb.github.io/gpuweb/#dom-gpushadermodule-getcompilationinfo")]
    public Task<GpuCompilationInfo> GetCompilationInfo()
    {
        var result = new TaskCompletionSource<GpuCompilationInfo>();
        var messages = Module.Messages.Select(static message => new GpuCompilationMessage(
            message.Text,
            message.Severity switch
            {
                WgslSeverity.Error => GpuCompilationMessageType.Error,
                WgslSeverity.Warning => GpuCompilationMessageType.Warning,
                _ => GpuCompilationMessageType.Info,
            },
            (ulong)message.Line,
            (ulong)message.LinePosition,
            (ulong)message.Offset,
            (ulong)message.Length)).ToArray();
        Device.Global.QueueGlobalTask(() => result.TrySetResult(new GpuCompilationInfo(messages)));
        return result.Task;
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpudevice-createshadermodule
    internal static GpuShaderModule Create(GpuDevice device, GpuShaderModuleDescriptor descriptor)
    {
        var options = new WgslCompileOptions { AllowedExtensions = GetExtensions(device) };
        var module = new GpuShaderModule(device, descriptor.Label, WgslCompiler.Compile(descriptor.Code, options));
        if (!module.Module.Success)
        {
            var error = module.Module.Messages.FirstOrDefault(static message => message.Severity == WgslSeverity.Error);
            device.ValidationError($"The shader module has errors: {error?.Line}:{error?.LinePosition}: {error?.Text}");
            module.Invalidate();
        }
        else if (device.IsLost)
        {
            module.Invalidate();
        }

        return module;
    }

    /// <summary>The enable-extensions of WGSL allowed by the features of a device.</summary>
    private static HashSet<string> GetExtensions(GpuDevice device)
    {
        var extensions = new HashSet<string>(StringComparer.Ordinal);
        if (device.HasFeature(GpuFeatureName.ShaderF16))
        {
            extensions.Add("f16");
        }

        if (device.HasFeature(GpuFeatureName.ClipDistances))
        {
            extensions.Add("clip_distances");
        }

        if (device.HasFeature(GpuFeatureName.DualSourceBlending))
        {
            extensions.Add("dual_source_blending");
        }

        if (device.HasFeature(GpuFeatureName.PrimitiveIndex))
        {
            extensions.Add("primitive_index");
        }

        if (device.HasFeature(GpuFeatureName.Subgroups))
        {
            extensions.Add("subgroups");
        }

        if (device.HasFeature(GpuFeatureName.SubgroupSizeControl))
        {
            extensions.Add("subgroup_size_control");
        }

        if (device.HasFeature(GpuFeatureName.AtomicVec2uMinMax))
        {
            extensions.Add("atomic_vec2u_min_max");
        }

        return extensions;
    }
}

/// <summary>The messages of the compilation of a shader module.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucompilationinfo"/>
[IdlInterface("GPUCompilationInfo", "https://gpuweb.github.io/gpuweb/#gpucompilationinfo")]
public sealed class GpuCompilationInfo
{
    internal GpuCompilationInfo(IReadOnlyList<GpuCompilationMessage> messages) => Messages = messages;

    /// <summary>Gets the messages.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationinfo-messages"/>
    [IdlMember("messages", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationinfo-messages")]
    public IReadOnlyList<GpuCompilationMessage> Messages { get; }
}

/// <summary>A message of the compilation of a shader module.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpucompilationmessage"/>
[IdlInterface("GPUCompilationMessage", "https://gpuweb.github.io/gpuweb/#gpucompilationmessage")]
public sealed class GpuCompilationMessage
{
    internal GpuCompilationMessage(string message, GpuCompilationMessageType type, ulong lineNum, ulong linePos, ulong offset, ulong length)
    {
        Message = message;
        Type = type;
        LineNum = lineNum;
        LinePos = linePos;
        Offset = offset;
        Length = length;
    }

    /// <summary>Gets the text of the message.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-message"/>
    [IdlMember("message", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-message")]
    public string Message { get; }

    /// <summary>Gets the severity of the message.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-type"/>
    [IdlMember("type", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-type")]
    public GpuCompilationMessageType Type { get; }

    /// <summary>Gets the line of the message (1-based), or 0.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-linenum"/>
    [IdlMember("lineNum", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-linenum")]
    public ulong LineNum { get; }

    /// <summary>Gets the position of the message in its line, in UTF-16 code units (1-based), or 0.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-linepos"/>
    [IdlMember("linePos", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-linepos")]
    public ulong LinePos { get; }

    /// <summary>Gets the offset of the message in the code, in UTF-16 code units.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-offset"/>
    [IdlMember("offset", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-offset")]
    public ulong Offset { get; }

    /// <summary>Gets the length of the code the message refers to, in UTF-16 code units.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-length"/>
    [IdlMember("length", "https://gpuweb.github.io/gpuweb/#dom-gpucompilationmessage-length")]
    public ulong Length { get; }
}
