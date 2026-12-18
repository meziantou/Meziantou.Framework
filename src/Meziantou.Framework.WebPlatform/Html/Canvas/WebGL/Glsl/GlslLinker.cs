using System.Globalization;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>The result of a successful link (the state of a <see cref="GlslProgram"/>).</summary>
internal sealed class GlslLinkResult
{
    public string InfoLog { get; set; } = "";

    public required GlslStageProgram Vertex { get; init; }

    public required GlslStageProgram Fragment { get; init; }

    public List<GlslActiveVariable> Attributes { get; } = [];

    public List<GlslActiveUniform> ActiveUniforms { get; } = [];

    public List<GlslUniformInfo> Uniforms { get; } = [];

    public List<GlslUniformBlock> Blocks { get; } = [];

    public List<GlslActiveVariable> TransformFeedbackCandidates { get; } = [];

    public List<GlslFragmentOutputInfo> FragmentOutputs { get; } = [];

    public int VaryingComponentCount { get; set; }

    public bool[] VaryingIsFlat { get; set; } = [];

    public int FragDepthAddress { get; set; } = -1;

    public bool BroadcastsFragColor { get; set; }

    public bool UsesFragColor { get; set; }

    public bool UsesFragData { get; set; }

    public (int Address, GlslType Type, int Location)[] AttributeSlots { get; set; } = [];

    public (int Address, int Count, int Offset)[] VertexOutputSlots { get; set; } = [];

    public (int Address, int Count, int Offset)[] FragmentInputSlots { get; set; } = [];

    public (int Address, int Components, int Location, int ArraySize, bool IsInteger)[] FragmentOutputSlots { get; set; } = [];

    public int ColorCount { get; set; } = 1;
}

/// <summary>Links a vertex and a fragment shader (GLSL ES and WebGL link rules).</summary>
internal static class GlslLinker
{
    private const int MaxUniformBlocksPerStage = 12;
    private const int MaxCombinedUniformBlocks = 24;

    /// <summary>Links two compiled shaders. Never throws: the errors are reported in the info log of the program.</summary>
    public static GlslProgram Link(GlslShader vertex, GlslShader fragment, IReadOnlyDictionary<string, int> boundAttributeLocations, int maxVertexAttributes)
    {
        var log = new StringBuilder();
        void Error(string message) => log.Append("ERROR: Linking error: ").Append(message).Append('\n');

        if (vertex.Stage != GlslShaderStage.Vertex || fragment.Stage != GlslShaderStage.Fragment)
        {
            Error("a vertex shader and a fragment shader are required");
            return new GlslProgram(log.ToString());
        }

        if (!vertex.Success || vertex.Unit is null)
            Error("the vertex shader is not compiled");

        if (!fragment.Success || fragment.Unit is null)
            Error("the fragment shader is not compiled");

        if (log.Length > 0)
            return new GlslProgram(log.ToString());

        var vs = vertex.Unit!;
        var fs = fragment.Unit!;
        if (vs.Version != fs.Version)
        {
            Error("Versions of linked shaders have a difference");
            return new GlslProgram(log.ToString());
        }

        GlslStageProgram vertexProgram;
        GlslStageProgram fragmentProgram;
        try
        {
            vertexProgram = GlslStageProgram.Create(vs);
            fragmentProgram = GlslStageProgram.Create(fs);
        }
        catch (GlslCompileException ex)
        {
            Error(ex.Message);
            return new GlslProgram(log.ToString());
        }

        var result = new GlslLinkResult { Vertex = vertexProgram, Fragment = fragmentProgram };
        var options = vertex.Options;
        LinkVaryings(result, vs, fs, options, Error);
        LinkUniforms(result, vs, fs, vertex.Options, fragment.Options, Error);
        LinkBlocks(result, vs, fs, Error);
        LinkAttributes(result, vs, boundAttributeLocations, maxVertexAttributes, Error);
        LinkFragmentOutputs(result, fs);
        if (log.Length > 0)
            return new GlslProgram(log.ToString());

        return new GlslProgram(result);
    }

    private static void LinkVaryings(GlslLinkResult result, GlslTranslationUnit vs, GlslTranslationUnit fs, GlslCompileOptions options, Action<string> error)
    {
        var outputs = vs.Globals.Where(v => v.Storage == GlslStorage.VertexOutput).ToList();
        var inputs = fs.Globals.Where(v => v.Storage == GlslStorage.FragmentInput).ToList();
        var offsets = new Dictionary<string, (GlslVariable Variable, int Offset)>(StringComparer.Ordinal);
        var offset = 0;
        var flat = new List<bool>();
        var vertexSlots = new List<(int Address, int Count, int Offset)>();
        foreach (var output in outputs)
        {
            offsets[output.Name] = (output, offset);
            vertexSlots.Add((result.Vertex.GetAddress(output), output.Type.SlotCount, offset));
            AddFlatSlots(output.Type, output.IsFlat, flat);

            // The location of a transform feedback candidate is its component offset in GlslVertexOutput.Varyings
            result.TransformFeedbackCandidates.Add(new GlslActiveVariable(output.Name, output.Type.GLType, Math.Max(output.Type.ArrayLength, 1), offset));
            offset += output.Type.SlotCount;
        }

        result.TransformFeedbackCandidates.Add(new GlslActiveVariable("gl_Position", GlslGLTypes.FloatVec4, 1, -1));
        result.TransformFeedbackCandidates.Add(new GlslActiveVariable("gl_PointSize", GlslGLTypes.Float, 1, -1));
        result.VaryingComponentCount = offset;
        result.VaryingIsFlat = [.. flat];
        result.VertexOutputSlots = [.. vertexSlots];

        var fragmentSlots = new List<(int Address, int Count, int Offset)>();
        var packed = new List<(int Rows, int Columns)>();
        foreach (var input in inputs)
        {
            var address = result.Fragment.GetAddress(input);
            if (!offsets.TryGetValue(input.Name, out var match))
            {
                if (fs.UsedVariables.Contains(input))
                    error("Fragment shader varying " + input.Name + " does not match any vertex shader varying");

                fragmentSlots.Add((address, input.Type.SlotCount, -1));
                continue;
            }

            if (!GlslType.AreEquivalent(match.Variable.Type, input.Type))
            {
                error("Types of varying " + input.Name + " differ between shaders");
                continue;
            }

            if (vs.Version == 300 && match.Variable.IsFlat != input.IsFlat)
                error("Interpolation types for varying " + input.Name + " differ between shaders");

            if (vs.Version == 100 && match.Variable.IsInvariant != input.IsInvariant)
                error("Invariance for varying " + input.Name + " differs between shaders");

            fragmentSlots.Add((address, input.Type.SlotCount, match.Offset));
            GlslPacking.AddVariable(input.Type, packed);
        }

        result.FragmentInputSlots = [.. fragmentSlots];
        if (!GlslPacking.Fits(packed, options.MaxVaryingVectors))
            error("Too many varyings: the varyings do not fit in " + options.MaxVaryingVectors.ToString(CultureInfo.InvariantCulture) + " vectors");
    }

    private static void AddFlatSlots(GlslType type, bool flat, List<bool> slots)
    {
        if (type.IsArray)
        {
            for (var i = 0; i < type.ArrayLength; i++)
                AddFlatSlots(type.ElementType!, flat, slots);

            return;
        }

        if (type.Struct is not null)
        {
            foreach (var field in type.Struct.Fields)
                AddFlatSlots(field.Type, flat, slots);

            return;
        }

        for (var i = 0; i < type.SlotCount; i++)
            slots.Add(flat || type.IsInteger);
    }

    private static void FlattenUniform(string name, GlslType type, int offset, List<(string Name, GlslType Type, int ArrayLength, int Offset)> leaves)
    {
        if (type.IsArray)
        {
            var element = type.ElementType!;
            if (element.Struct is not null)
            {
                for (var i = 0; i < type.ArrayLength; i++)
                    FlattenUniform(name + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", element, offset + (i * element.SlotCount), leaves);

                return;
            }

            leaves.Add((name, element, type.ArrayLength, offset));
            return;
        }

        if (type.Struct is not null)
        {
            foreach (var field in type.Struct.Fields)
                FlattenUniform(name + "." + field.Name, field.Type, offset + field.SlotOffset, leaves);

            return;
        }

        leaves.Add((name, type, 0, offset));
    }

    private static void LinkUniforms(GlslLinkResult result, GlslTranslationUnit vs, GlslTranslationUnit fs, GlslCompileOptions vertexOptions, GlslCompileOptions fragmentOptions, Action<string> error)
    {
        static List<GlslVariable> GetUniforms(GlslTranslationUnit unit) => unit.Globals.Where(v => v.Storage == GlslStorage.Uniform && v.Block is null).ToList();

        var vertexUniforms = GetUniforms(vs);
        var fragmentUniforms = GetUniforms(fs);
        var fragmentByName = fragmentUniforms.ToDictionary(u => u.Name, StringComparer.Ordinal);
        var ordered = new List<(GlslVariable? Vertex, GlslVariable? Fragment)>();
        foreach (var uniform in vertexUniforms)
        {
            fragmentByName.TryGetValue(uniform.Name, out var other);
            if (other is not null)
            {
                if (!GlslType.AreEquivalent(uniform.Type, other.Type))
                {
                    error("Types of uniform '" + uniform.Name + "' differ between shaders");
                    continue;
                }

                if (uniform.Type.IsBasic && uniform.Precision != other.Precision && (vs.UsedVariables.Contains(uniform) || fs.UsedVariables.Contains(other)))
                {
                    error("Precisions of uniform '" + uniform.Name + "' differ between shaders");
                    continue;
                }
            }

            ordered.Add((uniform, other));
        }

        var vertexNames = new HashSet<string>(vertexUniforms.Select(u => u.Name), StringComparer.Ordinal);
        foreach (var uniform in fragmentUniforms)
        {
            if (!vertexNames.Contains(uniform.Name))
                ordered.Add((null, uniform));
        }

        var vertexPacking = new List<(int Rows, int Columns)>();
        var fragmentPacking = new List<(int Rows, int Columns)>();
        var vertexSamplers = 0;
        var fragmentSamplers = 0;
        foreach (var (vertexUniform, fragmentUniform) in ordered)
        {
            var vertexActive = vertexUniform is not null && vs.UsedVariables.Contains(vertexUniform);
            var fragmentActive = fragmentUniform is not null && fs.UsedVariables.Contains(fragmentUniform);
            if (!vertexActive && !fragmentActive)
                continue;

            var variable = vertexUniform ?? fragmentUniform!;
            if (vertexActive)
            {
                GlslPacking.AddVariable(variable.Type, vertexPacking);
                vertexSamplers += CountSamplers(variable.Type);
            }

            if (fragmentActive)
            {
                GlslPacking.AddVariable(variable.Type, fragmentPacking);
                fragmentSamplers += CountSamplers(variable.Type);
            }

            var leaves = new List<(string Name, GlslType Type, int ArrayLength, int Offset)>();
            FlattenUniform(variable.Name, variable.Type, 0, leaves);
            var vertexBase = vertexUniform is null ? -1 : result.Vertex.GetAddress(vertexUniform);
            var fragmentBase = fragmentUniform is null ? -1 : result.Fragment.GetAddress(fragmentUniform);
            foreach (var (name, type, arrayLength, offset) in leaves)
            {
                result.Uniforms.Add(new GlslUniformInfo
                {
                    Name = name,
                    Type = type,
                    ArrayLength = arrayLength,
                    VertexAddress = vertexBase < 0 ? -1 : vertexBase + offset,
                    FragmentAddress = fragmentBase < 0 ? -1 : fragmentBase + offset,
                });

                result.ActiveUniforms.Add(new GlslActiveUniform(arrayLength > 0 ? name + "[0]" : name, type.GLType, Math.Max(arrayLength, 1), -1, -1, -1, -1, IsRowMajor: false));
            }
        }

        if (!GlslPacking.Fits(vertexPacking, vertexOptions.MaxVertexUniformVectors))
            error("Too many vertex shader uniforms");

        if (!GlslPacking.Fits(fragmentPacking, fragmentOptions.MaxFragmentUniformVectors))
            error("Too many fragment shader uniforms");

        if (vertexSamplers > vertexOptions.MaxVertexTextureImageUnits)
            error("Too many vertex shader samplers");

        if (fragmentSamplers > fragmentOptions.MaxTextureImageUnits)
            error("Too many fragment shader samplers");

        if (vertexSamplers + fragmentSamplers > vertexOptions.MaxCombinedTextureImageUnits)
            error("Too many samplers");
    }

    private static int CountSamplers(GlslType type)
    {
        if (type.Struct is not null)
            return Math.Max(type.ArrayLength, 1) * type.Struct.Fields.Sum(f => CountSamplers(f.Type));

        return type.BaseType == GlslBaseType.Sampler ? Math.Max(type.ArrayLength, 1) : 0;
    }

    private static bool AreBlocksEquivalent(GlslInterfaceBlock a, GlslInterfaceBlock b)
    {
        if (a.ArrayLength != b.ArrayLength || (a.InstanceName is null) != (b.InstanceName is null) || a.Members.Count != b.Members.Count)
            return false;

        for (var i = 0; i < a.Members.Count; i++)
        {
            var ma = a.Members[i];
            var mb = b.Members[i];
            if (ma.Name != mb.Name || ma.IsRowMajor != mb.IsRowMajor || !GlslType.AreEquivalent(ma.Type, mb.Type))
                return false;
        }

        return true;
    }

    private static void LinkBlocks(GlslLinkResult result, GlslTranslationUnit vs, GlslTranslationUnit fs, Action<string> error)
    {
        if (vs.Blocks.Count > MaxUniformBlocksPerStage || fs.Blocks.Count > MaxUniformBlocksPerStage)
            error("Too many uniform blocks");

        var defaultNames = new HashSet<string>(result.Uniforms.Select(u => u.Name.Split('.', '[')[0]), StringComparer.Ordinal);
        var fragmentByName = fs.Blocks.ToDictionary(b => b.Name, StringComparer.Ordinal);
        var ordered = new List<(GlslInterfaceBlock? Vertex, GlslInterfaceBlock? Fragment)>();
        foreach (var block in vs.Blocks)
        {
            fragmentByName.TryGetValue(block.Name, out var other);
            if (other is not null && !AreBlocksEquivalent(block, other))
            {
                error("Uniform block '" + block.Name + "' differs between shaders");
                continue;
            }

            ordered.Add((block, other));
        }

        var vertexNames = new HashSet<string>(vs.Blocks.Select(b => b.Name), StringComparer.Ordinal);
        foreach (var block in fs.Blocks)
        {
            if (!vertexNames.Contains(block.Name))
                ordered.Add((null, block));
        }

        var blockEntries = 0;
        foreach (var (vertexBlock, fragmentBlock) in ordered)
            blockEntries += Math.Max((vertexBlock ?? fragmentBlock)!.ArrayLength, 1);

        if (blockEntries > MaxCombinedUniformBlocks)
            error("Too many uniform blocks");

        foreach (var (vertexBlock, fragmentBlock) in ordered)
        {
            var block = (vertexBlock ?? fragmentBlock)!;
            if (block.InstanceName is null)
            {
                foreach (var member in block.Members)
                {
                    if (defaultNames.Contains(member.Name))
                        error("Uniform block member '" + member.Name + "' conflicts with a uniform of the same name");
                }
            }

            var memberOffsets = GlslStd140.GetMemberOffsets(block, out var dataSize);
            var leaves = new List<GlslBlockLeaf>();
            for (var i = 0; i < block.Members.Count; i++)
            {
                var member = block.Members[i];
                var name = block.InstanceName is null ? member.Name : block.Name + "." + member.Name;
                GlslStd140.AddLeaves(name, member.Type, memberOffsets[i], member.IsRowMajor, leaves);
            }

            var firstIndex = result.Blocks.Count;
            var uniformIndices = new List<int>();
            foreach (var leaf in leaves)
            {
                uniformIndices.Add(result.ActiveUniforms.Count);
                result.ActiveUniforms.Add(new GlslActiveUniform(leaf.ArrayLength > 0 ? leaf.Name + "[0]" : leaf.Name, leaf.Type.GLType, Math.Max(leaf.ArrayLength, 1), firstIndex, leaf.Offset, leaf.ArrayStride, leaf.MatrixStride, leaf.IsRowMajor));
            }

            var referencedByVertex = vertexBlock is not null && IsBlockUsed(vertexBlock, vs);
            var referencedByFragment = fragmentBlock is not null && IsBlockUsed(fragmentBlock, fs);
            var elements = Math.Max(block.ArrayLength, 1);
            for (var element = 0; element < elements; element++)
            {
                var entry = result.Blocks.Count;
                var name = block.ArrayLength > 0 ? block.Name + "[" + element.ToString(CultureInfo.InvariantCulture) + "]" : block.Name;
                result.Blocks.Add(new GlslUniformBlock(name, dataSize, uniformIndices, referencedByVertex, referencedByFragment));
                if (referencedByVertex)
                    result.Vertex.AddBlockCopy(entry, GetBlockSlots(result.Vertex, vertexBlock!, element, memberOffsets));

                if (referencedByFragment)
                    result.Fragment.AddBlockCopy(entry, GetBlockSlots(result.Fragment, fragmentBlock!, element, memberOffsets));
            }
        }
    }

    private static bool IsBlockUsed(GlslInterfaceBlock block, GlslTranslationUnit unit)
    {
        if (block.Instance is not null && unit.UsedVariables.Contains(block.Instance))
            return true;

        return block.Members.Exists(unit.UsedVariables.Contains);
    }

    private static (int Offset, int Address, bool IsBool)[] GetBlockSlots(GlslStageProgram stage, GlslInterfaceBlock block, int element, int[] memberOffsets)
    {
        var result = new List<(int Offset, int Address, bool IsBool)>();
        var elementOffset = block.Instance is { Type.IsArray: true } instance ? element * instance.Type.ElementType!.SlotCount : 0;

        for (var i = 0; i < block.Members.Count; i++)
        {
            var member = block.Members[i];
            var slots = new List<(int Offset, bool IsBool)>();
            GlslStd140.AddSlots(member.Type, memberOffsets[i], member.IsRowMajor, slots);
            var address = stage.GetAddress(member) + elementOffset;
            for (var k = 0; k < slots.Count; k++)
                result.Add((slots[k].Offset, address + k, slots[k].IsBool));
        }

        return [.. result];
    }

    private static void LinkAttributes(GlslLinkResult result, GlslTranslationUnit vs, IReadOnlyDictionary<string, int> bound, int maxVertexAttributes, Action<string> error)
    {
        var attributes = vs.Globals.Where(v => v.Storage == GlslStorage.VertexInput && vs.UsedVariables.Contains(v)).ToList();
        var used = new bool[Math.Max(maxVertexAttributes, 0)];
        var assigned = new Dictionary<GlslVariable, int>();
        var totalLocations = 0;
        foreach (var attribute in attributes)
        {
            var count = attribute.Type.IsMatrix ? attribute.Type.Columns : 1;
            totalLocations += count;
            var location = attribute.Location >= 0 ? attribute.Location : bound.TryGetValue(attribute.Name, out var boundLocation) ? boundLocation : -1;
            if (location < 0)
                continue;

            // (in 64 bits: the location of a layout qualifier can be int.MaxValue)
            if ((long)location + count > maxVertexAttributes)
            {
                error("Attribute '" + attribute.Name + "' location is out of range");
                continue;
            }

            for (var i = 0; i < count; i++)
            {
                if (used[location + i])
                    error("Attribute '" + attribute.Name + "' aliases another attribute at location " + (location + i).ToString(CultureInfo.InvariantCulture));

                used[location + i] = true;
            }

            assigned[attribute] = location;
        }

        if (totalLocations > maxVertexAttributes)
        {
            error("Too many attributes");
            return;
        }

        foreach (var attribute in attributes)
        {
            if (assigned.ContainsKey(attribute))
                continue;

            var count = attribute.Type.IsMatrix ? attribute.Type.Columns : 1;
            var found = -1;
            for (var start = 0; start + count <= used.Length && found < 0; start++)
            {
                var free = true;
                for (var i = 0; i < count; i++)
                    free &= !used[start + i];

                if (free)
                    found = start;
            }

            if (found < 0)
            {
                error("Too many attributes: cannot assign a location to '" + attribute.Name + "'");
                continue;
            }

            for (var i = 0; i < count; i++)
                used[found + i] = true;

            assigned[attribute] = found;
        }

        var slots = new List<(int Address, GlslType Type, int Location)>();
        foreach (var attribute in attributes)
        {
            if (!assigned.TryGetValue(attribute, out var location))
                continue;

            result.Attributes.Add(new GlslActiveVariable(attribute.Name, attribute.Type.GLType, 1, location));
            slots.Add((result.Vertex.GetAddress(attribute), attribute.Type, location));
        }

        result.AttributeSlots = [.. slots];
    }

    private static void LinkFragmentOutputs(GlslLinkResult result, GlslTranslationUnit fs)
    {
        var slots = new List<(int Address, int Components, int Location, int ArraySize, bool IsInteger)>();
        if (fs.Version == 300)
        {
            foreach (var output in fs.Globals.Where(v => v.Storage == GlslStorage.FragmentOutput))
            {
                var element = output.Type.IsArray ? output.Type.ElementType! : output.Type;
                var location = Math.Max(output.Location, 0);
                var size = Math.Max(output.Type.ArrayLength, 1);
                result.FragmentOutputs.Add(new GlslFragmentOutputInfo(output.Name, location, GlslType.GetVector(element.BaseType, 4).GLType, size));
                slots.Add((result.Fragment.GetAddress(output), element.Rows, location, size, element.IsInteger));
            }
        }
        else
        {
            var fragColor = fs.BuiltIns["gl_FragColor"];
            var fragData = fs.BuiltIns["gl_FragData"];
            result.UsesFragColor = fs.UsedVariables.Contains(fragColor);
            result.UsesFragData = fs.UsedVariables.Contains(fragData);
            if (result.UsesFragData)
            {
                var size = fragData.Type.ArrayLength;
                result.FragmentOutputs.Add(new GlslFragmentOutputInfo("gl_FragData", 0, GlslGLTypes.FloatVec4, size));
                slots.Add((result.Fragment.GetAddress(fragData), 4, 0, size, false));
            }
            else
            {
                result.FragmentOutputs.Add(new GlslFragmentOutputInfo("gl_FragColor", 0, GlslGLTypes.FloatVec4, 1));
                slots.Add((result.Fragment.GetAddress(fragColor), 4, 0, 1, false));
                result.BroadcastsFragColor = result.UsesFragColor && fs.EnabledExtensions.Contains("GL_EXT_draw_buffers");
            }
        }

        result.FragmentOutputSlots = [.. slots];
        result.ColorCount = Math.Max(1, slots.Count == 0 ? 1 : slots.Max(s => s.Location + s.ArraySize));

        var depth = fs.BuiltIns.TryGetValue("gl_FragDepth", out var fragDepth) ? fragDepth : fs.BuiltIns.GetValueOrDefault("gl_FragDepthEXT");
        if (depth is not null && fs.WrittenVariables.Contains(depth))
            result.FragDepthAddress = result.Fragment.GetAddress(depth);
    }
}
