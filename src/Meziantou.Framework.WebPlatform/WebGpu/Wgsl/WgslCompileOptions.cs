namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The options of a compilation: the features of the device that the shader may use.</summary>
internal sealed class WgslCompileOptions
{
    /// <summary>The language features of WGSL that the implementation supports (https://gpuweb.github.io/gpuweb/wgsl/#language-extensions-sec).</summary>
    public static readonly string[] SupportedLanguageFeatures =
    [
        "readonly_and_readwrite_storage_textures",
        "packed_4x8_integer_dot_product",
        "unrestricted_pointer_parameters",
        "pointer_composite_access",
        "uniform_buffer_standard_layout",
        "texture_formats_tier1",
        "immediate_address_space",
        "texture_and_sampler_let",
        "subgroup_id",
        "subgroup_uniformity",
        "swizzle_assignment",
        "linear_indexing",
        "fragment_depth",
        "buffer_view",
        "unrestricted_aliasing",
    ];

    /// <summary>The enable-extensions the device allows (https://gpuweb.github.io/gpuweb/wgsl/#enable-extensions-sec), e.g. "f16".</summary>
    public HashSet<string> AllowedExtensions { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The language features of the module (all the supported ones by default).</summary>
    public HashSet<string> LanguageFeatures { get; init; } = new(SupportedLanguageFeatures, StringComparer.Ordinal);

    public static WgslCompileOptions Default { get; } = new();

    /// <summary>The options of a device with all the extensions the implementation supports.</summary>
    public static WgslCompileOptions AllExtensions { get; } = new()
    {
        AllowedExtensions = new(StringComparer.Ordinal) { "f16", "clip_distances", "dual_source_blending", "primitive_index", "atomic_vec2u_min_max", "subgroups", "subgroup_size_control" },
    };
}
