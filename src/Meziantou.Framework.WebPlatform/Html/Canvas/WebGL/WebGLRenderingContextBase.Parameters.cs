using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// getParameter
public abstract partial class WebGLRenderingContextBase
{
    /// <summary>The name of the vendor (<c>VENDOR</c>).</summary>
    internal const string VendorName = "Meziantou";

    /// <summary>The name of the renderer (<c>RENDERER</c>).</summary>
    internal const string RendererName = "Meziantou.Framework.WebPlatform software renderer";

    /// <summary>Returns a parameter of the context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("getParameter", WebGLSpecs.WebGL1 + "#5.14.3")]
    public object? GetParameter(uint pname)
    {
        if (_contextLost)
            return null;

        if (TryGetParameter(pname, out var value))
            return value;

        SynthesizeError(INVALID_ENUM);
        return null;
    }

    /// <summary>Returns a parameter; WebGL 2 adds its parameters.</summary>
    private protected virtual bool TryGetParameter(uint pname, out object? value)
    {
        value = pname switch
        {
            ACTIVE_TEXTURE => TEXTURE0 + (uint)ActiveTextureUnit,
            ALIASED_LINE_WIDTH_RANGE => WebGLData.ToTypedArray(new float[] { 1, 1 }),
            ALIASED_POINT_SIZE_RANGE => WebGLData.ToTypedArray(new float[] { 1, WebGLLimits.MaxPointSize }),
            ALPHA_BITS => GetDrawBits(3),
            ARRAY_BUFFER_BINDING => ArrayBufferBinding,
            BLEND => IsCapabilityEnabled(BLEND),
            BLEND_COLOR => WebGLData.ToTypedArray(new[] { BlendColorValue.X, BlendColorValue.Y, BlendColorValue.Z, BlendColorValue.W }),
            BLEND_DST_ALPHA => BlendFuncValue.DstAlpha,
            BLEND_DST_RGB => BlendFuncValue.DstRgb,
            BLEND_EQUATION_ALPHA => BlendEquationValue.Alpha,
            BLEND_EQUATION_RGB => BlendEquationValue.Rgb,
            BLEND_SRC_ALPHA => BlendFuncValue.SrcAlpha,
            BLEND_SRC_RGB => BlendFuncValue.SrcRgb,
            BLUE_BITS => GetDrawBits(2),
            COLOR_CLEAR_VALUE => WebGLData.ToTypedArray(new[] { ClearColorValue.X, ClearColorValue.Y, ClearColorValue.Z, ClearColorValue.W }),
            COLOR_WRITEMASK => ColorWriteMask.ToArray(),
            COMPRESSED_TEXTURE_FORMATS => WebGLData.ToTypedArray(_extensions.CompressedTextureS3tc ? new[] { COMPRESSED_RGB_S3TC_DXT1_EXT, COMPRESSED_RGBA_S3TC_DXT1_EXT, COMPRESSED_RGBA_S3TC_DXT3_EXT, COMPRESSED_RGBA_S3TC_DXT5_EXT } : []),
            CULL_FACE => IsCapabilityEnabled(CULL_FACE),
            CULL_FACE_MODE => CullFaceMode,
            CURRENT_PROGRAM => CurrentProgram,
            DEPTH_BITS => GetDrawDepthStencilBits(depth: true),
            DEPTH_CLEAR_VALUE => (double)ClearDepthValue,
            DEPTH_FUNC => DepthFuncValue,
            DEPTH_RANGE => WebGLData.ToTypedArray(new[] { DepthRangeValue.Near, DepthRangeValue.Far }),
            DEPTH_TEST => IsCapabilityEnabled(DEPTH_TEST),
            DEPTH_WRITEMASK => DepthWriteMask,
            DITHER => IsCapabilityEnabled(DITHER),
            ELEMENT_ARRAY_BUFFER_BINDING => BoundVertexArray.ElementArrayBuffer,
            FRAMEBUFFER_BINDING => DrawFramebufferBinding,
            FRONT_FACE => FrontFaceMode,
            GENERATE_MIPMAP_HINT => _hints[GENERATE_MIPMAP_HINT],
            GREEN_BITS => GetDrawBits(1),
            IMPLEMENTATION_COLOR_READ_FORMAT => GetImplementationReadParameter(format: true),
            IMPLEMENTATION_COLOR_READ_TYPE => GetImplementationReadParameter(format: false),
            LINE_WIDTH => (double)LineWidthValue,
            MAX_COMBINED_TEXTURE_IMAGE_UNITS => WebGLLimits.MaxCombinedTextureImageUnits,
            MAX_CUBE_MAP_TEXTURE_SIZE => WebGLLimits.MaxCubeMapTextureSize,
            MAX_FRAGMENT_UNIFORM_VECTORS => WebGLLimits.MaxFragmentUniformVectors,
            MAX_RENDERBUFFER_SIZE => WebGLLimits.MaxRenderbufferSize,
            MAX_TEXTURE_IMAGE_UNITS => WebGLLimits.MaxTextureImageUnits,
            MAX_TEXTURE_SIZE => WebGLLimits.MaxTextureSize,
            MAX_VARYING_VECTORS => WebGLLimits.MaxVaryingVectors,
            MAX_VERTEX_ATTRIBS => WebGLLimits.MaxVertexAttribs,
            MAX_VERTEX_TEXTURE_IMAGE_UNITS => WebGLLimits.MaxVertexTextureImageUnits,
            MAX_VERTEX_UNIFORM_VECTORS => WebGLLimits.MaxVertexUniformVectors,
            MAX_VIEWPORT_DIMS => WebGLData.ToTypedArray(new[] { WebGLLimits.MaxViewportDimension, WebGLLimits.MaxViewportDimension }),
            PACK_ALIGNMENT => PackAlignment,
            POLYGON_OFFSET_FACTOR => (double)PolygonOffsetValue.Factor,
            POLYGON_OFFSET_FILL => IsCapabilityEnabled(POLYGON_OFFSET_FILL),
            POLYGON_OFFSET_UNITS => (double)PolygonOffsetValue.Units,
            RED_BITS => GetDrawBits(0),
            RENDERBUFFER_BINDING => RenderbufferBinding,
            RENDERER => "WebKit WebGL",
            SAMPLE_ALPHA_TO_COVERAGE => IsCapabilityEnabled(SAMPLE_ALPHA_TO_COVERAGE),
            SAMPLE_BUFFERS => 0,
            SAMPLE_COVERAGE => IsCapabilityEnabled(SAMPLE_COVERAGE),
            SAMPLE_COVERAGE_INVERT => SampleCoverageValue.Invert,
            SAMPLE_COVERAGE_VALUE => (double)SampleCoverageValue.Value,
            SAMPLES => 0,
            SCISSOR_BOX => WebGLData.ToTypedArray(new[] { Scissor.X, Scissor.Y, Scissor.Width, Scissor.Height }),
            SCISSOR_TEST => IsCapabilityEnabled(SCISSOR_TEST),
            SHADING_LANGUAGE_VERSION => IsWebGL2 ? "WebGL GLSL ES 3.00 (Meziantou)" : "WebGL GLSL ES 1.0 (Meziantou)",
            STENCIL_BACK_FAIL => StencilOpBack.Fail,
            STENCIL_BACK_FUNC => StencilFuncBack.Func,
            STENCIL_BACK_PASS_DEPTH_FAIL => StencilOpBack.ZFail,
            STENCIL_BACK_PASS_DEPTH_PASS => StencilOpBack.ZPass,
            STENCIL_BACK_REF => StencilFuncBack.Ref,
            STENCIL_BACK_VALUE_MASK => StencilFuncBack.Mask,
            STENCIL_BACK_WRITEMASK => StencilWriteMaskBack,
            STENCIL_BITS => GetDrawDepthStencilBits(depth: false),
            STENCIL_CLEAR_VALUE => ClearStencilValue,
            STENCIL_FAIL => StencilOpFront.Fail,
            STENCIL_FUNC => StencilFuncFront.Func,
            STENCIL_PASS_DEPTH_FAIL => StencilOpFront.ZFail,
            STENCIL_PASS_DEPTH_PASS => StencilOpFront.ZPass,
            STENCIL_REF => StencilFuncFront.Ref,
            STENCIL_TEST => IsCapabilityEnabled(STENCIL_TEST),
            STENCIL_VALUE_MASK => StencilFuncFront.Mask,
            STENCIL_WRITEMASK => StencilWriteMaskFront,
            SUBPIXEL_BITS => 4,
            TEXTURE_BINDING_2D => TextureUnits[ActiveTextureUnit][GetTargetIndex(TEXTURE_2D)],
            TEXTURE_BINDING_CUBE_MAP => TextureUnits[ActiveTextureUnit][GetTargetIndex(TEXTURE_CUBE_MAP)],
            UNPACK_ALIGNMENT => UnpackAlignment,
            UNPACK_COLORSPACE_CONVERSION_WEBGL => UnpackColorspaceConversion,
            UNPACK_FLIP_Y_WEBGL => UnpackFlipY,
            UNPACK_PREMULTIPLY_ALPHA_WEBGL => UnpackPremultiplyAlpha,
            VENDOR => "WebKit",
            VERSION => IsWebGL2 ? "WebGL 2.0 (Meziantou)" : "WebGL 1.0 (Meziantou)",
            VIEWPORT => WebGLData.ToTypedArray(new[] { Viewport.X, Viewport.Y, Viewport.Width, Viewport.Height }),
            _ => NotFound,
        };

        if (!ReferenceEquals(value, NotFound))
            return true;

        // The parameters of the extensions
        value = pname switch
        {
            UNMASKED_VENDOR_WEBGL when _extensions.Enabled.Contains("WEBGL_debug_renderer_info") => VendorName,
            UNMASKED_RENDERER_WEBGL when _extensions.Enabled.Contains("WEBGL_debug_renderer_info") => RendererName,
            FRAGMENT_SHADER_DERIVATIVE_HINT_OES when _extensions.StandardDerivatives || IsWebGL2 => _hints[FRAGMENT_SHADER_DERIVATIVE_HINT],
            MAX_TEXTURE_MAX_ANISOTROPY_EXT when _extensions.TextureFilterAnisotropic => 16.0,
            VERTEX_ARRAY_BINDING_OES when !IsWebGL2 && _extensions.Enabled.Contains("OES_vertex_array_object") => BoundVertexArrayObject,
            MAX_COLOR_ATTACHMENTS when !IsWebGL2 && _extensions.Enabled.Contains("WEBGL_draw_buffers") => WebGLLimits.MaxColorAttachments,
            MAX_DRAW_BUFFERS when !IsWebGL2 && _extensions.Enabled.Contains("WEBGL_draw_buffers") => WebGLLimits.MaxDrawBuffers,
            >= DRAW_BUFFER0 and < DRAW_BUFFER0 + (uint)WebGLLimits.MaxDrawBuffers when IsWebGL2 || _extensions.Enabled.Contains("WEBGL_draw_buffers") => GetDrawBuffer((int)(pname - DRAW_BUFFER0)),
            _ => NotFound,
        };

        return !ReferenceEquals(value, NotFound);
    }

    /// <summary>The marker of the parameters that are not handled.</summary>
    private protected static readonly object NotFound = new();

    /// <summary>Returns the draw buffer <paramref name="index"/> of the draw framebuffer.</summary>
    private uint GetDrawBuffer(int index)
    {
        if (DrawFramebufferBinding is { } framebuffer)
            return index < framebuffer.DrawBuffers.Length ? framebuffer.DrawBuffers[index] : NONE;

        return index == 0 ? DefaultDrawBuffer : NONE;
    }

    /// <summary>Returns the number of bits of a component of the color buffer of the draw framebuffer.</summary>
    private int GetDrawBits(int component)
    {
        if (DrawFramebufferBinding is not { } framebuffer)
            return DrawingBuffer.Color.Format.ColorBits[component];

        return framebuffer.Attachments.TryGetValue(COLOR_ATTACHMENT0, out var attachment) && attachment.Image is { Format.IsDepthOrStencil: false } image ? image.Format.ColorBits[component] : 0;
    }

    /// <summary>Returns the number of bits of the depth or the stencil buffer of the draw framebuffer.</summary>
    private int GetDrawDepthStencilBits(bool depth)
    {
        if (DrawFramebufferBinding is not { } framebuffer)
            return depth ? DrawingBuffer.Depth?.Format.DepthBits ?? 0 : DrawingBuffer.Stencil?.Format.StencilBits ?? 0;

        var bits = 0;
        foreach (var point in (ReadOnlySpan<uint>)[depth ? DEPTH_ATTACHMENT : STENCIL_ATTACHMENT, DEPTH_STENCIL_ATTACHMENT])
        {
            if (framebuffer.Attachments.TryGetValue(point, out var attachment) && attachment.Image is { } image)
            {
                bits = Math.Max(bits, depth ? image.Format.DepthBits : image.Format.StencilBits);
            }
        }

        return bits;
    }

    /// <summary>Returns <c>IMPLEMENTATION_COLOR_READ_FORMAT</c> or <c>IMPLEMENTATION_COLOR_READ_TYPE</c> for the read framebuffer.</summary>
    private uint? GetImplementationReadParameter(bool format)
    {
        WebGLFormat readFormat;
        if (ReadFramebufferBinding is { } framebuffer)
        {
            if (GetFramebufferStatus(framebuffer) != FRAMEBUFFER_COMPLETE)
            {
                SynthesizeError(INVALID_FRAMEBUFFER_OPERATION);
                return null;
            }

            if (!framebuffer.Attachments.TryGetValue(framebuffer.ReadBuffer, out var attachment) || attachment.Image is not { } image)
            {
                SynthesizeError(INVALID_OPERATION);
                return null;
            }

            readFormat = image.Format;
        }
        else
        {
            readFormat = DrawingBuffer.Color.Format;
        }

        var (readFormatValue, readType) = GetImplementationReadFormat(readFormat);
        return format ? readFormatValue : readType;
    }
}
