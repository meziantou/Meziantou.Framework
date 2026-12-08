#pragma warning disable MA0048 // File name must match type name: the partial classes of navigator.gpu
using Meziantou.Framework.WebPlatform.WebGpu;

namespace Meziantou.Framework.WebPlatform.Dom;

// https://gpuweb.github.io/gpuweb/#navigator-gpu
public sealed partial class Navigator
{
    /// <summary>Gets the entry point of WebGPU of the window.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-navigatorgpu-gpu"/>
    [IdlMember("gpu", "https://gpuweb.github.io/gpuweb/#dom-navigatorgpu-gpu")]
    public Gpu Gpu => _window.GetGpu();
}

// https://gpuweb.github.io/gpuweb/#navigator-gpu
public sealed partial class WorkerNavigator
{
    /// <summary>Gets the entry point of WebGPU of the worker.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-navigatorgpu-gpu"/>
    [IdlMember("gpu", "https://gpuweb.github.io/gpuweb/#dom-navigatorgpu-gpu")]
    public Gpu Gpu => _global.GetGpu();
}

public abstract partial class GlobalScope
{
    private Gpu? _gpu;

    /// <summary>The entry point of WebGPU of the global object, created by the first access to <c>navigator.gpu</c>.</summary>
    internal Gpu GetGpu() => _gpu ??= new Gpu(this);

    /// <summary>The window is unloaded or the worker is terminated: the devices of WebGPU are lost.</summary>
    internal void LoseGpuDevices() => _gpu?.OnDestroyed();
}
