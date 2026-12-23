using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

internal sealed partial class SoftwareRenderer
{
    /// <summary>A color attachment of the pass, with the state of its target in the pipeline and the output of the fragment stage it receives.</summary>
    private sealed class ColorTarget
    {
        public required SoftwareGpuTexture Texture { get; init; }

        public required GpuTextureFormat Format { get; init; }

        public required uint MipLevel { get; init; }

        public required uint Slice { get; init; }

        public required GpuColorTargetState State { get; init; }

        public required bool IsNormalized { get; init; }

        public required bool IsSigned { get; init; }

        public ShaderInterfaceVariable? Output { get; init; }

        public ShaderInterfaceVariable? Source1 { get; init; }
    }

    private sealed class DepthTarget
    {
        public required SoftwareGpuTexture Texture { get; init; }

        public required uint MipLevel { get; init; }

        public required uint Slice { get; init; }

        public required GpuDepthStencilState State { get; init; }

        public required bool HasDepth { get; init; }

        public required bool HasStencil { get; init; }

        public required bool DepthReadOnly { get; init; }

        public required bool StencilReadOnly { get; init; }
    }

    private sealed class DrawContext
    {
        private readonly SoftwareRenderer _renderer;
        private readonly GpuDrawCommand _draw;
        private readonly SoftwareRenderProgram _program;
        private readonly ShaderBudget _budget;
        private readonly ShaderExecution _vertexExecution;
        private readonly ShaderExecution? _fragmentExecution;
        private readonly ColorTarget?[] _targets;
        private readonly DepthTarget? _depth;
        private readonly (int Slot, GpuVertexAttribute Attribute, GpuVertexBufferLayout Layout)?[] _attributes;
        private readonly int[] _varyingSources;
        private readonly ShaderInterfaceVariable? _fragDepth;
        private readonly ShaderInterfaceVariable? _sampleMaskOutput;
        private readonly bool _testsBeforeShading;
        private readonly double _minDepth;
        private readonly double _maxDepth;

        // The vertices of the draw: the vertex of each index, and the distinct ones. The next instances and the next chunks reuse them
        private readonly Dictionary<long, int> _vertexNumbers = [];
        private readonly List<long> _vertexIndices = [];
        private readonly List<ClipVertex> _vertices = [];
        private readonly int[] _indexVertices;
        private readonly List<ClipVertex> _clippedVertices = [];
        private int _clippedVertexCount;

        // The pixels of the batch being filled: the lane 4q + i is the pixel (i % 2, i / 2) of the quad q
        private readonly int[] _x = new int[MaxLanes];
        private readonly int[] _y = new int[MaxLanes];
        private readonly uint[] _coverage = new uint[MaxLanes];
        private int _laneCount;

        // The state of the batch being shaded: the weights of the vertices at the centers of the pixels, and the samples that
        // passed the depth and stencil tests
        private readonly VertexWeights[] _weights = new VertexWeights[MaxLanes];
        private readonly VertexWeights[] _perspectiveWeights = new VertexWeights[MaxLanes];
        private readonly uint[] _passedSamples = new uint[MaxLanes];

        public DrawContext(SoftwareRenderer renderer, GpuDrawCommand draw, SoftwareRenderProgram program, ShaderBudget budget, int indexCount)
        {
            _renderer = renderer;
            _indexVertices = new int[indexCount];
            _draw = draw;
            _program = program;
            _budget = budget;
            Descriptor = draw.Pipeline.Descriptor;
            _vertexExecution = CreateExecution(program.Vertex, draw);
            if (program.Fragment is { } fragment)
            {
                _fragmentExecution = CreateExecution(fragment, draw);
                _fragmentExecution.IsQuad = true;
                _fragDepth = fragment.Outputs.Find(static output => output.Variable.Builtin == "frag_depth");
                _sampleMaskOutput = fragment.Outputs.Find(static output => output.Variable.Builtin == "sample_mask");
            }

            // The attribute of each input location of the vertex stage
            _attributes = new (int, GpuVertexAttribute, GpuVertexBufferLayout)?[program.Vertex.Inputs.Count];
            for (var i = 0; i < _attributes.Length; i++)
            {
                if (program.Vertex.Inputs[i].Variable.Location is not { } location)
                    continue;

                var buffers = Descriptor.Vertex.Buffers;
                for (var slot = 0; slot < buffers.Count; slot++)
                {
                    if (buffers[slot] is { } layout && layout.Attributes.FirstOrDefault(attribute => attribute.ShaderLocation == (uint)location) is { } attribute)
                    {
                        _attributes[i] = (slot, attribute, layout);
                    }
                }
            }

            _varyingSources = program.Varyings.ConvertAll(varying => program.Vertex.Outputs.Find(output => output.Variable.Location == varying.Location)!.ComponentOffset).ToArray();
            _targets = CreateColorTargets(renderer._pass, Descriptor, program.Fragment);
            _depth = CreateDepthTarget(renderer._pass, Descriptor);
            _testsBeforeShading = program.CanTestBeforeShading && !Descriptor.Multisample.AlphaToCoverageEnabled;
            _minDepth = Math.Min(renderer._viewport.MinDepth, renderer._viewport.MaxDepth);
            _maxDepth = Math.Max(renderer._viewport.MinDepth, renderer._viewport.MaxDepth);
        }

        public GpuRenderPipelineDescriptor Descriptor { get; }

        /// <summary>Releases the executions of the draw, so that the next draws of the pipeline reuse their registers.</summary>
        public void Release()
        {
            _program.Vertex.ReleaseExecution(_vertexExecution);
            if (_fragmentExecution is not null)
            {
                _program.Fragment!.ReleaseExecution(_fragmentExecution);
            }
        }

        public SoftwareRenderProgram Program => _program;

        /// <summary>The fragment shader runs for each sample of the pixels.</summary>
        public bool IsPerSample => _program.IsPerSample && _fragmentExecution is not null;

        /// <summary>Counts work of the draw that is not a statement of its shaders (e.g. the rasterization) in the budget.</summary>
        public void Charge(long count) => _vertexExecution.Charge(count);

        private ShaderExecution CreateExecution(ShaderProgram program, GpuDrawCommand draw)
        {
            var roots = SoftwareGpuDevice.CreateRoots(program, MaxLanes, draw.BindGroups, draw.Immediates);
            var execution = program.CreateExecution(MaxLanes, roots, _budget);
            execution.Resources = SoftwareGpuDevice.CreateResources(program, draw.BindGroups);
            return execution;
        }

        private static ColorTarget?[] CreateColorTargets(GpuRenderPassCommand pass, GpuRenderPipelineDescriptor descriptor, ShaderProgram? fragment)
        {
            var states = descriptor.Fragment?.Targets ?? [];
            var targets = new ColorTarget?[pass.ColorAttachments.Length];
            for (var i = 0; i < targets.Length; i++)
            {
                if (pass.ColorAttachments[i] is not { } attachment || i >= states.Count || states[i] is not { } state)
                    continue;

                var view = attachment.View;
                var name = view.Format.ToString();
                targets[i] = new ColorTarget
                {
                    Texture = (SoftwareGpuTexture)view.Texture.Storage!,
                    Format = view.Format,
                    MipLevel = view.BaseMipLevel,
                    Slice = view.Texture.Dimension == GpuTextureDimension.ThreeD ? attachment.DepthSlice : view.BaseArrayLayer,
                    State = state,
                    IsNormalized = name.Contains("norm", StringComparison.OrdinalIgnoreCase),
                    IsSigned = name.Contains("snorm", StringComparison.OrdinalIgnoreCase),
                    Output = fragment?.Outputs.Find(output => output.Variable.Location == i && output.Variable.BlendSource is null or 0),
                    Source1 = fragment?.Outputs.Find(output => output.Variable.Location == i && output.Variable.BlendSource == 1),
                };
            }

            return targets;
        }

        private static DepthTarget? CreateDepthTarget(GpuRenderPassCommand pass, GpuRenderPipelineDescriptor descriptor)
        {
            if (pass.DepthStencilAttachment is not { } attachment || descriptor.DepthStencil is not { } state)
                return null;

            var texture = (SoftwareGpuTexture)attachment.View.Texture.Storage!;
            return new DepthTarget
            {
                Texture = texture,
                MipLevel = attachment.View.BaseMipLevel,
                Slice = attachment.View.BaseArrayLayer,
                State = state,
                HasDepth = texture.Info.HasDepth,
                HasStencil = texture.Info.HasStencil,
                DepthReadOnly = attachment.DepthReadOnly,
                StencilReadOnly = attachment.StencilReadOnly,
            };
        }

        // ---- Vertex stage

        /// <summary>Sets the indices of the vertices to shade (-1 for a primitive restart): each distinct vertex is shaded once.</summary>
        public void SetIndices(ReadOnlySpan<long> indices)
        {
            _vertexNumbers.Clear();
            _vertexIndices.Clear();
            for (var i = 0; i < indices.Length; i++)
            {
                var index = indices[i];
                if (index < 0)
                    continue;

                ref var number = ref CollectionsMarshal.GetValueRefOrAddDefault(_vertexNumbers, index, out var exists);
                if (!exists)
                {
                    number = _vertexIndices.Count;
                    _vertexIndices.Add(index);
                }

                _indexVertices[i] = number;
            }

            while (_vertices.Count < _vertexIndices.Count)
            {
                _vertices.Add(new ClipVertex(_program.VaryingSize, _program.ClipDistanceCount));
            }
        }

        /// <summary>The vertex of an index of <see cref="SetIndices"/> that is not a primitive restart.</summary>
        public ClipVertex GetVertex(int position) => _vertices[_indexVertices[position]];

        /// <summary>Gets a vertex for a clipped primitive, until the next call of <see cref="ReleaseClippedVertices"/>.</summary>
        public ClipVertex RentClippedVertex()
        {
            if (_clippedVertexCount == _clippedVertices.Count)
            {
                _clippedVertices.Add(new ClipVertex(_program.VaryingSize, _program.ClipDistanceCount));
            }

            return _clippedVertices[_clippedVertexCount++];
        }

        public void ReleaseClippedVertices() => _clippedVertexCount = 0;

        /// <summary>Runs the vertex stage for the vertices of an instance.</summary>
        public void ShadeVertices(uint instance)
        {
            for (var start = 0; start < _vertexIndices.Count; start += MaxLanes)
            {
                ShadeVertexBatch(start, Math.Min(MaxLanes, _vertexIndices.Count - start), instance);
            }
        }

        private void ShadeVertexBatch(int start, int count, uint instance)
        {
            var execution = _vertexExecution;
            var program = _program.Vertex;
            var lanes = execution.Lanes;
            Span<uint> components = stackalloc uint[4];
            for (var i = 0; i < program.Inputs.Count; i++)
            {
                var input = program.Inputs[i];
                var register = execution.Registers[input.Register];
                var componentCount = input.Variable.Type.ComponentCount;
                var kind = ShaderTypeLayout.GetKind(input.Variable.Type.ScalarType!);
                for (var lane = 0; lane < count; lane++)
                {
                    var vertexIndex = (uint)_vertexIndices[start + lane];
                    switch (input.Variable.Builtin)
                    {
                        case "vertex_index":
                            register[(input.ComponentOffset * lanes) + lane] = vertexIndex;
                            continue;
                        case "instance_index":
                            register[(input.ComponentOffset * lanes) + lane] = instance;
                            continue;
                    }

                    FetchAttribute(i, vertexIndex, instance, kind, components);
                    for (var c = 0; c < componentCount; c++)
                    {
                        register[((input.ComponentOffset + c) * lanes) + lane] = components[c];
                    }
                }
            }

            var mask = execution.GetFirstLanes(count);
            Array.Clear(execution.Helpers);
            program.Run(execution, mask);

            var output = execution.Registers[program.ResultRegister];
            for (var lane = 0; lane < count; lane++)
            {
                var vertex = _vertices[start + lane];
                var position = vertex.Position;
                var positionOffset = _program.Position?.ComponentOffset ?? 0;
                for (var c = 0; c < 4; c++)
                {
                    position[c] = ShaderOperations.ToSingle(output[((positionOffset + c) * lanes) + lane]);
                }

                var varyings = vertex.Varyings;
                for (var v = 0; v < _program.Varyings.Count; v++)
                {
                    var varying = _program.Varyings[v];
                    for (var c = 0; c < varying.Count; c++)
                    {
                        var bits = output[((_varyingSources[v] + c) * lanes) + lane];
                        varyings[varying.Offset + c] = varying.Kind is ShaderComponentKind.F32 or ShaderComponentKind.F16 ? (double)ShaderOperations.ToSingle(bits) : (double)bits;
                    }
                }

                var clipDistances = vertex.ClipDistances;
                if (_program.ClipDistances is { } distances)
                {
                    for (var c = 0; c < clipDistances.Length; c++)
                    {
                        clipDistances[c] = ShaderOperations.ToSingle(output[((distances.ComponentOffset + c) * lanes) + lane]);
                    }
                }
            }
        }

        /// <summary>Reads a vertex attribute (https://gpuweb.github.io/gpuweb/#vertex-processing): outside of the vertex buffer, zero.</summary>
        private void FetchAttribute(int input, uint vertexIndex, uint instance, ShaderComponentKind kind, Span<uint> components)
        {
            components.Clear();
            components[3] = kind is ShaderComponentKind.F32 or ShaderComponentKind.F16 ? ShaderOperations.FromSingle(1) : 1;
            if (_attributes[input] is not var (slot, attribute, layout) || slot >= _draw.VertexBuffers.Length || _draw.VertexBuffers[slot] is not { } binding)
                return;

            var element = layout.StepMode == GpuVertexStepMode.Vertex ? vertexIndex : instance;
            var size = (ulong)SoftwareVertexFormats.GetByteSize(attribute.Format);
            var offset = ((ulong)element * layout.ArrayStride) + attribute.Offset;
            if (offset + size > binding.Size)
            {
                components.Clear();
                return;
            }

            var data = ((SoftwareGpuBuffer)binding.Buffer.Storage!).Bytes;
            SoftwareVertexFormats.Decode(attribute.Format, data.AsSpan((int)(binding.Offset + offset), (int)size), kind, components);
        }

        // ---- Fragment stage and output merging

        /// <summary>Adds a quad of the current primitive, at the pixel (x, y), with the covered samples of its pixels; a full batch is shaded.</summary>
        /// <param name="primitive">The primitive.</param>
        /// <param name="sample">The sample to shade, or -1 when the shader runs once per pixel.</param>
        /// <param name="x">The left column of the quad.</param>
        /// <param name="y">The top row of the quad.</param>
        /// <param name="topLeft">The covered samples of the pixel (x, y).</param>
        /// <param name="topRight">The covered samples of the pixel (x + 1, y).</param>
        /// <param name="bottomLeft">The covered samples of the pixel (x, y + 1).</param>
        /// <param name="bottomRight">The covered samples of the pixel (x + 1, y + 1).</param>
        public void AddQuad(Primitive primitive, int sample, int x, int y, uint topLeft, uint topRight, uint bottomLeft, uint bottomRight)
        {
            var samples = sample < 0 ? uint.MaxValue : 1u << sample;
            AddPixel(x, y, topLeft & samples);
            AddPixel(x + 1, y, topRight & samples);
            AddPixel(x, y + 1, bottomLeft & samples);
            AddPixel(x + 1, y + 1, bottomRight & samples);
            if (_laneCount == MaxLanes)
            {
                ShadeQuads(primitive, sample);
            }
        }

        private void AddPixel(int x, int y, uint coverage)
        {
            _x[_laneCount] = x;
            _y[_laneCount] = y;
            _coverage[_laneCount] = coverage;
            _laneCount++;
        }

        /// <summary>Shades the quads that were added, and merges their fragments in the attachments.</summary>
        public void ShadeQuads(Primitive primitive, int sample)
        {
            var laneCount = _laneCount;
            _laneCount = 0;
            if (laneCount == 0)
                return;

            for (var lane = 0; lane < laneCount; lane++)
            {
                _weights[lane] = primitive.GetWeights(_x[lane] + 0.5, _y[lane] + 0.5);
            }

            if (_fragmentExecution is not { } execution)
            {
                TestFragments(primitive, laneCount);
                return;
            }

            // The lanes to run: the quads that have a fragment to shade
            var fragments = _testsBeforeShading ? TestFragments(primitive, laneCount) : GetCoveredLanes(laneCount);
            var quads = (fragments | (fragments >> 1) | (fragments >> 2) | (fragments >> 3)) & 0x1111_1111_1111_1111;
            if (quads == 0)
                return;

            var program = _program.Fragment!;
            var mask = execution.GetFirstLanes(laneCount);
            mask[0] = quads * 0b1111;
            execution.Helpers[0] = mask[0] & ~fragments;
            SetInputs(execution, primitive, mask, sample);
            program.Run(execution, mask);

            // The fragments that the shader discarded are helpers
            fragments &= ~execution.Helpers[0];
            var outputs = program.ResultRegister >= 0 ? execution.Registers[program.ResultRegister] : null;
            for (; fragments != 0; fragments &= fragments - 1)
            {
                var lane = BitOperations.TrailingZeroCount(fragments);
                var passed = _testsBeforeShading ? _passedSamples[lane] : TestShadedFragment(primitive, lane, outputs);
                if (outputs is null)
                    continue;

                for (; passed != 0; passed &= passed - 1)
                {
                    WriteColors(outputs, lane, BitOperations.TrailingZeroCount(passed));
                }
            }
        }

        private ulong GetCoveredLanes(int laneCount)
        {
            var result = 0UL;
            for (var lane = 0; lane < laneCount; lane++)
            {
                if (_coverage[lane] != 0)
                {
                    result |= 1UL << lane;
                }
            }

            return result;
        }

        /// <summary>
        /// Runs the depth and stencil tests of the fragments before their shading: the samples that passed are in
        /// <see cref="_passedSamples"/>. Returns the lanes with a sample that passed.
        /// </summary>
        private ulong TestFragments(Primitive primitive, int laneCount)
        {
            var result = 0UL;
            for (var lane = 0; lane < laneCount; lane++)
            {
                var passed = _coverage[lane] == 0 ? 0 : TestSamples(primitive, lane, _coverage[lane], fragDepth: null);
                _passedSamples[lane] = passed;
                if (passed != 0)
                {
                    result |= 1UL << lane;
                }
            }

            return result;
        }

        /// <summary>Sets the inputs of the fragment stage for the lanes of a mask.</summary>
        private void SetInputs(ShaderExecution execution, Primitive primitive, ulong[] mask, int sample)
        {
            var lanes = execution.Lanes;
            if (_program.HasPerspectiveVaryings)
            {
                foreach (var lane in ShaderMask.Lanes(mask))
                {
                    _perspectiveWeights[lane] = primitive.ApplyPerspective(_weights[lane]);
                }
            }

            foreach (var input in _program.FragmentInputs)
            {
                var register = execution.Registers[input.Register];
                var offset = input.ComponentOffset * lanes;
                switch (input.Kind)
                {
                    case SoftwareFragmentInputKind.Varying:
                        SetVarying(register, primitive, input, input.Varying!, lanes, mask, sample);
                        break;

                    // The position is the center of the pixel, even when the shader runs per sample: only the inputs sampled at
                    // "sample" use the position of the sample
                    case SoftwareFragmentInputKind.Position:
                        foreach (var lane in ShaderMask.Lanes(mask))
                        {
                            register[offset + lane] = ShaderOperations.FromSingle((float)(_x[lane] + 0.5));
                            register[offset + lanes + lane] = ShaderOperations.FromSingle((float)(_y[lane] + 0.5));
                            register[offset + (2 * lanes) + lane] = ShaderOperations.FromSingle((float)primitive.GetDepth(_weights[lane], 0));
                            register[offset + (3 * lanes) + lane] = ShaderOperations.FromSingle((float)primitive.GetInverseW(_weights[lane]));
                        }

                        break;
                    case SoftwareFragmentInputKind.SampleMask:
                        _coverage.AsSpan(0, MaxLanes).CopyTo(register.AsSpan(offset));
                        break;
                    case SoftwareFragmentInputKind.SubgroupInvocationId:
                        for (var lane = 0; lane < lanes; lane++)
                        {
                            register[offset + lane] = (uint)(lane % execution.SubgroupSize);
                        }

                        break;
                    default:
                        register.AsSpan(offset, lanes).Fill(input.Kind switch
                        {
                            SoftwareFragmentInputKind.FrontFacing => primitive.IsFrontFacing ? 1u : 0u,
                            SoftwareFragmentInputKind.SampleIndex => (uint)Math.Max(0, sample),
                            SoftwareFragmentInputKind.PrimitiveIndex => primitive.Index,
                            _ => (uint)execution.SubgroupSize,
                        });
                        break;
                }
            }
        }

        /// <summary>Interpolates a varying (https://gpuweb.github.io/gpuweb/wgsl/#interpolation) for the lanes of a mask.</summary>
        private void SetVarying(uint[] register, Primitive primitive, SoftwareFragmentInput input, SoftwareVarying varying, int lanes, ulong[] mask, int sample)
        {
            var isFlat = varying.Interpolation == "flat";
            var isPerspective = varying.Interpolation == "perspective";
            var isCenter = varying.Sampling is not ("sample" or "centroid");
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                VertexWeights weights = default;
                if (isCenter)
                {
                    weights = isPerspective ? _perspectiveWeights[lane] : _weights[lane];
                }
                else if (!isFlat)
                {
                    var (x, y) = varying.Sampling == "sample" ? GetSamplePoint(lane, sample) : GetCentroid(lane);
                    weights = primitive.GetWeights(x, y);
                    if (isPerspective)
                    {
                        weights = primitive.ApplyPerspective(weights);
                    }
                }

                for (var c = 0; c < input.Count; c++)
                {
                    var component = varying.Offset + c;
                    var value = isFlat ? primitive.Provoking[component] : primitive.GetVarying(weights, component);
                    register[((input.ComponentOffset + c) * lanes) + lane] = varying.Kind switch
                    {
                        ShaderComponentKind.F32 => ShaderOperations.FromSingle((float)value),
                        ShaderComponentKind.F16 => ShaderOperations.FromDouble(value, isHalf: true),
                        _ => (uint)value,
                    };
                }
            }
        }

        /// <summary>The position of a sample of a pixel, or its center when the sample is -1.</summary>
        private (double X, double Y) GetSamplePoint(int lane, int sample)
        {
            if (sample < 0)
                return (_x[lane] + 0.5, _y[lane] + 0.5);

            var position = _renderer._samplePositions[sample];
            return (_x[lane] + position.X, _y[lane] + position.Y);
        }

        /// <summary>The centroid of a pixel: its center when all its samples are covered (or none), otherwise a covered sample.</summary>
        private (double X, double Y) GetCentroid(int lane)
        {
            var sampleCount = _renderer._samplePositions.Length;
            var coverage = _coverage[lane];
            return GetSamplePoint(lane, sampleCount > 1 && coverage != 0 && coverage != (1u << sampleCount) - 1 ? BitOperations.TrailingZeroCount(coverage) : -1);
        }

        /// <summary>Runs the depth and stencil tests of a fragment after its shading, with the depth and the sample mask of the shader; returns the samples that passed.</summary>
        private uint TestShadedFragment(Primitive primitive, int lane, uint[]? outputs)
        {
            var coverage = _coverage[lane];
            if (outputs is null)
                return TestSamples(primitive, lane, coverage, fragDepth: null);

            if (_sampleMaskOutput is not null)
            {
                coverage &= outputs[(_sampleMaskOutput.ComponentOffset * MaxLanes) + lane];
            }

            if (Descriptor.Multisample.AlphaToCoverageEnabled && _targets.Length > 0 && _targets[0]?.Output is { } output)
            {
                var alpha = Math.Clamp(ShaderOperations.ToSingle(outputs[((output.ComponentOffset + 3) * MaxLanes) + lane]), 0, 1);
                var covered = (int)Math.Round(alpha * _renderer._samplePositions.Length, MidpointRounding.AwayFromZero);
                coverage &= covered >= 32 ? uint.MaxValue : (1u << covered) - 1;
            }

            return TestSamples(primitive, lane, coverage, _fragDepth is null ? null : ShaderOperations.ToSingle(outputs[(_fragDepth.ComponentOffset * MaxLanes) + lane]));
        }

        /// <summary>The depth and stencil tests of the samples of a fragment, and the count of the occlusion query; returns the samples that passed.</summary>
        private uint TestSamples(Primitive primitive, int lane, uint coverage, double? fragDepth)
        {
            var renderer = _renderer;
            var sampleCount = renderer._samplePositions.Length;
            coverage &= Descriptor.Multisample.Mask & ((1u << sampleCount) - 1);
            if (_depth is not null)
            {
                for (var remaining = coverage; remaining != 0; remaining &= remaining - 1)
                {
                    var sample = BitOperations.TrailingZeroCount(remaining);
                    double depth;
                    if (fragDepth is { } written)
                    {
                        depth = written;
                    }
                    else
                    {
                        // The only sample of a pixel is its center
                        var (x, y) = GetSamplePoint(lane, sample);
                        var weights = sampleCount == 1 ? _weights[lane] : primitive.GetWeights(x, y);
                        depth = primitive.GetDepth(weights, primitive.DepthBias);
                    }

                    depth = Math.Clamp(double.IsNaN(depth) ? _minDepth : depth, _minDepth, _maxDepth);
                    if (!TestDepthStencil(primitive, _x[lane], _y[lane], sample, depth))
                    {
                        coverage &= ~(1u << sample);
                    }
                }
            }

            if (renderer._occlusionIndex >= 0)
            {
                renderer._occlusionCount += (uint)BitOperations.PopCount(coverage);
            }

            return coverage;
        }

        private bool TestDepthStencil(Primitive primitive, int x, int y, int sample, double depth)
        {
            if (_depth is not { } target)
                return true;

            var texture = target.Texture;
            var state = target.State;
            var stencilState = primitive.IsFrontFacing ? state.StencilFront : state.StencilBack;
            Span<byte> stencilData = target.HasStencil ? texture.GetData(SoftwareTexturePlane.Stencil, target.MipLevel) : [];
            var stencilOffset = target.HasStencil ? texture.GetOffset(SoftwareTexturePlane.Stencil, target.MipLevel, target.Slice, (uint)x, (uint)y) + sample : 0;
            if (target.HasStencil)
            {
                var stored = (uint)stencilData[stencilOffset];
                var reference = _renderer._stencilReference;
                var passed = ShaderTexture.Compare(stencilState.Compare, reference & state.StencilReadMask, stored & state.StencilReadMask);
                if (!passed)
                {
                    UpdateStencil(target, stencilData, stencilOffset, stencilState.FailOp);
                    return false;
                }
            }

            if (target.HasDepth && state.DepthCompare is { } compare)
            {
                var depthData = texture.GetData(SoftwareTexturePlane.Depth, target.MipLevel);
                var elementBytes = texture.GetElementBytes(SoftwareTexturePlane.Depth);
                var depthOffset = texture.GetOffset(SoftwareTexturePlane.Depth, target.MipLevel, target.Slice, (uint)x, (uint)y) + (sample * elementBytes);
                var storedDepth = texture.Format == GpuTextureFormat.Depth16unorm
                    ? BinaryPrimitives.ReadUInt16LittleEndian(depthData[depthOffset..]) / 65535.0
                    : BinaryPrimitives.ReadSingleLittleEndian(depthData[depthOffset..]);

                // The fragment depth is compared in the precision of the format
                Span<byte> encoded = stackalloc byte[4];
                SoftwareGpuDevice.EncodeDepth(texture.Format, (float)depth, encoded);
                var fragmentDepth = texture.Format == GpuTextureFormat.Depth16unorm ? BinaryPrimitives.ReadUInt16LittleEndian(encoded) / 65535.0 : BinaryPrimitives.ReadSingleLittleEndian(encoded);
                if (!ShaderTexture.Compare(compare, fragmentDepth, storedDepth))
                {
                    if (target.HasStencil)
                    {
                        UpdateStencil(target, stencilData, stencilOffset, stencilState.DepthFailOp);
                    }

                    return false;
                }

                if (state.DepthWriteEnabled == true && !target.DepthReadOnly)
                {
                    encoded[..elementBytes].CopyTo(depthData[depthOffset..]);
                }
            }

            if (target.HasStencil)
            {
                UpdateStencil(target, stencilData, stencilOffset, stencilState.PassOp);
            }

            return true;
        }

        private void UpdateStencil(DepthTarget target, Span<byte> data, int offset, GpuStencilOperation operation)
        {
            if (target.StencilReadOnly || operation == GpuStencilOperation.Keep)
                return;

            uint value = data[offset];
            var result = operation switch
            {
                GpuStencilOperation.Zero => 0u,
                GpuStencilOperation.Replace => _renderer._stencilReference,
                GpuStencilOperation.Invert => ~value,
                GpuStencilOperation.IncrementClamp => Math.Min(value + 1, 255u),
                GpuStencilOperation.DecrementClamp => value == 0 ? 0 : value - 1,
                GpuStencilOperation.IncrementWrap => value + 1,
                GpuStencilOperation.DecrementWrap => value - 1,
                _ => value,
            };

            var mask = target.State.StencilWriteMask;
            data[offset] = (byte)((value & ~mask) | (result & mask));
        }

        /// <summary>Writes the colors of a sample of a fragment in the attachments.</summary>
        /// <param name="outputs">The register of the outputs of the fragment stage.</param>
        /// <param name="lane">The lane of the fragment.</param>
        /// <param name="sample">The sample.</param>
        private void WriteColors(uint[] outputs, int lane, int sample)
        {
            var (x, y) = (_x[lane], _y[lane]);
            Span<double> source = stackalloc double[4];
            Span<double> source1 = stackalloc double[4];
            Span<double> destination = stackalloc double[4];
            Span<double> result = stackalloc double[4];
            foreach (var target in _targets)
            {
                if (target is null || target.Output is not { } output || target.State.WriteMask == 0)
                    continue;

                ReadOutput(outputs, lane, output, source);
                if (target.Source1 is { } source1Output)
                {
                    ReadOutput(outputs, lane, source1Output, source1);
                }

                var texture = target.Texture;
                var data = texture.GetData(SoftwareTexturePlane.Color, target.MipLevel);
                var bytes = texture.Info.BlockBytes;
                var texel = data.Slice(texture.GetOffset(SoftwareTexturePlane.Color, target.MipLevel, target.Slice, (uint)x, (uint)y) + (sample * bytes), bytes);
                var writeMask = target.State.WriteMask;
                if (target.State.Blend is null && (writeMask & 0xF) == 0xF)
                {
                    GpuTexelCodec.Encode(target.Format, source, texel);
                    continue;
                }

                GpuTexelCodec.Decode(target.Format, texel, destination);
                if (target.State.Blend is { } blend)
                {
                    if (target.IsNormalized)
                    {
                        var low = target.IsSigned ? -1 : 0;
                        for (var i = 0; i < 4; i++)
                        {
                            source[i] = Math.Clamp(source[i], low, 1);
                            source1[i] = Math.Clamp(source1[i], low, 1);
                        }
                    }

                    var constant = _renderer._blendConstant;
                    for (var i = 0; i < 4; i++)
                    {
                        var component = i < 3 ? blend.Color : blend.Alpha;
                        var sourceFactor = BlendFactor(component.SrcFactor, i, source, source1, destination, constant, target.IsNormalized);
                        var destinationFactor = BlendFactor(component.DstFactor, i, source, source1, destination, constant, target.IsNormalized);
                        result[i] = component.Operation switch
                        {
                            GpuBlendOperation.Subtract => (source[i] * sourceFactor) - (destination[i] * destinationFactor),
                            GpuBlendOperation.ReverseSubtract => (destination[i] * destinationFactor) - (source[i] * sourceFactor),
                            GpuBlendOperation.Min => Math.Min(source[i], destination[i]),
                            GpuBlendOperation.Max => Math.Max(source[i], destination[i]),
                            _ => (source[i] * sourceFactor) + (destination[i] * destinationFactor),
                        };
                    }
                }
                else
                {
                    source.CopyTo(result);
                }

                for (var i = 0; i < 4; i++)
                {
                    if ((writeMask & (1u << i)) == 0)
                    {
                        result[i] = destination[i];
                    }
                }

                GpuTexelCodec.Encode(target.Format, result, texel);
            }
        }

        private static void ReadOutput(uint[] outputs, int lane, ShaderInterfaceVariable output, Span<double> value)
        {
            var type = output.Variable.Type;
            var kind = type.ScalarType!.Kind;
            value[0] = 0;
            value[1] = 0;
            value[2] = 0;
            value[3] = 1;
            for (var c = 0; c < type.ComponentCount && c < 4; c++)
            {
                value[c] = ShaderOperations.ToDouble(outputs[((output.ComponentOffset + c) * MaxLanes) + lane], kind);
            }
        }

        /// <summary>The blend factors (https://gpuweb.github.io/gpuweb/#enumdef-gpublendfactor).</summary>
        private static double BlendFactor(GpuBlendFactor factor, int component, ReadOnlySpan<double> source, ReadOnlySpan<double> source1, ReadOnlySpan<double> destination, double[] constant, bool normalized)
        {
            var constantValue = normalized ? Math.Clamp(constant[component], 0, 1) : constant[component];
            var constantAlpha = normalized ? Math.Clamp(constant[3], 0, 1) : constant[3];
            return factor switch
            {
                GpuBlendFactor.Zero => 0,
                GpuBlendFactor.One => 1,
                GpuBlendFactor.Src => source[component],
                GpuBlendFactor.OneMinusSrc => 1 - source[component],
                GpuBlendFactor.SrcAlpha => source[3],
                GpuBlendFactor.OneMinusSrcAlpha => 1 - source[3],
                GpuBlendFactor.Dst => destination[component],
                GpuBlendFactor.OneMinusDst => 1 - destination[component],
                GpuBlendFactor.DstAlpha => destination[3],
                GpuBlendFactor.OneMinusDstAlpha => 1 - destination[3],
                GpuBlendFactor.SrcAlphaSaturated => component < 3 ? Math.Min(source[3], 1 - destination[3]) : 1,
                GpuBlendFactor.Constant => component < 3 ? constantValue : constantAlpha,
                GpuBlendFactor.OneMinusConstant => 1 - (component < 3 ? constantValue : constantAlpha),
                GpuBlendFactor.Src1 => source1[component],
                GpuBlendFactor.OneMinusSrc1 => 1 - source1[component],
                GpuBlendFactor.Src1Alpha => source1[3],
                GpuBlendFactor.OneMinusSrc1Alpha => 1 - source1[3],
                _ => 0,
            };
        }
    }
}
