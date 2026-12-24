---
title: WebGPU
description: Run the WebGPU code of a page, its WGSL compute and render shaders included, with a managed software backend.
---

`navigator.gpu` gives the pages the WebGPU API: adapters and devices, buffers, textures, samplers, bind groups, compute and render pipelines, command encoders, queries, and the `webgpu` context of the `canvas` elements and of the [OffscreenCanvas](cref:Meziantou.Framework.WebPlatform.Dom.OffscreenCanvas) objects. The WGSL shaders are compiled and run by an interpreter, and the primitives are drawn by a software rasterizer, so WebGPU needs no GPU and no rendering backend. The results are the same on every platform, including the browser (WebAssembly) and native AOT.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Html/CanvasTests.cs;region=WebPlatform_WebGpu;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JavaScriptScriptEngine();
using var context = new BrowsingContext(new BrowsingContextOptions
{
    ScriptEngine = engine,
    WebGpuBackend = new SoftwareWebGpuBackend { ShaderStepBudget = 10_000_000 },
});
var document = context.Navigate("https://example.com/", _ => """
    <script>
      (async () => {
        const device = await (await navigator.gpu.requestAdapter()).requestDevice();
        const module = device.createShaderModule({ code: `
          @group(0) @binding(0) var<storage, read_write> values: array<u32>;

          @compute @workgroup_size(4)
          fn main(@builtin(global_invocation_id) id: vec3u) {
            values[id.x] = id.x * id.x;
          }` });
        const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
        const storage = device.createBuffer({ size: 16, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
        const result = device.createBuffer({ size: 16, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
        const encoder = device.createCommandEncoder();
        const pass = encoder.beginComputePass();
        pass.setPipeline(pipeline);
        pass.setBindGroup(0, device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: storage } }] }));
        pass.dispatchWorkgroups(1);
        pass.end();
        encoder.copyBufferToBuffer(storage, 0, result, 0, 16);
        device.queue.submit([encoder.finish()]);
        await result.mapAsync(GPUMapMode.READ);
        document.title = new Uint32Array(result.getMappedRange()).join();
      })();
    </script>
    """);
context.EventLoop.RunUntilIdle();

Assert.Equal("0,1,4,9", document.Title);
```
<!-- endref -->

## Configuring the backend

[BrowsingContextOptions.WebGpuBackend](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.WebGpuBackend) is the implementation of the adapters. It defaults to [WebGpuBackend.Software](cref:Meziantou.Framework.WebPlatform.WebGpu.WebGpuBackend.Software); set it to a [SoftwareWebGpuBackend](cref:Meziantou.Framework.WebPlatform.WebGpu.SoftwareWebGpuBackend) to change its limits:

- [MemoryBudget](cref:Meziantou.Framework.WebPlatform.WebGpu.SoftwareWebGpuBackend.MemoryBudget): the bytes of the buffers, textures and query sets of all the devices of the backend (4 GiB by default). A larger allocation is an out-of-memory error, which the pages catch with the `out-of-memory` error scopes. The resources count until they are destroyed, or until the garbage collector collects their device. `WebGpuBackend.Software`, the default backend, is shared by the browsing contexts that do not set another one.
- [ShaderStepBudget](cref:Meziantou.Framework.WebPlatform.WebGpu.SoftwareWebGpuBackend.ShaderStepBudget): the work a command buffer can do, in shader statements (1 billion by default). A statement with a large expression counts as several ones, in proportion to its operations, and the other work counts too: the invocations, the commands, the bytes that are copied or cleared, the vertices, the primitives and the rows of pixels they cover. A command buffer that does more work is stopped and its device is lost, as a GPU watchdog does. The fragments that the depth and stencil tests reject are not shaded, unless the shader can discard fragments, sets their depth or their sample mask, writes a storage buffer or a storage texture, or uses the subgroup functions, or the pipeline uses `alphaToCoverageEnabled`: draw the opaque objects front to back.
- [MaxDegreeOfParallelism](cref:Meziantou.Framework.WebPlatform.WebGpu.SoftwareWebGpuBackend.MaxDegreeOfParallelism): the threads that run the workgroups and the batches of a command (`-1`, the default, uses every processor).

`queue.submit()` runs the commands before it returns, on the thread of the script. The budget bounds their work, not their time: 1 billion statements take from seconds to minutes. The limits of the script bound the time, and the commands stop soon after one of these events:

- The script reaches its [Timeout](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngineOptions.Timeout) or its memory limit, or the cancellation token of its engine is canceled. The script is terminated, as when it runs a loop that never ends.
- The page calls `terminate()` on the worker that submitted the commands.
- The host cancels the token it passed to [RunUntilIdleAsync()](cref:Meziantou.Framework.WebPlatform.Dom.DomEventLoop.RunUntilIdleAsync), or disposes the event loop.

The device is then lost, because its resources hold partial results.

Set `WebGpuBackend` to `null` to keep the API without an adapter: `requestAdapter()` resolves `null`, as in a browser on a machine without a supported GPU. Set [WebPlatformFeatures.WebGpuEnabled](cref:Meziantou.Framework.WebPlatform.Dom.WebPlatformFeatures.WebGpuEnabled) to false to remove the API: `navigator.gpu` and the `GPU*` interfaces are not exposed, and `getContext("webgpu")` returns `null`.

## What is supported

- The whole API of the specification, in the windows and in the workers: the validation and its errors (error scopes, `uncapturederror` events), the loss of the devices, the mapping of the buffers (`mapAsync()`, `getMappedRange()`), the copies, `writeBuffer()` and `writeTexture()`, the render bundles, the indirect draws and dispatches, the occlusion and timestamp queries (the nanoseconds since the creation of the device, quantized to 100 microseconds), and the transient attachments (`TRANSIENT_ATTACHMENT`). The adapter has the default limits of the specification, except `maxColorAttachmentBytesPerSample`, which is 64: 8 color attachments of 8 bytes.
- The immediate data: `setImmediates()` sets the bytes that the `var<immediate>` variable of the shaders reads (the `immediate_address_space` language feature of WGSL), up to the `maxImmediateSize` limit (64 bytes). A draw or a dispatch is an error when a byte of the variable that the shaders use is not set, except for the padding of its structures; `executeBundles()` unsets them.
- WGSL: the whole language, with its const and override expressions, the uniformity analysis, the alias analysis of the pointer arguments, the diagnostics and their filters, and the messages of `getCompilationInfo()`. An operation whose known operands make it invalid is an error even when its other operands are runtime values (`x / 0`, `x << 32u`, `clamp(x, 2.0, 1.0)`...): in the shader module for a const-expression, and when the pipeline is created for an override-expression. The variables of a function can use 16 KiB of the function address space, twice the minimum of the specification. Each invocation has 64 KiB for the private variables and the variables of all the functions that its entry point calls: a shader that needs more loses the device when it runs. A constructor whose arguments are const-expressions, such as the zero value `array<f32, 100000>()`, builds a value of at most 65536 components: a larger one is an error in the shader module. A value, such as an array loaded at once from a buffer, has at most 65536 components, and the values of an invocation have at most 262144 components: a shader that needs more loses the device when it runs. The compute shaders run with their workgroup memory, barriers and atomics. The fragment shaders run in quads of 2×2 pixels, so the derivatives (`dpdx()`, `fwidth()`...) and the implicit level of detail of the texture lookups are the ones of a GPU. A sampler with a `maxAnisotropy` greater than 1 (up to 16) filters anisotropically: it uses the level of detail of the minor axis of the footprint and averages the samples along its major axis.
- The WGSL language features of `navigator.gpu.wgslLanguageFeatures`, which the shaders use without a `requires` directive:
  - `swizzle_assignment`: a swizzle of a vector variable is assigned (`v.zx = vec2f(1, 2);`), as are its compound assignments.
  - `buffer_view`: the `buffer` and `buffer<N>` types are untyped memory that `bufferView()` and `bufferArrayView()` view as other types, and `bufferLength()` measures. A view that does not fit in the buffer is an error when its offset and size are const-expressions (or override-expressions, when the pipeline is created); at runtime, it is an invalid pointer, whose reads return zero and whose writes are dropped. The views of a runtime-sized buffer give the minimum binding size of the default layout.
  - `linear_indexing`: the `global_invocation_index` and `workgroup_index` built-in values of the compute shaders. A dispatch whose invocations cannot be indexed by a `u32` is an error.
  - `fragment_depth`: `@builtin(frag_depth, less)` and `@builtin(frag_depth, greater)`.
  - `texture_and_sampler_let`: a `let` holds a texture or a sampler.
  - `unrestricted_aliasing`: the pointer arguments of a function can alias the memory it writes.
  - `subgroup_id`: the `subgroup_id` and `num_subgroups` built-in values of the compute shaders.
  - `subgroup_uniformity`: the subgroup and quad functions must be called in a control flow that is uniform in the subgroup, not in the workgroup, and the reductions (`subgroupAdd()`, `subgroupBallot()`, `subgroupBroadcast()`...) return values that are uniform in the subgroup.
- The texture formats of the core specification, and the features `depth-clip-control`, `depth32float-stencil8`, `texture-compression-bc`, `texture-compression-bc-sliced-3d`, `texture-compression-etc2`, `texture-compression-astc`, `texture-compression-astc-sliced-3d`, `timestamp-query`, `indirect-first-instance`, `shader-f16`, `rg11b10ufloat-renderable`, `bgra8unorm-storage`, `float32-filterable`, `float32-blendable`, `clip-distances`, `dual-source-blending`, `texture-formats-tier1`, `texture-formats-tier2`, `primitive-index`, `texture-component-swizzle`, `texture-compression-unaligned`, `atomic-vec2u-min-max`, `subgroups` and `subgroup-size-control`. With `texture-compression-unaligned`, the size of a compressed texture need not be a multiple of its block size: the blocks at the edges are partly outside the texture. With `atomic-vec2u-min-max`, the shaders that `enable atomic_vec2u_min_max;` declare `atomic<vec2u>` variables, 64-bit unsigned integers whose component 0 holds the low 32 bits, and update them with `atomicStoreMin()` and `atomicStoreMax()`. The ASTC formats are decoded with the LDR profile, as the GPUs: an `-unorm` format at the precision of `f16` (decode_float16), an `-unorm-srgb` format at 8 bits. An illegal block, or a block of HDR data, reads as magenta, the error color of ASTC.
- The subgroups of the compute and fragment shaders that `enable subgroups;`: the subgroup and quad functions, and the `subgroup_invocation_id` and `subgroup_size` built-in values. A subgroup has 32 invocations: the consecutive invocations of a workgroup (by `local_invocation_index`), or 8 quads of the fragments of a triangle, in the order of the rows. The helper invocations take part in the quad functions only. With `subgroup-size-control`, the `@subgroup_size` attribute of a compute entry point sets the size, a power of two from 4 to 128 that divides the size of the workgroup along x.
- The sampling of the specification: nearest and linear filtering, mipmaps, anisotropic filtering, the bias of `textureSampleBias()` (clamped to [-16, 15.99]), the depth comparisons (the swizzle of the view applies to their result), and the seamless filtering of the cubes: a texel across an edge of a face comes from the adjacent face, and a texel at a corner of the cube is the texel of the face.
- The rasterization of the specification: clipping (with a guard band, as the GPUs: a triangle that the viewport cuts is rasterized whole, not split in triangles, and its samples outside of the viewport are not drawn), viewport and scissor, culling, depth bias and depth clamping, stencil, blending (with the dual-source factors), multisampling with 4 samples (sample masks, alpha-to-coverage, resolve), and the per-sample shading.
- The canvas shows its current texture when the page is painted (with a [rendering backend](01-Overview.md)), and `toDataURL()`, `toBlob()`, `drawImage()` and `copyExternalImageToTexture()` read it, in the color space of the canvas (`display-p3` keeps the colors out of the sRGB gamut). The current texture expires at the end of the task that got it, as in the browsers, or when the rendering of the document is updated: the canvas shows that frame until the next `getCurrentTexture()`, which returns a new texture, transparent black. Render to the texture in the task that gets it. `transferToImageBitmap()` of an `OffscreenCanvas` returns the frame and clears the canvas. `importExternalTexture()` and `copyExternalImageToTexture()` accept the images (SVG images included), canvases, image bitmaps, videos and video frames.

## Limits

The [WPT coverage](../10-WptCoverage/webgpu.md) gives the results of the WebGPU conformance test suite ([gpuweb/cts](https://github.com/gpuweb/cts)), and why the tests that do not pass fail.

- The renderer is slow: every invocation of a shader runs in the interpreter. It suits tests, compute shaders on small data and small canvases, not the animations of large canvases.
- The frames of a video come from the [media backend](../05-LoadingPages/12-AudioAndVideo.md): `MetadataMediaBackend` decodes no frame, so the external textures and the copies of its videos are black.
- The precision of the floating-point operations is the one of .NET: the results of the transcendental functions may differ in the last bits from a GPU, within the accuracy that WGSL allows.
- The compiler rejects the shaders whose statements or expressions are nested more than 127 times, whose expression trees (such as `a + b + c + ...`) are deeper than 1024, or whose types nest more than 255 arrays and structures. The uniformity analysis copies the values of the variables of a function at each loop and branch: a function with thousands of variables and thousands of loops or branches is an error in the shader module.
