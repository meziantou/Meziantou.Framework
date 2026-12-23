using System.Numerics;
using Meziantou.Framework.WebPlatform.Glsl;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The textures and the uniform buffers of a draw for the shaders: texture completeness, the selection of the level, the
/// wrapping, the filtering and the depth comparison (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 3.8).
/// </summary>
internal sealed class WebGLShaderEnvironment(WebGLRenderingContextBase context) : IGlslEnvironment
{
    private readonly Dictionary<(int Unit, uint Target), (WebGLTexture Texture, WebGLSamplerState State, int BaseLevel, int MaxLevel)?> _textures = [];

    private static readonly Vector4 IncompleteColor = new(0, 0, 0, 1);

    public Vector4 Sample(int unit, int samplerType, ReadOnlySpan<float> coords, float? lod, float bias, float? compare, ReadOnlySpan<int> offset)
    {
        var target = WebGLRenderingContextBase.GetSamplerTarget((uint)samplerType);
        var integer = IsIntegerSampler((uint)samplerType);
        if (GetTexture(unit, target) is not var (texture, state, baseLevel, maxLevel))
            return integer ? IntegerColor(0, 0, 0, 1) : IncompleteColor;

        // The level of detail: the derivatives are not computed, so an implicit level of detail is the bias
        var lambda = ClampLevelOfDetail((lod ?? 0) + bias, state);
        var mipmapped = state.MinFilter is not (NEAREST or LINEAR);
        var linear = lambda > 0 ? state.MinFilter is LINEAR or LINEAR_MIPMAP_NEAREST or LINEAR_MIPMAP_LINEAR : state.MagFilter == LINEAR;
        if (integer)
        {
            linear = false;
        }

        if (lambda <= 0 || !mipmapped)
            return SampleLevel(texture, state, target, baseLevel, coords, linear, compare, offset, integer);

        // The level of detail of the smallest image: above it, the result is the one of the smallest image
        var maxQ = maxLevel;
        lambda = Math.Min(lambda, maxQ - baseLevel);
        if (state.MinFilter is NEAREST_MIPMAP_NEAREST or LINEAR_MIPMAP_NEAREST)
        {
            var level = Math.Min(baseLevel + (int)MathF.Ceiling(lambda + 0.5f) - 1, maxQ);
            return SampleLevel(texture, state, target, level, coords, linear, compare, offset, integer);
        }

        var level0 = Math.Min(baseLevel + (int)MathF.Floor(lambda), maxQ);
        var level1 = Math.Min(level0 + 1, maxQ);
        var a = SampleLevel(texture, state, target, level0, coords, linear, compare, offset, integer);
        var b = SampleLevel(texture, state, target, level1, coords, linear, compare, offset, integer);
        return Vector4.Lerp(a, b, lambda - MathF.Floor(lambda));
    }

    /// <summary>
    /// Clamps a level of detail to the range of the sampler. The range can be empty (<c>TEXTURE_MIN_LOD</c> greater than
    /// <c>TEXTURE_MAX_LOD</c>, whose result is undefined: here the maximum wins) and its bounds can be infinite or NaN (a NaN
    /// does not limit the level).
    /// </summary>
    private static float ClampLevelOfDetail(float lod, WebGLSamplerState state)
    {
        if (float.IsNaN(lod))
        {
            lod = 0;
        }

        if (lod < state.MinLod)
        {
            lod = state.MinLod;
        }

        if (lod > state.MaxLod)
        {
            lod = state.MaxLod;
        }

        return lod;
    }

    public (int Width, int Height, int Depth) TextureSize(int unit, int samplerType, int lod)
    {
        var target = WebGLRenderingContextBase.GetSamplerTarget((uint)samplerType);
        if (GetTexture(unit, target) is not var (texture, _, baseLevel, _) || texture.Images.GetValueOrDefault((0, baseLevel + lod)) is not { } image)
            return (0, 0, 0);

        return (image.Width, image.Height, target == TEXTURE_CUBE_MAP ? 1 : image.Depth);
    }

    public Vector4 TexelFetch(int unit, int samplerType, int x, int y, int z, int lod)
    {
        var target = WebGLRenderingContextBase.GetSamplerTarget((uint)samplerType);
        var integer = IsIntegerSampler((uint)samplerType);
        if (GetTexture(unit, target) is not var (texture, _, baseLevel, _) || texture.Images.GetValueOrDefault((0, baseLevel + lod)) is not { } image)
            return integer ? IntegerColor(0, 0, 0, 1) : IncompleteColor;

        if (x < 0 || y < 0 || z < 0 || x >= image.Width || y >= image.Height || z >= image.Depth)
            return integer ? IntegerColor(0, 0, 0, 0) : Vector4.Zero;

        return Texel(image, x, y, z, integer);
    }

    public ReadOnlySpan<byte> GetUniformBlockData(int bindingPoint)
    {
        if (bindingPoint < 0 || bindingPoint >= context.UniformBufferBindings.Length || context.UniformBufferBindings[bindingPoint] is not { Buffer: { } buffer } binding)
            return [];

        var data = buffer.Data;
        var start = (int)Math.Min(binding.Offset, data.Length);
        var size = binding.Size == 0 ? data.Length - start : (int)Math.Min(binding.Size, data.Length - start);
        return data.AsSpan(start, size);
    }

    private static bool IsIntegerSampler(uint type) => type is INT_SAMPLER_2D or INT_SAMPLER_3D or INT_SAMPLER_CUBE or INT_SAMPLER_2D_ARRAY
        or UNSIGNED_INT_SAMPLER_2D or UNSIGNED_INT_SAMPLER_3D or UNSIGNED_INT_SAMPLER_CUBE or UNSIGNED_INT_SAMPLER_2D_ARRAY;

    private static Vector4 IntegerColor(int r, int g, int b, int a) => new(BitConverter.Int32BitsToSingle(r), BitConverter.Int32BitsToSingle(g), BitConverter.Int32BitsToSingle(b), BitConverter.Int32BitsToSingle(a));

    /// <summary>Returns the texture of a unit when it is complete, with its sampling parameters.</summary>
    private (WebGLTexture Texture, WebGLSamplerState State, int BaseLevel, int MaxLevel)? GetTexture(int unit, uint target)
    {
        if (_textures.TryGetValue((unit, target), out var cached))
            return cached;

        (WebGLTexture, WebGLSamplerState, int, int)? result = null;
        if (unit >= 0 && unit < WebGLLimits.MaxCombinedTextureImageUnits && context.TextureUnits[unit][WebGLRenderingContextBase.GetTargetIndex(target)] is { IsDeleted: false } texture)
        {
            var state = context.SamplerUnits[unit] is { IsDeleted: false } sampler ? sampler.Parameters : texture.Parameters;
            if (IsComplete(texture, state, target, out var baseLevel, out var maxLevel))
            {
                result = (texture, state, baseLevel, maxLevel);
            }
        }

        _textures[(unit, target)] = result;
        return result;
    }

    /// <summary>The completeness of a texture (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 3.8.13, and https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    private bool IsComplete(WebGLTexture texture, WebGLSamplerState state, uint target, out int baseLevel, out int maxLevel)
    {
        var parameters = texture.Parameters;
        baseLevel = parameters.BaseLevel;
        maxLevel = parameters.MaxLevel;
        if (texture.ImmutableLevels > 0)
        {
            baseLevel = Math.Min(baseLevel, texture.ImmutableLevels - 1);
            maxLevel = Math.Clamp(maxLevel, baseLevel, texture.ImmutableLevels - 1);
        }

        var faces = target == TEXTURE_CUBE_MAP ? 6 : 1;
        if (texture.Images.GetValueOrDefault((0, baseLevel)) is not { Width: > 0, Height: > 0, Depth: > 0 } baseImage)
            return false;

        for (var face = 1; face < faces; face++)
        {
            if (texture.Images.GetValueOrDefault((face, baseLevel)) is not { } faceImage || faceImage.Width != baseImage.Width || faceImage.Height != baseImage.Height || faceImage.Format != baseImage.Format)
                return false;
        }

        if (faces == 6 && baseImage.Width != baseImage.Height)
            return false;

        var mipmapped = state.MinFilter is not (NEAREST or LINEAR);
        if (mipmapped)
        {
            var size = Math.Max(baseImage.Width, Math.Max(baseImage.Height, target == TEXTURE_3D ? baseImage.Depth : 1));
            var last = Math.Min(baseLevel + BitOperations.Log2((uint)size), maxLevel);
            for (var level = baseLevel + 1; level <= last; level++)
            {
                var shift = level - baseLevel;
                for (var face = 0; face < faces; face++)
                {
                    if (texture.Images.GetValueOrDefault((face, level)) is not { } image || image.Format != baseImage.Format
                        || image.Width != Math.Max(1, baseImage.Width >> shift) || image.Height != Math.Max(1, baseImage.Height >> shift)
                        || image.Depth != (target == TEXTURE_3D ? Math.Max(1, baseImage.Depth >> shift) : baseImage.Depth))
                    {
                        return false;
                    }
                }
            }

            maxLevel = last;
        }
        else
        {
            maxLevel = baseLevel;
        }

        // WebGL 1: the textures whose size is not a power of two have no mipmaps and are clamped to the edges
        if (!context.IsWebGL2 && (!BitOperations.IsPow2(baseImage.Width) || !BitOperations.IsPow2(baseImage.Height)) && (mipmapped || state.WrapS != CLAMP_TO_EDGE || state.WrapT != CLAMP_TO_EDGE))
            return false;

        var format = baseImage.Format;
        var linearFilter = state.MagFilter != NEAREST || state.MinFilter is not (NEAREST or NEAREST_MIPMAP_NEAREST);
        if (linearFilter)
        {
            if (format.IsInteger)
                return false;

            if (format.IsDepthOrStencil && context.IsWebGL2 && state.CompareMode == NONE)
                return false;

            if (!format.Filterable && !format.IsDepthOrStencil)
            {
                var floatLinear = format.Kind == WebGLComponentKind.Float && (format.ColorBits[0] == 32 || format.Types.Contains(FLOAT) && format.IsUnsized)
                    ? context.Extensions.Enabled.Contains("OES_texture_float_linear")
                    : context.Extensions.Enabled.Contains("OES_texture_half_float_linear") || context.IsWebGL2;
                if (!floatLinear)
                    return false;
            }
        }

        return true;
    }

    private static Vector4 Texel(WebGLImage image, int x, int y, int z, bool integer)
    {
        if (integer)
        {
            var (r, g, b, a) = image.GetInteger(x, y, z);
            return IntegerColor(r, g, b, a);
        }

        if (image.Format.HasDepth)
            return new Vector4(image.GetDepth(x, y, z), 0, 0, 1);

        return image.GetLinearColor(x, y, z);
    }

    private static int Wrap(int coordinate, int size, uint mode)
    {
        switch (mode)
        {
            case REPEAT:
                return ((coordinate % size) + size) % size;
            case MIRRORED_REPEAT:
                var period = size * 2;
                var m = ((coordinate % period) + period) % period;
                return m < size ? m : period - 1 - m;
            default:
                return Math.Clamp(coordinate, 0, size - 1);
        }
    }

    private Vector4 SampleLevel(WebGLTexture texture, WebGLSamplerState state, uint target, int level, ReadOnlySpan<float> coords, bool linear, float? compare, ReadOnlySpan<int> offset, bool integer)
    {
        var face = 0;
        float s = coords.Length > 0 ? coords[0] : 0;
        float t = coords.Length > 1 ? coords[1] : 0;
        float r = coords.Length > 2 ? coords[2] : 0;
        var wrapS = state.WrapS;
        var wrapT = state.WrapT;
        if (target == TEXTURE_CUBE_MAP)
        {
            (face, s, t) = GetCubeFace(s, t, r);
            wrapS = CLAMP_TO_EDGE;
            wrapT = CLAMP_TO_EDGE;
        }

        if (texture.Images.GetValueOrDefault((face, level)) is not { } image)
            return IncompleteColor;

        var layer = 0;
        var w = 0f;
        if (target == TEXTURE_2D_ARRAY)
        {
            layer = Math.Clamp((int)MathF.Floor(r + 0.5f), 0, image.Depth - 1);
        }
        else if (target == TEXTURE_3D)
        {
            w = r * image.Depth;
        }

        // The texels of a fixed-point depth texture are in [0, 1], and the reference is clamped to the same range
        // (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 3.8.15)
        if (compare is { } value && image.Format.HasFixedPointDepth)
        {
            compare = Math.Clamp(value, 0, 1);
        }

        var u = (s * image.Width) + (offset.Length > 0 ? offset[0] : 0);
        var v = (t * image.Height) + (offset.Length > 1 ? offset[1] : 0);
        if (target == TEXTURE_3D && offset.Length > 2)
        {
            w += offset[2];
        }

        Vector4 Fetch(int i, int j, int k)
        {
            var texel = Texel(image, Wrap(i, image.Width, wrapS), Wrap(j, image.Height, wrapT), target == TEXTURE_3D ? Wrap(k, image.Depth, state.WrapR) : layer, integer);
            if (compare is { } reference && image.Format.HasDepth && state.CompareMode == COMPARE_REF_TO_TEXTURE)
            {
                var d = texel.X;
                var passed = state.CompareFunc switch
                {
                    NEVER => false,
                    LESS => reference < d,
                    EQUAL => reference == d,
                    LEQUAL => reference <= d,
                    GREATER => reference > d,
                    NOTEQUAL => reference != d,
                    GEQUAL => reference >= d,
                    _ => true,
                };
                return new Vector4(passed ? 1 : 0, 0, 0, 1);
            }

            return texel;
        }

        if (!linear)
            return Fetch((int)MathF.Floor(u), (int)MathF.Floor(v), (int)MathF.Floor(w));

        var i0 = (int)MathF.Floor(u - 0.5f);
        var j0 = (int)MathF.Floor(v - 0.5f);
        var alpha = u - 0.5f - i0;
        var beta = v - 0.5f - j0;
        Vector4 Bilinear(int k) => Vector4.Lerp(Vector4.Lerp(Fetch(i0, j0, k), Fetch(i0 + 1, j0, k), alpha), Vector4.Lerp(Fetch(i0, j0 + 1, k), Fetch(i0 + 1, j0 + 1, k), alpha), beta);
        if (target != TEXTURE_3D)
            return Bilinear(0);

        var k0 = (int)MathF.Floor(w - 0.5f);
        return Vector4.Lerp(Bilinear(k0), Bilinear(k0 + 1), w - 0.5f - k0);
    }

    /// <summary>Selects the face of a cube map and the coordinates in the face (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, table 3.21).</summary>
    private static (int Face, float S, float T) GetCubeFace(float rx, float ry, float rz)
    {
        var ax = MathF.Abs(rx);
        var ay = MathF.Abs(ry);
        var az = MathF.Abs(rz);
        int face;
        float sc, tc, ma;
        if (ax >= ay && ax >= az)
        {
            (face, sc, tc, ma) = rx >= 0 ? (0, -rz, -ry, ax) : (1, rz, -ry, ax);
        }
        else if (ay >= az)
        {
            (face, sc, tc, ma) = ry >= 0 ? (2, rx, rz, ay) : (3, rx, -rz, ay);
        }
        else
        {
            (face, sc, tc, ma) = rz >= 0 ? (4, rx, -ry, az) : (5, -rx, -ry, az);
        }

        if (ma == 0)
            return (0, 0.5f, 0.5f);

        return (face, ((sc / ma) + 1) / 2, ((tc / ma) + 1) / 2);
    }
}
