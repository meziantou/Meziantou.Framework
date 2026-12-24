namespace Meziantou.Framework.WebPlatform.Wgsl;

internal sealed partial class WgslChecker
{
    private sealed record BuiltinValue(WgslShaderStage Stage, bool IsInput, WgslType Type, string? Extension = null, string? LanguageFeature = null);

    /// <summary>The built-in values (https://gpuweb.github.io/gpuweb/wgsl/#builtin-inputs-outputs).</summary>
    private static readonly Dictionary<string, BuiltinValue[]> BuiltinValues = new(StringComparer.Ordinal)
    {
        ["vertex_index"] = [new(WgslShaderStage.Vertex, true, WgslScalarType.U32)],
        ["instance_index"] = [new(WgslShaderStage.Vertex, true, WgslScalarType.U32)],
        ["position"] = [new(WgslShaderStage.Vertex, false, new WgslVectorType(4, WgslScalarType.F32)), new(WgslShaderStage.Fragment, true, new WgslVectorType(4, WgslScalarType.F32))],
        ["clip_distances"] = [],
        ["front_facing"] = [new(WgslShaderStage.Fragment, true, WgslScalarType.Bool)],
        ["frag_depth"] = [new(WgslShaderStage.Fragment, false, WgslScalarType.F32)],
        ["sample_index"] = [new(WgslShaderStage.Fragment, true, WgslScalarType.U32)],
        ["sample_mask"] = [new(WgslShaderStage.Fragment, true, WgslScalarType.U32), new(WgslShaderStage.Fragment, false, WgslScalarType.U32)],
        ["primitive_index"] = [new(WgslShaderStage.Fragment, true, WgslScalarType.U32, "primitive_index")],
        ["local_invocation_id"] = [new(WgslShaderStage.Compute, true, new WgslVectorType(3, WgslScalarType.U32))],
        ["local_invocation_index"] = [new(WgslShaderStage.Compute, true, WgslScalarType.U32)],
        ["global_invocation_id"] = [new(WgslShaderStage.Compute, true, new WgslVectorType(3, WgslScalarType.U32))],
        ["workgroup_id"] = [new(WgslShaderStage.Compute, true, new WgslVectorType(3, WgslScalarType.U32))],
        ["num_workgroups"] = [new(WgslShaderStage.Compute, true, new WgslVectorType(3, WgslScalarType.U32))],
        ["global_invocation_index"] = [new(WgslShaderStage.Compute, true, WgslScalarType.U32, LanguageFeature: "linear_indexing")],
        ["workgroup_index"] = [new(WgslShaderStage.Compute, true, WgslScalarType.U32, LanguageFeature: "linear_indexing")],
        ["subgroup_invocation_id"] = [new(WgslShaderStage.Compute, true, WgslScalarType.U32, "subgroups"), new(WgslShaderStage.Fragment, true, WgslScalarType.U32, "subgroups")],
        ["subgroup_size"] = [new(WgslShaderStage.Compute, true, WgslScalarType.U32, "subgroups"), new(WgslShaderStage.Fragment, true, WgslScalarType.U32, "subgroups")],
        ["subgroup_id"] = [new(WgslShaderStage.Compute, true, WgslScalarType.U32, "subgroups", "subgroup_id")],
        ["num_subgroups"] = [new(WgslShaderStage.Compute, true, WgslScalarType.U32, "subgroups", "subgroup_id")],
    };

    private static string Format(WgslShaderStage stage) => stage switch
    {
        WgslShaderStage.Vertex => "vertex",
        WgslShaderStage.Fragment => "fragment",
        _ => "compute",
    };

    /// <summary>Validates an entry point: its inputs and outputs, and what the functions it calls use.</summary>
    // The collections of the walks of the call graph, for each entry point
    private readonly HashSet<WgslFunctionDeclaration> _visitedFunctions = [];
    private readonly Stack<HashSet<WgslFunctionDeclaration>.Enumerator> _visitedCallees = new();

    private void CheckEntryPoint(WgslFunctionDeclaration function)
    {
        var stage = function.Stage!.Value;

        // Inputs
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            var parameter = function.Parameters[i];
            CollectIo(stage, isInput: true, parameter.Name, parameter.Type!, function.ParameterAttributes[i], parameter, i, function.Inputs);
        }

        // Outputs
        if (function.ReturnType is { } returnType)
        {
            if (stage == WgslShaderStage.Compute)
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, "a compute entry point cannot return a value");
            }

            CollectIo(stage, isInput: false, "return", returnType, function.ReturnAttributes, (WgslNode?)function.ReturnTypeExpression ?? function, -1, function.Outputs);
        }

        CheckIoUniqueness(function, function.Inputs, "input");
        CheckIoUniqueness(function, function.Outputs, "output");

        if (stage == WgslShaderStage.Vertex && !function.Outputs.Exists(output => output.Builtin == "position"))
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, "a vertex entry point must return the position built-in value");
        }

        CheckBlendSources(function);

        // The built-in functions and the module-scope variables used by the entry point
        var uses = function.ComputeTransitiveUses(_visitedFunctions, _visitedCallees);
        foreach (var name in uses.Builtins)
        {
            // The discard statement is recorded with the built-in functions: only the fragment shaders can use it
            if (name == "discard" && stage != WgslShaderStage.Fragment)
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the 'discard' statement cannot be used in a {Format(stage)} shader");
            }
            else if (WgslBuiltins.Get(name) is { Stages: { } stages } && Array.IndexOf(stages, stage) < 0)
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the built-in function '{name}' cannot be used in a {Format(stage)} shader");
            }
        }

        long privateBytes = 0;
        var bindings = new Dictionary<(int Group, int Binding), WgslVariableDeclaration>();
        WgslVariableDeclaration? immediate = null;
        foreach (var global in uses.Globals)
        {
            if (global is not WgslVariableDeclaration variable)
                continue;

            // An entry point uses at most one immediate variable: it starts at the offset 0 of the immediate data
            if (variable.AddressSpace == WgslAddressSpace.Immediate)
            {
                if (immediate is not null)
                {
                    _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the entry point uses the immediate variables '{immediate.Name}' and '{variable.Name}'");
                }

                immediate = variable;
            }

            // Two resources used by an entry point cannot have the same group and binding
            if (variable is { Group: >= 0, Binding: >= 0 } && !bindings.TryAdd((variable.Group, variable.Binding), variable))
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the resources '{bindings[(variable.Group, variable.Binding)].Name}' and '{variable.Name}' have the same group and binding");
            }

            if (variable.AddressSpace == WgslAddressSpace.Private && variable.StoreType is { } privateType)
            {
                privateBytes += WgslLayout.SizeOf(privateType);
            }

            if (variable.AddressSpace == WgslAddressSpace.Workgroup && stage != WgslShaderStage.Compute)
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the workgroup variable '{variable.Name}' cannot be used in a {Format(stage)} shader");
            }

            if (stage == WgslShaderStage.Vertex)
            {
                if (variable.AddressSpace == WgslAddressSpace.Storage && variable.AccessMode != WgslAccessMode.Read)
                {
                    _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the read-write storage variable '{variable.Name}' cannot be used in a vertex shader");
                }

                if (variable.StoreType is WgslTextureType { Kind: WgslTextureKind.Storage, Access: not WgslAccessMode.Read })
                {
                    _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the writable storage texture '{variable.Name}' cannot be used in a vertex shader");
                }
            }
        }

        if (privateBytes > MaxPrivateVariableBytes)
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the private variables used by the entry point '{function.Name}' use {privateBytes} bytes, more than {MaxPrivateVariableBytes}");
        }
    }

    private void CollectIo(WgslShaderStage stage, bool isInput, string name, WgslType type, List<WgslAttribute> attributes, WgslNode span, int parameterIndex, List<WgslIoVariable> result)
    {
        if (type is WgslStructType structure)
        {
            if (attributes.Count > 0)
            {
                _diagnostics.Fail(attributes[0].Offset, attributes[0].Length, "a structure input or output cannot have attributes");
            }

            for (var m = 0; m < structure.Members.Count; m++)
            {
                var member = structure.Members[m];
                var memberSpan = (WgslNode?)member.Declaration ?? span;
                if (member.Type is WgslStructType)
                {
                    _diagnostics.Fail(memberSpan.Offset, memberSpan.Length, "a nested structure cannot be an entry point input or output");
                }

                var variable = new WgslIoVariable(member.Name, member.Type, parameterIndex, m)
                {
                    Location = member.Location,
                    Builtin = member.Builtin,
                    Interpolation = member.Interpolation,
                    Invariant = member.Invariant,
                    BlendSource = member.BlendSource,
                };

                CheckIoVariable(stage, isInput, variable, memberSpan);
                result.Add(variable);
            }

            return;
        }

        int? location = null;
        string? builtin = null;
        WgslInterpolation? interpolation = null;
        var invariant = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in attributes)
        {
            if (!seen.Add(attribute.Name))
            {
                _diagnostics.Fail(attribute.Offset, attribute.Length, $"duplicate attribute '{attribute.Name}'");
            }

            switch (attribute.Name)
            {
                case "location":
                    location = GetNonNegativeIntegerArgument(attribute);
                    break;
                case "builtin":
                    builtin = GetBuiltinArgument(attribute);
                    break;
                case "interpolate":
                    interpolation = GetInterpolation(attribute);
                    break;
                case "invariant":
                    ExpectArgumentCount(attribute, 0);
                    invariant = true;
                    break;
                default:
                    _diagnostics.Fail(attribute.Offset, attribute.Length, $"the attribute '{attribute.Name}' is not valid on an entry point {(isInput ? "parameter" : "return type")}");
                    break;
            }
        }

        var io = new WgslIoVariable(name, type, parameterIndex, -1)
        {
            Location = location,
            Builtin = builtin,
            Interpolation = interpolation,
            Invariant = invariant,
        };

        CheckIoVariable(stage, isInput, io, span);
        result.Add(io);
    }

    private void CheckIoVariable(WgslShaderStage stage, bool isInput, WgslIoVariable variable, WgslNode span)
    {
        if ((variable.Location is null) == (variable.Builtin is null))
        {
            _diagnostics.Fail(span.Offset, span.Length, $"the entry point {(isInput ? "input" : "output")} '{variable.Name}' must have exactly one of @location and @builtin");
        }

        if (variable.Builtin is { } builtin)
        {
            CheckBuiltinValue(stage, isInput, builtin, variable.Type, span);
            if (variable.Interpolation is not null)
            {
                _diagnostics.Fail(span.Offset, span.Length, "@interpolate can only be applied to a user-defined input or output");
            }
        }

        if (variable.Invariant && variable.Builtin != "position")
        {
            _diagnostics.Fail(span.Offset, span.Length, "@invariant can only be applied to the position built-in value");
        }

        if (variable.Location is null)
            return;

        if (stage == WgslShaderStage.Compute)
        {
            _diagnostics.Fail(span.Offset, span.Length, "a compute entry point cannot have user-defined inputs or outputs");
        }

        var element = variable.Type switch
        {
            WgslScalarType scalar => scalar,
            WgslVectorType vector => vector.Element,
            _ => null,
        };

        if (element is null || element.Kind == WgslScalarKind.Bool || element.IsAbstract)
        {
            _diagnostics.Fail(span.Offset, span.Length, $"the type {variable.Type.Name} cannot be used for a user-defined input or output");
            return;
        }

        // The integers are not interpolated: the vertex outputs and the fragment inputs of an integer type must be flat
        var interpolated = (stage == WgslShaderStage.Vertex && !isInput) || (stage == WgslShaderStage.Fragment && isInput);
        if (interpolated && element.IsInteger && variable.Interpolation?.Type != "flat")
        {
            _diagnostics.Fail(span.Offset, span.Length, $"the user-defined {(isInput ? "input" : "output")} '{variable.Name}' of an integer type must have @interpolate(flat)");
        }
    }

    private void CheckBuiltinValue(WgslShaderStage stage, bool isInput, string builtin, WgslType type, WgslNode span)
    {
        if (builtin == "clip_distances")
        {
            RequireExtension(span, "clip_distances");
            if (stage != WgslShaderStage.Vertex || isInput)
            {
                _diagnostics.Fail(span.Offset, span.Length, "the clip_distances built-in value is a vertex shader output");
            }

            if (type is not WgslArrayType { Element: WgslScalarType { Kind: WgslScalarKind.F32 }, Count: >= 1 and <= 8 })
            {
                _diagnostics.Fail(span.Offset, span.Length, "the clip_distances built-in value must be an array<f32, N> with N in [1, 8]");
            }

            return;
        }

        if (!BuiltinValues.TryGetValue(builtin, out var values))
        {
            _diagnostics.Fail(span.Offset, span.Length, $"unknown built-in value '{builtin}'");
        }

        var value = Array.Find(values, candidate => candidate.Stage == stage && candidate.IsInput == isInput);
        if (value is null)
        {
            _diagnostics.Fail(span.Offset, span.Length, $"the built-in value '{builtin}' cannot be used as a {Format(stage)} shader {(isInput ? "input" : "output")}");
        }

        if (value.Extension is { } extension)
        {
            RequireExtension(span, extension);
        }

        if (value.LanguageFeature is { } feature && !HasLanguageFeature(feature))
        {
            _diagnostics.Fail(span.Offset, span.Length, $"the built-in value '{builtin}' requires the language feature '{feature}'");
        }

        if (value.Type != type)
        {
            _diagnostics.Fail(span.Offset, span.Length, $"the built-in value '{builtin}' must be of type {value.Type.Name}, found {type.Name}");
        }
    }

    private void CheckIoUniqueness(WgslFunctionDeclaration function, List<WgslIoVariable> variables, string kind)
    {
        var builtins = new HashSet<string>(StringComparer.Ordinal);
        var locations = new HashSet<(int, int)>();
        foreach (var variable in variables)
        {
            if (variable.Builtin is { } builtin && !builtins.Add(builtin))
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the built-in value '{builtin}' is used more than once as an entry point {kind}");
            }

            if (variable.Location is { } location && !locations.Add((location, variable.BlendSource ?? 0)))
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, $"the location {location} is used more than once as an entry point {kind}");
            }
        }
    }

    /// <summary>Dual source blending: the two outputs at location 0 with @blend_src(0) and @blend_src(1), of the same type, and no other location.</summary>
    private void CheckBlendSources(WgslFunctionDeclaration function)
    {
        var withBlendSource = function.Outputs.FindAll(output => output.BlendSource is not null);
        if (withBlendSource.Count == 0)
        {
            if (function.Inputs.Exists(input => input.BlendSource is not null))
            {
                _diagnostics.Fail(function.NameOffset, function.Name.Length, "@blend_src can only be applied to a fragment shader output");
            }

            return;
        }

        if (function.Stage != WgslShaderStage.Fragment)
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, "@blend_src can only be applied to a fragment shader output");
        }

        var locations = function.Outputs.FindAll(output => output.Location is not null);
        if (withBlendSource.Count != 2
            || locations.Count != 2
            || !withBlendSource.TrueForAll(output => output.Location == 0)
            || withBlendSource[0].BlendSource == withBlendSource[1].BlendSource
            || withBlendSource[0].BlendSource is not (0 or 1)
            || withBlendSource[1].BlendSource is not (0 or 1)
            || withBlendSource[0].Type != withBlendSource[1].Type)
        {
            _diagnostics.Fail(function.NameOffset, function.Name.Length, "dual source blending requires exactly two outputs at @location(0) with @blend_src(0) and @blend_src(1) of the same type");
        }
    }
}
