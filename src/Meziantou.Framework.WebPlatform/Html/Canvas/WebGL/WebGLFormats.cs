using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>How the components of a format are stored.</summary>
internal enum WebGLComponentKind
{
    /// <summary>Unsigned normalized fixed point values in [0, 1].</summary>
    UnsignedNormalized,

    /// <summary>Signed normalized fixed point values in [-1, 1].</summary>
    SignedNormalized,

    /// <summary>Floating point values.</summary>
    Float,

    /// <summary>Signed integers.</summary>
    Int,

    /// <summary>Unsigned integers.</summary>
    UnsignedInt,

    /// <summary>A depth format, possibly with a stencil.</summary>
    Depth,

    /// <summary>A compressed format.</summary>
    Compressed,
}

/// <summary>
/// The description of an internal format (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, tables 3.2, 3.3,
/// 3.13 and 3.14): its components, their size, and the formats and the types of the data that can be uploaded to it.
/// </summary>
internal sealed class WebGLFormat
{
    public required uint InternalFormat { get; init; }

    /// <summary>The format of the data (e.g. <c>RGBA</c> for <c>RGBA8</c>).</summary>
    public required uint Format { get; init; }

    /// <summary>The types of the data that can be uploaded with <see cref="Format"/>.</summary>
    public required uint[] Types { get; init; }

    public required WebGLComponentKind Kind { get; init; }

    /// <summary>The bits of the red, green, blue and alpha components (0 when the format does not have the component).</summary>
    public int[] ColorBits { get; init; } = [0, 0, 0, 0];

    public int DepthBits { get; init; }

    public int StencilBits { get; init; }

    /// <summary>Whether the format is unsized (WebGL 1 formats, and the unsized formats of WebGL 2).</summary>
    public bool IsUnsized { get; init; }

    /// <summary>Whether the format can be a color attachment without extension.</summary>
    public bool ColorRenderable { get; init; }

    /// <summary>Whether the format needs <c>EXT_color_buffer_float</c> (or <c>EXT_color_buffer_half_float</c>) to be color renderable.</summary>
    public bool FloatRenderable { get; init; }

    /// <summary>Whether a texture of the format can be filtered linearly without extension.</summary>
    public bool Filterable { get; init; }

    /// <summary>Whether the format is luminance or alpha (the components are replicated when sampled).</summary>
    public bool IsLuminanceAlpha { get; init; }

    /// <summary>Whether the red, green and blue components are stored with the sRGB transfer function (the shaders and the blending use linear values).</summary>
    public bool IsSrgb => InternalFormat is SRGB8 or SRGB8_ALPHA8;

    /// <summary>The size of the compressed blocks in bytes (4x4 texels), for a compressed format.</summary>
    public int BlockBytes { get; init; }

    /// <summary>The extension the format needs, or null.</summary>
    public string? Extension { get; init; }

    public bool HasDepth => DepthBits > 0;

    /// <summary>Whether the depth is stored as a fixed-point value, in [0, 1] (the depth of the other formats is a 32-bit float).</summary>
    public bool HasFixedPointDepth => DepthBits is 16 or 24;

    public bool HasStencil => StencilBits > 0;

    public bool IsDepthOrStencil => Kind == WebGLComponentKind.Depth;

    public bool IsInteger => Kind is WebGLComponentKind.Int or WebGLComponentKind.UnsignedInt;

    public bool IsCompressed => Kind == WebGLComponentKind.Compressed;

    /// <summary>The number of components of the format.</summary>
    public int ComponentCount => Format switch
    {
        RED or RED_INTEGER or ALPHA or LUMINANCE or DEPTH_COMPONENT => 1,
        RG or RG_INTEGER or LUMINANCE_ALPHA or DEPTH_STENCIL => 2,
        RGB or RGB_INTEGER => 3,
        _ => 4,
    };
}

/// <summary>The internal formats of the textures and the renderbuffers.</summary>
internal static class WebGLFormats
{
    private static readonly Dictionary<uint, WebGLFormat> Formats = Create();

    /// <summary>The formats of the textures of WebGL 1 with an unsized internal format and a type of <c>OES_texture_float</c> or <c>OES_texture_half_float</c>.</summary>
    private static readonly Dictionary<(uint InternalFormat, uint Type), WebGLFormat> UnsizedFloatFormats = CreateUnsizedFloatFormats();

    /// <summary>Returns the description of a sized internal format, or of an unsized one.</summary>
    public static WebGLFormat? Get(uint internalFormat) => Formats.GetValueOrDefault(internalFormat);

    /// <summary>Whether a format is one of the S3TC formats of <c>WEBGL_compressed_texture_s3tc</c>.</summary>
    public static bool IsS3tc(uint format) => format is >= COMPRESSED_RGB_S3TC_DXT1_EXT and <= COMPRESSED_RGBA_S3TC_DXT5_EXT;

    /// <summary>Whether a type is a type of the pixel data of WebGL 1 (with the extensions) or WebGL 2.</summary>
    public static bool IsValidType(uint type, bool webgl2, WebGLExtensionSet extensions) => type switch
    {
        UNSIGNED_BYTE or UNSIGNED_SHORT_5_6_5 or UNSIGNED_SHORT_4_4_4_4 or UNSIGNED_SHORT_5_5_5_1 => true,
        BYTE or SHORT or INT or HALF_FLOAT or UNSIGNED_INT_2_10_10_10_REV or UNSIGNED_INT_10F_11F_11F_REV or UNSIGNED_INT_5_9_9_9_REV or FLOAT_32_UNSIGNED_INT_24_8_REV => webgl2,
        UNSIGNED_SHORT or UNSIGNED_INT or UNSIGNED_INT_24_8 => webgl2 || extensions.DepthTexture,
        FLOAT => webgl2 || extensions.TextureFloat,
        HALF_FLOAT_OES => !webgl2 && extensions.TextureHalfFloat,
        _ => false,
    };

    /// <summary>Whether a format is a format of the pixel data of WebGL 1 (with the extensions) or WebGL 2.</summary>
    public static bool IsValidFormat(uint format, bool webgl2, WebGLExtensionSet extensions) => format switch
    {
        ALPHA or RGB or RGBA or LUMINANCE or LUMINANCE_ALPHA => true,
        RED or RED_INTEGER or RG or RG_INTEGER or RGB_INTEGER or RGBA_INTEGER => webgl2,
        DEPTH_COMPONENT or DEPTH_STENCIL => webgl2 || extensions.DepthTexture,
        _ => false,
    };

    /// <summary>
    /// Returns the format of a texture image specified by <c>texImage*</c> with an unsized or sized internal format, or null
    /// when the combination of the internal format, the format and the type is not valid (an <c>INVALID_OPERATION</c>).
    /// </summary>
    public static WebGLFormat? GetTextureFormat(uint internalFormat, uint format, uint type, bool webgl2, WebGLExtensionSet extensions)
    {
        if (Get(internalFormat) is not { } description || description.IsCompressed)
            return null;

        if (description.IsUnsized)
        {
            if (format != internalFormat)
                return null;

            // The unsized formats of WebGL 1 accept the float types of the extensions; WebGL 2 does not
            if (Array.IndexOf(description.Types, type) >= 0)
                return description;

            return !webgl2 && ((type == FLOAT && extensions.TextureFloat) || (type == HALF_FLOAT_OES && extensions.TextureHalfFloat)) ? UnsizedFloatFormats.GetValueOrDefault((internalFormat, type)) : null;
        }

        if (!webgl2)
            return null;

        return description.Format == format && Array.IndexOf(description.Types, type) >= 0 ? description : null;
    }

    /// <summary>The format of a sized internal format given by its components (the effective internal format of an unsized copy).</summary>
    public static WebGLFormat GetEffectiveCopyFormat(uint unsizedFormat, WebGLFormat source)
    {
        // https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, table 3.14: the effective internal format of an
        // unsized copy is the sized format whose components are the smallest ones that hold the source
        if (source.Kind != WebGLComponentKind.UnsignedNormalized)
            return Get(unsizedFormat)!;

        // Table 3.18: the copy of an sRGB source has the same encoding
        if (source.IsSrgb && unsizedFormat is RGBA or RGB)
            return Get(unsizedFormat == RGBA ? SRGB8_ALPHA8 : SRGB8)!;

        var bits = source.ColorBits;
        return unsizedFormat switch
        {
            RGBA when bits[0] <= 4 && bits[1] <= 4 && bits[2] <= 4 && bits[3] <= 4 && bits[3] > 0 => Get(RGBA4)!,
            RGBA when bits[0] <= 5 && bits[1] <= 5 && bits[2] <= 5 && bits[3] == 1 => Get(RGB5_A1)!,
            RGBA when bits[0] <= 8 && bits[1] <= 8 && bits[2] <= 8 => Get(RGBA8)!,
            RGB when bits[0] <= 5 && bits[1] <= 6 && bits[2] <= 5 => Get(RGB565)!,
            RGB when bits[0] <= 8 && bits[1] <= 8 && bits[2] <= 8 => Get(RGB8)!,
            _ => Get(unsizedFormat)!,
        };
    }

    /// <summary>The number of bytes of a component of a type, or of a packed pixel.</summary>
    public static int GetTypeSize(uint type) => type switch
    {
        UNSIGNED_BYTE or BYTE => 1,
        UNSIGNED_SHORT or SHORT or HALF_FLOAT or HALF_FLOAT_OES or UNSIGNED_SHORT_5_6_5 or UNSIGNED_SHORT_4_4_4_4 or UNSIGNED_SHORT_5_5_5_1 => 2,
        FLOAT_32_UNSIGNED_INT_24_8_REV => 8,
        _ => 4,
    };

    /// <summary>Whether a type packs all the components of a pixel, or of a vertex attribute, in one value.</summary>
    public static bool IsPackedType(uint type) => type is UNSIGNED_SHORT_5_6_5 or UNSIGNED_SHORT_4_4_4_4 or UNSIGNED_SHORT_5_5_5_1 or INT_2_10_10_10_REV or UNSIGNED_INT_2_10_10_10_REV or UNSIGNED_INT_10F_11F_11F_REV or UNSIGNED_INT_5_9_9_9_REV or UNSIGNED_INT_24_8 or FLOAT_32_UNSIGNED_INT_24_8_REV;

    /// <summary>The number of bytes of a pixel of a format and a type.</summary>
    public static int GetPixelSize(uint format, uint type)
    {
        if (IsPackedType(type))
            return GetTypeSize(type);

        var components = format switch
        {
            RED or RED_INTEGER or ALPHA or LUMINANCE or DEPTH_COMPONENT => 1,
            RG or RG_INTEGER or LUMINANCE_ALPHA => 2,
            RGB or RGB_INTEGER => 3,
            _ => 4,
        };
        return components * GetTypeSize(type);
    }

    /// <summary>The typed array type that holds the data of a type (<c>readPixels</c>, <c>texImage2D</c>).</summary>
    public static Scripting.JsBufferKind? GetArrayKind(uint type) => type switch
    {
        UNSIGNED_BYTE => Scripting.JsBufferKind.Uint8Array,
        BYTE => Scripting.JsBufferKind.Int8Array,
        SHORT => Scripting.JsBufferKind.Int16Array,
        UNSIGNED_SHORT or UNSIGNED_SHORT_5_6_5 or UNSIGNED_SHORT_4_4_4_4 or UNSIGNED_SHORT_5_5_5_1 or HALF_FLOAT or HALF_FLOAT_OES => Scripting.JsBufferKind.Uint16Array,
        INT => Scripting.JsBufferKind.Int32Array,
        UNSIGNED_INT or UNSIGNED_INT_2_10_10_10_REV or UNSIGNED_INT_10F_11F_11F_REV or UNSIGNED_INT_5_9_9_9_REV or UNSIGNED_INT_24_8 => Scripting.JsBufferKind.Uint32Array,
        FLOAT => Scripting.JsBufferKind.Float32Array,
        FLOAT_32_UNSIGNED_INT_24_8_REV => null,
        _ => null,
    };

    private static Dictionary<(uint InternalFormat, uint Type), WebGLFormat> CreateUnsizedFloatFormats()
    {
        var formats = new Dictionary<(uint InternalFormat, uint Type), WebGLFormat>();
        foreach (var (type, bits) in new[] { (FLOAT, 32), (HALF_FLOAT_OES, 16) })
        {
            foreach (var internalFormat in new[] { RGBA, RGB, LUMINANCE_ALPHA, LUMINANCE, ALPHA })
            {
                // WEBGL_color_buffer_float and EXT_color_buffer_half_float only require the RGBA textures to be renderable
                formats.Add((internalFormat, type), new WebGLFormat
                {
                    InternalFormat = internalFormat,
                    Format = internalFormat,
                    Types = [type],
                    Kind = WebGLComponentKind.Float,
                    ColorBits = Array.ConvertAll(Formats[internalFormat].ColorBits, value => value == 0 ? 0 : bits),
                    IsUnsized = true,
                    FloatRenderable = internalFormat == RGBA,
                    IsLuminanceAlpha = Formats[internalFormat].IsLuminanceAlpha,
                });
            }
        }

        return formats;
    }

    private static Dictionary<uint, WebGLFormat> Create()
    {
        var formats = new Dictionary<uint, WebGLFormat>();
        void Add(WebGLFormat format) => formats.Add(format.InternalFormat, format);

        void Color(uint internalFormat, uint format, uint[] types, WebGLComponentKind kind, int[] bits, bool renderable, bool filterable, bool floatRenderable = false)
            => Add(new WebGLFormat { InternalFormat = internalFormat, Format = format, Types = types, Kind = kind, ColorBits = bits, ColorRenderable = renderable, Filterable = filterable, FloatRenderable = floatRenderable });

        const WebGLComponentKind UNorm = WebGLComponentKind.UnsignedNormalized;
        const WebGLComponentKind SNorm = WebGLComponentKind.SignedNormalized;
        const WebGLComponentKind Float = WebGLComponentKind.Float;
        const WebGLComponentKind Int = WebGLComponentKind.Int;
        const WebGLComponentKind UInt = WebGLComponentKind.UnsignedInt;

        // The unsized formats (table 3.3)
        Add(new WebGLFormat { InternalFormat = RGBA, Format = RGBA, Types = [UNSIGNED_BYTE, UNSIGNED_SHORT_4_4_4_4, UNSIGNED_SHORT_5_5_5_1], Kind = UNorm, ColorBits = [8, 8, 8, 8], IsUnsized = true, ColorRenderable = true, Filterable = true });
        Add(new WebGLFormat { InternalFormat = RGB, Format = RGB, Types = [UNSIGNED_BYTE, UNSIGNED_SHORT_5_6_5], Kind = UNorm, ColorBits = [8, 8, 8, 0], IsUnsized = true, ColorRenderable = true, Filterable = true });
        Add(new WebGLFormat { InternalFormat = LUMINANCE_ALPHA, Format = LUMINANCE_ALPHA, Types = [UNSIGNED_BYTE], Kind = UNorm, ColorBits = [8, 8, 8, 8], IsUnsized = true, Filterable = true, IsLuminanceAlpha = true });
        Add(new WebGLFormat { InternalFormat = LUMINANCE, Format = LUMINANCE, Types = [UNSIGNED_BYTE], Kind = UNorm, ColorBits = [8, 8, 8, 0], IsUnsized = true, Filterable = true, IsLuminanceAlpha = true });
        Add(new WebGLFormat { InternalFormat = ALPHA, Format = ALPHA, Types = [UNSIGNED_BYTE], Kind = UNorm, ColorBits = [0, 0, 0, 8], IsUnsized = true, Filterable = true, IsLuminanceAlpha = true });
        Add(new WebGLFormat { InternalFormat = DEPTH_COMPONENT, Format = DEPTH_COMPONENT, Types = [UNSIGNED_SHORT, UNSIGNED_INT], Kind = WebGLComponentKind.Depth, DepthBits = 16, IsUnsized = true });
        Add(new WebGLFormat { InternalFormat = DEPTH_STENCIL, Format = DEPTH_STENCIL, Types = [UNSIGNED_INT_24_8], Kind = WebGLComponentKind.Depth, DepthBits = 24, StencilBits = 8, IsUnsized = true });

        // The sized formats (table 3.2 and 3.13)
        Color(R8, RED, [UNSIGNED_BYTE], UNorm, [8, 0, 0, 0], renderable: true, filterable: true);
        Color(R8_SNORM, RED, [BYTE], SNorm, [8, 0, 0, 0], renderable: false, filterable: true);
        Color(R16F, RED, [HALF_FLOAT, FLOAT], Float, [16, 0, 0, 0], renderable: false, filterable: true, floatRenderable: true);
        Color(R32F, RED, [FLOAT], Float, [32, 0, 0, 0], renderable: false, filterable: false, floatRenderable: true);
        Color(R8UI, RED_INTEGER, [UNSIGNED_BYTE], UInt, [8, 0, 0, 0], renderable: true, filterable: false);
        Color(R8I, RED_INTEGER, [BYTE], Int, [8, 0, 0, 0], renderable: true, filterable: false);
        Color(R16UI, RED_INTEGER, [UNSIGNED_SHORT], UInt, [16, 0, 0, 0], renderable: true, filterable: false);
        Color(R16I, RED_INTEGER, [SHORT], Int, [16, 0, 0, 0], renderable: true, filterable: false);
        Color(R32UI, RED_INTEGER, [UNSIGNED_INT], UInt, [32, 0, 0, 0], renderable: true, filterable: false);
        Color(R32I, RED_INTEGER, [INT], Int, [32, 0, 0, 0], renderable: true, filterable: false);
        Color(RG8, RG, [UNSIGNED_BYTE], UNorm, [8, 8, 0, 0], renderable: true, filterable: true);
        Color(RG8_SNORM, RG, [BYTE], SNorm, [8, 8, 0, 0], renderable: false, filterable: true);
        Color(RG16F, RG, [HALF_FLOAT, FLOAT], Float, [16, 16, 0, 0], renderable: false, filterable: true, floatRenderable: true);
        Color(RG32F, RG, [FLOAT], Float, [32, 32, 0, 0], renderable: false, filterable: false, floatRenderable: true);
        Color(RG8UI, RG_INTEGER, [UNSIGNED_BYTE], UInt, [8, 8, 0, 0], renderable: true, filterable: false);
        Color(RG8I, RG_INTEGER, [BYTE], Int, [8, 8, 0, 0], renderable: true, filterable: false);
        Color(RG16UI, RG_INTEGER, [UNSIGNED_SHORT], UInt, [16, 16, 0, 0], renderable: true, filterable: false);
        Color(RG16I, RG_INTEGER, [SHORT], Int, [16, 16, 0, 0], renderable: true, filterable: false);
        Color(RG32UI, RG_INTEGER, [UNSIGNED_INT], UInt, [32, 32, 0, 0], renderable: true, filterable: false);
        Color(RG32I, RG_INTEGER, [INT], Int, [32, 32, 0, 0], renderable: true, filterable: false);
        Color(RGB8, RGB, [UNSIGNED_BYTE], UNorm, [8, 8, 8, 0], renderable: true, filterable: true);
        Color(SRGB8, RGB, [UNSIGNED_BYTE], UNorm, [8, 8, 8, 0], renderable: false, filterable: true);
        Color(RGB565, RGB, [UNSIGNED_BYTE, UNSIGNED_SHORT_5_6_5], UNorm, [5, 6, 5, 0], renderable: true, filterable: true);
        Color(RGB8_SNORM, RGB, [BYTE], SNorm, [8, 8, 8, 0], renderable: false, filterable: true);
        Color(R11F_G11F_B10F, RGB, [UNSIGNED_INT_10F_11F_11F_REV, HALF_FLOAT, FLOAT], Float, [11, 11, 10, 0], renderable: false, filterable: true, floatRenderable: true);
        Color(RGB9_E5, RGB, [UNSIGNED_INT_5_9_9_9_REV, HALF_FLOAT, FLOAT], Float, [9, 9, 9, 0], renderable: false, filterable: true);
        Color(RGB16F, RGB, [HALF_FLOAT, FLOAT], Float, [16, 16, 16, 0], renderable: false, filterable: true);
        Color(RGB32F, RGB, [FLOAT], Float, [32, 32, 32, 0], renderable: false, filterable: false);
        Color(RGB8UI, RGB_INTEGER, [UNSIGNED_BYTE], UInt, [8, 8, 8, 0], renderable: false, filterable: false);
        Color(RGB8I, RGB_INTEGER, [BYTE], Int, [8, 8, 8, 0], renderable: false, filterable: false);
        Color(RGB16UI, RGB_INTEGER, [UNSIGNED_SHORT], UInt, [16, 16, 16, 0], renderable: false, filterable: false);
        Color(RGB16I, RGB_INTEGER, [SHORT], Int, [16, 16, 16, 0], renderable: false, filterable: false);
        Color(RGB32UI, RGB_INTEGER, [UNSIGNED_INT], UInt, [32, 32, 32, 0], renderable: false, filterable: false);
        Color(RGB32I, RGB_INTEGER, [INT], Int, [32, 32, 32, 0], renderable: false, filterable: false);
        Color(RGBA8, RGBA, [UNSIGNED_BYTE], UNorm, [8, 8, 8, 8], renderable: true, filterable: true);
        Color(SRGB8_ALPHA8, RGBA, [UNSIGNED_BYTE], UNorm, [8, 8, 8, 8], renderable: true, filterable: true);
        Color(RGBA8_SNORM, RGBA, [BYTE], SNorm, [8, 8, 8, 8], renderable: false, filterable: true);
        Color(RGB5_A1, RGBA, [UNSIGNED_BYTE, UNSIGNED_SHORT_5_5_5_1, UNSIGNED_INT_2_10_10_10_REV], UNorm, [5, 5, 5, 1], renderable: true, filterable: true);
        Color(RGBA4, RGBA, [UNSIGNED_BYTE, UNSIGNED_SHORT_4_4_4_4], UNorm, [4, 4, 4, 4], renderable: true, filterable: true);
        Color(RGB10_A2, RGBA, [UNSIGNED_INT_2_10_10_10_REV], UNorm, [10, 10, 10, 2], renderable: true, filterable: true);
        Color(RGBA16F, RGBA, [HALF_FLOAT, FLOAT], Float, [16, 16, 16, 16], renderable: false, filterable: true, floatRenderable: true);
        Color(RGBA32F, RGBA, [FLOAT], Float, [32, 32, 32, 32], renderable: false, filterable: false, floatRenderable: true);
        Color(RGBA8UI, RGBA_INTEGER, [UNSIGNED_BYTE], UInt, [8, 8, 8, 8], renderable: true, filterable: false);
        Color(RGBA8I, RGBA_INTEGER, [BYTE], Int, [8, 8, 8, 8], renderable: true, filterable: false);
        Color(RGB10_A2UI, RGBA_INTEGER, [UNSIGNED_INT_2_10_10_10_REV], UInt, [10, 10, 10, 2], renderable: true, filterable: false);
        Color(RGBA16UI, RGBA_INTEGER, [UNSIGNED_SHORT], UInt, [16, 16, 16, 16], renderable: true, filterable: false);
        Color(RGBA16I, RGBA_INTEGER, [SHORT], Int, [16, 16, 16, 16], renderable: true, filterable: false);
        Color(RGBA32I, RGBA_INTEGER, [INT], Int, [32, 32, 32, 32], renderable: true, filterable: false);
        Color(RGBA32UI, RGBA_INTEGER, [UNSIGNED_INT], UInt, [32, 32, 32, 32], renderable: true, filterable: false);
        Add(new WebGLFormat { InternalFormat = DEPTH_COMPONENT16, Format = DEPTH_COMPONENT, Types = [UNSIGNED_SHORT, UNSIGNED_INT], Kind = WebGLComponentKind.Depth, DepthBits = 16 });
        Add(new WebGLFormat { InternalFormat = DEPTH_COMPONENT24, Format = DEPTH_COMPONENT, Types = [UNSIGNED_INT], Kind = WebGLComponentKind.Depth, DepthBits = 24 });
        Add(new WebGLFormat { InternalFormat = DEPTH_COMPONENT32F, Format = DEPTH_COMPONENT, Types = [FLOAT], Kind = WebGLComponentKind.Depth, DepthBits = 32 });
        Add(new WebGLFormat { InternalFormat = DEPTH24_STENCIL8, Format = DEPTH_STENCIL, Types = [UNSIGNED_INT_24_8], Kind = WebGLComponentKind.Depth, DepthBits = 24, StencilBits = 8 });
        Add(new WebGLFormat { InternalFormat = DEPTH32F_STENCIL8, Format = DEPTH_STENCIL, Types = [FLOAT_32_UNSIGNED_INT_24_8_REV], Kind = WebGLComponentKind.Depth, DepthBits = 32, StencilBits = 8 });

        // The formats of the renderbuffers only
        Add(new WebGLFormat { InternalFormat = STENCIL_INDEX8, Format = 0, Types = [], Kind = WebGLComponentKind.Depth, StencilBits = 8 });

        // The S3TC formats of WEBGL_compressed_texture_s3tc
        Add(new WebGLFormat { InternalFormat = COMPRESSED_RGB_S3TC_DXT1_EXT, Format = 0, Types = [], Kind = WebGLComponentKind.Compressed, ColorBits = [8, 8, 8, 0], BlockBytes = 8, Filterable = true, Extension = "WEBGL_compressed_texture_s3tc" });
        Add(new WebGLFormat { InternalFormat = COMPRESSED_RGBA_S3TC_DXT1_EXT, Format = 0, Types = [], Kind = WebGLComponentKind.Compressed, ColorBits = [8, 8, 8, 8], BlockBytes = 8, Filterable = true, Extension = "WEBGL_compressed_texture_s3tc" });
        Add(new WebGLFormat { InternalFormat = COMPRESSED_RGBA_S3TC_DXT3_EXT, Format = 0, Types = [], Kind = WebGLComponentKind.Compressed, ColorBits = [8, 8, 8, 8], BlockBytes = 16, Filterable = true, Extension = "WEBGL_compressed_texture_s3tc" });
        Add(new WebGLFormat { InternalFormat = COMPRESSED_RGBA_S3TC_DXT5_EXT, Format = 0, Types = [], Kind = WebGLComponentKind.Compressed, ColorBits = [8, 8, 8, 8], BlockBytes = 16, Filterable = true, Extension = "WEBGL_compressed_texture_s3tc" });
        return formats;
    }
}
