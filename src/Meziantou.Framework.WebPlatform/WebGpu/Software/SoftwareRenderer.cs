using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// Runs the commands of a render pass (https://gpuweb.github.io/gpuweb/#rendering-operations): the vertex fetch, the shading of
/// the vertices, the primitive assembly, the clipping, the rasterization (top-left rule, 8 bits of subpixel precision, the
/// standard sample positions), the fragment shading by quads, the depth and stencil tests and the blending.
/// </summary>
internal sealed partial class SoftwareRenderer
{
    /// <summary>The invocations that run together: 64 vertices, or 16 quads of fragments.</summary>
    private const int MaxLanes = 64;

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
    private sealed class ClipVertex(int varyingSize, int clipDistanceCount)
    {
        public double[] Position { get; } = new double[4];

        public double[] Varyings { get; } = varyingSize == 0 ? [] : new double[varyingSize];

        public double[] ClipDistances { get; } = clipDistanceCount == 0 ? [] : new double[clipDistanceCount];
    }

    /// <summary>A vertex in the framebuffer: its position (snapped to 1/256), its depth, the reciprocal of its clip w.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ScreenVertex(double X, double Y, double Z, double InverseW, double[] Varyings);

    private void Draw(GpuDrawCommand draw)
    {
        var pipeline = draw.Pipeline;
        var program = SoftwareRenderProgram.Get(pipeline);
        if (!ResolveCounts(draw, out var count, out var instanceCount, out var first, out var baseVertex, out var firstInstance))
            return;

        // The bindings, the attachments and the memory of the shaders are prepared by each draw
        _budget.Charge(DrawSteps);
        var context = new DrawContext(this, draw, program, _budget, (int)Math.Min(DrawChunkSize, count));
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

        var indices = new long[Math.Min(DrawChunkSize, count)];
        for (var instance = 0u; instance < instanceCount; instance++)
        {
            var primitiveIndex = 0u;
            var start = 0u;
            var stripStart = 0L;
            while (true)
            {
                var chunkCount = Math.Min(DrawChunkSize, count - start);
                var chunk = indices.AsSpan(0, (int)chunkCount);

                // The indices are read and assembled even when the primitives draw nothing
                context.Charge(chunkCount);

                // The instances share the indices when they are read at once
                if (instance == 0 || count > DrawChunkSize)
                {
                    ReadIndices(draw, chunk, start, first, baseVertex, topology);
                    context.SetIndices(chunk);
                }

                context.ShadeVertices(firstInstance + instance);

                // The winding of the triangles of a strip depends on their position in the strip, which can start in a previous chunk
                var parity = (int)(Math.Max(0L, start - stripStart) & 1);
                DrawPrimitives(context, chunk, topology, parity, ref primitiveIndex);
                if (count - start <= DrawChunkSize)
                    break;

                var lastRestart = chunk.LastIndexOf(-1L);
                if (lastRestart >= 0)
                {
                    stripStart = start + lastRestart + 1L;
                }

                start += chunkCount - overlap;
            }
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

    /// <summary>Reads the vertex indices of the draw from the vertex <paramref name="start"/> (with the base vertex); -1 is a primitive restart.</summary>
    private static void ReadIndices(GpuDrawCommand draw, Span<long> indices, uint start, uint first, int baseVertex, GpuPrimitiveTopology topology)
    {
        first += start;
        if (!draw.Indexed || draw.IndexBuffer is not { } indexBuffer)
        {
            for (var i = 0; i < indices.Length; i++)
            {
                indices[i] = first + (uint)i;
            }

            return;
        }

        var storage = (SoftwareGpuBuffer)indexBuffer.Buffer.Storage!;
        var data = storage.Bytes;
        var is16 = indexBuffer.Format == GpuIndexFormat.Uint16;
        var restart = topology is GpuPrimitiveTopology.LineStrip or GpuPrimitiveTopology.TriangleStrip;
        for (var i = 0; i < indices.Length; i++)
        {
            var offset = indexBuffer.Offset + ((ulong)(first + (uint)i) * (is16 ? 2UL : 4UL));
            uint index = is16 ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)offset)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));
            if (restart && index == (is16 ? 0xFFFFu : 0xFFFF_FFFFu))
            {
                indices[i] = -1;
                continue;
            }

            indices[i] = (uint)(index + baseVertex);
        }
    }

    /// <summary>
    /// Assembles the primitives of a topology from the indices (https://gpuweb.github.io/gpuweb/#primitive-assembly), and draws them.
    /// <paramref name="parity"/> is the position, modulo 2, of the first index in its strip when the strip starts before the indices.
    /// </summary>
    private void DrawPrimitives(DrawContext context, ReadOnlySpan<long> indices, GpuPrimitiveTopology topology, int parity, ref uint primitiveIndex)
    {
        var size = topology switch
        {
            GpuPrimitiveTopology.PointList => 1,
            GpuPrimitiveTopology.LineList or GpuPrimitiveTopology.LineStrip => 2,
            _ => 3,
        };

        var step = topology is GpuPrimitiveTopology.LineStrip or GpuPrimitiveTopology.TriangleStrip ? 1 : size;
        var start = 0;
        while (start < indices.Length)
        {
            // A strip ends at a restart
            var length = indices[start..].IndexOf(-1L);
            var end = length < 0 ? indices.Length : start + length;
            for (var i = start; i + size <= end; i += step)
            {
                var vertex = context.GetVertex(i);
                switch (size)
                {
                    // The odd triangles of a strip keep their first vertex and their winding: (i, i + 2, i + 1)
                    case 3 when step == 1 && (i - start + parity) % 2 != 0:
                        DrawTriangle(context, vertex, context.GetVertex(i + 2), context.GetVertex(i + 1), primitiveIndex);
                        break;
                    case 3:
                        DrawTriangle(context, vertex, context.GetVertex(i + 1), context.GetVertex(i + 2), primitiveIndex);
                        break;
                    case 2:
                        DrawLine(context, vertex, context.GetVertex(i + 1), primitiveIndex);
                        break;
                    default:
                        DrawPoint(context, vertex, primitiveIndex);
                        break;
                }

                primitiveIndex++;
            }

            start = end + 1;
            parity = 0;
        }
    }
}
