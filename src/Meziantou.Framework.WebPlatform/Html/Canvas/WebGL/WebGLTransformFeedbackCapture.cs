using System.Buffers.Binary;
using Meziantou.Framework.WebPlatform.Glsl;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// Writes the captured varyings of the vertices of a draw to the buffers of the active transform feedback
/// (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 2.15.2).
/// </summary>
internal sealed class WebGLTransformFeedbackCapture
{
    private readonly WebGLTransformFeedback _transformFeedback;
    private readonly (GlslActiveVariable Variable, int Components, int Buffer)[] _varyings;

    /// <param name="transformFeedback">The active transform feedback.</param>
    /// <param name="varyings">The captured varyings of the program.</param>
    /// <param name="bufferMode"><c>INTERLEAVED_ATTRIBS</c> or <c>SEPARATE_ATTRIBS</c>.</param>
    public WebGLTransformFeedbackCapture(WebGLTransformFeedback transformFeedback, GlslActiveVariable[] varyings, uint bufferMode)
    {
        _transformFeedback = transformFeedback;
        _varyings = new (GlslActiveVariable, int, int)[varyings.Length];
        for (var i = 0; i < varyings.Length; i++)
        {
            var components = WebGLRenderingContextBase.GetUniformComponentCount((uint)varyings[i].GLType) * varyings[i].Size;
            _varyings[i] = (varyings[i], components, bufferMode == SEPARATE_ATTRIBS ? i : 0);
        }
    }

    /// <summary>The number of the primitives written.</summary>
    public long PrimitiveCount { get; private set; }

    /// <summary>Whether the buffers have enough space for the given number of vertices.</summary>
    public bool HasSpaceFor(long vertexCount)
    {
        // A range can start after the end of its buffer: only a draw that captures vertices is an error
        if (vertexCount == 0)
            return true;

        Span<long> strides = stackalloc long[WebGLLimits.MaxTransformFeedbackSeparateAttribs];
        strides.Clear();
        foreach (var (_, components, buffer) in _varyings)
        {
            strides[buffer] += components * 4;
        }

        for (var i = 0; i < strides.Length; i++)
        {
            if (strides[i] == 0)
                continue;

            var binding = _transformFeedback.Buffers[i];
            var available = (binding.Buffer?.Data.Length ?? 0) - binding.Offset;
            if (binding.Size != 0)
            {
                available = Math.Min(available, binding.Size);
            }

            // The number of vertices is less than 2^62 / stride: the product cannot overflow after the division
            if (vertexCount > (available - _transformFeedback.WrittenBytes[i]) / strides[i])
                return false;
        }

        return true;
    }

    /// <summary>Writes the varyings of a vertex: the space was checked by <see cref="HasSpaceFor"/>.</summary>
    public void Write(WebGLVertex vertex)
    {
        foreach (var (variable, components, buffer) in _varyings)
        {
            var binding = _transformFeedback.Buffers[buffer];
            ref var written = ref _transformFeedback.WrittenBytes[buffer];
            var destination = binding.Buffer!.Data.AsSpan((int)(binding.Offset + written), components * 4);
            for (var i = 0; i < components; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(destination[(i * 4)..], GetComponent(vertex, variable, i));
            }

            written += components * 4;
        }
    }

    public void EndPrimitive() => PrimitiveCount++;

    private static float GetComponent(WebGLVertex vertex, GlslActiveVariable variable, int component)
    {
        if (variable.Name == "gl_Position")
            return vertex.Position[component];

        if (variable.Name == "gl_PointSize")
            return vertex.PointSize;

        return vertex.Varyings[variable.Location + component];
    }
}
