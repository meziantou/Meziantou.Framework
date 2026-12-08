using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>An output of the vertex stage passed to the fragment stage: its location, its components in the vertex outputs, its interpolation.</summary>
internal sealed record SoftwareVarying(int Location, int Offset, int Count, ShaderComponentKind Kind, string Interpolation, string Sampling);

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
    }
}
