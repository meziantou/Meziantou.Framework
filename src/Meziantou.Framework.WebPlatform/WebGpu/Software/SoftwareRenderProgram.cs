using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>An output of the vertex stage passed to the fragment stage: its location, its components in the vertex outputs, its interpolation.</summary>
internal sealed record SoftwareVarying(int Location, int Offset, int Count, ShaderComponentKind Kind, string Interpolation, string Sampling);

/// <summary>The values that the renderer gives to the inputs of a fragment stage.</summary>
internal enum SoftwareFragmentInputKind
{
    Varying,
    Position,
    FrontFacing,
    SampleIndex,
    SampleMask,
    PrimitiveIndex,
    SubgroupInvocationId,
    SubgroupSize,
}

/// <summary>An input of the fragment stage: its register components, and the varying it receives.</summary>
/// <param name="Kind">The value of the input.</param>
/// <param name="Register">The register of the input.</param>
/// <param name="ComponentOffset">The first component of the input in the register.</param>
/// <param name="Varying">The varying, when the input is not a built-in value.</param>
/// <param name="Count">The number of components read from the varying.</param>
internal sealed record SoftwareFragmentInput(SoftwareFragmentInputKind Kind, int Register, int ComponentOffset, SoftwareVarying? Varying = null, int Count = 0);

/// <summary>The compiled stages of a render pipeline, and the layout of the outputs of its vertices.</summary>
internal sealed class SoftwareRenderProgram
{
    private SoftwareRenderProgram(ShaderProgram vertex, ShaderProgram? fragment)
    {
        Vertex = vertex;
        Fragment = fragment;
    }

    public ShaderProgram Vertex { get; }

    public ShaderProgram? Fragment { get; }

    /// <summary>The output of the vertex stage with the position.</summary>
    public ShaderInterfaceVariable? Position { get; private set; }

    /// <summary>The output with the clip distances (<c>clip_distances</c>), or null.</summary>
    public ShaderInterfaceVariable? ClipDistances { get; private set; }

    public int ClipDistanceCount { get; private set; }

    /// <summary>The outputs of the vertex stage with a location, packed in the varyings of a vertex.</summary>
    public List<SoftwareVarying> Varyings { get; } = [];

    /// <summary>The inputs of the fragment stage.</summary>
    public List<SoftwareFragmentInput> FragmentInputs { get; } = [];

    /// <summary>A varying is interpolated with perspective at the center of the pixels.</summary>
    public bool HasPerspectiveVaryings { get; private set; }

    /// <summary>
    /// The shading of a fragment has no other effect than its colors: the depth and stencil tests can run before, and the
    /// fragments that they reject are not shaded. The subgroup functions see the fragments of the other quads, so their results
    /// would depend on the rejected ones.
    /// </summary>
    public bool CanTestBeforeShading { get; private set; }

    /// <summary>The number of components of the varyings of a vertex.</summary>
    public int VaryingSize { get; private set; }

    /// <summary>The components of the varyings interpolated without perspective ("linear"), indexed by their offset.</summary>
    public bool[] LinearComponents { get; private set; } = [];

    /// <summary>The fragment shader runs for each sample (an input sampled per sample, or the <c>sample_index</c> built-in).</summary>
    public bool IsPerSample { get; private set; }

    public static SoftwareRenderProgram Get(GpuRenderPipeline pipeline)
    {
        if (pipeline.Program is SoftwareRenderProgram program)
            return program;

        var vertex = ShaderCompiler.Compile(pipeline.VertexEntryPoint!, pipeline.VertexOverrides ?? WgslOverrideValues.Empty);
        var fragment = pipeline.FragmentEntryPoint is { } entryPoint ? ShaderCompiler.Compile(entryPoint, pipeline.FragmentOverrides ?? WgslOverrideValues.Empty) : null;
        program = new SoftwareRenderProgram(vertex, fragment);
        program.Initialize();
        pipeline.Program = program;
        return program;
    }

    private void Initialize()
    {
        var offset = 0;
        foreach (var output in Vertex.Outputs)
        {
            var variable = output.Variable;
            switch (variable.Builtin)
            {
                case "position":
                    Position = output;
                    continue;
                case "clip_distances":
                    ClipDistances = output;
                    ClipDistanceCount = variable.Type.ComponentCount;
                    continue;
            }

            if (variable.Location is not { } location)
                continue;

            // The interpolation is declared on the input of the fragment stage (and must match the output of the vertex stage)
            var input = Fragment?.Inputs.Find(input => input.Variable.Location == location)?.Variable ?? variable;
            var element = variable.Type.ScalarType!;
            var kind = ShaderTypeLayout.GetKind(element);
            var interpolation = element.IsFloat ? input.Interpolation?.Type ?? "perspective" : "flat";
            var sampling = input.Interpolation?.Sampling ?? (interpolation == "flat" ? "first" : "center");
            Varyings.Add(new SoftwareVarying(location, offset, variable.Type.ComponentCount, kind, interpolation, sampling));
            offset += variable.Type.ComponentCount;
        }

        VaryingSize = offset;
        LinearComponents = new bool[offset];
        foreach (var varying in Varyings)
        {
            if (varying.Interpolation == "linear")
            {
                LinearComponents.AsSpan(varying.Offset, varying.Count).Fill(true);
            }
        }

        IsPerSample = Fragment?.Inputs.Exists(input => input.Variable.Builtin == "sample_index" || input.Variable.Interpolation?.Sampling == "sample") == true;
        if (Fragment is null)
            return;

        CanTestBeforeShading = !Fragment.UsesDiscard && !Fragment.UsesSubgroups && !Fragment.HasWritableBindings && !Fragment.Outputs.Exists(static output => output.Variable.Builtin is "frag_depth" or "sample_mask");
        foreach (var input in Fragment.Inputs)
        {
            SoftwareFragmentInputKind? kind = input.Variable.Builtin switch
            {
                "position" => SoftwareFragmentInputKind.Position,
                "front_facing" => SoftwareFragmentInputKind.FrontFacing,
                "sample_index" => SoftwareFragmentInputKind.SampleIndex,
                "sample_mask" => SoftwareFragmentInputKind.SampleMask,
                "primitive_index" => SoftwareFragmentInputKind.PrimitiveIndex,
                "subgroup_invocation_id" => SoftwareFragmentInputKind.SubgroupInvocationId,
                "subgroup_size" => SoftwareFragmentInputKind.SubgroupSize,
                _ => null,
            };

            if (kind is { } builtin)
            {
                FragmentInputs.Add(new SoftwareFragmentInput(builtin, input.Register, input.ComponentOffset));
            }
            else if (input.Variable.Location is { } location && Varyings.Find(varying => varying.Location == location) is { } varying)
            {
                FragmentInputs.Add(new SoftwareFragmentInput(SoftwareFragmentInputKind.Varying, input.Register, input.ComponentOffset, varying, Math.Min(varying.Count, input.Variable.Type.ComponentCount)));
                HasPerspectiveVaryings |= varying is { Interpolation: "perspective", Sampling: not ("sample" or "centroid") };
            }
        }
    }
}
