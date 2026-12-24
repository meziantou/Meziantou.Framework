using System.Numerics;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.WebGpu;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The limits of the software implementation, which are at least the minimums of WebGL 2.</summary>
internal static class WebGLLimits
{
    public const int MaxTextureSize = 4096;
    public const int MaxCubeMapTextureSize = 4096;
    public const int MaxRenderbufferSize = 4096;
    public const int Max3DTextureSize = 256;
    public const int MaxArrayTextureLayers = 256;
    public const int MaxVertexAttribs = 16;
    public const int MaxTextureImageUnits = 16;
    public const int MaxVertexTextureImageUnits = 16;
    public const int MaxCombinedTextureImageUnits = 32;
    public const int MaxVaryingVectors = 15;
    public const int MaxVertexUniformVectors = 256;
    public const int MaxFragmentUniformVectors = 224;
    public const int MaxDrawBuffers = 4;
    public const int MaxColorAttachments = 4;
    public const int MaxSamples = 4;
    public const int MaxUniformBufferBindings = 24;
    public const int MaxUniformBlockSize = 16384;
    public const int MaxTransformFeedbackSeparateAttribs = 4;
    public const int MaxViewportDimension = 4096;
    public const float MaxPointSize = 1024;
    public const int UniformBufferOffsetAlignment = 256;
    public const int MaxElementIndex = int.MaxValue;
    public const int MaxDrawingBufferPixels = 4096 * 4096;

    /// <summary>
    /// The largest storage of one image of a texture (1 GiB, as the <c>webgl.max-size-per-texture-mib</c> preference of
    /// Firefox): a larger image is an <c>OUT_OF_MEMORY</c> error.
    /// </summary>
    public const long MaxTextureImageBytes = 1L << 30;

    /// <summary>The largest storage of the images of the textures and of the renderbuffers of a context (4 GiB): more is an <c>OUT_OF_MEMORY</c> error.</summary>
    public const long MaxTextureStorageBytes = 4L << 30;
}

/// <summary>The extensions enabled by <c>getExtension</c>.</summary>
internal sealed class WebGLExtensionSet
{
    public HashSet<string> Enabled { get; } = new(StringComparer.Ordinal);

    public bool DepthTexture => Enabled.Contains("WEBGL_depth_texture");

    public bool TextureFloat => Enabled.Contains("OES_texture_float");

    public bool TextureHalfFloat => Enabled.Contains("OES_texture_half_float");

    public bool CompressedTextureS3tc => Enabled.Contains("WEBGL_compressed_texture_s3tc");

    /// <summary>Whether the 32-bit float formats are color renderable: <c>OES_texture_float</c> enables <c>WEBGL_color_buffer_float</c> implicitly.</summary>
    public bool ColorBufferFloat => Enabled.Contains("EXT_color_buffer_float") || Enabled.Contains("WEBGL_color_buffer_float") || TextureFloat;

    /// <summary>Whether the 16-bit float formats are color renderable: <c>OES_texture_half_float</c> enables <c>EXT_color_buffer_half_float</c> implicitly.</summary>
    public bool ColorBufferHalfFloat => Enabled.Contains("EXT_color_buffer_half_float") || TextureHalfFloat || ColorBufferFloat;

    public bool ElementIndexUint => Enabled.Contains("OES_element_index_uint");

    public bool StandardDerivatives => Enabled.Contains("OES_standard_derivatives");

    public bool FragDepth => Enabled.Contains("EXT_frag_depth");

    public bool ShaderTextureLod => Enabled.Contains("EXT_shader_texture_lod");

    public bool BlendMinMax => Enabled.Contains("EXT_blend_minmax");

    public bool TextureFilterAnisotropic => Enabled.Contains("EXT_texture_filter_anisotropic");
}

/// <summary>The parameters of a texture or a sampler.</summary>
internal sealed class WebGLSamplerState
{
    public uint MinFilter { get; set; } = NEAREST_MIPMAP_LINEAR;

    public uint MagFilter { get; set; } = LINEAR;

    public uint WrapS { get; set; } = REPEAT;

    public uint WrapT { get; set; } = REPEAT;

    public uint WrapR { get; set; } = REPEAT;

    public float MinLod { get; set; } = -1000;

    public float MaxLod { get; set; } = 1000;

    public uint CompareMode { get; set; } = NONE;

    public uint CompareFunc { get; set; } = LEQUAL;

    public int BaseLevel { get; set; }

    public int MaxLevel { get; set; } = 1000;

    public float MaxAnisotropy { get; set; } = 1;
}

/// <summary>
/// An image of a texture or a renderbuffer: its size, its format, and its texels, allocated when they are written the first
/// time (a texture specified without data is transparent black). The colors are stored as floats (normalized and float
/// formats) or integers (integer formats), quantized to the precision of the format.
/// </summary>
internal sealed class WebGLImage
{
    /// <summary>The bytes of the storage of a texel, whatever its format: 4 components of 4 bytes.</summary>
    public const int BytesPerTexel = 16;

    private float[]? _floats;
    private int[]? _ints;
    private float[]? _depth;
    private byte[]? _stencil;

    public WebGLImage(int width, int height, int depth, WebGLFormat format, uint type)
    {
        Width = width;
        Height = height;
        Depth = depth;
        Format = format;
        Type = type;
    }

    public int Width { get; }

    public int Height { get; }

    public int Depth { get; }

    public WebGLFormat Format { get; }

    /// <summary>The type of the data of the image (the type that <c>texSubImage*</c> must use for an unsized format).</summary>
    public uint Type { get; }

    /// <summary>The compressed data of the image, for a compressed format.</summary>
    public byte[]? CompressedData { get; set; }

    public long TexelCount => (long)Width * Height * Depth;

    /// <summary>The bytes of the storage of the texels, once they are written.</summary>
    public long StorageBytes => TexelCount * BytesPerTexel;

    /// <summary>
    /// Releases the storage of the texels of a deleted texture or renderbuffer, which cannot be read or drawn any more. The page can keep
    /// a reference to the deleted object, and a framebuffer that was not bound keeps its attachment, whose format can still be queried.
    /// </summary>
    public void ReleaseStorage()
    {
        _floats = null;
        _ints = null;
        _depth = null;
        _stencil = null;
        CompressedData = null;
    }

    private int Index(int x, int y, int z) => (((z * Height) + y) * Width) + x;

    private float[] Floats => _floats ??= Allocate<float>(TexelCount * 4);

    private int[] Ints => _ints ??= Allocate<int>(TexelCount * 4);

    private float[] DepthValues => _depth ??= Allocate<float>(TexelCount);

    private byte[] StencilValues => _stencil ??= Allocate<byte>(TexelCount);

    private static T[] Allocate<T>(long length)
        where T : unmanaged
    {
        RunningScript.EnsureCanAllocate(length * System.Runtime.CompilerServices.Unsafe.SizeOf<T>());
        return new T[length];
    }

    /// <summary>
    /// Returns the color of a texel for the operations that use linear values (the sampling, the blending, the scaling): the
    /// colors of an sRGB format are decoded (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 3.8.16).
    /// </summary>
    public Vector4 GetLinearColor(int x, int y, int z)
    {
        var color = GetColor(x, y, z);
        return Format.IsSrgb ? new Vector4(Decode(color.X), Decode(color.Y), Decode(color.Z), color.W) : color;

        static float Decode(float value) => (float)GpuTexelCodec.SrgbToLinear((byte)((value * 255) + 0.5f));
    }

    /// <summary>Writes a linear color: see <see cref="Encode"/>.</summary>
    public void SetLinearColor(int x, int y, int z, Vector4 color) => SetColor(x, y, z, Encode(color));

    /// <summary>
    /// Converts a linear color to the encoding of the format: the red, green and blue components of an sRGB format are encoded
    /// (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 4.1.8).
    /// </summary>
    public Vector4 Encode(Vector4 color)
    {
        return Format.IsSrgb ? new Vector4(EncodeComponent(color.X), EncodeComponent(color.Y), EncodeComponent(color.Z), color.W) : color;

        static float EncodeComponent(float value) => float.IsNaN(value) ? 0 : (float)GpuTexelCodec.LinearToSrgb(Math.Clamp(value, 0, 1));
    }

    /// <summary>Returns the stored color of a texel; the missing components are 0, the missing alpha is 1.</summary>
    public Vector4 GetColor(int x, int y, int z)
    {
        var bits = Format.ColorBits;
        var alphaDefault = bits[3] == 0 ? 1f : 0f;
        if (_floats is null)
            return new Vector4(0, 0, 0, alphaDefault);

        var i = Index(x, y, z) * 4;
        return new Vector4(_floats[i], _floats[i + 1], _floats[i + 2], bits[3] == 0 ? 1 : _floats[i + 3]);
    }

    /// <summary>Returns the integer components of a texel (bits of unsigned values); the missing alpha is 1.</summary>
    public (int R, int G, int B, int A) GetInteger(int x, int y, int z)
    {
        if (_ints is null)
            return (0, 0, 0, Format.ColorBits[3] == 0 ? 1 : 0);

        var i = Index(x, y, z) * 4;
        return (_ints[i], _ints[i + 1], _ints[i + 2], Format.ColorBits[3] == 0 ? 1 : _ints[i + 3]);
    }

    /// <summary>Writes the stored color of a texel, quantized to the format.</summary>
    public void SetColor(int x, int y, int z, Vector4 color)
    {
        var floats = Floats;
        var i = Index(x, y, z) * 4;
        var bits = Format.ColorBits;
        floats[i] = Quantize(color.X, bits[0]);
        floats[i + 1] = Quantize(color.Y, bits[1]);
        floats[i + 2] = Quantize(color.Z, bits[2]);
        floats[i + 3] = Quantize(color.W, bits[3]);
    }

    /// <summary>Writes the integer components of a texel, clamped to the range of the format.</summary>
    public void SetInteger(int x, int y, int z, int r, int g, int b, int a)
    {
        var ints = Ints;
        var i = Index(x, y, z) * 4;
        var bits = Format.ColorBits;
        ints[i] = ClampInteger(r, bits[0]);
        ints[i + 1] = ClampInteger(g, bits[1]);
        ints[i + 2] = ClampInteger(b, bits[2]);
        ints[i + 3] = ClampInteger(a, bits[3]);
    }

    public float GetDepth(int x, int y, int z) => _depth is null ? 0 : _depth[Index(x, y, z)];

    public void SetDepth(int x, int y, int z, float value) => DepthValues[Index(x, y, z)] = QuantizeDepth(value);

    /// <summary>
    /// The value that the image stores for a depth. The depth test compares the stored depths with this value, so that a
    /// second pass of the same fragments finds equal depths.
    /// </summary>
    public float QuantizeDepth(float value)
    {
        if (float.IsNaN(value))
            return 0;

        value = Math.Clamp(value, 0, 1);
        if (!Format.HasFixedPointDepth)
            return value;

        // A float has not enough precision for the product by 2^24 - 1
        var max = (1 << Format.DepthBits) - 1;
        return (float)(Math.Round(value * (double)max, MidpointRounding.ToEven) / max);
    }

    public byte GetStencil(int x, int y, int z) => _stencil is null ? (byte)0 : _stencil[Index(x, y, z)];

    public void SetStencil(int x, int y, int z, byte value) => StencilValues[Index(x, y, z)] = value;

    /// <summary>Copies the texels of another image of the same size and kind.</summary>
    public void CopyFrom(WebGLImage source)
    {
        _floats = source._floats?.ToArray();
        _ints = source._ints?.ToArray();
        _depth = source._depth?.ToArray();
        _stencil = source._stencil?.ToArray();
    }

    private float Quantize(float value, int bits)
    {
        if (bits == 0)
            return 0;

        switch (Format.Kind)
        {
            case WebGLComponentKind.UnsignedNormalized or WebGLComponentKind.Compressed:
            {
                if (float.IsNaN(value))
                    return 0;

                var max = (1L << bits) - 1;
                return (float)(Math.Round(Math.Clamp(value, 0, 1) * (double)max, MidpointRounding.AwayFromZero) / max);
            }

            case WebGLComponentKind.SignedNormalized:
            {
                if (float.IsNaN(value))
                    return 0;

                var max = (1L << (bits - 1)) - 1;
                return (float)(Math.Round(Math.Clamp(value, -1, 1) * (double)max, MidpointRounding.AwayFromZero) / max);
            }

            case WebGLComponentKind.Float when bits < 32:
                // The 16-bit floats and the packed floats (11 and 10 bits, without sign) have the precision of a half
                return bits < 16 ? (float)(Half)Math.Max(0, value) : (float)(Half)value;

            default:
                return value;
        }
    }

    private int ClampInteger(int value, int bits)
    {
        if (bits is 0 or 32)
            return bits == 0 ? 0 : value;

        if (Format.Kind == WebGLComponentKind.UnsignedInt)
            return (int)Math.Min((uint)value, (1u << bits) - 1);

        var max = (1 << (bits - 1)) - 1;
        return Math.Clamp(value, -max - 1, max);
    }
}

/// <summary>An attachment of a framebuffer: a renderbuffer, or a level (and a face or a layer) of a texture.</summary>
internal sealed record WebGLAttachment(WebGLRenderbuffer? Renderbuffer, WebGLTexture? Texture, uint TextureTarget, int Level, int Layer)
{
    /// <summary>The image of the attachment, or null when it has none (a texture level that is not specified).</summary>
    public WebGLImage? Image
    {
        get
        {
            if (Renderbuffer is not null)
                return Renderbuffer.Image;

            if (Texture is null)
                return null;

            var face = TextureTarget is >= TEXTURE_CUBE_MAP_POSITIVE_X and <= TEXTURE_CUBE_MAP_NEGATIVE_Z ? (int)(TextureTarget - TEXTURE_CUBE_MAP_POSITIVE_X) : 0;
            return Texture.Images.GetValueOrDefault((face, Level));
        }
    }

    /// <summary>The z coordinate of the attached layer in the image.</summary>
    public int Z => Texture?.Target is TEXTURE_3D or TEXTURE_2D_ARRAY ? Layer : 0;

    public WebGLObject Object => (WebGLObject?)Renderbuffer ?? Texture!;
}

/// <summary>A buffer bound to an indexed binding point (<c>bindBufferBase</c>, <c>bindBufferRange</c>).</summary>
internal readonly record struct WebGLIndexedBinding(WebGLBuffer? Buffer, long Offset, long Size);

/// <summary>A vertex attribute array.</summary>
internal sealed class WebGLVertexAttribute
{
    public bool Enabled { get; set; }

    public WebGLBuffer? Buffer { get; set; }

    public int Size { get; set; } = 4;

    public uint Type { get; set; } = FLOAT;

    public bool Normalized { get; set; }

    public bool Integer { get; set; }

    public int Stride { get; set; }

    public long Offset { get; set; }

    public int Divisor { get; set; }

    /// <summary>The number of bytes of an element: a packed type holds all its components in one value.</summary>
    public int ElementSize => WebGLFormats.IsPackedType(Type) ? WebGLFormats.GetTypeSize(Type) : Size * WebGLFormats.GetTypeSize(Type);

    /// <summary>The number of bytes between two elements.</summary>
    public int EffectiveStride => Stride != 0 ? Stride : ElementSize;
}

/// <summary>The state of a vertex array object: the attribute arrays and the element array buffer.</summary>
internal sealed class WebGLVertexArrayState
{
    public WebGLVertexArrayState()
    {
        Attributes = new WebGLVertexAttribute[WebGLLimits.MaxVertexAttribs];
        for (var i = 0; i < Attributes.Length; i++)
        {
            Attributes[i] = new WebGLVertexAttribute();
        }
    }

    public WebGLVertexAttribute[] Attributes { get; }

    public WebGLBuffer? ElementArrayBuffer { get; set; }
}
