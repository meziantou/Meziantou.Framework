#pragma warning disable MA0048 // File name must match type name: the entry point of WebGPU and the adapters
using System.Collections;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// The entry point of WebGPU (<c>navigator.gpu</c>): requests the adapters of the backend of the browsing context (see
/// <see cref="BrowsingContextOptions.WebGpuBackend"/>).
/// </summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpu-interface"/>
[IdlInterface("GPU", "https://gpuweb.github.io/gpuweb/#gpu-interface")]
public sealed class Gpu
{
    internal Gpu(GlobalScope global)
    {
        Global = global;
        WgslLanguageFeatures = new WgslLanguageFeatures(WgslCompileOptions.SupportedLanguageFeatures);
    }

    internal GlobalScope Global { get; }

    /// <summary>The devices created by the adapters of this object, lost when the global object is destroyed.</summary>
    internal List<WeakReference<GpuDevice>> Devices { get; } = [];

    /// <summary>Gets the language extensions of WGSL that the implementation supports.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpu-wgsllanguagefeatures"/>
    [IdlMember("wgslLanguageFeatures", "https://gpuweb.github.io/gpuweb/#dom-gpu-wgsllanguagefeatures")]
    public WgslLanguageFeatures WgslLanguageFeatures { get; }

    /// <summary>Requests an adapter. The result is null when the backend has no adapter that matches the options.</summary>
    /// <param name="options">The criteria of the adapter.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpu-requestadapter"/>
    [IdlMember("requestAdapter", "https://gpuweb.github.io/gpuweb/#dom-gpu-requestadapter")]
    public Task<GpuAdapter?> RequestAdapter(GpuRequestAdapterOptions? options = null)
    {
        options ??= new GpuRequestAdapterOptions();
        var result = new TaskCompletionSource<GpuAdapter?>();
        GpuBackendAdapter? adapter = null;
        if (Global.Options.WebGpuBackend is { } backend && options.FeatureLevel is "core" or "compatibility")
        {
            adapter = backend.RequestAdapter(options);
        }

        Global.QueueGlobalTask(() => result.TrySetResult(adapter is null ? null : new GpuAdapter(this, adapter)));
        return result.Task;
    }

    /// <summary>Returns the optimal format of the textures of a canvas: the canvas stores RGBA bitmaps.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpu-getpreferredcanvasformat"/>
    [IdlMember("getPreferredCanvasFormat", "https://gpuweb.github.io/gpuweb/#dom-gpu-getpreferredcanvasformat")]
    public GpuTextureFormat GetPreferredCanvasFormat() => GpuTextureFormat.Rgba8unorm;

    /// <summary>The window is unloaded or the worker is terminated: its devices are lost.</summary>
    internal void OnDestroyed()
    {
        foreach (var reference in Devices.ToArray())
        {
            if (reference.TryGetTarget(out var device))
            {
                device.Lose(GpuDeviceLostReason.Unknown, "The global object of the device was destroyed.");
            }
        }

        Devices.Clear();
    }
}

/// <summary>A read-only set of strings (the <c>setlike&lt;DOMString&gt;</c> of WebGPU), in insertion order.</summary>
public abstract class GpuReadOnlyStringSet : IReadOnlyCollection<string>
{
    private readonly List<string> _values = [];
    private readonly HashSet<string> _set = new(StringComparer.Ordinal);

    private protected GpuReadOnlyStringSet(IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            if (_set.Add(value))
            {
                _values.Add(value);
            }
        }
    }

    /// <summary>Gets the number of values.</summary>
    [NotInIdl("The size member of setlike<DOMString>")]
    public int Count => _values.Count;

    /// <summary>Returns whether the set contains the value.</summary>
    [NotInIdl("The has() member of setlike<DOMString>")]
    public bool Has(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _set.Contains(value);
    }

    /// <inheritdoc/>
    public IEnumerator<string> GetEnumerator() => _values.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The features of an adapter or of a device.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpusupportedfeatures"/>
[IdlInterface("GPUSupportedFeatures", "https://gpuweb.github.io/gpuweb/#gpusupportedfeatures")]
public sealed class GpuSupportedFeatures : GpuReadOnlyStringSet
{
    internal GpuSupportedFeatures(IEnumerable<GpuFeatureName> features)
        : this([.. features])
    {
    }

    private GpuSupportedFeatures(GpuFeatureName[] features)
        : base(features.Select(static feature => feature.ToIdlString()))
    {
        Features = new HashSet<GpuFeatureName>(features);
    }

    internal IReadOnlySet<GpuFeatureName> Features { get; }

    /// <summary>Returns whether the set contains the feature.</summary>
    /// <param name="feature">The feature.</param>
    [NotInIdl("A .NET-friendly overload of has()")]
    public bool Has(GpuFeatureName feature) => Features.Contains(feature);
}

/// <summary>The language extensions of WGSL that the implementation supports.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuwgsllanguagefeatures"/>
[IdlInterface("WGSLLanguageFeatures", "https://gpuweb.github.io/gpuweb/#gpuwgsllanguagefeatures")]
public sealed class WgslLanguageFeatures : GpuReadOnlyStringSet
{
    internal WgslLanguageFeatures(IEnumerable<string> features)
        : base(features)
    {
    }
}

/// <summary>The description of an adapter.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuadapterinfo"/>
[IdlInterface("GPUAdapterInfo", "https://gpuweb.github.io/gpuweb/#gpuadapterinfo")]
public sealed class GpuAdapterInfo
{
    internal GpuAdapterInfo(GpuBackendAdapterInfo info)
    {
        Vendor = info.Vendor;
        Architecture = info.Architecture;
        Device = info.Device;
        Description = info.Description;
        IsFallbackAdapter = info.IsFallbackAdapter;
    }

    /// <summary>Gets the vendor of the adapter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-vendor"/>
    [IdlMember("vendor", "https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-vendor")]
    public string Vendor { get; }

    /// <summary>Gets the family of the adapter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-architecture"/>
    [IdlMember("architecture", "https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-architecture")]
    public string Architecture { get; }

    /// <summary>Gets the identifier of the adapter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-device"/>
    [IdlMember("device", "https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-device")]
    public string Device { get; }

    /// <summary>Gets the description of the adapter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-description"/>
    [IdlMember("description", "https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-description")]
    public string Description { get; }

    /// <summary>Gets the minimum size of the subgroups.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-subgroupminsize"/>
    [IdlMember("subgroupMinSize", "https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-subgroupminsize")]
    public uint SubgroupMinSize => 4;

    /// <summary>Gets the maximum size of the subgroups.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-subgroupmaxsize"/>
    [IdlMember("subgroupMaxSize", "https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-subgroupmaxsize")]
    public uint SubgroupMaxSize => 128;

    /// <summary>Gets whether the adapter is a fallback adapter (e.g. a software implementation).</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-isfallbackadapter"/>
    [IdlMember("isFallbackAdapter", "https://gpuweb.github.io/gpuweb/#dom-gpuadapterinfo-isfallbackadapter")]
    public bool IsFallbackAdapter { get; }
}

/// <summary>An adapter: an implementation of WebGPU, which creates one device.</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#gpuadapter"/>
[IdlInterface("GPUAdapter", "https://gpuweb.github.io/gpuweb/#gpuadapter")]
public sealed class GpuAdapter
{
    private readonly Gpu _gpu;
    private readonly GpuBackendAdapter _adapter;
    private bool _consumed;

    internal GpuAdapter(Gpu gpu, GpuBackendAdapter adapter)
    {
        _gpu = gpu;
        _adapter = adapter;
        Features = new GpuSupportedFeatures(adapter.Features);
        Limits = new GpuSupportedLimits([.. adapter.Limits]);
        Info = new GpuAdapterInfo(adapter.Info);
    }

    /// <summary>Gets the features the adapter supports.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapter-features"/>
    [IdlMember("features", "https://gpuweb.github.io/gpuweb/#dom-gpuadapter-features")]
    public GpuSupportedFeatures Features { get; }

    /// <summary>Gets the best limits the adapter supports.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapter-limits"/>
    [IdlMember("limits", "https://gpuweb.github.io/gpuweb/#dom-gpuadapter-limits")]
    public GpuSupportedLimits Limits { get; }

    /// <summary>Gets the description of the adapter.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapter-info"/>
    [IdlMember("info", "https://gpuweb.github.io/gpuweb/#dom-gpuadapter-info")]
    public GpuAdapterInfo Info { get; }

    /// <summary>Requests a device. An adapter creates one device: the next requests are rejected.</summary>
    /// <param name="descriptor">The features and the limits of the device.</param>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpuadapter-requestdevice"/>
    [IdlMember("requestDevice", "https://gpuweb.github.io/gpuweb/#dom-gpuadapter-requestdevice")]
    public Task<GpuDevice> RequestDevice(GpuDeviceDescriptor? descriptor = null)
    {
        descriptor ??= new GpuDeviceDescriptor();
        var result = new TaskCompletionSource<GpuDevice>();
        var global = _gpu.Global;
        var error = Validate(descriptor, out var features, out var limits);
        if (error is null && _consumed)
        {
            error = new DomException("The adapter was already used to create a device.", "OperationError");
        }

        if (error is not null)
        {
            global.QueueGlobalTask(() => result.TrySetException(error));
            return result.Task;
        }

        _consumed = true;
        var backendDevice = _adapter.CreateDevice(features, limits);
        var device = new GpuDevice(_gpu, backendDevice, new GpuSupportedFeatures(features), new GpuSupportedLimits(limits), new GpuAdapterInfo(_adapter.Info), descriptor);
        _gpu.Devices.RemoveAll(static reference => !reference.TryGetTarget(out _));
        _gpu.Devices.Add(new WeakReference<GpuDevice>(device));
        global.QueueGlobalTask(() => result.TrySetResult(device));
        return result.Task;
    }

    // https://gpuweb.github.io/gpuweb/#dom-gpuadapter-requestdevice: the requirements of the descriptor
    private Exception? Validate(GpuDeviceDescriptor descriptor, out HashSet<GpuFeatureName> features, out ulong[] limits)
    {
        features = [GpuFeatureName.CoreFeaturesAndLimits];
        limits = [.. GpuLimits.Defaults];
        foreach (var feature in descriptor.RequiredFeatures)
        {
            if (!Features.Has(feature))
                return new TypeErrorException($"The adapter does not support the feature '{feature.ToIdlString()}'.");

            features.Add(feature);
        }

        // texture-formats-tier2 extends texture-formats-tier1, which extends rg11b10ufloat-renderable: they are enabled with it
        if (features.Contains(GpuFeatureName.TextureFormatsTier2))
        {
            features.Add(GpuFeatureName.TextureFormatsTier1);
        }

        if (features.Contains(GpuFeatureName.TextureFormatsTier1))
        {
            features.Add(GpuFeatureName.Rg11b10ufloatRenderable);
        }

        // subgroup-size-control enables subgroups
        if (features.Contains(GpuFeatureName.SubgroupSizeControl))
        {
            features.Add(GpuFeatureName.Subgroups);
        }

        foreach (var (key, value) in descriptor.RequiredLimits)
        {
            // The undefined values are ignored, even for the names that are not limits
            if (value is not { } requested)
                continue;

            if (GpuLimits.Parse(key) is not { } limit)
                return new DomException($"'{key}' is not a limit.", "OperationError");

            var supported = _adapter.Limits[(int)limit];
            if (GpuLimits.IsAlignment(limit))
            {
                if (!ulong.IsPow2(requested) || requested > uint.MaxValue)
                    return new DomException($"The limit '{key}' must be a power of 2.", "OperationError");

                if (requested < supported)
                    return new DomException($"The limit '{key}' is better than the limit of the adapter ({supported}).", "OperationError");

                limits[(int)limit] = Math.Min(requested, GpuLimits.Defaults[(int)limit]);
            }
            else
            {
                if (requested > supported)
                    return new DomException($"The limit '{key}' is better than the limit of the adapter ({supported}).", "OperationError");

                limits[(int)limit] = Math.Max(requested, GpuLimits.Defaults[(int)limit]);
            }
        }

        return null;
    }
}
