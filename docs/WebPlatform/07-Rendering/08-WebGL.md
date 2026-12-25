---
title: WebGL
description: Run the WebGL 1 and WebGL 2 code of a page with a managed software renderer, and read the pixels it draws.
---

The `canvas` elements and the [OffscreenCanvas](cref:Meziantou.Framework.WebPlatform.Dom.OffscreenCanvas) objects have WebGL contexts: `getContext("webgl")` (or `"experimental-webgl"`) returns a [WebGLRenderingContext](cref:Meziantou.Framework.WebPlatform.Dom.WebGLRenderingContext), and `getContext("webgl2")` a [WebGL2RenderingContext](cref:Meziantou.Framework.WebPlatform.Dom.WebGL2RenderingContext). The shaders are compiled and run by a GLSL ES interpreter and the primitives are drawn by a software rasterizer, so WebGL needs no GPU and no rendering backend. The pixels are the same on every platform.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Html/CanvasTests.cs;region=WebPlatform_WebGL;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JavaScriptScriptEngine();
using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });
var document = context.Navigate("https://example.com/", _ => """
    <canvas id="scene" width="64" height="64"></canvas>
    <script>
      const gl = document.getElementById('scene').getContext('webgl');
      gl.clearColor(0, 0.5, 1, 1);
      gl.clear(gl.COLOR_BUFFER_BIT);
    </script>
    """);
context.EventLoop.RunUntilIdle();

// The context created by the page, read from .NET
var canvas = (HtmlCanvasElement)document.GetElementById("scene")!;
var gl = (WebGLRenderingContext)canvas.GetContext("webgl")!;
var pixel = new byte[4];
gl.ReadPixels(0, 0, 1, 1, format: 0x1908 /* RGBA */, type: 0x1401 /* UNSIGNED_BYTE */, pixel);
Assert.Equal([0, 128, 255, 255], pixel);
```
<!-- endref -->

## What is supported

- The whole API of WebGL 1 and WebGL 2: buffers, textures (2D, cube maps, 3D and 2D arrays, immutable storage, pixel unpacking from arrays, images (SVG images included), canvases, image bitmaps and video frames), renderbuffers, framebuffers, the draws and the instanced draws, the per-fragment operations (scissor, stencil, depth, blending, color mask, polygon offset), queries, samplers, sync objects, transform feedback, uniform buffers and vertex array objects.
- The shaders of GLSL ES 1.00 and 3.00, with the errors and the info logs of the compiler and of the linker. The values that GLSL leaves undefined (a variable without initializer, the result of a function that ends without `return`) are zero, in every invocation: the same draw call always gives the same pixels.
- The errors of the WebGL specification (`getError()`), and the loss of the context (`WEBGL_lose_context`, `webglcontextlost` and `webglcontextrestored` events). A restored context has the state of a new one: the objects created before the loss are invalid, and the page must create them and call `getExtension()` again.
- The sRGB textures and renderbuffers of WebGL 2 (`SRGB8`, `SRGB8_ALPHA8`): the shaders, the filters and the blending use linear colors.
- The float textures of WebGL 1 (`OES_texture_float`, `OES_texture_half_float`) keep their values. The `LINEAR` filters need `OES_texture_float_linear` or `OES_texture_half_float_linear`, and only the `RGBA` textures can be attached to a framebuffer.
- The extensions that do not need a GPU, such as `ANGLE_instanced_arrays`, `OES_vertex_array_object`, `WEBGL_draw_buffers`, `OES_texture_float`, `EXT_color_buffer_float`, `WEBGL_compressed_texture_s3tc` and `WEBGL_debug_shaders`.
- `makeXRCompatible()` resolves its promise: the software renderer works for any device.
- The canvas shows the drawing buffer when the page is painted (with a [rendering backend](01-Overview.md)), and `toDataURL()`, `toBlob()`, `drawImage()` and `transferToImageBitmap()` read it.
- `drawingBufferToneMapping()` is experimental (`WEBPLATEXP0031`, see [Experimental APIs](../09-Limitations.md#experimental-apis)).

## Limits

- The renderer is slow: every vertex and every fragment runs in the interpreter. It suits tests and small canvases, not animations of large canvases.
- A shader invocation stops (as if it was discarded) after 1,000,000 loop iterations. A draw call stops after 1,000,000,000 units of work, and the context is lost, as a GPU that runs a draw call for too long: the page gets a `webglcontextlost` event and the context cannot be restored. Each shader invocation, each loop iteration and each function call costs one unit, plus one unit for each 8 operations of its code. The code that does not run is not counted (the other branch of an `if`, of a `switch` or of a `?:`, the right operand of `&&` and `||`, the statements after an early `return` or a `discard`), unless it has less than 32 operations. The rasterizer also charges the primitives, the rows and the pixels that it visits. A `drawArrays()` call of more vertices than the budget loses the context before it runs.
- The limits of the script engine apply during a draw call: the timeout and the cancellation stop the draw and the script that called it. The memory limit is checked before the storage of the buffers, of the textures, of the renderbuffers and of the canvas is allocated.
- A texel takes 16 bytes, whatever the format of the texture. An image of a texture larger than 1 GiB (as the `webgl.max-size-per-texture-mib` preference of Firefox), or images of the textures and of the renderbuffers of a context larger than 4 GiB in total, give an `OUT_OF_MEMORY` error. The texels of a texture or of a renderbuffer are released when it is deleted, even when the page keeps a reference to it. The deleted objects, and the ones that the page no longer references once the garbage collector has collected them, do not count.
- There is no multisampling: `antialias` is ignored and the multisampled renderbuffers have one sample.
- The derivatives of GLSL (`dFdx()`, `dFdy()`, `fwidth()`) return 0, and the texture lookups with gradients use the level of detail of the sampler.
- `XRWebGLLayer` and the WebXR sessions are not implemented.
