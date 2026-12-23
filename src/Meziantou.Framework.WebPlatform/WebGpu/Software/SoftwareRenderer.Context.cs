using System.Buffers.Binary;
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

    /// <summary>A rasterized primitive: its vertices in the framebuffer, the values of its first vertex (flat interpolation), its facing.</summary>
    private sealed class Primitive
    {
        public required ScreenVertex[] Vertices { get; init; }

        public required double[] Provoking { get; init; }

        public bool IsFrontFacing { get; init; } = true;

        public uint Index { get; init; }

        public double DepthBias { get; init; }

        /// <summary>The weights of the vertices (in the framebuffer, without perspective) at a point.</summary>
        public required Func<double, double, double[]> Weights { get; init; }
    }

    /// <summary>A pixel of a quad: its coverage (a bit per sample).</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct QuadPixel
    {
        public int X;
        public int Y;
        public uint Coverage;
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
        private readonly List<QuadPixel[]> _quads = [];
        private readonly (int Slot, GpuVertexAttribute Attribute, GpuVertexBufferLayout Layout)?[] _attributes;
        private readonly int[] _varyingSources;
        private readonly ShaderInterfaceVariable? _fragDepth;
        private readonly ShaderInterfaceVariable? _sampleMaskOutput;

        public DrawContext(SoftwareRenderer renderer, GpuDrawCommand draw, SoftwareRenderProgram program, ShaderBudget budget)
        {
            _renderer = renderer;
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

        /// <summary>Runs the vertex stage for the indices of an instance (each distinct vertex once).</summary>
        public ClipVertex[] ShadeVertices(long[] indices, uint instance)
        {
            var result = new ClipVertex[indices.Length];
            var shaded = new Dictionary<long, ClipVertex>();
            var pending = new List<long>();
            foreach (var index in indices)
            {
                if (index >= 0 && !shaded.ContainsKey(index) && !pending.Contains(index))
                {
                    pending.Add(index);
                    if (pending.Count == MaxLanes)
                    {
                        ShadeBatch(pending, instance, shaded);
                        pending.Clear();
                    }
                }
            }

            if (pending.Count > 0)
            {
                ShadeBatch(pending, instance, shaded);
            }

            for (var i = 0; i < indices.Length; i++)
            {
                if (indices[i] >= 0)
                {
                    result[i] = shaded[indices[i]];
                }
            }

            return result;
        }

        private void ShadeBatch(List<long> indices, uint instance, Dictionary<long, ClipVertex> shaded)
        {
            var execution = _vertexExecution;
            var program = _program.Vertex;
            var lanes = execution.Lanes;
            Span<uint> components = stackalloc uint[4];
            for (var i = 0; i < program.Inputs.Count; i++)
            {
                var input = program.Inputs[i];
                var register = execution.Registers[input.Register];
                var count = input.Variable.Type.ComponentCount;
                var kind = ShaderTypeLayout.GetKind(input.Variable.Type.ScalarType!);
                for (var lane = 0; lane < indices.Count; lane++)
                {
                    var vertexIndex = (uint)indices[lane];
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
                    for (var c = 0; c < count; c++)
                    {
                        register[((input.ComponentOffset + c) * lanes) + lane] = components[c];
                    }
                }
            }

            var mask = execution.GetFirstLanes(indices.Count);
            Array.Clear(execution.Helpers);
            program.Run(execution, mask);

            var output = execution.Registers[program.ResultRegister];
            for (var lane = 0; lane < indices.Count; lane++)
            {
                var position = new double[4];
                var positionOffset = _program.Position?.ComponentOffset ?? 0;
                for (var c = 0; c < 4; c++)
                {
                    position[c] = ShaderOperations.ToSingle(output[((positionOffset + c) * lanes) + lane]);
                }

                var varyings = new double[_program.VaryingSize];
                for (var v = 0; v < _program.Varyings.Count; v++)
                {
                    var varying = _program.Varyings[v];
                    for (var c = 0; c < varying.Count; c++)
                    {
                        var bits = output[((_varyingSources[v] + c) * lanes) + lane];
                        varyings[varying.Offset + c] = varying.Kind is ShaderComponentKind.F32 or ShaderComponentKind.F16 ? (double)ShaderOperations.ToSingle(bits) : (double)bits;
                    }
                }

                var clipDistances = new double[_program.ClipDistanceCount];
                if (_program.ClipDistances is { } distances)
                {
                    for (var c = 0; c < clipDistances.Length; c++)
                    {
                        clipDistances[c] = ShaderOperations.ToSingle(output[((distances.ComponentOffset + c) * lanes) + lane]);
                    }
                }

                shaded[indices[lane]] = new ClipVertex(position, varyings, clipDistances);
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

        /// <summary>Adds a quad (4 pixels, row by row) of the current primitive.</summary>
        public void AddQuad(QuadPixel[] pixels) => _quads.Add(pixels);

        public void Flush()
        {
        }

        /// <summary>Shades the quads of a primitive and merges the fragments in the attachments.</summary>
        public void ShadePrimitive(Primitive primitive)
        {
            if (_quads.Count == 0)
                return;

            var samples = _renderer._samplePositions.Length;
            if (_program.IsPerSample && _fragmentExecution is not null)
            {
                for (var sample = 0; sample < samples; sample++)
                {
                    ShadeQuads(primitive, sample);
                }
            }
            else
            {
                ShadeQuads(primitive, sample: -1);
            }

            _quads.Clear();
        }

        private void ShadeQuads(Primitive primitive, int sample)
        {
            for (var start = 0; start < _quads.Count; start += MaxQuads)
            {
                var count = Math.Min(MaxQuads, _quads.Count - start);
                var pixels = new QuadPixel[count * 4];
                for (var q = 0; q < count; q++)
                {
                    _quads[start + q].CopyTo(pixels, q * 4);
                }

                if (sample >= 0)
                {
                    for (var i = 0; i < pixels.Length; i++)
                    {
                        pixels[i].Coverage &= 1u << sample;
                    }
                }

                ShadeBatch(primitive, pixels, sample);
            }
        }

        private void ShadeBatch(Primitive primitive, QuadPixel[] pixels, int sample)
        {
            var lanes = pixels.Length;
            var outputs = new uint[lanes][];
            var shaded = new bool[lanes];
            var fragDepth = new double?[lanes];
            var sampleMask = new uint[lanes];
            Array.Fill(sampleMask, uint.MaxValue);
            if (_fragmentExecution is { } execution)
            {
                var program = _program.Fragment!;
                Array.Clear(execution.Helpers);
                for (var lane = 0; lane < lanes; lane++)
                {
                    if (pixels[lane].Coverage == 0)
                    {
                        ShaderMask.Set(execution.Helpers, lane);
                    }

                    SetInputs(execution, program, primitive, pixels[lane], lane, sample);
                }

                program.Run(execution, execution.GetFirstLanes(lanes));
                var result = program.ResultRegister >= 0 ? execution.Registers[program.ResultRegister] : null;
                for (var lane = 0; lane < lanes; lane++)
                {
                    if (ShaderMask.Contains(execution.Helpers, lane))
                        continue;

                    shaded[lane] = true;
                    if (result is null)
                        continue;

                    var components = program.RegisterSizes[program.ResultRegister];
                    var values = new uint[components];
                    for (var c = 0; c < components; c++)
                    {
                        values[c] = result[(c * execution.Lanes) + lane];
                    }

                    outputs[lane] = values;
                    if (_fragDepth is not null)
                    {
                        fragDepth[lane] = ShaderOperations.ToSingle(values[_fragDepth.ComponentOffset]);
                    }

                    if (_sampleMaskOutput is not null)
                    {
                        sampleMask[lane] = values[_sampleMaskOutput.ComponentOffset];
                    }
                }
            }
            else
            {
                for (var lane = 0; lane < lanes; lane++)
                {
                    shaded[lane] = pixels[lane].Coverage != 0;
                }
            }

            for (var lane = 0; lane < lanes; lane++)
            {
                if (shaded[lane])
                {
                    Merge(primitive, pixels[lane], outputs[lane], fragDepth[lane], sampleMask[lane]);
                }
            }
        }

        /// <summary>The point where a pixel is shaded: its center, or the position of the sample.</summary>
        private (double X, double Y) GetShadingPoint(QuadPixel pixel, int sample, bool centroid)
        {
            var positions = _renderer._samplePositions;
            if (sample >= 0)
                return (pixel.X + positions[sample].X, pixel.Y + positions[sample].Y);

            // A centroid is the center when it is covered, otherwise a covered sample
            if (centroid && positions.Length > 1 && pixel.Coverage != 0 && pixel.Coverage != (1u << positions.Length) - 1)
            {
                var first = System.Numerics.BitOperations.TrailingZeroCount(pixel.Coverage);
                return (pixel.X + positions[first].X, pixel.Y + positions[first].Y);
            }

            return (pixel.X + 0.5, pixel.Y + 0.5);
        }

        private void SetInputs(ShaderExecution execution, ShaderProgram program, Primitive primitive, QuadPixel pixel, int lane, int sample)
        {
            var lanes = execution.Lanes;

            // The position is the center of the pixel, even when the shader runs per sample: only the inputs sampled at
            // "sample" use the position of the sample
            var (x, y) = (pixel.X + 0.5, pixel.Y + 0.5);
            var weights = primitive.Weights(x, y);
            var sampleWeights = sample >= 0 ? WeightsAt(GetShadingPoint(pixel, sample, centroid: false)) : weights;
            foreach (var input in program.Inputs)
            {
                var register = execution.Registers[input.Register];
                var offset = input.ComponentOffset;
                switch (input.Variable.Builtin)
                {
                    case "position":
                    {
                        var inverseW = 0.0;
                        var depth = 0.0;
                        for (var i = 0; i < weights.Length; i++)
                        {
                            inverseW += weights[i] * primitive.Vertices[i].InverseW;
                            depth += weights[i] * primitive.Vertices[i].Z;
                        }

                        register[(offset * lanes) + lane] = ShaderOperations.FromSingle((float)x);
                        register[((offset + 1) * lanes) + lane] = ShaderOperations.FromSingle((float)y);
                        register[((offset + 2) * lanes) + lane] = ShaderOperations.FromSingle((float)depth);
                        register[((offset + 3) * lanes) + lane] = ShaderOperations.FromSingle((float)inverseW);
                        continue;
                    }

                    case "front_facing":
                        register[(offset * lanes) + lane] = primitive.IsFrontFacing ? 1u : 0u;
                        continue;
                    case "sample_index":
                        register[(offset * lanes) + lane] = (uint)Math.Max(0, sample);
                        continue;
                    case "sample_mask":
                        register[(offset * lanes) + lane] = pixel.Coverage;
                        continue;
                    case "primitive_index":
                        register[(offset * lanes) + lane] = primitive.Index;
                        continue;
                    case "subgroup_invocation_id":
                        register[(offset * lanes) + lane] = (uint)(lane % execution.SubgroupSize);
                        continue;
                    case "subgroup_size":
                        register[(offset * lanes) + lane] = (uint)execution.SubgroupSize;
                        continue;
                }

                if (input.Variable.Location is not { } location || _program.Varyings.Find(varying => varying.Location == location) is not { } varyingInfo)
                    continue;

                var varyingWeights = varyingInfo.Sampling switch
                {
                    "sample" => sampleWeights,
                    "centroid" => WeightsAt(GetShadingPoint(pixel, sample: -1, centroid: true)),
                    _ => weights,
                };
                var perspective = varyingInfo.Interpolation == "perspective" ? GetPerspectiveWeights(primitive, varyingWeights) : varyingWeights;
                var count = Math.Min(varyingInfo.Count, input.Variable.Type.ComponentCount);
                for (var c = 0; c < count; c++)
                {
                    double value;
                    if (varyingInfo.Interpolation == "flat")
                    {
                        value = primitive.Provoking[varyingInfo.Offset + c];
                    }
                    else
                    {
                        value = 0;
                        for (var i = 0; i < perspective.Length; i++)
                        {
                            value += perspective[i] * primitive.Vertices[i].Varyings[varyingInfo.Offset + c];
                        }
                    }

                    register[((offset + c) * lanes) + lane] = varyingInfo.Kind switch
                    {
                        ShaderComponentKind.F32 => ShaderOperations.FromSingle((float)value),
                        ShaderComponentKind.F16 => ShaderOperations.FromDouble(value, isHalf: true),
                        _ => (uint)value,
                    };
                }
            }

            double[] WeightsAt((double X, double Y) point) => primitive.Weights(point.X, point.Y);
        }

        private static double[] GetPerspectiveWeights(Primitive primitive, double[] weights)
        {
            var result = new double[weights.Length];
            var sum = 0.0;
            for (var i = 0; i < weights.Length; i++)
            {
                result[i] = weights[i] * primitive.Vertices[i].InverseW;
                sum += result[i];
            }

            if (sum != 0)
            {
                for (var i = 0; i < result.Length; i++)
                {
                    result[i] /= sum;
                }
            }

            return result;
        }

        /// <summary>The depth and stencil tests, then the writes of the colors, for each sample covered by a fragment.</summary>
        private void Merge(Primitive primitive, QuadPixel pixel, uint[]? outputs, double? fragDepth, uint shaderMask)
        {
            var renderer = _renderer;
            var positions = renderer._samplePositions;
            var sampleCount = positions.Length;
            var multisample = Descriptor.Multisample;
            var coverage = pixel.Coverage & multisample.Mask & shaderMask & ((1u << sampleCount) - 1);
            if (multisample.AlphaToCoverageEnabled && outputs is not null && _targets.Length > 0 && _targets[0]?.Output is { } output0)
            {
                var alpha = Math.Clamp(ShaderOperations.ToSingle(outputs[output0.ComponentOffset + 3]), 0, 1);
                var covered = (int)Math.Round(alpha * sampleCount, MidpointRounding.AwayFromZero);
                coverage &= covered >= 32 ? uint.MaxValue : (1u << covered) - 1;
            }

            var (minDepth, maxDepth) = (Math.Min(renderer._viewport.MinDepth, renderer._viewport.MaxDepth), Math.Max(renderer._viewport.MinDepth, renderer._viewport.MaxDepth));
            for (var sample = 0; sample < sampleCount; sample++)
            {
                if ((coverage & (1u << sample)) == 0)
                    continue;

                double depth;
                if (fragDepth is { } written)
                {
                    depth = written;
                }
                else
                {
                    var weights = primitive.Weights(pixel.X + positions[sample].X, pixel.Y + positions[sample].Y);
                    depth = primitive.DepthBias;
                    for (var i = 0; i < weights.Length; i++)
                    {
                        depth += weights[i] * primitive.Vertices[i].Z;
                    }
                }

                depth = Math.Clamp(double.IsNaN(depth) ? minDepth : depth, minDepth, maxDepth);
                if (!TestDepthStencil(primitive, pixel.X, pixel.Y, sample, depth))
                    continue;

                if (renderer._occlusionIndex >= 0)
                {
                    renderer._occlusionCount++;
                }

                if (outputs is not null)
                {
                    WriteColors(outputs, pixel.X, pixel.Y, sample);
                }
            }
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

        private void WriteColors(uint[] outputs, int x, int y, int sample)
        {
            Span<double> source = stackalloc double[4];
            Span<double> source1 = stackalloc double[4];
            Span<double> destination = stackalloc double[4];
            Span<double> result = stackalloc double[4];
            foreach (var target in _targets)
            {
                if (target is null || target.Output is not { } output || target.State.WriteMask == 0)
                    continue;

                ReadOutput(outputs, output, source);
                if (target.Source1 is { } source1Output)
                {
                    ReadOutput(outputs, source1Output, source1);
                }

                var texture = target.Texture;
                var data = texture.GetData(SoftwareTexturePlane.Color, target.MipLevel);
                var bytes = texture.Info.BlockBytes;
                var texel = data.Slice(texture.GetOffset(SoftwareTexturePlane.Color, target.MipLevel, target.Slice, (uint)x, (uint)y) + (sample * bytes), bytes);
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

                var writeMask = target.State.WriteMask;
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

        private static void ReadOutput(uint[] outputs, ShaderInterfaceVariable output, Span<double> value)
        {
            var type = output.Variable.Type;
            var kind = type.ScalarType!.Kind;
            value[0] = 0;
            value[1] = 0;
            value[2] = 0;
            value[3] = 1;
            for (var c = 0; c < type.ComponentCount && c < 4; c++)
            {
                value[c] = ShaderOperations.ToDouble(outputs[output.ComponentOffset + c], kind);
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
