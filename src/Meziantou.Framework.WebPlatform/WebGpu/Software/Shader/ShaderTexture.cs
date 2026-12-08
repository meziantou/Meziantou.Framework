#pragma warning disable MA0048 // File name must match type name: the resources of the shaders
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A texture or a sampler bound to a shader.</summary>
internal abstract class ShaderResource;

internal sealed class ShaderSampler(GpuSamplerDescriptor descriptor) : ShaderResource
{
    public GpuSamplerDescriptor Descriptor { get; } = descriptor;
}

/// <summary>
/// A texture view bound to a shader (or the frame of an external texture): the reads of its texels, the filtering
/// (https://gpuweb.github.io/gpuweb/#texture-sampling), the cube maps, the depth comparisons and the gathers.
/// </summary>
internal sealed class ShaderTexture : ShaderResource
{
    private readonly SoftwareGpuTexture? _texture;
    private readonly BitmapPixels? _frame;
    private readonly SoftwareTexturePlane _plane;
    private readonly string _swizzle;

    public ShaderTexture(GpuTextureView view)
    {
        _texture = (SoftwareGpuTexture)view.Texture.Storage!;
        Format = view.Format;
        Dimension = view.Dimension;
        BaseMipLevel = view.BaseMipLevel;
        MipLevelCount = view.MipLevelCount;
        BaseArrayLayer = view.BaseArrayLayer;
        ArrayLayerCount = view.ArrayLayerCount;
        SampleCount = _texture.SampleCount;
        _plane = _texture.GetPlane(view.Aspect);
        _swizzle = view.Swizzle;
    }

    public ShaderTexture(BitmapPixels frame)
    {
        _frame = frame;
        Format = GpuTextureFormat.Rgba8unorm;
        Dimension = GpuTextureViewDimension.TwoD;
        MipLevelCount = 1;
        ArrayLayerCount = 1;
        SampleCount = 1;
        _plane = SoftwareTexturePlane.Color;
        _swizzle = "rgba";
    }

    public GpuTextureFormat Format { get; }

    public GpuTextureViewDimension Dimension { get; }

    public uint BaseMipLevel { get; }

    public uint MipLevelCount { get; }

    public uint BaseArrayLayer { get; }

    /// <summary>The number of array layers of the view (6 per cube).</summary>
    public uint ArrayLayerCount { get; }

    public uint SampleCount { get; }

    public bool IsCube => Dimension is GpuTextureViewDimension.Cube or GpuTextureViewDimension.CubeArray;

    /// <summary>The size of a mip level of the view (width, height, depth of a 3D texture).</summary>
    public (int Width, int Height, int Depth) GetSize(int level)
    {
        if (_frame is not null)
            return (_frame.Width, _frame.Height, 1);

        var mip = (int)BaseMipLevel + level;
        var texture = _texture!;
        return (
            (int)Math.Max(1, texture.Width >> mip),
            texture.Dimension == GpuTextureDimension.OneD ? 1 : (int)Math.Max(1, texture.Height >> mip),
            texture.Dimension == GpuTextureDimension.ThreeD ? (int)Math.Max(1, texture.DepthOrArrayLayers >> mip) : 1);
    }

    /// <summary>
    /// Reads a texel of a mip level of the view: <paramref name="slice"/> is the layer in the view (with the face of a
    /// cube), or the depth of a 3D texture. Returns false (and zeros) outside of the texture.
    /// </summary>
    public bool ReadTexel(int x, int y, int slice, int level, int sample, Span<double> value)
    {
        if (!ReadUnswizzledTexel(x, y, slice, level, sample, value))
            return false;

        ApplySwizzle(value);
        return true;
    }

    /// <summary>Reads a texel without the swizzle of the view: the depth comparisons apply the swizzle to their result.</summary>
    private bool ReadUnswizzledTexel(int x, int y, int slice, int level, int sample, Span<double> value)
    {
        var (width, height, depth) = (uint)level < MipLevelCount ? GetSize(level) : (0, 0, 0);
        var slices = Dimension == GpuTextureViewDimension.ThreeD ? depth : (int)ArrayLayerCount;
        if ((uint)x >= (uint)width || (uint)y >= (uint)height || (uint)slice >= (uint)slices || (uint)sample >= SampleCount)
        {
            value[..4].Clear();
            return false;
        }

        if (_frame is not null)
        {
            var rgba = _frame.Rgba;
            var offset = ((y * _frame.Width) + x) * 4;
            for (var i = 0; i < 4; i++)
            {
                value[i] = rgba[offset + i] / 255.0;
            }

            return true;
        }

        var textureSlice = Dimension == GpuTextureViewDimension.ThreeD ? (uint)slice : BaseArrayLayer + (uint)slice;
        SoftwareTexels.Read(_texture!, Format, _plane, BaseMipLevel + (uint)level, textureSlice, (uint)x, (uint)y, (uint)sample, value);
        return true;
    }

    /// <summary>Writes a texel of the first mip level of the view (a storage texture); writes outside of the texture are discarded.</summary>
    public void WriteTexel(int x, int y, int slice, ReadOnlySpan<double> value)
    {
        var (width, height, depth) = GetSize(0);
        var slices = Dimension == GpuTextureViewDimension.ThreeD ? depth : (int)ArrayLayerCount;
        if (_texture is null || (uint)x >= (uint)width || (uint)y >= (uint)height || (uint)slice >= (uint)slices)
            return;

        var textureSlice = Dimension == GpuTextureViewDimension.ThreeD ? (uint)slice : BaseArrayLayer + (uint)slice;
        SoftwareTexels.Write(_texture, Format, BaseMipLevel, textureSlice, (uint)x, (uint)y, value);
    }

    private void ApplySwizzle(Span<double> value)
    {
        if (_swizzle == "rgba")
            return;

        Span<double> source = stackalloc double[4];
        value[..4].CopyTo(source);
        for (var i = 0; i < 4; i++)
        {
            value[i] = _swizzle[i] switch
            {
                'r' => source[0],
                'g' => source[1],
                'b' => source[2],
                'a' => source[3],
                '0' => 0,
                _ => 1,
            };
        }
    }

    // ---- Sampling

    /// <summary>
    /// Projects a direction on the face of a cube (https://gpuweb.github.io/gpuweb/#texture-cube): the face, and the
    /// coordinates in [0, 1] on the face.
    /// </summary>
    public static (int Face, double S, double T) ProjectCube(double x, double y, double z)
    {
        var (ax, ay, az) = (Math.Abs(x), Math.Abs(y), Math.Abs(z));
        int face;
        double sc, tc, ma;
        if (az >= ax && az >= ay)
        {
            face = z >= 0 ? 4 : 5;
            (sc, tc, ma) = z >= 0 ? (x, -y, az) : (-x, -y, az);
        }
        else if (ay >= ax)
        {
            face = y >= 0 ? 2 : 3;
            (sc, tc, ma) = y >= 0 ? (x, z, ay) : (x, -z, ay);
        }
        else
        {
            face = x >= 0 ? 0 : 1;
            (sc, tc, ma) = x >= 0 ? (-z, -y, ax) : (z, -y, ax);
        }

        if (ma == 0)
            return (face, 0.5, 0.5);

        return (face, ((sc / ma) + 1) / 2, ((tc / ma) + 1) / 2);
    }

    /// <summary>
    /// The level of detail of derivatives of the normalized coordinates (https://gpuweb.github.io/gpuweb/#texture-sampling),
    /// before the bias and the clamps of the sampler.
    /// </summary>
    public double ComputeLod(ReadOnlySpan<double> ddx, ReadOnlySpan<double> ddy, int dimensions)
    {
        var (width, height, depth) = GetSize(0);
        double x2 = 0;
        double y2 = 0;
        for (var i = 0; i < dimensions; i++)
        {
            var size = i switch { 0 => width, 1 => height, _ => depth };
            x2 += ddx[i] * size * ddx[i] * size;
            y2 += ddy[i] * size * ddy[i] * size;
        }

        var rho = Math.Sqrt(Math.Max(x2, y2));
        return rho <= 0 ? double.NegativeInfinity : Math.Log2(rho);
    }

    /// <summary>
    /// Samples the view at normalized coordinates (u, v, w for a 3D texture; s, t on a face for a cube) with a level of
    /// detail; <paramref name="compare"/> is the reference of a depth comparison.
    /// </summary>
    public void Sample(GpuSamplerDescriptor sampler, double u, double v, double w, int layer, double lod, ReadOnlySpan<int> offset, double? compare, Span<double> result)
    {
        lod = Math.Clamp(double.IsNaN(lod) ? 0 : lod, sampler.LodMinClamp, sampler.LodMaxClamp);
        var magnify = lod <= 0;
        var filter = magnify ? sampler.MagFilter : sampler.MinFilter;
        var maxLevel = (int)MipLevelCount - 1;
        var level = Math.Max(0, lod);
        if (sampler.MipmapFilter == GpuMipmapFilterMode.Linear && !magnify && maxLevel > 0)
        {
            var low = Math.Min((int)Math.Floor(level), maxLevel);
            var high = Math.Min(low + 1, maxLevel);
            var fraction = level - Math.Floor(level);
            Span<double> second = stackalloc double[4];
            SampleLevel(sampler, filter, u, v, w, layer, low, offset, compare, result);
            if (fraction > 0 && high != low)
            {
                SampleLevel(sampler, filter, u, v, w, layer, high, offset, compare, second);
                for (var i = 0; i < 4; i++)
                {
                    result[i] += (second[i] - result[i]) * fraction;
                }
            }

            return;
        }

        // The nearest level: d <= 0.5 is the level 0 (https://registry.khronos.org/vulkan/specs/latest/html/vkspec.html#textures-level-of-detail-operation)
        var nearest = level <= 0.5 ? 0 : (int)Math.Ceiling(level + 0.5) - 1;
        SampleLevel(sampler, filter, u, v, w, layer, Math.Min(nearest, maxLevel), offset, compare, result);
    }

    private void SampleLevel(GpuSamplerDescriptor sampler, GpuFilterMode filter, double u, double v, double w, int layer, int level, ReadOnlySpan<int> offset, double? compare, Span<double> result)
    {
        var (width, height, depth) = GetSize(level);
        var is3D = Dimension == GpuTextureViewDimension.ThreeD;
        var is1D = Dimension == GpuTextureViewDimension.OneD;
        var cube = IsCube;
        var modeU = cube ? GpuAddressMode.ClampToEdge : sampler.AddressModeU;
        var modeV = cube ? GpuAddressMode.ClampToEdge : sampler.AddressModeV;
        var modeW = sampler.AddressModeW;
        var offsetX = offset.Length > 0 ? offset[0] : 0;
        var offsetY = offset.Length > 1 ? offset[1] : 0;
        var offsetZ = offset.Length > 2 ? offset[2] : 0;
        Span<double> texel = stackalloc double[4];
        result[..4].Clear();
        if (filter == GpuFilterMode.Nearest)
        {
            var x = Address((int)Math.Floor(u * width) + offsetX, width, modeU);
            var y = is1D ? 0 : Address((int)Math.Floor(v * height) + offsetY, height, modeV);
            var z = is3D ? Address((int)Math.Floor(w * depth) + offsetZ, depth, modeW) : layer;
            ReadFiltered(x, y, z, level, compare, sampler.Compare, result);
            return;
        }

        var fx = (u * width) - 0.5 + offsetX;
        var fy = (v * height) - 0.5 + offsetY;
        var fz = (w * depth) - 0.5 + offsetZ;
        var x0 = (int)Math.Floor(fx);
        var y0 = (int)Math.Floor(fy);
        var z0 = (int)Math.Floor(fz);
        var ax = fx - x0;
        var ay = is1D ? 0 : fy - y0;
        var az = is3D ? fz - z0 : 0;
        for (var corner = 0; corner < (is3D ? 8 : is1D ? 2 : 4); corner++)
        {
            var dx = corner & 1;
            var dy = (corner >> 1) & 1;
            var dz = (corner >> 2) & 1;
            var weight = (dx == 0 ? 1 - ax : ax) * (dy == 0 ? 1 - ay : ay) * (dz == 0 ? 1 - az : az);
            if (weight == 0)
                continue;

            var (x, y, z) = cube
                ? WrapCube(x0 + dx, y0 + dy, layer, width)
                : (Address(x0 + dx, width, modeU), is1D ? 0 : Address(y0 + dy, height, modeV), is3D ? Address(z0 + dz, depth, modeW) : layer);
            ReadFiltered(x, y, z, level, compare, sampler.Compare, texel);
            for (var i = 0; i < 4; i++)
            {
                result[i] += texel[i] * weight;
            }
        }
    }

    /// <summary>
    /// Reads a texel, or the result of the depth comparison of a texel (https://gpuweb.github.io/gpuweb/#comparison-sampler):
    /// the swizzle of the view applies to the result of the comparison, (result, 0, 0, 1).
    /// </summary>
    private void ReadFiltered(int x, int y, int slice, int level, double? reference, GpuCompareFunction? function, Span<double> value)
    {
        if (reference is not { } r || function is not { } compare)
        {
            ReadTexel(x, y, slice, level, 0, value);
            return;
        }

        ReadUnswizzledTexel(x, y, slice, level, 0, value);
        value[0] = Compare(compare, r, value[0]) ? 1.0 : 0.0;
        value[1] = 0;
        value[2] = 0;
        value[3] = 1;
        ApplySwizzle(value);
    }

    /// <summary>The four texels of the bilinear footprint of level 0 (https://gpuweb.github.io/gpuweb/wgsl/#texturegather): (umin, vmax), (umax, vmax), (umax, vmin), (umin, vmin).</summary>
    public void Gather(GpuSamplerDescriptor sampler, double u, double v, int layer, ReadOnlySpan<int> offset, int component, double? compare, Span<double> result)
    {
        var (width, height, _) = GetSize(0);
        var cube = IsCube;
        var x0 = (int)Math.Floor((u * width) - 0.5) + (offset.Length > 0 ? offset[0] : 0);
        var y0 = (int)Math.Floor((v * height) - 0.5) + (offset.Length > 1 ? offset[1] : 0);
        Span<double> texel = stackalloc double[4];
        ReadOnlySpan<(int X, int Y)> corners = [(0, 1), (1, 1), (1, 0), (0, 0)];
        for (var i = 0; i < 4; i++)
        {
            var (x, y, z) = cube
                ? WrapCube(x0 + corners[i].X, y0 + corners[i].Y, layer, width)
                : (Address(x0 + corners[i].X, width, sampler.AddressModeU), Address(y0 + corners[i].Y, height, sampler.AddressModeV), layer);
            ReadFiltered(x, y, z, 0, compare, compare is null ? null : sampler.Compare, texel);
            result[i] = texel[component];
        }
    }

    /// <summary>
    /// The texel of a cube face at coordinates that can be outside of the face, in the seamless filtering of the cubes
    /// (https://gpuweb.github.io/gpuweb/#texture-cube): a texel outside of an edge is the texel of the adjacent face in the
    /// direction of its center. Outside of two edges (a corner of the cube, whose texel the specifications leave to the
    /// implementation), the coordinates are clamped to the face.
    /// </summary>
    private static (int X, int Y, int Layer) WrapCube(int x, int y, int layer, int size)
    {
        var outsideX = (uint)x >= (uint)size;
        var outsideY = (uint)y >= (uint)size;
        if (outsideX == outsideY)
            return (Math.Clamp(x, 0, size - 1), Math.Clamp(y, 0, size - 1), layer);

        // The direction of the center of the texel: the inverse of ProjectCube
        var face = layer % 6;
        var sc = (((2.0 * x) + 1) / size) - 1;
        var tc = (((2.0 * y) + 1) / size) - 1;
        var (dx, dy, dz) = face switch
        {
            0 => (1.0, -tc, -sc),
            1 => (-1.0, -tc, sc),
            2 => (sc, 1.0, tc),
            3 => (sc, -1.0, -tc),
            4 => (sc, -tc, 1.0),
            _ => (-sc, -tc, -1.0),
        };

        var (adjacent, s, t) = ProjectCube(dx, dy, dz);
        return (Math.Clamp((int)Math.Floor(s * size), 0, size - 1), Math.Clamp((int)Math.Floor(t * size), 0, size - 1), layer - face + adjacent);
    }

    public static bool Compare(GpuCompareFunction function, double reference, double value) => function switch
    {
        GpuCompareFunction.Never => false,
        GpuCompareFunction.Less => reference < value,
        GpuCompareFunction.Equal => reference == value,
        GpuCompareFunction.LessEqual => reference <= value,
        GpuCompareFunction.Greater => reference > value,
        GpuCompareFunction.NotEqual => reference != value,
        GpuCompareFunction.GreaterEqual => reference >= value,
        _ => true,
    };

    /// <summary>Applies an address mode to a texel coordinate (https://gpuweb.github.io/gpuweb/#enumdef-gpuaddressmode).</summary>
    private static int Address(int coordinate, int size, GpuAddressMode mode)
    {
        switch (mode)
        {
            case GpuAddressMode.Repeat:
            {
                var value = coordinate % size;
                return value < 0 ? value + size : value;
            }

            case GpuAddressMode.MirrorRepeat:
            {
                var period = 2 * size;
                var value = coordinate % period;
                if (value < 0)
                {
                    value += period;
                }

                return value < size ? value : period - 1 - value;
            }

            default:
                return Math.Clamp(coordinate, 0, size - 1);
        }
    }
}
