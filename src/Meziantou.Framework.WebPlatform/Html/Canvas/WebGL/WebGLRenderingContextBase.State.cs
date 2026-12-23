using System.Numerics;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// The fixed-function state of the context: the capabilities, the per-fragment operations, the viewport and the pixel storage
public abstract partial class WebGLRenderingContextBase
{
    internal (int X, int Y, int Width, int Height) Viewport { get; private set; }

    internal (int X, int Y, int Width, int Height) Scissor { get; private set; }

    internal Vector4 ClearColorValue { get; private set; }

    internal float ClearDepthValue { get; private set; } = 1;

    internal int ClearStencilValue { get; private set; }

    internal bool[] ColorWriteMask { get; } = [true, true, true, true];

    internal bool DepthWriteMask { get; private set; } = true;

    internal uint StencilWriteMaskFront { get; private set; } = uint.MaxValue;

    internal uint StencilWriteMaskBack { get; private set; } = uint.MaxValue;

    internal (uint Func, int Ref, uint Mask) StencilFuncFront { get; private set; } = (ALWAYS, 0, uint.MaxValue);

    internal (uint Func, int Ref, uint Mask) StencilFuncBack { get; private set; } = (ALWAYS, 0, uint.MaxValue);

    internal (uint Fail, uint ZFail, uint ZPass) StencilOpFront { get; private set; } = (KEEP, KEEP, KEEP);

    internal (uint Fail, uint ZFail, uint ZPass) StencilOpBack { get; private set; } = (KEEP, KEEP, KEEP);

    internal uint DepthFuncValue { get; private set; } = LESS;

    internal (float Near, float Far) DepthRangeValue { get; private set; } = (0, 1);

    internal Vector4 BlendColorValue { get; private set; }

    internal (uint Rgb, uint Alpha) BlendEquationValue { get; private set; } = (FUNC_ADD, FUNC_ADD);

    internal (uint SrcRgb, uint DstRgb, uint SrcAlpha, uint DstAlpha) BlendFuncValue { get; private set; } = (ONE, ZERO, ONE, ZERO);

    internal uint CullFaceMode { get; private set; } = BACK;

    internal uint FrontFaceMode { get; private set; } = CCW;

    internal float LineWidthValue { get; private set; } = 1;

    internal (float Factor, float Units) PolygonOffsetValue { get; private set; }

    internal (float Value, bool Invert) SampleCoverageValue { get; private set; } = (1, false);

    private readonly Dictionary<uint, uint> _hints = new() { [GENERATE_MIPMAP_HINT] = DONT_CARE, [FRAGMENT_SHADER_DERIVATIVE_HINT] = DONT_CARE };

    private readonly HashSet<uint> _enabledCapabilities = [DITHER];

    // The pixel storage parameters
    internal int PackAlignment { get; private set; } = 4;

    internal int UnpackAlignment { get; private set; } = 4;

    internal bool UnpackFlipY { get; private set; }

    internal bool UnpackPremultiplyAlpha { get; private set; }

    internal uint UnpackColorspaceConversion { get; private set; } = BROWSER_DEFAULT_WEBGL;

    internal int PackRowLength { get; private set; }

    internal int PackSkipPixels { get; private set; }

    internal int PackSkipRows { get; private set; }

    internal int UnpackRowLength { get; private set; }

    internal int UnpackImageHeight { get; private set; }

    internal int UnpackSkipPixels { get; private set; }

    internal int UnpackSkipRows { get; private set; }

    internal int UnpackSkipImages { get; private set; }

    /// <summary>Sets the initial values of the state of this file: the ones of its declarations.</summary>
    private void ResetFixedFunctionState()
    {
        Viewport = (0, 0, DrawingBuffer.Width, DrawingBuffer.Height);
        Scissor = Viewport;
        ClearColorValue = Vector4.Zero;
        ClearDepthValue = 1;
        ClearStencilValue = 0;
        Array.Fill(ColorWriteMask, value: true);
        DepthWriteMask = true;
        StencilWriteMaskFront = uint.MaxValue;
        StencilWriteMaskBack = uint.MaxValue;
        StencilFuncFront = (ALWAYS, 0, uint.MaxValue);
        StencilFuncBack = (ALWAYS, 0, uint.MaxValue);
        StencilOpFront = (KEEP, KEEP, KEEP);
        StencilOpBack = (KEEP, KEEP, KEEP);
        DepthFuncValue = LESS;
        DepthRangeValue = (0, 1);
        BlendColorValue = Vector4.Zero;
        BlendEquationValue = (FUNC_ADD, FUNC_ADD);
        BlendFuncValue = (ONE, ZERO, ONE, ZERO);
        CullFaceMode = BACK;
        FrontFaceMode = CCW;
        LineWidthValue = 1;
        PolygonOffsetValue = default;
        SampleCoverageValue = (1, false);
        _hints[GENERATE_MIPMAP_HINT] = DONT_CARE;
        _hints[FRAGMENT_SHADER_DERIVATIVE_HINT] = DONT_CARE;
        _enabledCapabilities.Clear();
        _enabledCapabilities.Add(DITHER);
        PackAlignment = 4;
        UnpackAlignment = 4;
        UnpackFlipY = false;
        UnpackPremultiplyAlpha = false;
        UnpackColorspaceConversion = BROWSER_DEFAULT_WEBGL;
        PackRowLength = 0;
        PackSkipPixels = 0;
        PackSkipRows = 0;
        UnpackRowLength = 0;
        UnpackImageHeight = 0;
        UnpackSkipPixels = 0;
        UnpackSkipRows = 0;
        UnpackSkipImages = 0;
    }

    internal bool IsCapabilityEnabled(uint cap) => _enabledCapabilities.Contains(cap);

    private bool IsValidCapability(uint cap) => cap switch
    {
        BLEND or CULL_FACE or DEPTH_TEST or DITHER or POLYGON_OFFSET_FILL or SAMPLE_ALPHA_TO_COVERAGE or SAMPLE_COVERAGE or SCISSOR_TEST or STENCIL_TEST => true,
        RASTERIZER_DISCARD => IsWebGL2,
        _ => false,
    };

    /// <summary>Enables a capability (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("enable", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void Enable(uint cap) => SetCapability(cap, enabled: true);

    /// <summary>Disables a capability (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("disable", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void Disable(uint cap) => SetCapability(cap, enabled: false);

    private void SetCapability(uint cap, bool enabled)
    {
        if (!Begin())
            return;

        if (!IsValidCapability(cap))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (enabled)
        {
            _enabledCapabilities.Add(cap);
        }
        else
        {
            _enabledCapabilities.Remove(cap);
        }
    }

    /// <summary>Returns whether a capability is enabled (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("isEnabled", WebGLSpecs.WebGL1 + "#5.14.3")]
    public bool IsEnabled(uint cap)
    {
        if (_contextLost)
            return false;

        if (!IsValidCapability(cap))
        {
            SynthesizeError(INVALID_ENUM);
            return false;
        }

        return _enabledCapabilities.Contains(cap);
    }

    /// <summary>Sets the viewport (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.4).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.4"/>
    [IdlMember("viewport", WebGLSpecs.WebGL1 + "#5.14.4")]
    public void SetViewport(int x, int y, int width, int height)
    {
        if (!Begin())
            return;

        if (width < 0 || height < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        Viewport = (x, y, Math.Min(width, WebGLLimits.MaxViewportDimension), Math.Min(height, WebGLLimits.MaxViewportDimension));
    }

    /// <summary>Sets the scissor box (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("scissor", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void SetScissor(int x, int y, int width, int height)
    {
        if (!Begin())
            return;

        if (width < 0 || height < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        Scissor = (x, y, width, height);
    }

    /// <summary>Sets the color used by <see cref="Clear"/> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("clearColor", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void ClearColor(float red, float green, float blue, float alpha)
    {
        if (Begin())
        {
            ClearColorValue = new Vector4(red, green, blue, alpha);
        }
    }

    /// <summary>Sets the depth used by <see cref="Clear"/>, clamped to [0, 1] (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("clearDepth", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void ClearDepth(float depth)
    {
        if (Begin())
        {
            ClearDepthValue = float.IsNaN(depth) ? 0 : Math.Clamp(depth, 0, 1);
        }
    }

    /// <summary>Sets the stencil value used by <see cref="Clear"/> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("clearStencil", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void ClearStencil(int s)
    {
        if (Begin())
        {
            ClearStencilValue = s;
        }
    }

    /// <summary>Sets which components of the colors are written (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("colorMask", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void ColorMask(bool red, bool green, bool blue, bool alpha)
    {
        if (!Begin())
            return;

        ColorWriteMask[0] = red;
        ColorWriteMask[1] = green;
        ColorWriteMask[2] = blue;
        ColorWriteMask[3] = alpha;
    }

    /// <summary>Sets whether the depth buffer is written (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("depthMask", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void DepthMask(bool flag)
    {
        if (Begin())
        {
            DepthWriteMask = flag;
        }
    }

    /// <summary>Sets the comparison of the depth test (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("depthFunc", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void DepthFunc(uint func)
    {
        if (!Begin())
            return;

        if (!IsComparisonFunction(func))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        DepthFuncValue = func;
    }

    /// <summary>Sets the range of the depths of the window coordinates (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.4).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.4"/>
    [IdlMember("depthRange", WebGLSpecs.WebGL1 + "#5.14.4")]
    public void DepthRange(float zNear, float zFar)
    {
        if (!Begin())
            return;

        // https://registry.khronos.org/webgl/specs/latest/1.0/#VIEWPORT_DEPTH_RANGE: zNear must not be greater than zFar
        if (zNear > zFar)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        DepthRangeValue = (Math.Clamp(zNear, 0, 1), Math.Clamp(zFar, 0, 1));
    }

    /// <summary>Sets the stencil test of both faces (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("stencilFunc", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void StencilFunc(uint func, int @ref, uint mask) => StencilFuncSeparate(FRONT_AND_BACK, func, @ref, mask);

    /// <summary>Sets the stencil test of the front or back faces (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("stencilFuncSeparate", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void StencilFuncSeparate(uint face, uint func, int @ref, uint mask)
    {
        if (!Begin())
            return;

        if (!IsFace(face) || !IsComparisonFunction(func))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (face is FRONT or FRONT_AND_BACK)
        {
            StencilFuncFront = (func, @ref, mask);
        }

        if (face is BACK or FRONT_AND_BACK)
        {
            StencilFuncBack = (func, @ref, mask);
        }
    }

    /// <summary>Sets which bits of the stencil buffer are written, for both faces (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("stencilMask", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void StencilMask(uint mask) => StencilMaskSeparate(FRONT_AND_BACK, mask);

    /// <summary>Sets which bits of the stencil buffer are written, for the front or back faces (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("stencilMaskSeparate", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void StencilMaskSeparate(uint face, uint mask)
    {
        if (!Begin())
            return;

        if (!IsFace(face))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (face is FRONT or FRONT_AND_BACK)
        {
            StencilWriteMaskFront = mask;
        }

        if (face is BACK or FRONT_AND_BACK)
        {
            StencilWriteMaskBack = mask;
        }
    }

    /// <summary>Sets the operations of the stencil test, for both faces (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("stencilOp", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void StencilOp(uint fail, uint zfail, uint zpass) => StencilOpSeparate(FRONT_AND_BACK, fail, zfail, zpass);

    /// <summary>Sets the operations of the stencil test, for the front or back faces (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("stencilOpSeparate", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void StencilOpSeparate(uint face, uint fail, uint zfail, uint zpass)
    {
        if (!Begin())
            return;

        if (!IsFace(face) || !IsStencilOperation(fail) || !IsStencilOperation(zfail) || !IsStencilOperation(zpass))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (face is FRONT or FRONT_AND_BACK)
        {
            StencilOpFront = (fail, zfail, zpass);
        }

        if (face is BACK or FRONT_AND_BACK)
        {
            StencilOpBack = (fail, zfail, zpass);
        }
    }

    /// <summary>Sets the constant color of the blending (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("blendColor", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void BlendColor(float red, float green, float blue, float alpha)
    {
        if (Begin())
        {
            BlendColorValue = new Vector4(red, green, blue, alpha);
        }
    }

    /// <summary>Sets the equation of the blending (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("blendEquation", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void BlendEquation(uint mode) => BlendEquationSeparate(mode, mode);

    /// <summary>Sets the equations of the blending of the colors and of the alpha (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("blendEquationSeparate", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void BlendEquationSeparate(uint modeRGB, uint modeAlpha)
    {
        if (!Begin())
            return;

        if (!IsBlendEquation(modeRGB) || !IsBlendEquation(modeAlpha))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        BlendEquationValue = (modeRGB, modeAlpha);
    }

    /// <summary>Sets the factors of the blending (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("blendFunc", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void BlendFunc(uint sfactor, uint dfactor) => BlendFuncSeparate(sfactor, dfactor, sfactor, dfactor);

    /// <summary>Sets the factors of the blending of the colors and of the alpha (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("blendFuncSeparate", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void BlendFuncSeparate(uint srcRGB, uint dstRGB, uint srcAlpha, uint dstAlpha)
    {
        if (!Begin())
            return;

        if (!IsBlendFactor(srcRGB) || !IsBlendFactor(dstRGB) || !IsBlendFactor(srcAlpha) || !IsBlendFactor(dstAlpha) || (!IsWebGL2 && dstRGB == SRC_ALPHA_SATURATE) || (!IsWebGL2 && dstAlpha == SRC_ALPHA_SATURATE))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        // https://registry.khronos.org/webgl/specs/latest/1.0/#6.13: a constant color and a constant alpha cannot be used together
        static bool IsConstantColor(uint f) => f is CONSTANT_COLOR or ONE_MINUS_CONSTANT_COLOR;
        static bool IsConstantAlpha(uint f) => f is CONSTANT_ALPHA or ONE_MINUS_CONSTANT_ALPHA;
        if ((IsConstantColor(srcRGB) && IsConstantAlpha(dstRGB)) || (IsConstantAlpha(srcRGB) && IsConstantColor(dstRGB)))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        BlendFuncValue = (srcRGB, dstRGB, srcAlpha, dstAlpha);
    }

    /// <summary>Sets which faces are culled (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("cullFace", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void CullFace(uint mode)
    {
        if (!Begin())
            return;

        if (!IsFace(mode))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        CullFaceMode = mode;
    }

    /// <summary>Sets the winding of the front faces (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("frontFace", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void FrontFace(uint mode)
    {
        if (!Begin())
            return;

        if (mode is not (CW or CCW))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        FrontFaceMode = mode;
    }

    /// <summary>Sets the width of the lines (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3): the implementation draws lines of 1 pixel.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("lineWidth", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void LineWidth(float width)
    {
        if (!Begin())
            return;

        if (float.IsNaN(width) || width <= 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        LineWidthValue = width;
    }

    /// <summary>Sets the offset added to the depths of the polygons (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("polygonOffset", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void PolygonOffset(float factor, float units)
    {
        if (Begin())
        {
            PolygonOffsetValue = (factor, units);
        }
    }

    /// <summary>Sets the coverage of the multisampling (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3): the drawing buffer is not multisampled.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("sampleCoverage", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void SampleCoverage(float value, bool invert)
    {
        if (Begin())
        {
            SampleCoverageValue = (Math.Clamp(value, 0, 1), invert);
        }
    }

    /// <summary>Sets a hint (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3): it has no effect.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.3"/>
    [IdlMember("hint", WebGLSpecs.WebGL1 + "#5.14.3")]
    public void Hint(uint target, uint mode)
    {
        if (!Begin())
            return;

        if (mode is not (FASTEST or NICEST or DONT_CARE) || target is not GENERATE_MIPMAP_HINT && !(target == FRAGMENT_SHADER_DERIVATIVE_HINT && (IsWebGL2 || _extensions.StandardDerivatives)))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        _hints[target] = mode;
    }

    /// <summary>Sets a parameter of the storage of the pixels (https://registry.khronos.org/webgl/specs/latest/1.0/#PIXEL_STORAGE_PARAMETERS).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#PIXEL_STORAGE_PARAMETERS"/>
    [IdlMember("pixelStorei", WebGLSpecs.WebGL1 + "#PIXEL_STORAGE_PARAMETERS")]
    public void PixelStorei(uint pname, int param)
    {
        if (!Begin())
            return;

        switch (pname)
        {
            case PACK_ALIGNMENT or UNPACK_ALIGNMENT:
                if (param is not (1 or 2 or 4 or 8))
                {
                    SynthesizeError(INVALID_VALUE);
                    return;
                }

                if (pname == PACK_ALIGNMENT)
                {
                    PackAlignment = param;
                }
                else
                {
                    UnpackAlignment = param;
                }

                return;

            case UNPACK_FLIP_Y_WEBGL:
                UnpackFlipY = param != 0;
                return;

            case UNPACK_PREMULTIPLY_ALPHA_WEBGL:
                UnpackPremultiplyAlpha = param != 0;
                return;

            case UNPACK_COLORSPACE_CONVERSION_WEBGL:
                if ((uint)param is not (BROWSER_DEFAULT_WEBGL or NONE))
                {
                    SynthesizeError(INVALID_ENUM);
                    return;
                }

                UnpackColorspaceConversion = (uint)param;
                return;

            case PACK_ROW_LENGTH or PACK_SKIP_PIXELS or PACK_SKIP_ROWS or UNPACK_ROW_LENGTH or UNPACK_IMAGE_HEIGHT or UNPACK_SKIP_PIXELS or UNPACK_SKIP_ROWS or UNPACK_SKIP_IMAGES when IsWebGL2:
                if (param < 0)
                {
                    SynthesizeError(INVALID_VALUE);
                    return;
                }

                switch (pname)
                {
                    case PACK_ROW_LENGTH: PackRowLength = param; break;
                    case PACK_SKIP_PIXELS: PackSkipPixels = param; break;
                    case PACK_SKIP_ROWS: PackSkipRows = param; break;
                    case UNPACK_ROW_LENGTH: UnpackRowLength = param; break;
                    case UNPACK_IMAGE_HEIGHT: UnpackImageHeight = param; break;
                    case UNPACK_SKIP_PIXELS: UnpackSkipPixels = param; break;
                    case UNPACK_SKIP_ROWS: UnpackSkipRows = param; break;
                    default: UnpackSkipImages = param; break;
                }

                return;

            default:
                SynthesizeError(INVALID_ENUM);
                return;
        }
    }

    /// <summary>Waits for the commands to complete (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11): the commands run synchronously.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11"/>
    [IdlMember("finish", WebGLSpecs.WebGL1 + "#5.14.11")]
    public void Finish()
    {
    }

    /// <summary>Flushes the commands (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11): the commands run synchronously.</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11"/>
    [IdlMember("flush", WebGLSpecs.WebGL1 + "#5.14.11")]
    public void Flush()
    {
    }

    private static bool IsFace(uint face) => face is FRONT or BACK or FRONT_AND_BACK;

    private static bool IsComparisonFunction(uint func) => func is NEVER or LESS or EQUAL or LEQUAL or GREATER or NOTEQUAL or GEQUAL or ALWAYS;

    private static bool IsStencilOperation(uint op) => op is KEEP or ZERO or REPLACE or INCR or INCR_WRAP or DECR or DECR_WRAP or INVERT;

    private bool IsBlendEquation(uint mode) => mode is FUNC_ADD or FUNC_SUBTRACT or FUNC_REVERSE_SUBTRACT || (mode is MIN or MAX && (IsWebGL2 || _extensions.BlendMinMax));

    private static bool IsBlendFactor(uint factor) => factor is ZERO or ONE or SRC_COLOR or ONE_MINUS_SRC_COLOR or DST_COLOR or ONE_MINUS_DST_COLOR or SRC_ALPHA or ONE_MINUS_SRC_ALPHA or DST_ALPHA or ONE_MINUS_DST_ALPHA or CONSTANT_COLOR or ONE_MINUS_CONSTANT_COLOR or CONSTANT_ALPHA or ONE_MINUS_CONSTANT_ALPHA or SRC_ALPHA_SATURATE;
}
