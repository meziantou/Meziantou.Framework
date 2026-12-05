using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

public sealed class WebGpuTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    // The script sets document.title; it runs in an async function, with the adapter and the device
    private string Run(string script, Func<BrowsingContextOptions, BrowsingContextOptions>? configure = null)
    {
        var options = new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        };

        var context = _contexts.Create(configure is null ? options : configure(options));
        var document = context.Navigate("https://example.com/", _ => "<canvas id=c width=2 height=2></canvas><script>(async () => {\n" + script + "\n})().catch(e => document.title = 'error: ' + e.name + ': ' + e.message);</script>");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document.Title;
    }

    private const string CreateDevice = """
        const adapter = await navigator.gpu.requestAdapter();
        const device = await adapter.requestDevice();

        """;

    [Fact]
    public void RequestAdapter_ReturnsTheSoftwareAdapter()
    {
        var result = Run(CreateDevice + """
            const results = [adapter.info.isFallbackAdapter, adapter.features.has('shader-f16'), device.features.has('shader-f16'), device.features.has('core-features-and-limits')];
            results.push(device.limits.maxBindGroups, device.limits.maxBufferSize, navigator.gpu.getPreferredCanvasFormat(), navigator.gpu.wgslLanguageFeatures.size > 0);
            results.push(await adapter.requestDevice().then(() => 'resolved', e => e.name));
            const device2 = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['shader-f16'], requiredLimits: { maxBindGroups: 2, maxStorageBufferBindingSize: undefined } });
            results.push(device2.features.has('shader-f16'), device2.limits.maxBindGroups);
            results.push(await (await navigator.gpu.requestAdapter()).requestDevice({ requiredLimits: { unknownLimit: 1 } }).then(() => 'resolved', e => e.name));
            document.title = results.join();
            """);

        Assert.Equal("true,true,false,true,4,268435456,rgba8unorm,true,OperationError,true,4,OperationError", result);
    }

    [Fact]
    public void Buffers_AreWrittenCopiedAndMapped()
    {
        var result = Run(CreateDevice + """
            const source = device.createBuffer({ size: 16, usage: GPUBufferUsage.COPY_SRC, mappedAtCreation: true });
            const created = source.getMappedRange();
            new Uint32Array(created).set([1, 2, 3, 4]);
            source.unmap();
            const destination = device.createBuffer({ size: 16, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            device.queue.writeBuffer(destination, 0, new Uint32Array([9, 9, 9, 9, 9]), 1, 4);
            const encoder = device.createCommandEncoder();
            encoder.copyBufferToBuffer(source, 4, destination, 8, 8);
            device.queue.submit([encoder.finish()]);
            const results = [created.byteLength, destination.mapState];
            const map = destination.mapAsync(GPUMapMode.READ);
            results.push(destination.mapState);
            await map;
            const range = destination.getMappedRange();
            results.push(destination.mapState, Array.from(new Uint32Array(range)).join(' '));
            destination.unmap();
            results.push(range.byteLength, destination.mapState);
            document.title = results.join();
            """);

        Assert.Equal("0,unmapped,pending,mapped,9 9 2 3,0,unmapped", result);
    }

    [Fact]
    public void Errors_AreReportedToTheErrorScopes()
    {
        var result = Run(CreateDevice + """
            const results = [];
            device.pushErrorScope('out-of-memory');
            device.pushErrorScope('validation');
            device.createBuffer({ size: 4, usage: GPUBufferUsage.MAP_READ | GPUBufferUsage.MAP_WRITE });
            const error = await device.popErrorScope();
            results.push(error.constructor.name, error.message.length > 0, await device.popErrorScope());
            results.push(await device.popErrorScope().then(() => 'resolved', e => e.name));
            const uncaptured = new Promise(resolve => device.addEventListener('uncapturederror', e => resolve(e.error.constructor.name)));
            device.createTexture({ size: [0, 0], format: 'rgba8unorm', usage: GPUTextureUsage.TEXTURE_BINDING });
            results.push(await uncaptured);
            try { device.createBuffer({ size: 6, usage: GPUBufferUsage.COPY_DST, mappedAtCreation: true }); } catch (e) { results.push(e.name); }
            device.destroy();
            const info = await device.lost;
            results.push(info.reason);
            document.title = results.join();
            """);

        Assert.Equal("GPUValidationError,true,,OperationError,GPUValidationError,RangeError,destroyed", result);
    }

    [Fact]
    public void RenderPass_ClearsTheAttachment()
    {
        var result = Run(CreateDevice + """
            const texture = device.createTexture({ size: [2, 2], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_SRC });
            const buffer = device.createBuffer({ size: 512, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [{ view: texture.createView(), loadOp: 'clear', storeOp: 'store', clearValue: [1, 0, 0.5, 1] }] });
            pass.end();
            encoder.copyTextureToBuffer({ texture, origin: [1, 1] }, { buffer, bytesPerRow: 256 }, [1, 1]);
            device.pushErrorScope('validation');
            device.queue.submit([encoder.finish()]);
            const error = await device.popErrorScope();
            await buffer.mapAsync(GPUMapMode.READ);
            document.title = [error, Array.from(new Uint8Array(buffer.getMappedRange(), 0, 4)).join(' ')].join();
            """);

        Assert.Equal(",255 0 128 255", result);
    }

    [Fact]
    public void CanvasContext_PresentsTheCurrentTexture()
    {
        var result = Run(CreateDevice + """
            const canvas = document.getElementById('c');
            const context = canvas.getContext('webgpu');
            const results = [context === canvas.getContext('webgpu'), canvas.getContext('2d'), context.getConfiguration()];
            try { context.getCurrentTexture(); } catch (e) { results.push(e.name); }
            context.configure({ device, format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT, alphaMode: 'premultiplied' });
            const texture = context.getCurrentTexture();
            results.push(texture === context.getCurrentTexture(), texture.width, texture.format, context.getConfiguration().alphaMode);
            const encoder = device.createCommandEncoder();
            encoder.beginRenderPass({ colorAttachments: [{ view: texture.createView(), loadOp: 'clear', storeOp: 'store', clearValue: [0, 0, 1, 1] }] }).end();
            device.queue.submit([encoder.finish()]);

            // The pixels of the canvas are copied to a texture
            const copy = device.createTexture({ size: [2, 2], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_DST | GPUTextureUsage.COPY_SRC });
            device.queue.copyExternalImageToTexture({ source: canvas }, { texture: copy }, [2, 2]);
            const buffer = device.createBuffer({ size: 4, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const copyEncoder = device.createCommandEncoder();
            copyEncoder.copyTextureToBuffer({ texture: copy, origin: [1, 0] }, { buffer }, [1, 1]);
            device.queue.submit([copyEncoder.finish()]);
            await buffer.mapAsync(GPUMapMode.READ);
            results.push(Array.from(new Uint8Array(buffer.getMappedRange())).join(' '));
            context.unconfigure();
            results.push(context.getConfiguration());
            document.title = results.join();
            """);

        Assert.Equal("true,,,InvalidStateError,true,2,rgba8unorm,premultiplied,0 0 255 255,", result);
    }

    // Runs a compute shader on a storage buffer of 'size' bytes at binding 0 (and an optional uniform buffer at binding 1), then reads the buffer back
    private const string RunCompute = """
        async function runCompute(code, size, workgroups, uniform) {
            const module = device.createShaderModule({ code });
            const info = await module.getCompilationInfo();
            if (info.messages.length > 0) throw new Error(info.messages.map(m => m.message).join('; '));
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const storage = device.createBuffer({ size, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
            const entries = [{ binding: 0, resource: { buffer: storage } }];
            if (uniform) {
                const buffer = device.createBuffer({ size: uniform.byteLength, usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST });
                device.queue.writeBuffer(buffer, 0, uniform);
                entries.push({ binding: 1, resource: { buffer } });
            }

            const bindGroup = device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries });
            const readback = device.createBuffer({ size, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginComputePass();
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, bindGroup);
            pass.dispatchWorkgroups(workgroups);
            pass.end();
            encoder.copyBufferToBuffer(storage, 0, readback, 0, size);
            device.queue.submit([encoder.finish()]);
            await readback.mapAsync(GPUMapMode.READ);
            return readback.getMappedRange().slice(0);
        }

        """;

    [Fact]
    public void Compute_RunsTheWorkgroups()
    {
        var result = Run(CreateDevice + RunCompute + """
            const code = `
                struct Data { count: atomic<u32>, values: array<u32> }
                @group(0) @binding(0) var<storage, read_write> data: Data;
                @group(0) @binding(1) var<uniform> factor: vec4u;
                var<workgroup> scratch: array<u32, 64>;

                fn square(x: u32) -> u32 { return x * x; }

                @compute @workgroup_size(64)
                fn main(@builtin(local_invocation_index) index: u32, @builtin(global_invocation_id) id: vec3u) {
                    scratch[index] = index;
                    workgroupBarrier();
                    var sum = 0u;
                    for (var i = 0u; i < 64u; i++) {
                        if (i % 2u == 0u) { continue; }
                        sum += scratch[i];
                        if (i > 60u) { break; }
                    }

                    atomicAdd(&data.count, 1u);
                    if (id.x < arrayLength(&data.values)) {
                        data.values[id.x] = square(id.x) + sum * factor.x;
                    }
                }`;
            const values = new Uint32Array(await runCompute(code, 404, 2, new Uint32Array([2, 0, 0, 0])));
            document.title = [values[0], values[1], values[6], values[100]].join();
            """);

        Assert.Equal("128,1922,1947,11723", result);
    }

    [Fact]
    public void Compute_RunsTheDivergentInvocations()
    {
        var result = Run(CreateDevice + RunCompute + """
            const code = `
                @group(0) @binding(0) var<storage, read_write> out: array<u32>;

                fn classify(x: u32) -> u32 {
                    if (x % 3u == 0u) { return 100u; }
                    var steps = 0u;
                    var v = x;
                    while (v != 1u) {
                        if (v % 2u == 0u) { v /= 2u; } else { v = 3u * v + 1u; }
                        steps++;
                    }
                    return steps;
                }

                @compute @workgroup_size(8)
                fn main(@builtin(global_invocation_id) id: vec3u) {
                    let x = id.x + 1u;
                    switch (x % 4u) {
                        case 0u: { out[id.x] = classify(x) + 1000u; }
                        default: { out[id.x] = classify(x); }
                    }
                }`;
            document.title = Array.from(new Uint32Array(await runCompute(code, 32, 1))).join();
            """);

        Assert.Equal("0,1,100,1002,5,100,16,1003", result);
    }

    [Fact]
    public void Compute_LosesTheDeviceWhenTheShaderRunsTooLong()
    {
        var result = Run(CreateDevice + RunCompute + """
            const code = `
                @group(0) @binding(0) var<storage, read_write> out: array<u32>;

                @compute @workgroup_size(1)
                fn main() {
                    var i = 0u;
                    loop {
                        i++;
                        if (i == 0u) { break; }
                    }
                    out[0] = i;
                }`;
            const lost = runCompute(code, 4, 1).then(() => 'mapped', e => e.name);
            const info = await device.lost;
            document.title = [info.reason, await lost].join();
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 10_000 } });

        Assert.Equal("unknown,OperationError", result);
    }

    [Fact]
    public void WebGpu_CanBeDisabled()
    {
        var disabled = Run("""
            document.title = [typeof navigator.gpu, typeof GPUDevice, document.getElementById('c').getContext('webgpu')].join();
            """, options => options with { Features = new WebPlatformFeatures { WebGpuEnabled = false } });
        var withoutBackend = Run("""
            document.title = [typeof navigator.gpu, await navigator.gpu.requestAdapter()].join();
            """, options => options with { WebGpuBackend = null });

        Assert.Equal("undefined,undefined,", disabled);
        Assert.Equal("object,", withoutBackend);
    }
}
