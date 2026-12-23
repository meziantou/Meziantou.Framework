using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

internal sealed partial class ShaderCompiler
{
    private ShaderValue CompileTextureOrDerivative(WgslBuiltinCallTarget target, WgslCallExpression call)
    {
        var name = target.Function.Name;
        if (!name.StartsWith("texture", StringComparison.Ordinal))
            return CompileDerivative(name, CompileValue(call.Arguments[0]), target.ReturnType!);

        var arguments = call.Arguments.ConvertAll(CompileValue).ToArray();
        var textureIndex = Array.FindIndex(target.ParameterTypes, static type => type is WgslTextureType);
        var textureType = (WgslTextureType)target.ParameterTypes[textureIndex];
        var resultType = target.ReturnType;
        var register = AddResult(resultType?.ComponentCount ?? 1, work: name.StartsWith("textureSample", StringComparison.Ordinal) || name.StartsWith("textureGather", StringComparison.Ordinal) ? SampleWork : TexelWork);
        ShaderStatement body = name switch
        {
            "textureDimensions" => CompileTextureDimensions(arguments, textureIndex, textureType, register),
            "textureNumLayers" or "textureNumLevels" or "textureNumSamples" => CompileTextureQuery(name, arguments[textureIndex], register),
            "textureLoad" => CompileTextureLoad(arguments, target, textureIndex, textureType, register),
            "textureStore" => CompileTextureStore(arguments, target, textureIndex, textureType),
            _ => CompileTextureSample(name, arguments, target, textureIndex, textureType, register),
        };

        return new ShaderValue(register, resultType ?? WgslScalarType.Bool, (execution, mask) =>
        {
            foreach (var argument in arguments)
            {
                argument.Run(execution, mask);
            }

            body(execution, mask);
        });
    }

    private static uint Component(ShaderExecution execution, ShaderValue value, int component, int lane) => execution.Registers[value.Register][(component * execution.Lanes) + lane];

    private static ShaderTexture GetTexture(ShaderExecution execution, ShaderValue texture, int lane) => (ShaderTexture)execution.Resources[Component(execution, texture, 0, lane)]!;

    /// <summary>Reads an integer argument (i32 or u32) as a signed value: a large u32 is out of bounds anyway.</summary>
    private static int ReadInteger(ShaderExecution execution, ShaderValue value, int component, int lane) =>
        value.Type.ScalarType!.Kind == WgslScalarKind.I32 ? (int)Component(execution, value, component, lane) : (int)Math.Min(Component(execution, value, component, lane), int.MaxValue);

    private static double ReadFloat(ShaderExecution execution, ShaderValue value, int component, int lane) => ShaderOperations.ToSingle(Component(execution, value, component, lane));

    private static ShaderStatement CompileTextureDimensions(ShaderValue[] arguments, int textureIndex, WgslTextureType textureType, int register)
    {
        var texture = arguments[textureIndex];
        var level = arguments.Length > textureIndex + 1 ? arguments[textureIndex + 1] : null;
        var count = textureType.Dimension switch
        {
            WgslTextureDimension.D1 => 1,
            WgslTextureDimension.D3 => 3,
            _ => 2,
        };

        return (execution, mask) =>
        {
            var lanes = execution.Lanes;
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var view = GetTexture(execution, texture, lane);
                var mip = level is null ? 0 : Math.Clamp(ReadInteger(execution, level, 0, lane), 0, (int)view.MipLevelCount - 1);
                var (width, height, depth) = view.GetSize(mip);
                result[lane] = (uint)width;
                if (count > 1)
                {
                    result[lanes + lane] = (uint)height;
                }

                if (count > 2)
                {
                    result[(2 * lanes) + lane] = (uint)depth;
                }
            }
        };
    }

    private static ShaderStatement CompileTextureQuery(string name, ShaderValue texture, int register) => (execution, mask) =>
    {
        var result = execution.Registers[register];
        foreach (var lane in ShaderMask.Lanes(mask))
        {
            var view = GetTexture(execution, texture, lane);
            result[lane] = name switch
            {
                "textureNumLayers" => view.IsCube ? view.ArrayLayerCount / 6 : view.ArrayLayerCount,
                "textureNumLevels" => view.MipLevelCount,
                _ => view.SampleCount,
            };
        }
    };

    /// <summary>Writes the 4 components of a texel to a result register (a vec4 of the sampled type, or the first component).</summary>
    private static void WriteTexel(uint[] result, int lanes, int lane, ReadOnlySpan<double> value, WgslType resultType)
    {
        var kind = resultType.ScalarType!.Kind;
        var count = resultType.ComponentCount;
        for (var c = 0; c < count; c++)
        {
            result[(c * lanes) + lane] = kind switch
            {
                WgslScalarKind.I32 => unchecked((uint)(int)value[c]),
                WgslScalarKind.U32 => (uint)value[c],
                _ => ShaderOperations.FromSingle((float)value[c]),
            };
        }
    }

    private static ShaderStatement CompileTextureLoad(ShaderValue[] arguments, WgslBuiltinCallTarget target, int textureIndex, WgslTextureType textureType, int register)
    {
        var texture = arguments[textureIndex];
        var coordinates = arguments[textureIndex + 1];
        var next = textureIndex + 2;
        var arrayIndex = textureType.IsArrayed ? arguments[next++] : null;
        var levelOrSample = arguments.Length > next ? arguments[next] : null;
        var multisampled = textureType.Kind is WgslTextureKind.Multisampled or WgslTextureKind.DepthMultisampled;
        var coordinateCount = coordinates.Type.ComponentCount;
        var resultType = target.ReturnType!;
        return (execution, mask) =>
        {
            var lanes = execution.Lanes;
            var result = execution.Registers[register];
            Span<double> value = stackalloc double[4];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var view = GetTexture(execution, texture, lane);
                var x = ReadInteger(execution, coordinates, 0, lane);
                var y = coordinateCount > 1 ? ReadInteger(execution, coordinates, 1, lane) : 0;
                var slice = coordinateCount > 2 ? ReadInteger(execution, coordinates, 2, lane) : arrayIndex is null ? 0 : ReadInteger(execution, arrayIndex, 0, lane);
                var extra = levelOrSample is null ? 0 : ReadInteger(execution, levelOrSample, 0, lane);
                view.ReadTexel(x, y, slice, multisampled ? 0 : extra, multisampled ? extra : 0, value);
                WriteTexel(result, lanes, lane, value, resultType);
            }
        };
    }

    private static ShaderStatement CompileTextureStore(ShaderValue[] arguments, WgslBuiltinCallTarget target, int textureIndex, WgslTextureType textureType)
    {
        var texture = arguments[textureIndex];
        var coordinates = arguments[textureIndex + 1];
        var next = textureIndex + 2;
        var arrayIndex = textureType.IsArrayed ? arguments[next++] : null;
        var value = arguments[next];
        var kind = target.ParameterTypes[next].ScalarType!.Kind;
        var coordinateCount = coordinates.Type.ComponentCount;
        return (execution, mask) =>
        {
            Span<double> texel = stackalloc double[4];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                // The helper invocations have no side effect
                if (ShaderMask.Contains(execution.Helpers, lane))
                    continue;

                var view = GetTexture(execution, texture, lane);
                var x = ReadInteger(execution, coordinates, 0, lane);
                var y = coordinateCount > 1 ? ReadInteger(execution, coordinates, 1, lane) : 0;
                var slice = coordinateCount > 2 ? ReadInteger(execution, coordinates, 2, lane) : arrayIndex is null ? 0 : ReadInteger(execution, arrayIndex, 0, lane);
                for (var c = 0; c < 4; c++)
                {
                    texel[c] = ShaderOperations.ToDouble(Component(execution, value, c, lane), kind);
                }

                view.WriteTexel(x, y, slice, texel);
            }
        };
    }

    private static ShaderStatement CompileTextureSample(string name, ShaderValue[] arguments, WgslBuiltinCallTarget target, int textureIndex, WgslTextureType textureType, int register)
    {
        var texture = arguments[textureIndex];
        var sampler = arguments[textureIndex + 1];
        var coordinates = arguments[textureIndex + 2];
        var next = textureIndex + 3;
        var arrayIndex = textureType.IsArrayed ? arguments[next++] : null;
        ShaderValue? bias = null, level = null, ddx = null, ddy = null, reference = null;
        switch (name)
        {
            case "textureSampleBias":
                bias = arguments[next];
                break;
            case "textureSampleLevel":
                level = arguments[next];
                break;
            case "textureSampleGrad":
                ddx = arguments[next];
                ddy = arguments[next + 1];
                break;
            case "textureSampleCompare" or "textureSampleCompareLevel" or "textureGatherCompare":
                reference = arguments[next];
                break;
        }

        var offset = target.OffsetIndex >= 0 ? arguments[target.OffsetIndex] : null;
        var gather = name.StartsWith("textureGather", StringComparison.Ordinal);
        var component = textureIndex > 0 ? arguments[0] : null;
        var implicitLod = name is "textureSample" or "textureSampleBias" or "textureSampleCompare";
        var clampToEdge = name == "textureSampleBaseClampToEdge";
        var dimensions = textureType.Dimension switch
        {
            WgslTextureDimension.D1 => 1,
            WgslTextureDimension.D3 or WgslTextureDimension.Cube or WgslTextureDimension.CubeArray => 3,
            _ => 2,
        };

        var cube = textureType.Dimension is WgslTextureDimension.Cube or WgslTextureDimension.CubeArray;
        var resultType = target.ReturnType!;
        return (execution, mask) =>
        {
            var lanes = execution.Lanes;
            var result = execution.Registers[register];
            Span<double> value = stackalloc double[4];
            Span<double> coordinate = stackalloc double[3];
            Span<double> dx = stackalloc double[3];
            Span<double> dy = stackalloc double[3];
            Span<double> tap = stackalloc double[4];
            Span<int> offsets = stackalloc int[3];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var view = GetTexture(execution, texture, lane);
                var anisotropy = default(Anisotropy);
                var descriptor = ((ShaderSampler)execution.Resources[Component(execution, sampler, 0, lane)]!).Descriptor;
                for (var i = 0; i < dimensions; i++)
                {
                    coordinate[i] = ReadFloat(execution, coordinates, i, lane);
                }

                var offsetCount = offset?.Type.ComponentCount ?? 0;
                for (var i = 0; i < offsetCount; i++)
                {
                    offsets[i] = (int)Component(execution, offset!, i, lane);
                }

                var layer = arrayIndex is null ? 0 : Math.Clamp(ReadInteger(execution, arrayIndex, 0, lane), 0, (int)(view.IsCube ? (view.ArrayLayerCount / 6) - 1 : view.ArrayLayerCount - 1));
                double? compare = reference is null ? null : ReadFloat(execution, reference, 0, lane);
                var (u, v, w) = (coordinate[0], dimensions > 1 ? coordinate[1] : 0, dimensions > 2 ? coordinate[2] : 0);
                if (cube)
                {
                    var (face, s, t) = ShaderTexture.ProjectCube(u, v, w);
                    (u, v, w) = (s, t, 0);
                    layer = (layer * 6) + face;
                }

                if (clampToEdge)
                {
                    var (width, height, _) = view.GetSize(0);
                    u = Math.Clamp(u, 0.5 / width, 1 - (0.5 / width));
                    v = Math.Clamp(v, 0.5 / height, 1 - (0.5 / height));
                }

                if (gather)
                {
                    var channel = component is null ? 0 : (int)Component(execution, component, 0, lane);
                    view.Gather(descriptor, u, v, layer, offsets[..offsetCount], channel, compare, value);
                    WriteTexel(result, lanes, lane, value, resultType);
                    continue;
                }

                double lod = 0;
                if (level is not null)
                {
                    lod = level.Type.ScalarType!.Kind is WgslScalarKind.F32 ? ReadFloat(execution, level, 0, lane) : ReadInteger(execution, level, 0, lane);
                }
                else if (ddx is not null && ddy is not null)
                {
                    for (var i = 0; i < dimensions; i++)
                    {
                        dx[i] = ReadFloat(execution, ddx, i, lane);
                        dy[i] = ReadFloat(execution, ddy, i, lane);
                    }

                    lod = ComputeLod(view, coordinate, dx, dy, dimensions, cube, descriptor.MaxAnisotropy, out anisotropy);
                }
                else if (implicitLod && execution.IsQuad)
                {
                    // The derivatives of the coordinates in the quad (coarse: the differences with the first pixel)
                    var first = lane & ~3;
                    for (var i = 0; i < dimensions; i++)
                    {
                        var origin = ReadFloat(execution, coordinates, i, first);
                        dx[i] = ReadFloat(execution, coordinates, i, first + 1) - origin;
                        dy[i] = ReadFloat(execution, coordinates, i, first + 2) - origin;
                    }

                    lod = ComputeLod(view, coordinate, dx, dy, dimensions, cube, descriptor.MaxAnisotropy, out anisotropy);
                }

                if (bias is not null)
                {
                    // The bias is clamped to [-16.0, 15.99] (https://gpuweb.github.io/gpuweb/wgsl/#texturesamplebias)
                    lod += Math.Clamp(ReadFloat(execution, bias, 0, lane), -16.0, 15.99);
                }

                if (anisotropy.Taps > 1)
                {
                    // Anisotropic filtering: the average of samples along the major axis of the footprint
                    value.Clear();
                    for (var i = 0; i < anisotropy.Taps; i++)
                    {
                        var position = ((i + 0.5) / anisotropy.Taps) - 0.5;
                        view.Sample(descriptor, u + (anisotropy.AxisU * position), v + (anisotropy.AxisV * position), w, layer, lod, offsets[..offsetCount], compare, tap);
                        for (var c = 0; c < 4; c++)
                        {
                            value[c] += tap[c] / anisotropy.Taps;
                        }
                    }
                }
                else
                {
                    view.Sample(descriptor, u, v, w, layer, lod, offsets[..offsetCount], compare, value);
                }

                WriteTexel(result, lanes, lane, value, resultType);
            }
        };
    }

    private const int MaxAnisotropy = 16;

    /// <summary>The samples of an anisotropic filtering: their number, and the major axis of the footprint in normalized coordinates.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Anisotropy(int Taps, double AxisU, double AxisV);

    /// <summary>The level of detail of derivatives; for a cube, the derivatives of the coordinates on the face of the direction.</summary>
    private static double ComputeLod(ShaderTexture view, ReadOnlySpan<double> coordinate, Span<double> dx, Span<double> dy, int dimensions, bool cube, ushort maxAnisotropy, out Anisotropy anisotropy)
    {
        anisotropy = default;
        if (!cube && dimensions == 2 && maxAnisotropy > 1)
        {
            // The level of detail of the minor axis of the footprint, up to maxAnisotropy samples along its major axis
            // (as EXT_texture_filter_anisotropic): a sampler with maxAnisotropy > 1 filters linearly. The value is clamped to 16,
            // the maximum of the GPUs (https://gpuweb.github.io/gpuweb/#dom-gpusamplerdescriptor-maxanisotropy)
            var (width, height, _) = view.GetSize(0);
            var lengthX = double.Hypot(dx[0] * width, dx[1] * height);
            var lengthY = double.Hypot(dy[0] * width, dy[1] * height);
            var major = Math.Max(lengthX, lengthY);
            var minor = Math.Min(lengthX, lengthY);
            if (minor > 0 && major > minor)
            {
                var taps = (int)Math.Min(Math.Ceiling(major / minor), Math.Min((int)maxAnisotropy, MaxAnisotropy));
                anisotropy = lengthX >= lengthY ? new Anisotropy(taps, dx[0], dx[1]) : new Anisotropy(taps, dy[0], dy[1]);
                return Math.Log2(major / taps);
            }
        }

        if (!cube)
            return view.ComputeLod(dx, dy, dimensions);

        var (face, s, t) = ShaderTexture.ProjectCube(coordinate[0], coordinate[1], coordinate[2]);
        var (faceX, sx, tx) = ShaderTexture.ProjectCube(coordinate[0] + dx[0], coordinate[1] + dx[1], coordinate[2] + dx[2]);
        var (faceY, sy, ty) = ShaderTexture.ProjectCube(coordinate[0] + dy[0], coordinate[1] + dy[1], coordinate[2] + dy[2]);
        Span<double> faceDx = [faceX == face ? sx - s : 0, faceX == face ? tx - t : 0];
        Span<double> faceDy = [faceY == face ? sy - s : 0, faceY == face ? ty - t : 0];
        return view.ComputeLod(faceDx, faceDy, 2);
    }

    /// <summary>
    /// The derivatives (https://gpuweb.github.io/gpuweb/wgsl/#derivative-builtin-functions): the differences of the values of
    /// the pixels of the quad, fine (by row and column) or coarse (with the first pixel). Outside of a fragment shader, zero.
    /// </summary>
    private ShaderValue CompileDerivative(string name, ShaderValue value, WgslType resultType)
    {
        var count = resultType.ComponentCount;
        var isX = name.StartsWith("dpdx", StringComparison.Ordinal);
        var isWidth = name.StartsWith("fwidth", StringComparison.Ordinal);
        var coarse = name.EndsWith("Coarse", StringComparison.Ordinal);
        var register = AddResult(count, work: 2);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            value.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[value.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                for (var c = 0; c < count; c++)
                {
                    var offset = c * lanes;
                    if (!execution.IsQuad)
                    {
                        result[offset + lane] = 0;
                        continue;
                    }

                    var first = lane & ~3;
                    var position = lane & 3;

                    // Fine: the row (for x) or the column (for y) of the pixel; coarse: the first row or column
                    var row = coarse ? first : first + (position & 2);
                    var column = coarse ? first : first + (position & 1);
                    var derivativeX = ShaderOperations.ToSingle(source[offset + row + 1]) - ShaderOperations.ToSingle(source[offset + row]);
                    var derivativeY = ShaderOperations.ToSingle(source[offset + column + 2]) - ShaderOperations.ToSingle(source[offset + column]);
                    var derivative = isWidth ? Math.Abs(derivativeX) + Math.Abs(derivativeY) : isX ? derivativeX : derivativeY;
                    result[offset + lane] = ShaderOperations.FromSingle(derivative);
                }
            }
        });
    }
}
