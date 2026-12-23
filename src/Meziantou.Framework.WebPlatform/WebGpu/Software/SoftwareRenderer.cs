using System.Buffers.Binary;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// Runs the commands of a render pass (https://gpuweb.github.io/gpuweb/#rendering-operations): the vertex fetch, the shading of
/// the vertices, the primitive assembly, the clipping, the rasterization (top-left rule, 8 bits of subpixel precision, the
/// standard sample positions), the fragment shading by quads, the depth and stencil tests and the blending.
/// </summary>
internal sealed partial class SoftwareRenderer
{
    private const int MaxLanes = 64;
    private const int MaxQuads = MaxLanes / 4;

    // The number of vertices of a draw that are fetched, shaded and assembled together, so that the memory of a draw does not
    // depend on its vertex count. It is a multiple of the sizes of the primitives, so the primitives of a list do not cross chunks.
    private const uint DrawChunkSize = 6 * 8192;

    /// <summary>The work of a draw before its vertices, in statements of the budget.</summary>
    private const int DrawSteps = 64;

    private static readonly (double X, double Y)[] SinglePosition = [(0.5, 0.5)];
    private static readonly (double X, double Y)[] FourPositions = [(0.375, 0.125), (0.875, 0.375), (0.125, 0.625), (0.625, 0.875)];

    private readonly ShaderBudget _budget;
    private readonly GpuRenderPassCommand _pass;
    private readonly (double X, double Y)[] _samplePositions;
    private (double X, double Y, double Width, double Height, double MinDepth, double MaxDepth) _viewport;
    private (int X, int Y, int Width, int Height) _scissor;
    private readonly double[] _blendConstant = new double[4];
    private uint _stencilReference;
    private int _occlusionIndex = -1;
    private ulong _occlusionCount;

    public SoftwareRenderer(GpuRenderPassCommand pass, ShaderBudget budget)
    {
        _budget = budget;
        _pass = pass;
        _samplePositions = pass.SampleCount == 4 ? FourPositions : SinglePosition;
        _viewport = (0, 0, pass.Width, pass.Height, 0, 1);
        _scissor = (0, 0, (int)pass.Width, (int)pass.Height);
    }

    public void Run() => Run(_pass.Commands);

    private void Run(IReadOnlyList<GpuRenderCommand> commands)
    {
        foreach (var command in commands)
        {
            _budget.Charge(1);
            switch (command)
            {
                case GpuSetViewportCommand viewport:
                    _viewport = (viewport.X, viewport.Y, viewport.Width, viewport.Height, viewport.MinDepth, viewport.MaxDepth);
                    break;
                case GpuSetScissorRectCommand scissor:
                    _scissor = ((int)scissor.X, (int)scissor.Y, (int)scissor.Width, (int)scissor.Height);
                    break;
                case GpuSetBlendConstantCommand blend:
                    (_blendConstant[0], _blendConstant[1], _blendConstant[2], _blendConstant[3]) = (blend.R, blend.G, blend.B, blend.A);
                    break;
                case GpuSetStencilReferenceCommand stencil:
                    // The stencil aspect has 8 bits: the reference keeps its 8 least significant bits
                    _stencilReference = stencil.Reference & 0xFF;
                    break;
                case GpuBeginOcclusionQueryCommand begin:
                    _occlusionIndex = (int)begin.QueryIndex;
                    _occlusionCount = 0;
                    break;
                case GpuEndOcclusionQueryCommand:
                    if (_occlusionIndex >= 0 && _pass.OcclusionQuerySet is { } querySet)
                    {
                        ((SoftwareGpuQuerySet)querySet.Storage!).Values[_occlusionIndex] = _occlusionCount;
                    }

                    _occlusionIndex = -1;
                    break;
                case GpuDrawCommand draw:
                    Draw(draw);
                    break;
                case GpuExecuteBundleCommand execute:
                    Run(execute.Bundle.Commands);
                    break;
            }
        }
    }

    // ---- Draws

    /// <summary>A vertex after the vertex stage: its clip position, its varyings (the floats as values, the integers as their bits), its clip distances.</summary>
    private sealed class ClipVertex(double[] position, double[] varyings, double[] clipDistances)
    {
        public double[] Position { get; } = position;

        public double[] Varyings { get; } = varyings;

        public double[] ClipDistances { get; } = clipDistances;
    }

    /// <summary>A vertex in the framebuffer: its position (snapped to 1/256), its depth, the reciprocal of its clip w.</summary>
    private readonly record struct ScreenVertex(double X, double Y, double Z, double InverseW, double[] Varyings);

    private void Draw(GpuDrawCommand draw)
    {
        var pipeline = draw.Pipeline;
        var program = SoftwareRenderProgram.Get(pipeline);
        if (!ResolveCounts(draw, out var count, out var instanceCount, out var first, out var baseVertex, out var firstInstance))
            return;

        // The bindings, the attachments and the memory of the shaders are prepared by each draw
        _budget.Charge(DrawSteps);
        var context = new DrawContext(this, draw, program, _budget);
        try
        {
            Draw(context, draw, count, instanceCount, first, baseVertex, firstInstance);
        }
        finally
        {
            context.Release();
        }
    }

    private void Draw(DrawContext context, GpuDrawCommand draw, uint count, uint instanceCount, uint first, int baseVertex, uint firstInstance)
    {
        var topology = draw.Pipeline.Descriptor.Primitive.Topology;

        // The primitives of a strip share vertices with the previous primitive: a chunk starts with the last vertices of the previous chunk
        var overlap = topology switch
        {
            GpuPrimitiveTopology.LineStrip => 1u,
            GpuPrimitiveTopology.TriangleStrip => 2u,
            _ => 0u,
        };

        var allIndices = count <= DrawChunkSize ? GetIndices(draw, 0, count, first, baseVertex, topology) : null;
        for (var instance = 0u; instance < instanceCount; instance++)
        {
            var primitiveIndex = 0u;
            var start = 0u;
            var stripStart = 0L;
            while (true)
            {
                var chunkCount = Math.Min(DrawChunkSize, count - start);

                // The indices are read and assembled even when the primitives draw nothing
                context.Charge(chunkCount);
                var indices = allIndices ?? GetIndices(draw, start, chunkCount, first, baseVertex, topology);
                var vertices = context.ShadeVertices(indices, firstInstance + instance);

                // The winding of the triangles of a strip depends on their position in the strip, which can start in a previous chunk
                var parity = (int)(Math.Max(0L, start - stripStart) & 1);
                foreach (var primitive in AssemblePrimitives(indices, topology, parity))
                {
                    var corners = new ClipVertex[primitive.Length];
                    for (var i = 0; i < primitive.Length; i++)
                    {
                        corners[i] = vertices[primitive[i]];
                    }

                    switch (corners.Length)
                    {
                        case 3:
                            DrawTriangle(context, corners, primitiveIndex);
                            break;
                        case 2:
                            DrawLine(context, corners, primitiveIndex);
                            break;
                        default:
                            DrawPoint(context, corners[0], primitiveIndex);
                            break;
                    }

                    primitiveIndex++;
                }

                if (count - start <= DrawChunkSize)
                    break;

                var lastRestart = Array.LastIndexOf(indices, -1L);
                if (lastRestart >= 0)
                {
                    stripStart = start + lastRestart + 1L;
                }

                start += chunkCount - overlap;
            }

            context.Flush();
        }
    }

    /// <summary>Reads the arguments of an indirect draw; returns false when the draw does nothing.</summary>
    private static bool ResolveCounts(GpuDrawCommand draw, out uint count, out uint instanceCount, out uint first, out int baseVertex, out uint firstInstance)
    {
        (count, instanceCount, first, baseVertex, firstInstance) = (draw.Count, draw.InstanceCount, draw.First, draw.BaseVertex, draw.FirstInstance);
        if (draw.IndirectBuffer is { } buffer)
        {
            Span<byte> arguments = stackalloc byte[20];
            var storage = (SoftwareGpuBuffer)buffer.Storage!;
            storage.Read(draw.IndirectOffset, arguments[..(draw.Indexed ? 20 : 16)]);
            count = BinaryPrimitives.ReadUInt32LittleEndian(arguments);
            instanceCount = BinaryPrimitives.ReadUInt32LittleEndian(arguments[4..]);
            first = BinaryPrimitives.ReadUInt32LittleEndian(arguments[8..]);
            if (draw.Indexed)
            {
                baseVertex = BinaryPrimitives.ReadInt32LittleEndian(arguments[12..]);
                firstInstance = BinaryPrimitives.ReadUInt32LittleEndian(arguments[16..]);
            }
            else
            {
                baseVertex = 0;
                firstInstance = BinaryPrimitives.ReadUInt32LittleEndian(arguments[12..]);
            }

            // A first instance without the feature indirect-first-instance makes the draw a no-op
            if (firstInstance != 0 && !draw.Pipeline.Device.HasFeature(GpuFeatureName.IndirectFirstInstance))
                return false;

            // The indices read by an indirect draw must be in the index buffer
            if (draw.Indexed && draw.IndexBuffer is { } indexBuffer)
            {
                var indexSize = indexBuffer.Format == GpuIndexFormat.Uint16 ? 2UL : 4UL;
                if (((ulong)first + count) * indexSize > indexBuffer.Size)
                    return false;
            }
        }

        return count > 0 && instanceCount > 0;
    }

    /// <summary>The vertex indices of <paramref name="count"/> vertices of the draw from the vertex <paramref name="start"/> (with the base vertex); -1 is a primitive restart.</summary>
    private static long[] GetIndices(GpuDrawCommand draw, uint start, uint count, uint first, int baseVertex, GpuPrimitiveTopology topology)
    {
        var indices = new long[count];
        first += start;
        if (!draw.Indexed || draw.IndexBuffer is not { } indexBuffer)
        {
            for (var i = 0u; i < count; i++)
            {
                indices[i] = first + i;
            }

            return indices;
        }

        var storage = (SoftwareGpuBuffer)indexBuffer.Buffer.Storage!;
        var data = storage.Bytes;
        var is16 = indexBuffer.Format == GpuIndexFormat.Uint16;
        var restart = topology is GpuPrimitiveTopology.LineStrip or GpuPrimitiveTopology.TriangleStrip;
        for (var i = 0u; i < count; i++)
        {
            var offset = indexBuffer.Offset + ((ulong)(first + i) * (is16 ? 2UL : 4UL));
            uint index = is16 ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)offset)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));
            if (restart && index == (is16 ? 0xFFFFu : 0xFFFF_FFFFu))
            {
                indices[i] = -1;
                continue;
            }

            indices[i] = (uint)(index + baseVertex);
        }

        return indices;
    }

    /// <summary>
    /// The primitives of a topology, as positions in the indices (https://gpuweb.github.io/gpuweb/#primitive-assembly).
    /// <paramref name="parity"/> is the position, modulo 2, of the first index in its strip when the strip starts before the indices.
    /// </summary>
    private static IEnumerable<int[]> AssemblePrimitives(long[] indices, GpuPrimitiveTopology topology, int parity)
    {
        var size = topology switch
        {
            GpuPrimitiveTopology.PointList => 1,
            GpuPrimitiveTopology.LineList or GpuPrimitiveTopology.LineStrip => 2,
            _ => 3,
        };

        var strip = topology is GpuPrimitiveTopology.LineStrip or GpuPrimitiveTopology.TriangleStrip;
        var start = 0;
        while (start < indices.Length)
        {
            // A strip ends at a restart
            var end = start;
            while (end < indices.Length && indices[end] >= 0)
            {
                end++;
            }

            if (strip)
            {
                for (var i = start; i + size <= end; i++)
                {
                    // The odd triangles of a strip keep their first vertex and their winding: (i, i + 2, i + 1)
                    yield return size == 3 ? ((i - start + parity) % 2 == 0 ? [i, i + 1, i + 2] : [i, i + 2, i + 1]) : [i, i + 1];
                }
            }
            else
            {
                for (var i = start; i + size <= end; i += size)
                {
                    yield return size switch
                    {
                        1 => [i],
                        2 => [i, i + 1],
                        _ => [i, i + 1, i + 2],
                    };
                }
            }

            start = end + 1;
            parity = 0;
        }
    }
}
