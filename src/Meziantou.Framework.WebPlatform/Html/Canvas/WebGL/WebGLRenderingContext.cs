namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The WebGL 1 rendering context of a canvas (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14): the OpenGL ES 2.0 API,
/// rendered by a software rasterizer.
/// </summary>
/// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14"/>
[IdlInterface("WebGLRenderingContext", WebGLSpecs.WebGL1 + "#5.14")]
public sealed class WebGLRenderingContext : WebGLRenderingContextBase
{
    internal WebGLRenderingContext(HtmlCanvasElement canvas, WebGLContextAttributes attributes)
        : base(canvas, attributes)
    {
    }

    internal WebGLRenderingContext(OffscreenCanvas canvas, WebGLContextAttributes attributes)
        : base(canvas, attributes)
    {
    }

    internal override bool IsWebGL2 => false;
}
