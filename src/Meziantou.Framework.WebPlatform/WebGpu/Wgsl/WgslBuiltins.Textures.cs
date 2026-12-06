namespace Meziantou.Framework.WebPlatform.Wgsl;

internal static partial class WgslBuiltins
{
    // ---- Atomics (https://gpuweb.github.io/gpuweb/wgsl/#atomic-builtin-functions)

    private static void AddAtomicFunctions(Dictionary<string, WgslBuiltinFunction> functions)
    {
        functions.Add("atomicLoad", new WgslBuiltinFunction { Name = "atomicLoad", Stages = FragmentAndCompute, IsCallStatementAllowed = true, Resolver = (_, _, types) => ResolveAtomic("atomicLoad", types, valueCount: 0, hasResult: true) });
        functions.Add("atomicStore", new WgslBuiltinFunction { Name = "atomicStore", Stages = FragmentAndCompute, Resolver = (_, _, types) => ResolveAtomic("atomicStore", types, valueCount: 1, hasResult: false) });
        foreach (var name in new[] { "atomicAdd", "atomicSub", "atomicMax", "atomicMin", "atomicAnd", "atomicOr", "atomicXor", "atomicExchange" })
        {
            functions.Add(name, new WgslBuiltinFunction { Name = name, Stages = FragmentAndCompute, IsCallStatementAllowed = true, Resolver = (_, _, types) => ResolveAtomic(name, types, valueCount: 1, hasResult: true) });
        }

        // atomic_vec2u_min_max (https://gpuweb.github.io/gpuweb/wgsl/#atomic-store-min-max)
        foreach (var name in new[] { "atomicStoreMin", "atomicStoreMax" })
        {
            functions.Add(name, new WgslBuiltinFunction { Name = name, Stages = FragmentAndCompute, Extension = "atomic_vec2u_min_max", Resolver = (_, _, types) => ResolveAtomicVec2u(name, types) });
        }

        functions.Add("atomicCompareExchangeWeak", new WgslBuiltinFunction
        {
            Name = "atomicCompareExchangeWeak",
            Stages = FragmentAndCompute,
            IsCallStatementAllowed = true,
            Resolver = (_, _, types) =>
            {
                var resolution = ResolveAtomic("atomicCompareExchangeWeak", types, valueCount: 2, hasResult: true);
                if (resolution.Target is not { } target)
                    return resolution;

                return Ok(target.ParameterTypes, AtomicCompareExchangeResult((WgslScalarType)target.ReturnType!));
            },
        });
    }

    private static WgslBuiltinResolution ResolveAtomic(string name, WgslType[] types, int valueCount, bool hasResult)
    {
        if (types.Length != valueCount + 1
            || types[0] is not WgslPointerType { AddressSpace: WgslAddressSpace.Storage or WgslAddressSpace.Workgroup, AccessMode: WgslAccessMode.ReadWrite, StoreType: WgslAtomicType { IsVector: false } atomic } pointer)
        {
            return Error($"no matching overload for {name}({WgslNames.FormatTypes(types)})");
        }

        var parameters = new WgslType[types.Length];
        parameters[0] = pointer;
        for (var i = 1; i < types.Length; i++)
        {
            if (WgslConversions.Rank(types[i], atomic.Element) == int.MaxValue)
                return Error($"no matching overload for {name}({WgslNames.FormatTypes(types)})");

            parameters[i] = atomic.Element;
        }

        return Ok(parameters, hasResult ? atomic.Element : null);
    }

    private static WgslBuiltinResolution ResolveAtomicVec2u(string name, WgslType[] types)
    {
        if (types is not [WgslPointerType { AddressSpace: WgslAddressSpace.Storage, AccessMode: WgslAccessMode.ReadWrite, StoreType: WgslAtomicType { IsVector: true } atomic } pointer, var value]
            || WgslConversions.Rank(value, atomic.ValueType) == int.MaxValue)
        {
            return Error($"no matching overload for {name}({WgslNames.FormatTypes(types)})");
        }

        return Ok([pointer, atomic.ValueType], null);
    }

    // ---- Textures (https://gpuweb.github.io/gpuweb/wgsl/#texture-builtin-functions)

    private static void AddTextureFunctions(Dictionary<string, WgslBuiltinFunction> functions)
    {
        void Add(string name, Func<string, WgslType[], WgslBuiltinResolution?> resolver, WgslShaderStage[]? stages = null)
        {
            functions.Add(name, new WgslBuiltinFunction
            {
                Name = name,
                Stages = stages,
                Resolver = (_, _, types) => resolver(name, types) ?? Error($"no matching overload for {name}({WgslNames.FormatTypes(types)})"),
            });
        }

        Add("textureDimensions", ResolveTextureDimensions);
        Add("textureGather", ResolveTextureGather);
        Add("textureGatherCompare", (_, types) => ResolveSampleCompare(types, gather: true));
        Add("textureLoad", ResolveTextureLoad);
        Add("textureNumLayers", (_, types) => types is [WgslTextureType { IsArrayed: true } or WgslTextureType { Kind: WgslTextureKind.Storage, Dimension: WgslTextureDimension.D2Array }] ? Ok(types, WgslScalarType.U32) : null);
        Add("textureNumLevels", (_, types) => types is [WgslTextureType { Kind: WgslTextureKind.Sampled or WgslTextureKind.Depth }] ? Ok(types, WgslScalarType.U32) : null);
        Add("textureNumSamples", (_, types) => types is [WgslTextureType { Kind: WgslTextureKind.Multisampled or WgslTextureKind.DepthMultisampled }] ? Ok(types, WgslScalarType.U32) : null);
        Add("textureSample", (_, types) => ResolveSample(types, SampleKind.Implicit), FragmentOnly);
        Add("textureSampleBias", (_, types) => ResolveSample(types, SampleKind.Bias), FragmentOnly);
        Add("textureSampleCompare", (_, types) => ResolveSampleCompare(types, gather: false), FragmentOnly);
        Add("textureSampleCompareLevel", (_, types) => ResolveSampleCompare(types, gather: false));
        Add("textureSampleGrad", (_, types) => ResolveSample(types, SampleKind.Grad));
        Add("textureSampleLevel", (_, types) => ResolveSample(types, SampleKind.Level));
        Add("textureSampleBaseClampToEdge", (_, types) => types is [WgslTextureType { Kind: WgslTextureKind.External } or WgslTextureType { Kind: WgslTextureKind.Sampled, Dimension: WgslTextureDimension.D2, SampledType.Kind: WgslScalarKind.F32 }, WgslSamplerType { IsComparison: false }, _]
            ? new TextureArguments(types).Next().Next().Float(2).Finish(Vec4(WgslScalarType.F32))
            : null);
        Add("textureStore", ResolveTextureStore);
    }

    private enum SampleKind
    {
        Implicit,
        Bias,
        Level,
        Grad,
    }

    private static WgslVectorType Vec4(WgslScalarType element) => new(4, element);

    private static bool SupportsOffset(WgslTextureType texture) => texture.Dimension is WgslTextureDimension.D2 or WgslTextureDimension.D2Array or WgslTextureDimension.D3;

    private static WgslBuiltinResolution? ResolveTextureDimensions(string name, WgslType[] types)
    {
        if (types.Length is < 1 or > 2 || types[0] is not WgslTextureType texture)
            return null;

        var result = texture.Dimension switch
        {
            WgslTextureDimension.D1 => (WgslType)WgslScalarType.U32,
            WgslTextureDimension.D3 => new WgslVectorType(3, WgslScalarType.U32),
            _ => new WgslVectorType(2, WgslScalarType.U32),
        };

        if (types.Length == 1)
            return Ok(types, result);

        if (texture.Kind is not (WgslTextureKind.Sampled or WgslTextureKind.Depth))
            return null;

        return new TextureArguments(types).Next().Integer(0).Finish(result);
    }

    private static WgslBuiltinResolution? ResolveTextureGather(string name, WgslType[] types)
    {
        var arguments = new TextureArguments(types);
        WgslTextureType? texture;
        WgslType result;
        if (types.Length > 0 && types[0] is WgslTextureType { Kind: WgslTextureKind.Depth } depth)
        {
            texture = depth;
            result = Vec4(WgslScalarType.F32);
        }
        else
        {
            arguments.Integer(0);
            texture = types.Length > 1 ? types[1] as WgslTextureType : null;
            if (texture is not { Kind: WgslTextureKind.Sampled, Dimension: not (WgslTextureDimension.D1 or WgslTextureDimension.D3) })
                return null;

            result = Vec4(texture.SampledType!);
        }

        if (texture is null || texture.Dimension is WgslTextureDimension.D1 or WgslTextureDimension.D3)
            return null;

        arguments.Next().Sampler(comparison: false).Float(texture.CoordinateCount);
        if (texture.IsArrayed)
        {
            arguments.Integer(0);
        }

        var offsetIndex = -1;
        if (arguments.Remaining == 1 && SupportsOffset(texture))
        {
            offsetIndex = arguments.Index;
            arguments.SignedInt(texture.CoordinateCount);
        }

        return arguments.Finish(result, offsetIndex);
    }

    private static WgslBuiltinResolution? ResolveSampleCompare(WgslType[] types, bool gather)
    {
        if (types.Length == 0 || types[0] is not WgslTextureType { Kind: WgslTextureKind.Depth } texture)
            return null;

        var arguments = new TextureArguments(types).Next().Sampler(comparison: true).Float(texture.CoordinateCount);
        if (texture.IsArrayed)
        {
            arguments.Integer(0);
        }

        arguments.Float(0);
        var offsetIndex = -1;
        if (arguments.Remaining == 1 && SupportsOffset(texture))
        {
            offsetIndex = arguments.Index;
            arguments.SignedInt(texture.CoordinateCount);
        }

        return arguments.Finish(gather ? Vec4(WgslScalarType.F32) : WgslScalarType.F32, offsetIndex);
    }

    private static WgslBuiltinResolution? ResolveSample(WgslType[] types, SampleKind kind)
    {
        if (types.Length == 0 || types[0] is not WgslTextureType texture)
            return null;

        var isDepth = texture.Kind == WgslTextureKind.Depth;
        if (!isDepth && texture is not { Kind: WgslTextureKind.Sampled, SampledType.Kind: WgslScalarKind.F32 })
            return null;

        // 1D textures only have textureSample and textureSampleLevel; depth textures have no bias and no gradient variants
        if (texture.Dimension == WgslTextureDimension.D1 && kind is SampleKind.Bias or SampleKind.Grad)
            return null;

        if (isDepth && kind is SampleKind.Bias or SampleKind.Grad)
            return null;

        var arguments = new TextureArguments(types).Next().Sampler(comparison: false).Float(texture.CoordinateCount);
        if (texture.IsArrayed)
        {
            arguments.Integer(0);
        }

        switch (kind)
        {
            case SampleKind.Bias:
                arguments.Float(0);
                break;
            case SampleKind.Level when isDepth:
                arguments.Integer(0);
                break;
            case SampleKind.Level:
                arguments.Float(0);
                break;
            case SampleKind.Grad:
                arguments.Float(texture.CoordinateCount).Float(texture.CoordinateCount);
                break;
        }

        var offsetIndex = -1;
        if (arguments.Remaining == 1 && SupportsOffset(texture))
        {
            offsetIndex = arguments.Index;
            arguments.SignedInt(texture.CoordinateCount);
        }

        return arguments.Finish(isDepth ? WgslScalarType.F32 : Vec4(WgslScalarType.F32), offsetIndex);
    }

    private static WgslBuiltinResolution? ResolveTextureLoad(string name, WgslType[] types)
    {
        // There is no textureLoad() overload for the cube textures
        if (types.Length == 0 || types[0] is not WgslTextureType texture || texture.Dimension is WgslTextureDimension.Cube or WgslTextureDimension.CubeArray)
            return null;

        var arguments = new TextureArguments(types).Next();
        WgslType result;
        switch (texture.Kind)
        {
            case WgslTextureKind.Sampled:
                arguments.Integer(texture.CoordinateCount);
                if (texture.IsArrayed)
                {
                    arguments.Integer(0);
                }

                arguments.Integer(0);
                result = Vec4(texture.SampledType!);
                break;
            case WgslTextureKind.Depth:
                arguments.Integer(2);
                if (texture.IsArrayed)
                {
                    arguments.Integer(0);
                }

                arguments.Integer(0);
                result = WgslScalarType.F32;
                break;
            case WgslTextureKind.Multisampled or WgslTextureKind.DepthMultisampled:
                arguments.Integer(2).Integer(0);
                result = texture.Kind == WgslTextureKind.Multisampled ? Vec4(texture.SampledType!) : WgslScalarType.F32;
                break;
            case WgslTextureKind.External:
                arguments.Integer(2);
                result = Vec4(WgslScalarType.F32);
                break;
            case WgslTextureKind.Storage when texture.Access != WgslAccessMode.Write:
                arguments.Integer(texture.CoordinateCount);
                if (texture.IsArrayed)
                {
                    arguments.Integer(0);
                }

                result = Vec4(WgslNames.GetTexelChannelType(texture.TexelFormat!));
                break;
            default:
                return null;
        }

        return arguments.Finish(result);
    }

    private static WgslBuiltinResolution? ResolveTextureStore(string name, WgslType[] types)
    {
        if (types.Length == 0 || types[0] is not WgslTextureType { Kind: WgslTextureKind.Storage, Access: not WgslAccessMode.Read } texture)
            return null;

        var arguments = new TextureArguments(types).Next().Integer(texture.CoordinateCount);
        if (texture.IsArrayed)
        {
            arguments.Integer(0);
        }

        arguments.Exact(Vec4(WgslNames.GetTexelChannelType(texture.TexelFormat!)));
        return arguments.Finish(result: null);
    }

    /// <summary>Matches the arguments of a texture function, one parameter after the other.</summary>
    private sealed class TextureArguments(WgslType[] types)
    {
        private readonly List<WgslType> _parameters = [];
        private bool _valid = true;

        public int Index => _parameters.Count;

        public int Remaining => types.Length - _parameters.Count;

        private WgslType? Current => _valid && Index < types.Length ? types[Index] : null;

        /// <summary>Takes the argument as is (a texture).</summary>
        public TextureArguments Next() => Take(Current);

        public TextureArguments Sampler(bool comparison) => Take(Current is WgslSamplerType sampler && sampler.IsComparison == comparison ? sampler : null);

        /// <summary>A f32 scalar (size 0 or 1, the coordinates of a 1D texture) or a vecN&lt;f32&gt;.</summary>
        public TextureArguments Float(int size) => Exact(size <= 1 ? WgslScalarType.F32 : new WgslVectorType(size, WgslScalarType.F32));

        /// <summary>A i32 or u32 scalar (size 0 or 1, the coordinates of a 1D texture) or vector; an abstract integer is a i32.</summary>
        public TextureArguments Integer(int size)
        {
            var current = Current;
            var element = current?.ScalarType;
            var shapeMatches = size <= 1 ? current is WgslScalarType : current is WgslVectorType vector && vector.Size == size;
            if (!shapeMatches || element is null)
                return Take(null);

            var parameterElement = element.Kind switch
            {
                WgslScalarKind.I32 or WgslScalarKind.AbstractInt => WgslScalarType.I32,
                WgslScalarKind.U32 => WgslScalarType.U32,
                _ => null,
            };

            if (parameterElement is null)
                return Take(null);

            return Take(size <= 1 ? parameterElement : new WgslVectorType(size, parameterElement));
        }

        /// <summary>A i32 scalar or vecN&lt;i32&gt; (an offset).</summary>
        public TextureArguments SignedInt(int size) => Exact(size <= 1 ? WgslScalarType.I32 : new WgslVectorType(size, WgslScalarType.I32));

        /// <summary>An argument that converts to a given type.</summary>
        public TextureArguments Exact(WgslType type) => Take(Current is { } current && WgslConversions.Rank(current, type) != int.MaxValue ? type : null);

        private TextureArguments Take(WgslType? parameter)
        {
            if (parameter is null)
            {
                _valid = false;
            }
            else
            {
                _parameters.Add(parameter);
            }

            return this;
        }

        public WgslBuiltinResolution? Finish(WgslType? result, int offsetIndex = -1)
        {
            if (!_valid || _parameters.Count != types.Length)
                return null;

            return OkWithOffset([.. _parameters], result, offsetIndex);
        }
    }
}
