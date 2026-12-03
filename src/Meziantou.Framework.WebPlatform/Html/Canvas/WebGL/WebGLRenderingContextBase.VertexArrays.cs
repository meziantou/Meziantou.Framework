using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// The vertex array objects, the instanced draws and the draw buffers, shared by WebGL 2 and the extensions of WebGL 1
public abstract partial class WebGLRenderingContextBase
{
    internal void DrawArraysInstancedCore(uint mode, int first, int count, int instanceCount) => DrawArraysCore(mode, first, count, instanceCount, instanced: true);

    internal void DrawElementsInstancedCore(uint mode, int count, uint type, long offset, int instanceCount) => DrawElementsCore(mode, count, type, offset, instanceCount, instanced: true, rangeEnd: null);

    /// <summary>Sets the divisor of an attribute array (<c>vertexAttribDivisor</c>).</summary>
    internal void SetAttributeDivisor(uint index, uint divisor)
    {
        if (!Begin())
            return;

        if (index >= WebGLLimits.MaxVertexAttribs)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        BoundVertexArray.Attributes[index].Divisor = (int)Math.Min(divisor, int.MaxValue);
    }

    /// <summary>
    /// Selects the color buffers the outputs of the fragment shader are written to (<c>drawBuffers</c>,
    /// https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 4.2.1).
    /// </summary>
    internal void SetDrawBuffers(IReadOnlyList<uint> buffers)
    {
        ArgumentNullException.ThrowIfNull(buffers);
        if (!Begin())
            return;

        if (DrawFramebufferBinding is not { } framebuffer)
        {
            if (buffers.Count != 1 || buffers[0] is not (BACK or NONE))
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            DefaultDrawBuffer = buffers[0];
            return;
        }

        if (buffers.Count > WebGLLimits.MaxDrawBuffers)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        for (var i = 0; i < buffers.Count; i++)
        {
            var buffer = buffers[i];
            if (buffer == NONE || buffer == COLOR_ATTACHMENT0 + (uint)i)
                continue;

            SynthesizeError(buffer == BACK || (buffer >= COLOR_ATTACHMENT0 && buffer < COLOR_ATTACHMENT0 + (uint)WebGLLimits.MaxColorAttachments) ? INVALID_OPERATION : INVALID_ENUM);
            return;
        }

        var values = new uint[WebGLLimits.MaxDrawBuffers];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = i < buffers.Count ? buffers[i] : NONE;
        }

        framebuffer.DrawBuffers = values;
    }

    // ---- Vertex array objects

    internal void DeleteVertexArrayCore(WebGLObject? arrayObject)
    {
        if (!Begin() || !ValidateObject(arrayObject, allowDeleted: true) || arrayObject is null || arrayObject.IsDeleted)
            return;

        arrayObject.IsDeleted = true;
        if (BoundVertexArrayObject == arrayObject)
        {
            BoundVertexArrayObject = null;
            BoundVertexArray = DefaultVertexArray;
        }
    }

    internal bool IsVertexArrayCore(WebGLObject? arrayObject) => IsLive(arrayObject);

    internal void BindVertexArrayCore(WebGLObject? arrayObject)
    {
        if (!Begin() || !ValidateObject(arrayObject))
            return;

        if (arrayObject is not null and not IWebGLVertexArray)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (arrayObject is not null)
        {
            arrayObject.WasBound = true;
        }

        BoundVertexArrayObject = arrayObject;
        BoundVertexArray = arrayObject is IWebGLVertexArray vertexArray ? vertexArray.State : DefaultVertexArray;
    }
}
