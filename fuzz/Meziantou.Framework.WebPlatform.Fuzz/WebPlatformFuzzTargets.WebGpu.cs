using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.WebGpu;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of WebGPU: the WGSL compiler and the shader interpreter, the decoders of the compressed texture blocks (BC and
/// ETC2/EAC), and the codecs of the uncompressed texel formats.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    // The interpreter runs the compute entry points whose memories are small, with a budget of statements
    private const int WgslMaxMemoryBytes = 64 * 1024;

    private static string[] WgslTokens =>
    [
        "enable f16;\n", "enable clip_distances;\n", "enable dual_source_blending;\n", "enable primitive_index;\n", "requires ", "diagnostic(off, derivative_uniformity);\n",
        "@diagnostic(warning, derivative_uniformity) ", "fn ", "main", "-> ", "return", "let ", "var ", "const ", "override ", "struct ", "alias ", "const_assert ",
        "var<private> ", "var<workgroup> ", "var<uniform> ", "var<storage, read_write> ", "var<storage, read> ", "var<immediate> ", "ptr<immediate, u32>", "@group(0) @binding(0) ", "@group(0) @binding(1) ",
        "@compute @workgroup_size(4) ", "@vertex ", "@fragment ", "@builtin(position) ", "@builtin(global_invocation_id) ", "@builtin(local_invocation_index) ",
        "@builtin(vertex_index) ", "@builtin(front_facing) ", "@builtin(frag_depth) ", "@location(0) ", "@blend_src(0) ", "@blend_src(1) ", "@interpolate(flat) ", "@id(1) ", "@align(16) ", "@size(8) ",
        "@must_use ", "i32", "u32", "f32", "f16", "bool", "vec2f", "vec3<f32>", "vec4u", "vec2i", "mat2x2f", "mat4x4<f32>", "array<u32, 4>", "array<f32>", "atomic<u32>",
        "ptr<function, i32>", "texture_2d<f32>", "texture_storage_2d<rgba8unorm, write>", "texture_depth_2d", "sampler", "sampler_comparison", "if ", "else ", "switch ",
        "case 1: ", "default: ", "loop ", "continuing ", "break if ", "for (var i = 0; i < 4; i++) ", "while ", "break;", "continue;", "discard;", "workgroupBarrier();",
        "storageBarrier();", "atomicAdd(&", "arrayLength(&", "select(", "dot(", "normalize(", "clamp(", "sqrt(", "pow(", "bitcast<u32>(", "bitcast<vec4<f16>>(", "ldexp(", "textureSample(",
        "textureLoad(", "textureStore(", "textureDimensions(", "dpdx(", "fwidth(", "pack4x8unorm(", "countOneBits(", "{", "}", "(", ")", "[", "]", "<", ">", ";", ":",
        ",", ".", "=", "+=", "++", "--", "+", "-", "*", "/", "%", "&", "|", "^", "~", "!", "&&", "||", "<<", ">>", "==", "!=", "<=", ">=", "->", "&", "0", "1", "1u", "2i",
        "1.5", "0.5f", "1h", "0x7fffffff", "4294967295u", "1e38", "true", "false", "enable atomic_vec2u_min_max;\n", "atomic<vec2u>", "atomicStoreMin(&",
        "atomicStoreMax(&", "buffer", "buffer<64>", "bufferView<u32>(&", "bufferArrayView<array<u32>>(&", "bufferLength(&", "@builtin(global_invocation_index) ",
        "@builtin(workgroup_index) ", "@builtin(frag_depth, less) ", ".zx = ", "enable subgroups;\n", "enable subgroup_size_control;\n", "@subgroup_size(4) ",
        "diagnostic(off, subgroup_uniformity);\n", "@builtin(subgroup_invocation_id) ", "@builtin(subgroup_size) ", "@builtin(subgroup_id) ", "@builtin(num_subgroups) ",
        "subgroupAdd(", "subgroupExclusiveAdd(", "subgroupInclusiveMul(", "subgroupBallot(", "subgroupElect()", "subgroupBroadcast(", "subgroupBroadcastFirst(",
        "subgroupShuffle(", "subgroupShuffleXor(", "subgroupShuffleUp(", "subgroupShuffleDown(", "subgroupMin(", "subgroupAll(", "subgroupAnd(", "quadBroadcast(",
        "quadSwapX(", "quadSwapDiagonal(",
    ];

    [FuzzTarget("webplatform-wgsl")]
    [FuzzSeedSource(nameof(GetWgslSeeds))]
    [FuzzDictionary(nameof(WgslTokens))]
    public static void WgslShaders(string source)
    {
        var module = WgslCompiler.Compile(source, WgslCompileOptions.AllExtensions);
        var again = WgslCompiler.CompileCore(source, WgslCompileOptions.AllExtensions, out var tooComplex);
        FuzzAssert.Equal(module.Success, again.Success, "The compilation is not deterministic");
        FuzzAssert.Equal(FormatMessages(module), FormatMessages(again), "The messages are not deterministic");

        // The module of a recent compilation is returned again (the module is alive: the cache references it weakly), unless
        // the shader is too complex for the stack of the thread
        var cached = WgslCompiler.Compile(source, WgslCompileOptions.AllExtensions);
        if (!tooComplex && source.Length <= WgslModuleCache.MaxSourceLength)
        {
            FuzzAssert.True(ReferenceEquals(module, cached) || FormatMessages(module) == FormatMessages(cached), "The cached module is not the module of the source");
        }
        FuzzAssert.Equal(module.Success, !module.Messages.Any(message => message.Severity == WgslSeverity.Error), "A compilation fails if and only if it has an error");
        foreach (var message in module.Messages)
        {
            FuzzAssert.True(message.Offset >= 0 && message.Length >= 0 && message.Offset + message.Length <= source.Length, $"The span of a message is out of the source: {message.Offset}+{message.Length}");
            FuzzAssert.True(message.Line >= 1 && message.LinePosition >= 1, $"Invalid position of a message: {message.Line}:{message.LinePosition}");
        }

        if (module.Unit is not { } unit)
            return;

        if (module.Success)
        {
            var overrideDeclarations = unit.Declarations.OfType<WgslValueDeclaration>().Where(declaration => declaration.Kind == WgslValueKind.Override).ToHashSet();
            FuzzAssert.True(overrideDeclarations.SetEquals(unit.Overrides) && overrideDeclarations.Count == unit.Overrides.Count, "The overrides of the module are not its declarations");
        }

        foreach (var entryPoint in unit.Declarations.OfType<WgslFunctionDeclaration>().Where(function => function.Stage is not null))
        {
            var used = new HashSet<WgslDeclaration>(entryPoint.TransitiveUses.Globals);
            var (overrides, error) = WgslOverrideValues.Resolve(unit, [], used);
            if (overrides is null)
            {
                FuzzAssert.True(!string.IsNullOrEmpty(error), "The overrides are not resolved and there is no error");
                continue;
            }

            // A pipeline-creation error (e.g. a division by an override whose value is 0), as GpuShaderReflection.ResolveStage
            // reports it before compiling the entry point
            if (overrides.ValidateFunctions(entryPoint) is not null)
                continue;

            if (used.OfType<WgslVariableDeclaration>().Any(variable => variable.StoreType is { } type && WgslLayout.SizeOf(type) > WgslMaxMemoryBytes))
                continue;

            ShaderProgram program;
            try
            {
                program = ShaderCompiler.Compile(entryPoint, overrides);
            }
            catch (GpuBackendDeviceLostException)
            {
                // A shader whose memory or values are too large loses the device
                continue;
            }

            if (entryPoint.Stage == WgslShaderStage.Compute && program.WorkgroupMemorySize <= WgslMaxMemoryBytes && program.Bindings.All(binding => binding.Root >= 0))
            {
                RunWgslCompute(program);
            }
        }

        static string FormatMessages(WgslModule module) => string.Join('\n', module.Messages.Select(message => $"{message.Severity} {message.Offset} {message.Length} {message.Text}"));
    }

    private static void RunWgslCompute(ShaderProgram program)
    {
        try
        {
            // The second run reuses the registers and the masks that the first one released
            var first = RunWgslWorkgroup(program);
            var second = RunWgslWorkgroup(program);
            FuzzAssert.True(first.AsSpan().SequenceEqual(second), "The result of a shader depends on the previous runs");
        }
        catch (ShaderBudgetExceededException)
        {
            // A shader that runs too long loses the device
        }
    }

    /// <summary>Runs a workgroup, and returns the content of the buffer that all the bindings share.</summary>
    private static byte[] RunWgslWorkgroup(ShaderProgram program)
    {
        const int Lanes = 4;
        var buffer = new byte[256];
        var roots = new ShaderRoot[ShaderProgram.FirstBindingRoot + program.Bindings.Count];
        roots[ShaderProgram.LaneRoot] = new ShaderRoot(new byte[Math.Max(1, program.LaneMemorySize * Lanes)], 0, program.LaneMemorySize, program.LaneMemorySize);
        roots[ShaderProgram.WorkgroupRoot] = new ShaderRoot(new byte[program.WorkgroupMemorySize], 0, program.WorkgroupMemorySize);
        roots[ShaderProgram.ImmediateRoot] = new ShaderRoot([], 0, 0);
        foreach (var binding in program.Bindings)
        {
            roots[binding.Root] = new ShaderRoot(buffer, 0, buffer.Length);
        }

        var execution = program.CreateExecution(Lanes, roots, new ShaderBudget(100_000));
        program.Run(execution, execution.GetFirstLanes(Lanes));
        FuzzAssert.True(ShaderMask.IsEmpty(execution.Dead), "A lane is still out of a statement after the run");
        program.ReleaseExecution(execution);
        return buffer;
    }

    // ---- Compressed texture blocks

    /// <summary>The compressed formats that the software backend decodes.</summary>
    private static readonly GpuTextureFormat[] WebGpuBlockFormats = [.. Enum.GetValues<GpuTextureFormat>().Where(format => GpuFormats.Get(format).IsCompressed)];

    /// <summary>ASTC blocks of the KTX 2.0 test files of Meziantou.Framework.Imaging (5x5, 10x8, 8x6 and 12x12 footprints), and a void-extent block of the color (1, 0.5, 0, 1).</summary>
    private static readonly string[] AstcSeedBlocks =
    [
        "ce898d439800fe0727a800fc071086e1",
        "51a8af018204b8225806970421ac7f7f",
        "f19007079440488e48d4ab866d7f3ffe",
        "44d3510328042ca1aae0f0f87cbedfef",
        "df8541120a618c384c60949196c3731e",
        "4491098decb329b110a80b0542bfdfef",
        "6510d6218ff5dcd6915f2def80ff7fbf",
        "248b976791663f497e1d18966ddf75dd",
        "3e84f117b709f24ebaf1082092fae878",
        "fcfdffffffffffffffff00800000ffff",
    ];

    /// <summary>The first byte selects the format, the next bytes are blocks of the format (at most 64). An illegal ASTC block decodes to opaque magenta.</summary>
    [FuzzTarget("webplatform-webgpu-texture-blocks")]
    [FuzzSeedSource(nameof(GetWebGpuTextureBlocksSeeds))]
    public static void WebGpuTextureBlocks(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var format = WebGpuBlockFormats[data[0] % WebGpuBlockFormats.Length];
        var info = GpuFormats.Get(format);
        var name = format.ToString();
        var isSigned = name.Contains("snorm", StringComparison.OrdinalIgnoreCase) || format == GpuTextureFormat.Bc6hRgbFloat;
        var hasAlpha = name.Contains("Rgba", StringComparison.Ordinal) || name.Contains("a1", StringComparison.Ordinal) || name.StartsWith("Astc", StringComparison.Ordinal);
        var length = info.BlockWidth * info.BlockHeight * 4;
        Span<double> texels = stackalloc double[length];
        Span<double> again = stackalloc double[length];
        for (var offset = 1; offset + info.BlockBytes <= data.Length && offset < 1 + (64 * info.BlockBytes); offset += info.BlockBytes)
        {
            var block = data.Slice(offset, info.BlockBytes);
            SoftwareTexels.DecodeBlock(format, block, texels);
            SoftwareTexels.DecodeBlock(format, block, again);
            FuzzAssert.True(texels.SequenceEqual(again), "The decoding is not deterministic");
            for (var i = 0; i < length; i++)
            {
                var value = texels[i];
                if (format is GpuTextureFormat.Bc6hRgbUfloat or GpuTextureFormat.Bc6hRgbFloat)
                {
                    // BC6H_SF16 supports -INF, an artifact of the format: a 16-bit endpoint of -32768 has the magnitude 0x7C00 after
                    // finish_unquantize. Every other value is a finite half
                    FuzzAssert.True((double.IsFinite(value) && Math.Abs(value) <= 65504 && (isSigned || value >= 0)) || (isSigned && double.IsNegativeInfinity(value)), $"Invalid BC6H value {value}");
                }
                else
                {
                    FuzzAssert.True(value >= (isSigned ? -1 : 0) && value <= 1, $"The component {value} of {format} is out of range");
                }

                if (i % 4 == 3 && !hasAlpha)
                {
                    FuzzAssert.True(value == 1, $"The texels of {format} are opaque");
                }
            }

            // The sRGB format of an ASTC footprint decodes the same block: the top 8 bits of the alpha of the UNORM format (decode_float16)
            if (name.StartsWith("Astc", StringComparison.Ordinal) && info.SrgbPair is { } pair)
            {
                SoftwareTexels.DecodeBlock(pair, block, again);
                for (var i = 3; i < length; i += 4)
                {
                    FuzzAssert.True(Math.Abs(texels[i] - again[i]) <= 2.0 / 255, $"The alpha {texels[i]} of {format} differs from the alpha {again[i]} of {pair}");
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWebGpuTextureBlocksSeeds()
    {
        for (var i = 0; i < WebGpuBlockFormats.Length; i++)
        {
            var info = GpuFormats.Get(WebGpuBlockFormats[i]);
            var seed = new byte[1 + (2 * info.BlockBytes)];
            seed[0] = (byte)i;
            for (var j = 1; j < seed.Length; j++)
            {
                seed[j] = (byte)((j * 37) + (i * 11));
            }

            yield return ("webgpu-blocks-" + WebGpuBlockFormats[i].ToString().ToLowerInvariant(), seed);
            if (WebGpuBlockFormats[i].ToString().StartsWith("Astc", StringComparison.Ordinal))
            {
                byte[] blocks = [(byte)i, .. AstcSeedBlocks.SelectMany(Convert.FromHexString)];
                yield return ("webgpu-blocks-" + WebGpuBlockFormats[i].ToString().ToLowerInvariant() + "-encoded", blocks);
            }
        }
    }

    // ---- Texel codecs

    /// <summary>The uncompressed color formats.</summary>
    private static readonly GpuTextureFormat[] WebGpuTexelFormats = [.. Enum.GetValues<GpuTextureFormat>().Where(GpuTexelCodec.IsSupported)];

    /// <summary>The first byte selects the format, the next bytes are texels of the format: decoding the encoding of a decoded texel gives the same values.</summary>
    [FuzzTarget("webplatform-webgpu-texel-codecs")]
    [FuzzSeedSource(nameof(GetWebGpuTexelCodecsSeeds))]
    public static void WebGpuTexelCodecs(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var format = WebGpuTexelFormats[data[0] % WebGpuTexelFormats.Length];
        var info = GpuFormats.Get(format);
        var name = format.ToString();
        Span<double> value = stackalloc double[4];
        Span<double> decoded = stackalloc double[4];
        Span<byte> encoded = stackalloc byte[16];
        for (var offset = 1; offset + info.BlockBytes <= data.Length && offset < 1 + (64 * info.BlockBytes); offset += info.BlockBytes)
        {
            value.Clear();
            GpuTexelCodec.Decode(format, data.Slice(offset, info.BlockBytes), value);
            for (var i = 0; i < 4; i++)
            {
                if (name.EndsWith("unorm", StringComparison.Ordinal) || name.EndsWith("unormSrgb", StringComparison.Ordinal))
                {
                    FuzzAssert.True(value[i] is >= 0 and <= 1, $"The component {value[i]} of {format} is out of [0, 1]");
                }
                else if (name.EndsWith("snorm", StringComparison.Ordinal))
                {
                    FuzzAssert.True(value[i] is >= -1 and <= 1, $"The component {value[i]} of {format} is out of [-1, 1]");
                }
            }

            encoded.Clear();
            GpuTexelCodec.Encode(format, value, encoded[..info.BlockBytes]);
            decoded.Clear();
            GpuTexelCodec.Decode(format, encoded[..info.BlockBytes], decoded);
            for (var i = 0; i < 4; i++)
            {
                FuzzAssert.True(decoded[i].Equals(value[i]), $"The component {i} of {format} changes from {value[i].ToString("R", CultureInfo.InvariantCulture)} to {decoded[i].ToString("R", CultureInfo.InvariantCulture)} when it is encoded again");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWebGpuTexelCodecsSeeds()
    {
        for (var i = 0; i < WebGpuTexelFormats.Length; i++)
        {
            var info = GpuFormats.Get(WebGpuTexelFormats[i]);
            byte[] seed = [(byte)i, .. Enumerable.Repeat((byte)0x00, info.BlockBytes), .. Enumerable.Repeat((byte)0xFF, info.BlockBytes), .. Enumerable.Range(0, info.BlockBytes).Select(j => (byte)((j * 53) + 7))];
            yield return ("webgpu-texels-" + WebGpuTexelFormats[i].ToString().ToLowerInvariant(), seed);
        }
    }
}
