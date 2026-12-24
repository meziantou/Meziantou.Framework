using System.Globalization;
using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.WebGpu;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

public sealed class WebGpuTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();
    private Document? _document;

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    // The script sets document.title; it runs in an async function, with the adapter and the device. The clock is advanced by
    // 'frames' animation frames
    private string Run(string script, Func<BrowsingContextOptions, BrowsingContextOptions>? configure = null, int frames = 0)
    {
        var clock = new FakeTimeProvider();
        var options = new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        };

        var context = _contexts.Create(configure is null ? options : configure(options));
        var document = context.Navigate("https://example.com/", _ => "<canvas id=c width=2 height=2></canvas><script>(async () => {\n" + script + "\n})().catch(e => document.title = 'error: ' + e.name + ': ' + e.message);</script>");
        _contexts.EventLoop.RunUntilIdle();
        for (var i = 0; i < frames; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(20));
            _contexts.EventLoop.RunUntilIdle();
        }

        Assert.Empty(_errors);
        _document = document;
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
    public async Task NearlyExhaustedStackWithoutThreads_ReportsErrors()
    {
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate("https://example.com/", _ => "");
        var adapter = await Complete(document.DefaultView!.Navigator.Gpu.RequestAdapter());
        var device = await Complete(adapter!.RequestDevice());
        var module = device.CreateShaderModule(new GpuShaderModuleDescriptor { Code = "@compute @workgroup_size(1) fn main() { var a = 1; a++; } @vertex fn vertex() -> @builtin(position) vec4f { return vec4f(); }" });
        var compute = new GpuComputePipelineDescriptor { Layout = GpuAutoLayoutMode.Auto, Compute = new GpuProgrammableStage { Module = module } };
        var render = new GpuRenderPipelineDescriptor { Layout = GpuAutoLayoutMode.Auto, Vertex = new GpuVertexState { Module = module }, DepthStencil = new GpuDepthStencilState { Format = GpuTextureFormat.Depth32float, DepthWriteEnabled = true, DepthCompare = GpuCompareFunction.Always } };

        // The module is already compiled: the creation of the pipelines checks its functions
        device.PushErrorScope(GpuErrorFilter.Internal);
        RunWithoutStack(() => device.CreateComputePipeline(compute));
        Assert.IsType<GpuInternalError>(await Complete(device.PopErrorScope()));
        device.PushErrorScope(GpuErrorFilter.Internal);
        RunWithoutStack(() => device.CreateRenderPipeline(render));
        Assert.IsType<GpuInternalError>(await Complete(device.PopErrorScope()));

        Task<GpuComputePipeline>? computeTask = null;
        Task<GpuRenderPipeline>? renderTask = null;
        RunWithoutStack(() => computeTask = device.CreateComputePipelineAsync(compute));
        RunWithoutStack(() => renderTask = device.CreateRenderPipelineAsync(render));
        Assert.Equal(GpuPipelineErrorReason.Internal, (await Assert.ThrowsAsync<GpuPipelineError>(() => Complete(computeTask!))).Reason);
        Assert.Equal(GpuPipelineErrorReason.Internal, (await Assert.ThrowsAsync<GpuPipelineError>(() => Complete(renderTask!))).Reason);

        // The shader is compiled and run by the submission
        var encoder = device.CreateCommandEncoder();
        var pass = encoder.BeginComputePass();
        pass.SetPipeline(device.CreateComputePipeline(compute));
        pass.DispatchWorkgroups(1);
        pass.End();
        var commands = encoder.Finish();
        RunWithoutStack(() => device.Queue.Submit([commands]));
        Assert.Equal(GpuDeviceLostReason.Unknown, (await Complete(device.Lost)).Reason);

        static void RunWithoutStack(Action action) => WgslTests.RunOnANearlyExhaustedStack(action, simulatesBrowser: true);

        Task<T> Complete<T>(Task<T> task)
        {
            _contexts.EventLoop.RunUntilIdle();
            return task;
        }
    }

    private sealed record UnknownCommand : GpuCommand;

    [Fact]
    public async Task Submit_AnUnexpectedExceptionOfTheBackend_LosesTheDevice()
    {
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate("https://example.com/", _ => "");
        var adapterTask = document.DefaultView!.Navigator.Gpu.RequestAdapter();
        _contexts.EventLoop.RunUntilIdle();
        var deviceTask = (await adapterTask)!.RequestDevice();
        _contexts.EventLoop.RunUntilIdle();
        var device = await deviceTask;
        var encoder = device.CreateCommandEncoder();
        encoder.Commands.Add(new UnknownCommand());
        device.Queue.Submit([encoder.Finish()]);
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(device.Lost.IsCompleted);
        var info = await device.Lost;
        Assert.Equal(GpuDeviceLostReason.Unknown, info.Reason);
        Assert.Contains(nameof(UnknownCommand), info.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Features_AllowUnalignedCompressedTexturesAnd64BitAtomics()
    {
        var result = Run("""
            const results = [];
            for (const requiredFeatures of [['texture-compression-bc'], ['texture-compression-bc', 'texture-compression-unaligned', 'atomic-vec2u-min-max']]) {
                const device = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures });
                device.pushErrorScope('validation');
                device.createTexture({ size: [5, 3], format: 'bc1-rgba-unorm', usage: GPUTextureUsage.TEXTURE_BINDING });
                results.push((await device.popErrorScope()) ? 'error' : 'ok');

                const module = device.createShaderModule({ code: 'enable atomic_vec2u_min_max;' });
                results.push((await module.getCompilationInfo()).messages.length > 0 ? 'error' : 'ok');
            }

            document.title = results.join();
            """);

        Assert.Equal("error,error,ok,ok", result);
    }

    [Fact]
    public void Textures_DecodeTheAstcBlocks()
    {
        var result = Run("""
            const device = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['texture-compression-astc'] });
            // A void-extent block of the color (1, 0.5, 0, 1) as UNORM16, then an illegal block (a reserved block mode), which decodes to magenta
            const blocks = new Uint8Array(32);
            blocks.set([0xFC, 0xFD, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x80, 0x00, 0x00, 0xFF, 0xFF]);
            const views = ['astc-6x6-unorm', 'astc-6x6-unorm-srgb'].map(format => {
                const texture = device.createTexture({ size: [12, 6], format, usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST });
                device.queue.writeTexture({ texture }, blocks, { bytesPerRow: 32 }, [12, 6]);
                return texture.createView();
            });
            const module = device.createShaderModule({ code: `
                @group(0) @binding(0) var linear: texture_2d<f32>;
                @group(0) @binding(1) var srgb: texture_2d<f32>;
                @group(0) @binding(2) var<storage, read_write> output: array<vec4f, 3>;
                @compute @workgroup_size(1) fn main() {
                    output[0] = textureLoad(linear, vec2u(1, 2), 0);
                    output[1] = textureLoad(srgb, vec2u(5, 5), 0);
                    output[2] = textureLoad(linear, vec2u(7, 3), 0);
                }` });
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const storage = device.createBuffer({ size: 48, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
            const readback = device.createBuffer({ size: 48, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const entries = [{ binding: 0, resource: views[0] }, { binding: 1, resource: views[1] }, { binding: 2, resource: { buffer: storage } }];
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginComputePass();
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries }));
            pass.dispatchWorkgroups(1);
            pass.end();
            encoder.copyBufferToBuffer(storage, 0, readback, 0, 48);
            device.queue.submit([encoder.finish()]);
            await readback.mapAsync(GPUMapMode.READ);
            document.title = Array.from(new Float32Array(readback.getMappedRange()), v => v.toFixed(4)).join(' ');
            """);

        Assert.Equal("1.0000 0.5000 0.0000 1.0000 1.0000 0.2159 0.0000 1.0000 1.0000 0.0000 1.0000 1.0000", result);
    }

    [Fact]
    public void Atomics_TheWritableBindingsOfADispatchDoNotOverlap()
    {
        // The software device updates the aligned 32-bit atomics with interlocked operations, and the 64-bit atomicStoreMax under
        // a lock: they must never access the same bytes, which the validation of the overlapping writable bindings guarantees
        var result = Run("""
            const adapter = await navigator.gpu.requestAdapter();
            const device = await adapter.requestDevice({ requiredFeatures: ['atomic-vec2u-min-max'] });
            const module = device.createShaderModule({ code: `
                enable atomic_vec2u_min_max;
                @group(0) @binding(0) var<storage, read_write> wide: atomic<vec2u>;
                @group(0) @binding(1) var<storage, read_write> narrow: atomic<u32>;
                @compute @workgroup_size(4) fn main() {
                    atomicStoreMax(&wide, vec2u(5, 1));
                    atomicAdd(&narrow, 3);
                }` });
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const storage = device.createBuffer({ size: 512, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
            const readback = device.createBuffer({ size: 512, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            async function dispatch(narrowOffset) {
                device.pushErrorScope('validation');
                const encoder = device.createCommandEncoder();
                const pass = encoder.beginComputePass();
                pass.setPipeline(pipeline);
                pass.setBindGroup(0, device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [
                    { binding: 0, resource: { buffer: storage, offset: 0, size: 8 } },
                    { binding: 1, resource: { buffer: storage, offset: narrowOffset, size: 4 } },
                ] }));
                pass.dispatchWorkgroups(2);
                pass.end();
                device.queue.submit([encoder.finish()]);
                return (await device.popErrorScope()) ? 'error' : 'ok';
            }

            const results = [await dispatch(256), await dispatch(0)];
            const encoder = device.createCommandEncoder();
            encoder.copyBufferToBuffer(storage, 0, readback, 0, 512);
            device.queue.submit([encoder.finish()]);
            await readback.mapAsync(GPUMapMode.READ);
            const values = new Uint32Array(readback.getMappedRange());
            results.push(values[0], values[1], values[64]);
            document.title = results.join();
            """);

        Assert.Equal("ok,error,5,1,24", result);
    }

    [Fact]
    public void Textures_DecodeTheBc6hBlocksOfSignedEndpointsOfMinus32768ToNegativeInfinity()
    {
        // A block of mode 0x0F (one region, 16-bit endpoints and 4-bit deltas) whose indices are 0: the endpoint E0 is
        // (2, -5120, -32768). finish_unquantize maps the magnitude 32768 to 0x7C00, so the blue component is the half 0xFC00:
        // BC6H_SF16 supports -INF, an artifact of the format (the other components are the halves 0x0001 and 0x9360)
        byte[] block = [0x4F, 0x00, 0x00, 0x00, 0x00, 0x00, 0x6E, 0x0F, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        var texels = new double[64];
        WebGpu.SoftwareTexels.DecodeBlock(WebGpu.GpuTextureFormat.Bc6hRgbFloat, block, texels);
        for (var i = 0; i < 16; i++)
        {
            Assert.Equal((double)BitConverter.UInt16BitsToHalf(0x0001), texels[i * 4]);
            Assert.Equal((double)BitConverter.UInt16BitsToHalf(0x9360), texels[(i * 4) + 1]);
            Assert.Equal(double.NegativeInfinity, texels[(i * 4) + 2]);
            Assert.Equal(1, texels[(i * 4) + 3]);
        }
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
    public void CreateBuffer_MappedAtCreationLargerThanTheLimit_ThrowsWithoutAllocatingTheMapping()
    {
        // A buffer larger than maxBufferSize is invalid: its mapping is not allocated
        var result = Run(CreateDevice + """
            const results = [];
            for (let i = 0; i < 4; i++) {
                try { device.createBuffer({ size: device.limits.maxBufferSize + 4, usage: GPUBufferUsage.COPY_SRC, mappedAtCreation: true }); results.push('created'); } catch (e) { results.push(e.name); }
            }

            const buffer = device.createBuffer({ size: 16, usage: GPUBufferUsage.COPY_SRC, mappedAtCreation: true });
            results.push(buffer.getMappedRange().byteLength);
            document.title = results.join();
            """);

        Assert.Equal("RangeError,RangeError,RangeError,RangeError,16", result);
    }

    [Fact]
    public void CreateTexture_LargerThanAnArray_ReportsAnOutOfMemoryErrorWithoutChangingTheMemoryBudget()
    {
        // 8192 x 8192 texels of 8 bytes and 4 samples: 2^31 bytes, which does not fit in an array nor in an int
        var result = Run(CreateDevice + """
            async function check(action) {
                device.pushErrorScope('out-of-memory');
                device.pushErrorScope('validation');
                action();
                const validation = await device.popErrorScope();
                const memory = await device.popErrorScope();
                return validation?.constructor.name ?? memory?.constructor.name ?? 'ok';
            }

            const results = [];
            results.push(await check(() => device.createTexture({ size: [8192, 8192], format: 'rgba16float', sampleCount: 4, usage: GPUTextureUsage.RENDER_ATTACHMENT })));
            results.push(await check(() => device.createBuffer({ size: 2 * 1024 * 1024, usage: GPUBufferUsage.COPY_DST })));
            results.push(await check(() => device.createBuffer({ size: 1024, usage: GPUBufferUsage.COPY_DST })));
            document.title = results.join();
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { MemoryBudget = 1024 * 1024 } });

        Assert.Equal("GPUOutOfMemoryError,GPUOutOfMemoryError,ok", result);
    }

    [Fact]
    public void CreateBuffer_TheDevicesOfTheBackendShareTheMemoryBudget()
    {
        var result = Run("""
            async function check(device, size) {
                device.pushErrorScope('out-of-memory');
                const buffer = device.createBuffer({ size, usage: GPUBufferUsage.COPY_DST });
                const error = await device.popErrorScope();
                return [error?.constructor.name ?? 'ok', buffer];
            }

            const first = await (await navigator.gpu.requestAdapter()).requestDevice();
            const second = await (await navigator.gpu.requestAdapter()).requestDevice();
            const results = [];
            const [firstResult, firstBuffer] = await check(first, 768 * 1024);
            results.push(firstResult);
            results.push((await check(second, 768 * 1024))[0]);
            firstBuffer.destroy();
            results.push((await check(second, 768 * 1024))[0]);
            document.title = results.join();
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { MemoryBudget = 1024 * 1024 } });

        Assert.Equal("ok,GPUOutOfMemoryError,ok", result);
    }

    [Fact]
    public void Validation_FollowsTheDetailsOfTheSpecification()
    {
        var result = Run(CreateDevice + """
            const results = [];
            async function validate(action) {
                device.pushErrorScope('validation');
                action();
                return (await device.popErrorScope()) ? 'error' : 'ok';
            }

            results.push(await (await navigator.gpu.requestAdapter()).requestDevice({ requiredLimits: { unknownLimit: undefined } }).then(() => 'resolved', e => e.name));

            // A map of a buffer that has a pending map is already rejected when mapAsync() returns
            const buffer = device.createBuffer({ size: 16, usage: GPUBufferUsage.MAP_READ });
            const first = buffer.mapAsync(GPUMapMode.READ);
            let early = false;
            device.pushErrorScope('validation');
            const second = buffer.mapAsync(GPUMapMode.READ);
            second.catch(() => { early = true; });
            await Promise.resolve();
            results.push(early, (await device.popErrorScope()) ? 'error' : 'ok', await second.catch(e => e.name));
            await first;

            // unmap() rejects a pending map with an AbortError, even when its validation fails
            const storage = device.createBuffer({ size: 8, usage: GPUBufferUsage.STORAGE });
            device.pushErrorScope('validation');
            const invalidMap = storage.mapAsync(GPUMapMode.READ).catch(e => e.name);
            storage.unmap();
            results.push(await invalidMap);
            await device.popErrorScope();

            // getBindGroupLayout() returns a new object, an empty layout past the layouts of the pipeline layout
            const layout = device.createPipelineLayout({ bindGroupLayouts: [device.createBindGroupLayout({ entries: [] })] });
            const pipeline = device.createComputePipeline({ layout, compute: { module: device.createShaderModule({ code: '@compute @workgroup_size(1) fn main() { }' }) } });
            results.push(pipeline.getBindGroupLayout(0) !== pipeline.getBindGroupLayout(0), await validate(() => pipeline.getBindGroupLayout(3)), await validate(() => pipeline.getBindGroupLayout(4)));

            // The textures have no binding view dimension in core mode, and the default view of a texture with layers is a 2d-array
            const texture = device.createTexture({ size: [4, 4, 6], format: 'rgba8unorm', usage: GPUTextureUsage.TEXTURE_BINDING });
            results.push(String(texture.textureBindingViewDimension), await validate(() => texture.createView({ arrayLayerCount: 2 })));
            results.push(await validate(() => device.createTexture({ size: [4, 4], format: 'r32uint', sampleCount: 4, usage: GPUTextureUsage.RENDER_ATTACHMENT })));

            // A view without usage has the usage of the texture, even when its format cannot be used for storage textures
            const storage2d = device.createTexture({ size: [1, 1], format: 'rgba8unorm', usage: GPUTextureUsage.STORAGE_BINDING, viewFormats: ['rgba8unorm-srgb'] });
            results.push(await validate(() => storage2d.createView({ format: 'rgba8unorm-srgb' })));

            // The images before the last one count in the size of the data, even when the copy has no row
            const texture3d = device.createTexture({ size: [4, 4, 2], dimension: '3d', format: 'r8unorm', usage: GPUTextureUsage.COPY_DST });
            results.push(await validate(() => device.queue.writeTexture({ texture: texture3d }, new Uint8Array(4), { bytesPerRow: 256, rowsPerImage: 4 }, [4, 0, 2])));

            // Alpha to coverage requires a fragment stage
            const vertex = { module: device.createShaderModule({ code: '@vertex fn main() -> @builtin(position) vec4f { return vec4f(); }' }) };
            results.push(await validate(() => device.createRenderPipeline({ layout: 'auto', vertex, depthStencil: { format: 'depth32float', depthWriteEnabled: false, depthCompare: 'always' }, multisample: { count: 4, alphaToCoverageEnabled: true } })));
            document.title = results.join();
            """);

        Assert.Equal("resolved,true,error,OperationError,AbortError,true,ok,error,undefined,ok,error,error,error,error", result);
    }

    [Fact]
    public void UsageScope_ChecksTheBindGroupsOfTheRenderPassesAndTheDispatches()
    {
        var result = Run(CreateDevice + """
            const texture = device.createTexture({ size: [4, 4], format: 'r32float', usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.STORAGE_BINDING | GPUTextureUsage.RENDER_ATTACHMENT });
            const target = device.createTexture({ size: [4, 4], format: 'r32float', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            const layout = entry => device.createBindGroupLayout({ entries: [{ binding: 0, visibility: GPUShaderStage.FRAGMENT | GPUShaderStage.COMPUTE, ...entry }] });
            const layouts = {
                sampled: layout({ texture: { sampleType: 'unfilterable-float' } }),
                writeOnly: layout({ storageTexture: { access: 'write-only', format: 'r32float' } }),
                readWrite: layout({ storageTexture: { access: 'read-write', format: 'r32float' } }),
            };
            const group = name => device.createBindGroup({ layout: layouts[name], entries: [{ binding: 0, resource: texture.createView() }] });
            async function validate(record) {
                device.pushErrorScope('validation');
                const encoder = device.createCommandEncoder();
                record(encoder);
                encoder.finish();
                return (await device.popErrorScope()) ? 'error' : 'ok';
            }

            function render(attachment, ...groups) {
                return validate(encoder => {
                    const pass = encoder.beginRenderPass({ colorAttachments: [{ view: attachment.createView(), loadOp: 'clear', storeOp: 'store' }] });
                    groups.forEach((name, index) => pass.setBindGroup(index, group(name)));
                    pass.end();
                });
            }

            // In a render pass, the bind groups are in the usage scope without a draw
            const results = [await render(target, 'sampled', 'writeOnly'), await render(texture, 'sampled'), await render(target, 'writeOnly', 'writeOnly'), await render(target, 'writeOnly', 'readWrite')];

            // In a compute pass, only the dispatches are checked, and a dispatch cannot write a texture through two bindings
            const module = device.createShaderModule({ code: `
                @group(0) @binding(0) var a: texture_storage_2d<r32float, write>;
                @group(1) @binding(0) var b: texture_storage_2d<r32float, write>;
                @compute @workgroup_size(1) fn main() { textureStore(a, vec2(0), vec4f()); textureStore(b, vec2(1), vec4f()); }` });
            const pipeline = device.createComputePipeline({ layout: device.createPipelineLayout({ bindGroupLayouts: [layouts.writeOnly, layouts.writeOnly] }), compute: { module } });
            for (const dispatch of [false, true]) {
                results.push(await validate(encoder => {
                    const pass = encoder.beginComputePass();
                    pass.setPipeline(pipeline);
                    pass.setBindGroup(0, group('writeOnly'));
                    pass.setBindGroup(1, group('writeOnly'));
                    if (dispatch) {
                        pass.dispatchWorkgroups(1);
                    }

                    pass.end();
                }));
            }

            document.title = results.join();
            """);

        Assert.Equal("error,error,ok,error,ok,error", result);
    }

    [Theory]
    [InlineData("texture-formats-tier1", "r16unorm r16snorm rg16unorm rg16snorm rgba16unorm rgba16snorm r32float rg32float rgba32float", "error")]
    [InlineData("texture-formats-tier1", "r8unorm r8snorm rg8unorm rgba8unorm r16float rg16float rgba16float rgb10a2unorm", "ok")]
    [InlineData("float32-filterable", "r16unorm r16snorm rg16unorm rg16snorm rgba16unorm rgba16snorm", "error")]
    [InlineData("float32-filterable", "r32float rg32float rgba32float r8unorm", "ok")]
    public void CreateBindGroup_OnlyTheFilterableFormatsAreFloatSampleTypes(string feature, string formats, string expected)
    {
        var result = Run($$"""
            const device = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['texture-formats-tier1', '{{feature}}'] });
            const results = new Set();
            for (const format of '{{formats}}'.split(' ')) {
                const texture = device.createTexture({ size: [1, 1], format, usage: GPUTextureUsage.TEXTURE_BINDING });
                for (const sampleType of ['float', 'unfilterable-float']) {
                    const layout = device.createBindGroupLayout({ entries: [{ binding: 0, visibility: GPUShaderStage.FRAGMENT, texture: { sampleType } }] });
                    device.pushErrorScope('validation');
                    device.createBindGroup({ layout, entries: [{ binding: 0, resource: texture.createView() }] });
                    results.add(sampleType + ' ' + ((await device.popErrorScope()) ? 'error' : 'ok'));
                }
            }

            document.title = [...results].join();
            """);

        Assert.Equal($"float {expected},unfilterable-float ok", result);
    }

    [Fact]
    public void CreatePipeline_ValidatesTheOverridesAndTheSamplers()
    {
        var result = Run(CreateDevice + """
            async function validate(create) {
                device.pushErrorScope('validation');
                create();
                return (await device.popErrorScope()) ? 'error' : 'ok';
            }

            // An override-expression in a function is evaluated when the pipeline is created: a division by zero is an error
            const module = device.createShaderModule({ code: `
                override d: i32 = 1;
                @group(0) @binding(0) var<storage, read_write> output: i32;
                fn divide(x: i32) -> i32 { return x / d; }
                @compute @workgroup_size(1) fn main() { output = divide(output); }` });
            const results = [];
            for (const d of [2, 0]) {
                results.push(await validate(() => device.createComputePipeline({ layout: 'auto', compute: { module, constants: { d } } })));
            }

            // A filtering sampler cannot sample a texture whose sample type is not 'float'
            const samplerModule = device.createShaderModule({ code: `
                @group(0) @binding(0) var t: texture_2d<f32>;
                @group(0) @binding(1) var s: sampler;
                @group(0) @binding(2) var<storage, read_write> output: vec4f;
                @compute @workgroup_size(1) fn main() { output = textureSampleLevel(t, s, vec2f(0), 0); }` });
            for (const [sampleType, type] of [['float', 'filtering'], ['unfilterable-float', 'non-filtering'], ['unfilterable-float', 'filtering']]) {
                const layout = device.createBindGroupLayout({ entries: [
                    { binding: 0, visibility: GPUShaderStage.COMPUTE, texture: { sampleType } },
                    { binding: 1, visibility: GPUShaderStage.COMPUTE, sampler: { type } },
                    { binding: 2, visibility: GPUShaderStage.COMPUTE, buffer: { type: 'storage' } },
                ] });
                results.push(await validate(() => device.createComputePipeline({ layout: device.createPipelineLayout({ bindGroupLayouts: [layout] }), compute: { module: samplerModule } })));
            }

            // An index given by an override-expression is checked when the pipeline is created
            const indexModule = device.createShaderModule({ code: `
                override i: i32 = 0;
                @group(0) @binding(0) var<storage, read_write> output: array<i32, 4>;
                @compute @workgroup_size(1) fn main() { output[i] = 1; }` });
            for (const i of [3, 4, -1]) {
                results.push(await validate(() => device.createComputePipeline({ layout: 'auto', compute: { module: indexModule, constants: { i } } })));
            }

            document.title = results.join();
            """);

        Assert.Equal("ok,error,ok,ok,error,ok,error,error", result);
    }

    [Fact]
    public void CreatePipeline_DerivesTheSampleTypesOfTheDefaultLayout()
    {
        var result = Run(CreateDevice + """
            // A f32 texture is 'float' when a texture built-in function uses it with a sampler, and 'unfilterable-float' otherwise
            const module = device.createShaderModule({ code: `
                @group(0) @binding(0) var loaded: texture_2d<f32>;
                @group(0) @binding(1) var sampled: texture_2d<f32>;
                @group(0) @binding(2) var s: sampler;
                @group(0) @binding(3) var<storage, read_write> output: vec4f;
                fn sample() -> vec4f { return textureSampleLevel(sampled, s, vec2f(0), 0); }
                @compute @workgroup_size(1) fn main() { output = textureLoad(loaded, vec2u(0), 0) + sample(); }` });
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const layout = pipeline.getBindGroupLayout(0);
            const results = [];
            for (const [format, binding] of [['depth16unorm', 0], ['r32float', 0], ['depth16unorm', 1], ['r32float', 1], ['rgba8unorm', 1]]) {
                const view = device.createTexture({ size: [1, 1], format, usage: GPUTextureUsage.TEXTURE_BINDING }).createView();
                const entries = [0, 1].map(i => ({ binding: i, resource: i === binding ? view : device.createTexture({ size: [1, 1], format: 'rgba8unorm', usage: GPUTextureUsage.TEXTURE_BINDING }).createView() }));
                entries.push({ binding: 2, resource: device.createSampler() }, { binding: 3, resource: { buffer: device.createBuffer({ size: 16, usage: GPUBufferUsage.STORAGE }) } });
                device.pushErrorScope('validation');
                device.createBindGroup({ layout, entries });
                results.push((await device.popErrorScope()) ? 'error' : 'ok');
            }

            document.title = results.join();
            """);

        Assert.Equal("ok,ok,error,error,ok", result);
    }

    [Fact]
    public void Textures_ValidateTheTransientAttachments()
    {
        var result = Run(CreateDevice + """
            async function validate(create) {
                device.pushErrorScope('validation');
                const value = create();
                return (await device.popErrorScope()) ? 'error' : (value ?? 'ok');
            }

            const transient = GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TRANSIENT_ATTACHMENT;
            const results = [];
            for (const descriptor of [{}, { usage: transient | GPUTextureUsage.TEXTURE_BINDING }, { size: [4, 4, 2] }, { mipLevelCount: 2 }, { viewFormats: ['rgba8unorm-srgb'] }]) {
                results.push(await validate(() => { device.createTexture({ size: [4, 4], format: 'rgba8unorm', usage: transient, ...descriptor }); }));
            }

            // The content of a transient attachment cannot be loaded or stored
            const view = device.createTexture({ size: [4, 4], format: 'rgba8unorm', usage: transient }).createView();
            for (const [loadOp, storeOp] of [['clear', 'discard'], ['load', 'discard'], ['clear', 'store']]) {
                results.push(await validate(() => {
                    const encoder = device.createCommandEncoder();
                    encoder.beginRenderPass({ colorAttachments: [{ view, loadOp, storeOp, clearValue: [0, 0, 0, 0] }] }).end();
                    encoder.finish();
                }));
            }

            // A failed mapAsync is pending until its promise is rejected
            const buffer = device.createBuffer({ size: 4, usage: GPUBufferUsage.MAP_READ });
            device.pushErrorScope('validation');
            const map = buffer.mapAsync(GPUMapMode.WRITE);
            results.push(buffer.mapState, await map.then(() => 'resolved', e => e.name), buffer.mapState, (await device.popErrorScope())?.constructor.name);
            document.title = results.join();
            """);

        Assert.Equal("ok,error,error,error,error,ok,error,error,pending,OperationError,unmapped,GPUValidationError", result);
    }

    [Fact]
    public void RenderPass_ValidatesTheCommands()
    {
        var result = Run(CreateDevice + """
            async function validate(record) {
                device.pushErrorScope('validation');
                try {
                    record();
                } catch (e) {
                    device.popErrorScope();
                    return e.name;
                }

                return (await device.popErrorScope()) ? 'error' : 'ok';
            }

            const texture = device.createTexture({ size: [1, 1], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING });
            const module = device.createShaderModule({ code: `
                @vertex fn vs() -> @builtin(position) vec4f { return vec4f(); }
                @fragment fn fs() -> @location(0) vec4f { return vec4f(); }` });
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] }, primitive: { topology: 'line-strip' } });
            const index = device.createBuffer({ size: 16, usage: GPUBufferUsage.INDEX });
            function pass(record, descriptor = {}) {
                return validate(() => {
                    const encoder = device.createCommandEncoder();
                    const pass = encoder.beginRenderPass({ colorAttachments: [{ view: texture.createView(), loadOp: 'clear', storeOp: 'store' }], ...descriptor });
                    record(pass);
                    pass.end();
                    encoder.finish();
                });
            }

            const bundleEncoder = device.createRenderBundleEncoder({ colorFormats: ['rgba8unorm'] });
            bundleEncoder.setPipeline(pipeline);
            bundleEncoder.draw(2);
            const bundle = bundleEncoder.finish();
            const max = device.limits.maxTextureDimension2D;
            const results = [
                // The draws of the bundles count in maxDrawCount
                await pass(p => p.executeBundles([bundle, bundle]), { maxDrawCount: 2 }),
                await pass(p => p.executeBundles([bundle, bundle]), { maxDrawCount: 1 }),
                // An indexed draw of a strip topology requires the stripIndexFormat of the pipeline
                await pass(p => { p.setPipeline(pipeline); p.setIndexBuffer(index, 'uint16'); p.drawIndexed(2); }),
                // The size of the viewport is limited by maxTextureDimension2D
                await pass(p => p.setViewport(0, 0, max, max, 0, 1)),
                await pass(p => p.setViewport(0, 0, max + 1, 1, 0, 1)),
                // An invalid swizzle throws, a non-identity swizzle is valid for sampling only
                await validate(() => texture.createView({ swizzle: 'rgb' })),
            ];

            document.title = results.join();
            """);

        Assert.Equal("ok,error,error,ok,error,TypeError", result);
    }

    [Fact]
    public void RenderPass_ValidatesTheResolveTargets()
    {
        var result = Run(CreateDevice + """
            function createTexture(size, sampleCount, mipLevelCount = 1) {
                return device.createTexture({ size, sampleCount, mipLevelCount, format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            }

            const target = createTexture([4, 4], 1);
            const layers = createTexture([4, 4, 2], 1);
            const levels = createTexture([8, 8], 1, 2);
            async function validate(...resolveTargets) {
                device.pushErrorScope('validation');
                const encoder = device.createCommandEncoder();
                const colorAttachments = resolveTargets.map(resolveTarget => ({ view: createTexture([4, 4], 4).createView(), resolveTarget, loadOp: 'clear', storeOp: 'discard' }));
                encoder.beginRenderPass({ colorAttachments }).end();
                encoder.finish();
                return (await device.popErrorScope())?.message ?? 'ok';
            }

            const layer = baseArrayLayer => layers.createView({ dimension: '2d', baseArrayLayer, arrayLayerCount: 1 });
            document.title = [
                await validate(target.createView(), target.createView()),
                await validate(layer(0), undefined, layer(0)),
                await validate(target.createView(), layer(0), layer(1), levels.createView({ baseMipLevel: 1 })),
            ].join();
            """);

        Assert.Equal("The resolveTarget of the color attachment 1 is the same subresource as another resolveTarget.,The resolveTarget of the color attachment 2 is the same subresource as another resolveTarget.,ok", result);
    }

    [Fact]
    public void RenderPass_ExecuteBundles_UsesAMemoryProportionalToTheNumberOfBundles()
    {
        const string Script = CreateDevice + """
            const texture = device.createTexture({ size: [1, 1], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            const module = device.createShaderModule({ code: `
                @vertex fn vs() -> @builtin(position) vec4f { return vec4f(); }
                @fragment fn fs() -> @location(0) vec4f { return vec4f(); }` });
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
            const bundleEncoder = device.createRenderBundleEncoder({ colorFormats: ['rgba8unorm'] });
            bundleEncoder.setPipeline(pipeline);
            for (let i = 0; i < 1000; i++) {
                bundleEncoder.draw(0);
            }

            const bundles = Array(COUNT).fill(bundleEncoder.finish());
            const results = [];
            for (const maxDrawCount of [COUNT * 1000, COUNT * 1000 - 1]) {
                device.pushErrorScope('validation');
                const encoder = device.createCommandEncoder();
                const pass = encoder.beginRenderPass({ colorAttachments: [{ view: texture.createView(), loadOp: 'clear', storeOp: 'store' }], maxDrawCount });
                pass.executeBundles(bundles);
                pass.end();
                encoder.finish();
                results.push((await device.popErrorScope())?.message ?? 'ok');
            }

            document.title = results.join();
            """;
        _ = GetAllocatedBytes(1);
        var one = GetAllocatedBytes(1);
        var many = GetAllocatedBytes(1000);
        Assert.InRange(many - one, long.MinValue, 4_000_000);

        long GetAllocatedBytes(int count)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var result = Run(Script.Replace("COUNT", count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
            Assert.Equal("ok,The number of draws exceeds the maxDrawCount of the render pass.", result);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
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

    // Reads the top-left pixel of the canvas 'c' (copied to a texture)
    private const string ReadCanvas = """
        async function readCanvas() {
            const copy = device.createTexture({ size: [2, 2], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_DST | GPUTextureUsage.COPY_SRC });
            device.queue.copyExternalImageToTexture({ source: document.getElementById('c') }, { texture: copy }, [2, 2]);
            const buffer = device.createBuffer({ size: 4, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            encoder.copyTextureToBuffer({ texture: copy }, { buffer }, [1, 1]);
            device.queue.submit([encoder.finish()]);
            await buffer.mapAsync(GPUMapMode.READ);
            return Array.from(new Uint8Array(buffer.getMappedRange())).join(' ');
        }

        function clear(texture, color) {
            const encoder = device.createCommandEncoder();
            encoder.beginRenderPass({ colorAttachments: [{ view: texture.createView(), loadOp: 'clear', storeOp: 'store', clearValue: color }] }).end();
            device.queue.submit([encoder.finish()]);
        }

        """;

    [Fact]
    public void CanvasContext_ValidatesTheConfigurationAndKeepsTheColorSpace()
    {
        var result = Run(CreateDevice + ReadCanvas + """
            const results = [];
            const canvas = document.createElement('canvas');
            canvas.width = 0;
            const context = canvas.getContext('webgpu');
            try { context.configure({ device, format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TRANSIENT_ATTACHMENT }); } catch (e) { results.push(e.name); }

            // A canvas of size zero is a validation error, and its texture is invalid until the canvas is resized
            for (const create of [() => context.configure({ device, format: 'rgba8unorm' }), () => context.getCurrentTexture().createView()]) {
                device.pushErrorScope('validation');
                create();
                results.push((await device.popErrorScope())?.constructor.name);
            }

            canvas.width = 1;
            results.push(context.getCurrentTexture().width);

            // A display-p3 canvas keeps the colors that are out of the sRGB gamut
            const p3 = document.getElementById('c').getContext('webgpu');
            p3.configure({ device, format: 'rgba8unorm', colorSpace: 'display-p3' });
            clear(p3.getCurrentTexture(), [0, 0.4, 0, 1]);
            const copy = device.createTexture({ size: [2, 2], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_DST | GPUTextureUsage.COPY_SRC });
            device.queue.copyExternalImageToTexture({ source: document.getElementById('c') }, { texture: copy, colorSpace: 'display-p3' }, [2, 2]);
            const buffer = device.createBuffer({ size: 4, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            encoder.copyTextureToBuffer({ texture: copy }, { buffer }, [1, 1]);
            device.queue.submit([encoder.finish()]);
            await buffer.mapAsync(GPUMapMode.READ);
            results.push(Array.from(new Uint8Array(buffer.getMappedRange())).join(' '));

            // The 16-bit normalized formats can be the destination of a copy of an image
            const tier1 = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['texture-formats-tier1'] });
            const r16 = tier1.createTexture({ size: [2, 2], format: 'r16unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_DST });
            tier1.pushErrorScope('validation');
            tier1.queue.copyExternalImageToTexture({ source: document.getElementById('c') }, { texture: r16 }, [2, 2]);
            results.push((await tier1.popErrorScope())?.constructor.name ?? 'ok');
            document.title = results.join();
            """);

        Assert.Equal("TypeError,GPUValidationError,GPUValidationError,1,0 102 0 255,ok", result);
    }

    [Theory]
    [InlineData("bgra8unorm", "opaque")]
    [InlineData("bgra8unorm", "premultiplied")]
    [InlineData("rgba8unorm", "opaque")]
    [InlineData("rgba8unorm", "premultiplied")]
    [InlineData("rgba16float", "opaque")]
    [InlineData("rgba16float", "premultiplied")]
    public void CanvasContext_ConvertsTheTexelsOfTheCanvasFormats(string format, string alphaMode)
    {
        // The pixel (x, y) has the red x, the green 255 - x, the blue x / 2 and the alpha y. The last column is not a multiple of a vector
        const int Width = 257;
        const int Height = 256;
        var result = Run(CreateDevice + $$"""
            const canvas = document.getElementById('c');
            canvas.width = {{Width}};
            canvas.height = {{Height}};
            const context = canvas.getContext('webgpu');
            context.configure({ device, format: '{{format}}', alphaMode: '{{alphaMode}}', usage: GPUTextureUsage.COPY_DST });
            const isHalf = '{{format}}' === 'rgba16float';
            const data = new (isHalf ? Float16Array : Uint8Array)({{Width}} * {{Height}} * 4);
            for (let y = 0; y < {{Height}}; y++) {
                for (let x = 0; x < {{Width}}; x++) {
                    const color = [x & 255, 255 - (x & 255), x >> 1, y];
                    if ('{{format}}' === 'bgra8unorm') {
                        [color[0], color[2]] = [color[2], color[0]];
                    }

                    data.set(isHalf ? color.map(c => c / 255) : color, (y * {{Width}} + x) * 4);
                }
            }

            device.queue.writeTexture({ texture: context.getCurrentTexture() }, data, { bytesPerRow: {{Width}} * 4 * data.BYTES_PER_ELEMENT }, [{{Width}}, {{Height}}]);
            document.title = 'written';
            """);
        Assert.Equal("written", result);

        var context = (ICanvasPixelContext)((HtmlCanvasElement)_document!.GetElementById("c")!).RenderingContext!;
        var pixels = context.GetBitmap();
        Assert.Equal((Width, Height), (pixels.Width, pixels.Height));
        var expected = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                ReadOnlySpan<int> color = [x & 255, 255 - (x & 255), x >> 1];
                var pixel = expected.AsSpan(((y * Width) + x) * 4, 4);
                for (var c = 0; c < 3; c++)
                {
                    pixel[c] = alphaMode == "opaque" ? Encode(ToFormat(color[c])) : y == 0 ? (byte)0 : Encode(Math.Min(1, ToFormat(color[c]) / ToFormat(y)));
                }

                pixel[3] = alphaMode == "opaque" ? (byte)255 : (byte)y;
            }
        }

        Assert.Equal(expected, pixels.Rgba);

        // The canvas still shows the frame once it is presented
        Assert.Equal(expected, context.Present().Rgba);
        Assert.Equal(expected, context.Present().Rgba);

        double ToFormat(int value) => format == "rgba16float" ? (double)(Half)(value / 255.0) : value / 255.0;

        static byte Encode(double value) => (byte)Math.Floor((value * 255) + 0.5);
    }

    [Fact]
    public void CanvasContext_ReadsAnOpaqueFrameWithOneCopy()
    {
        Run(CreateDevice + """
            const canvas = document.getElementById('c');
            canvas.width = canvas.height = 512;
            const context = canvas.getContext('webgpu');
            context.configure({ device, format: 'bgra8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            context.getCurrentTexture();
            document.title = 'done';
            """);
        var context = (ICanvasPixelContext)((HtmlCanvasElement)_document!.GetElementById("c")!).RenderingContext!;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var pixels = context.GetBitmap();
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 512 * 512 * 4 * 3 / 2);
        Assert.Equal(512 * 512 * 4, pixels.Rgba.Length);
        Assert.Same(pixels, context.GetBitmap());
    }

    [Fact]
    public void CanvasContext_ReturnsANewTextureAtEveryAnimationFrame()
    {
        var result = Run(CreateDevice + """
            const canvas = document.createElement('canvas');
            canvas.width = canvas.height = 2;
            canvas.style.position = 'fixed';
            canvas.style.opacity = '50%';
            document.body.appendChild(canvas);
            const context = canvas.getContext('webgpu');
            context.configure({ device, format: 'bgra8unorm', usage: GPUTextureUsage.COPY_SRC | GPUTextureUsage.RENDER_ATTACHMENT });
            const results = [];
            let previous;
            await new Promise(resolve => {
                let frames = 0;
                function frame() {
                    const texture = context.getCurrentTexture();
                    if (previous) {
                        results.push(texture !== previous);
                    }

                    const encoder = device.createCommandEncoder();
                    encoder.beginRenderPass({ colorAttachments: [{ view: texture.createView(), clearValue: [1, 0, 0, 1], loadOp: 'clear', storeOp: 'store' }] }).end();
                    const buffer = device.createBuffer({ size: 512, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
                    encoder.copyTextureToBuffer({ texture }, { buffer, bytesPerRow: 256 }, [2, 2]);
                    device.queue.submit([encoder.finish()]);
                    buffer.mapAsync(GPUMapMode.READ);
                    previous = texture;
                    if (frames++ < 3) {
                        requestAnimationFrame(frame);
                    } else {
                        resolve();
                    }
                }

                requestAnimationFrame(frame);
            });
            document.title = results.join();
            """, frames: 10);

        Assert.Equal("true,true,true", result);
    }

    [Fact]
    public void CanvasContext_ExpiresTheCurrentTextureWhenTheRenderingIsUpdated()
    {
        var result = Run(CreateDevice + ReadCanvas + """
            const context = document.getElementById('c').getContext('webgpu');
            context.configure({ device, format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            const texture = context.getCurrentTexture();
            clear(texture, [0, 1, 0, 1]);

            // The canvas shows the frame until the next one, which starts transparent black (shown opaque: the alpha mode is 'opaque')
            await new Promise(resolve => requestAnimationFrame(() => setTimeout(resolve)));
            const results = [await readCanvas()];
            const next = context.getCurrentTexture();
            results.push(next !== texture, await readCanvas());

            // The texture expires at the end of the task that got it. A destroyed texture is still the current texture, and cannot be used
            const current = context.getCurrentTexture();
            clear(current, [1, 0, 0, 1]);
            current.destroy();
            results.push(current !== next && current === context.getCurrentTexture());
            device.pushErrorScope('validation');
            clear(current, [0, 0, 1, 1]);
            const error = await device.popErrorScope();
            results.push(error?.constructor.name, await readCanvas());
            document.title = results.join();
            """, frames: 5);

        Assert.Equal("0 255 0 255,true,0 0 0 255,true,GPUValidationError,255 0 0 255", result);
    }

    [Fact]
    public void CanvasContext_ShowsTheFrameAtEveryPaint()
    {
        var result = Run(CreateDevice + ReadCanvas + """
            const context = document.getElementById('c').getContext('webgpu');
            context.configure({ device, format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            clear(context.getCurrentTexture(), [0, 1, 0, 1]);
            document.title = 'drawn';
            """, frames: 2);

        Assert.Equal("drawn", result);
        var canvas = (HtmlCanvasElement)_document!.GetElementById("c")!;
        var context = (ICanvasPixelContext)canvas.RenderingContext!;
        Assert.Equal("0 255 0 255", string.Join(' ', context.Present().Rgba[..4]));
        Assert.Equal("0 255 0 255", string.Join(' ', context.Present().Rgba[..4]));
    }

    [Fact]
    public void Errors_ArePoppedAsNullOnceTheDeviceIsLost()
    {
        var result = Run(CreateDevice + """
            device.pushErrorScope('validation');
            device.createBuffer({ size: 4, usage: 0 });
            device.destroy();
            document.title = [await device.popErrorScope(), await device.popErrorScope(), await device.popErrorScope()].map(e => String(e)).join();
            """);

        Assert.Equal("null,null,null", result);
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
    public void Compute_SkipsTheRightOperandOfTheShortCircuitedOperators()
    {
        // The evaluation of the right operands would fail (sqrt of a negative number, division by zero): they are not evaluated
        var result = Run(CreateDevice + RunCompute + """
            const code = `
                const zero = 0i;
                @group(0) @binding(0) var<storage, read_write> output: array<u32, 4>;

                @compute @workgroup_size(1)
                fn main() {
                    let x = f32(output[3]);
                    output[0] = select(0u, 1u, true || sqrt(-1.0) <= 0.0);
                    output[1] = select(0u, 1u, false && (1 / zero) == 0);
                    output[2] = select(0u, 1u, true || x + 2 * sqrt(-1.0) > 0.0);
                    output[3] = select(0u, 1u, true || vec2(sqrt(-1.0)).x > 0.0);
                }`;
            const values = new Uint32Array(await runCompute(code, 16, 1));
            document.title = Array.from(values).join();
            """);

        Assert.Equal("1,0,1,1", result);
    }

    [Fact]
    public void Compute_SizesTheWorkgroupArraysWithTheOverridesOfEachPipeline()
    {
        // The pipelines share the module: each one sizes the workgroup array with its own constants, even when the other
        // pipelines are created later (the last one exceeds the maxComputeWorkgroupStorageSize limit). The index 1000 is
        // clamped to the last element, which the loop writes last.
        var result = Run(CreateDevice + """
            const module = device.createShaderModule({ code: `
                override n: u32;
                @group(0) @binding(0) var<storage, read_write> out: array<u32, 2>;
                var<workgroup> a: array<u32, n>;

                @compute @workgroup_size(1)
                fn main() {
                    for (var i = 100i; i >= 0i; i--) {
                        a[i] = u32(i);
                    }

                    out[0] = a[1000u];
                    out[1] = n;
                }` });
            const results = [];
            const pipelines = [];
            for (const n of [16, 8, 5000]) {
                device.pushErrorScope('validation');
                pipelines.push(device.createComputePipeline({ layout: 'auto', compute: { module, constants: { n } } }));
                results.push((await device.popErrorScope()) ? 'error' : 'ok');
            }

            for (const pipeline of pipelines.slice(0, 2)) {
                const storage = device.createBuffer({ size: 8, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
                const readback = device.createBuffer({ size: 8, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
                const bindGroup = device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: storage } }] });
                const encoder = device.createCommandEncoder();
                const pass = encoder.beginComputePass();
                pass.setPipeline(pipeline);
                pass.setBindGroup(0, bindGroup);
                pass.dispatchWorkgroups(1);
                pass.end();
                encoder.copyBufferToBuffer(storage, 0, readback, 0, 8);
                device.queue.submit([encoder.finish()]);
                await readback.mapAsync(GPUMapMode.READ);
                results.push(Array.from(new Uint32Array(readback.getMappedRange())).join(' '));
            }

            document.title = results.join();
            """);

        Assert.Equal("ok,ok,error,15 16,7 8", result);
    }

    [Fact]
    public void Compute_UsesTheLinearIndicesAndTheBufferViews()
    {
        var result = Run(CreateDevice + RunCompute + """
            const code = `
                @group(0) @binding(0) var<storage, read_write> data: buffer;

                @compute @workgroup_size(2, 2)
                fn main(@builtin(global_invocation_index) global: u32, @builtin(workgroup_index) group: u32) {
                    let values = bufferArrayView<array<u32>>(&data, 0, 64);
                    values[global] = group * 100u + global;
                }`;
            const values = new Uint32Array(await runCompute(code, 64, 3));
            const results = [Array.from(values.slice(0, 12)).join(' ')];

            // The minimum binding size of the default layout comes from the views of the entry point
            const module = device.createShaderModule({ code: `
                @group(0) @binding(0) var<storage, read_write> data: buffer;
                @compute @workgroup_size(1) fn main() { bufferView<vec4u>(&data, 32).x = 1u; }
                fn unused() { bufferView<array<u32, 16>>(&data, 0)[0] = 1u; }` });
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            for (const size of [12, 16]) {
                device.pushErrorScope('validation');
                device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: device.createBuffer({ size, usage: GPUBufferUsage.STORAGE }) } }] });
                results.push((await device.popErrorScope()) ? 'error' : 'ok');
            }

            document.title = results.join();
            """);

        Assert.Equal("0 1 102 103 204 205 6 7 108 109 210 211,error,ok", result);
    }

    [Fact]
    public void Compute_ReadsTheImmediateData()
    {
        var result = Run(CreateDevice + """
            // The immediate data starts at the offset 0: the slots 0, 4 and 5 hold the members, the others are padding
            const module = device.createShaderModule({ code: `
                struct Params { scale: u32, @align(16) offset: vec2u }
                var<immediate> params: Params;
                @group(0) @binding(0) var<storage, read_write> output: array<u32, 2>;
                @compute @workgroup_size(2) fn main(@builtin(local_invocation_index) i: u32) { output[i] = i * params.scale + params.offset[i]; }` });
            const results = [];

            // The layout must be large enough for the immediate data of the shaders
            device.pushErrorScope('validation');
            device.createComputePipeline({ layout: device.createPipelineLayout({ bindGroupLayouts: [], immediateSize: 16 }), compute: { module } });
            results.push((await device.popErrorScope()) ? 'error' : 'ok');

            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const storage = device.createBuffer({ size: 8, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
            const bindGroup = device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: storage } }] });
            function encode(setImmediates) {
                const encoder = device.createCommandEncoder();
                const pass = encoder.beginComputePass();
                pass.setPipeline(pipeline);
                pass.setBindGroup(0, bindGroup);
                setImmediates(pass);
                pass.dispatchWorkgroups(1);
                pass.end();
                return encoder;
            }

            // All the slots used by the shader must be set, but not the padding
            device.pushErrorScope('validation');
            encode(pass => pass.setImmediates(0, new Uint32Array([3]))).finish();
            results.push((await device.popErrorScope()) ? 'error' : 'ok');

            const readback = device.createBuffer({ size: 8, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = encode(pass => {
                pass.setImmediates(0, new Uint32Array([3]));
                pass.setImmediates(16, new Uint32Array([0, 10, 20, 0]), 1, 2);
            });
            encoder.copyBufferToBuffer(storage, 0, readback, 0, 8);
            device.queue.submit([encoder.finish()]);
            await readback.mapAsync(GPUMapMode.READ);
            results.push(...new Uint32Array(readback.getMappedRange()));
            document.title = results.join();
            """);

        Assert.Equal("error,error,10,23", result);
    }

    [Fact]
    public void Compute_ImmediateDataLargerThanTheLimit_IsAValidationError()
    {
        // The immediate struct takes almost 2 GB: the pipeline is invalid, the slots of its data are not allocated
        var result = Run(CreateDevice + """
            const results = [];
            for (const member of ['@size(2147483000) a: u32, b: u32', 'a: u32, @size(2147483000) b: u32', '@size(2147483640) a: u32, b: u32']) {
                const module = device.createShaderModule({ code: `
                    struct Params { ${member} }
                    var<immediate> params: Params;
                    @compute @workgroup_size(1) fn main() { _ = params.b; }` });
                for (const layout of ['auto', device.createPipelineLayout({ bindGroupLayouts: [], immediateSize: 64 })]) {
                    device.pushErrorScope('validation');
                    device.createComputePipeline({ layout, compute: { module } });
                    const error = await device.popErrorScope();
                    results.push(error ? error.constructor.name : 'ok');
                }
            }

            document.title = results.join();
            """);

        Assert.Equal(string.Join(',', Enumerable.Repeat("GPUValidationError", 6)), result);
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
    public void Compute_TheDispatchesOfACommandBufferShareTheBudget()
    {
        // Each dispatch runs about 300 statements, less than the budget, but the 100 dispatches of the command buffer run more
        var result = Run(CreateDevice + """
            const module = device.createShaderModule({ code: `
                @group(0) @binding(0) var<storage, read_write> out: array<u32>;

                @compute @workgroup_size(1)
                fn main() {
                    var i = 0u;
                    loop {
                        i++;
                        if (i == 100u) { break; }
                    }
                    out[0] = i;
                }` });
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const storage = device.createBuffer({ size: 4, usage: GPUBufferUsage.STORAGE });
            const bindGroup = device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: storage } }] });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginComputePass();
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, bindGroup);
            for (let i = 0; i < 100; i++) {
                pass.dispatchWorkgroups(1);
            }

            pass.end();
            device.queue.submit([encoder.finish()]);
            const info = await device.lost;
            document.title = info.reason;
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 10_000 } });

        Assert.Equal("unknown", result);
    }

    [Fact]
    public void Compute_TheWorkgroupsOfAnEmptyShaderAreCountedInTheBudget()
    {
        // The shader runs no statement: each of its 1,000,000 invocations counts as one
        var result = Run(CreateDevice + """
            const module = device.createShaderModule({ code: '@compute @workgroup_size(1) fn main() { }' });
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginComputePass();
            pass.setPipeline(pipeline);
            pass.dispatchWorkgroups(1000, 1000);
            pass.end();
            device.queue.submit([encoder.finish()]);
            const info = await device.lost;
            document.title = info.reason;
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 100_000 } });

        Assert.Equal("unknown", result);
    }

    [Fact]
    public void Compute_TheComponentsOfTheValuesCopiedAtOnceAreCountedInTheBudget()
    {
        // Each iteration loads an array of 4,096 components: about 4,000 statements, but 4,000,000 components
        var result = Run(CreateDevice + RunCompute + """
            const code = `
                @group(0) @binding(0) var<storage, read_write> out: array<u32, 4096>;

                @compute @workgroup_size(1)
                fn main() {
                    var sum = 0u;
                    for (var i = 0u; i < 1000u; i++) {
                        let values = out;
                        sum += values[i];
                    }

                    out[0] = sum;
                }`;
            const lost = runCompute(code, 16384, 1).then(() => 'mapped', e => e.name);
            const info = await device.lost;
            document.title = [info.reason, await lost].join();
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 100_000 } });

        Assert.Equal("unknown,AbortError", result);
    }

    [Theory]
    [InlineData("struct Value { items: array<u32, 4096>, last: u32 }", "let items = value.items; sum += items[i];")]
    [InlineData("struct Value { items: array<array<u32, 2048>, 2>, last: u32 }", "let items = value.items[i % 2]; sum += items[i];")]
    [InlineData("struct Value { items: array<u32, 4096>, last: u32 }", "let v = vec4u(i); let items = array(ITEMS); sum += items[i % 512].x;")]
    [InlineData("struct Value { items: array<u32, 4096>, last: u32 } fn call(PARAMETERS) { }", "let v = vec4u(i); call(ARGUMENTS);")]
    public void Compute_TheComponentsOfTheValuesCopiedByAnExpressionAreCountedInTheBudget(string declarations, string statement)
    {
        // The value is loaded once, and each iteration copies a large part of it, or many small values, with few expressions
        var result = Run(CreateDevice + RunCompute + $$"""
            const repeat = (count, create) => Array.from({ length: count }, (_, i) => create(i)).join();
            const code = `
                @group(0) @binding(0) var<storage, read_write> out: Value;
                {{declarations}}

                @compute @workgroup_size(1)
                fn main() {
                    let value = out;
                    var sum = 0u;
                    for (var i = 0u; i < 1000u; i++) {
                        {{statement}}
                    }

                    out.last = sum;
                }`.replace('ITEMS', repeat(512, () => 'v')).replace('PARAMETERS', repeat(255, i => `p${i}: mat4x4f`)).replace('vec4u(i); call', 'mat4x4f(); call').replace('ARGUMENTS', repeat(255, () => 'v'));
            const lost = runCompute(code, 16388, 1).then(() => 'mapped', e => e.name + e.message);
            const info = await Promise.race([device.lost, lost]);
            document.title = [info.reason, await lost].join().slice(0, 100);
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 100_000 } });

        Assert.StartsWith("unknown,AbortError", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(100_000, "let a = out; out[0] = a[1];")]
    [InlineData(60_000, "let a = out; let b = out; let c = out; let d = out; let e = out; out[0] = a[1] + b[1] + c[1] + d[1] + e[1];")]
    public void Compute_ValuesLargerThanTheLimit_LoseTheDevice(int length, string body)
    {
        // The registers of the values are not allocated: a value has at most 65,536 components, and the values of an
        // invocation 262,144
        var result = Run(CreateDevice + RunCompute + $$"""
            const code = `
                @group(0) @binding(0) var<storage, read_write> out: array<u32, {{length}}>;

                @compute @workgroup_size(1)
                fn main() { {{body}} }`;
            const lost = runCompute(code, {{length * 4}}, 1).then(() => 'mapped', e => e.name);
            const info = await device.lost;
            document.title = [info.reason, info.message.includes('components'), await lost].join();
            """);

        Assert.Equal("unknown,true,AbortError", result);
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

        Assert.Equal("unknown,AbortError", result);
    }

    // The commands of these command buffers need minutes or hours, and the budget of the backend does not stop them
    private const string EndlessCommands = """
        const endless = {
            loop(encoder) { dispatch(encoder, 1, 'x = sin(x) + 1;'); },
            workgroups(encoder) { dispatch(encoder, 1000, 'x = sin(x) + 1;'); },
            expression(encoder) { dispatch(encoder, 1, `x = ${Array(1000).fill('sin(x)').join(' + ')};`); },
            resolves(encoder) {
                const [view, resolveTarget] = [4, 1].map(sampleCount => device.createTexture({ size: [2048, 2048], sampleCount, format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT }).createView());
                for (let i = 0; i < 1000; i++) {
                    encoder.beginRenderPass({ colorAttachments: [{ view, resolveTarget, loadOp: 'load', storeOp: 'store' }] }).end();
                }
            },
            primitives(encoder) {
                const module = device.createShaderModule({ code: `
                    @vertex fn vs() -> @builtin(position) vec4f { return vec4f(); }
                    @fragment fn fs() -> @location(0) vec4f { return vec4f(); }` });
                const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
                const target = device.createTexture({ size: [1, 1], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
                const indices = device.createBuffer({ size: 2 * 49152, usage: GPUBufferUsage.INDEX });
                const pass = encoder.beginRenderPass({ colorAttachments: [{ view: target.createView(), loadOp: 'clear', storeOp: 'store' }] });
                pass.setPipeline(pipeline);
                pass.setIndexBuffer(indices, 'uint16');
                pass.drawIndexed(49152, 100_000_000);
                pass.end();
            },
        };

        function dispatch(encoder, workgroups, statement) {
            const module = device.createShaderModule({ code: `
                @group(0) @binding(0) var<storage, read_write> out: array<f32, 1>;

                @compute @workgroup_size(1) fn main() {
                    var x = out[0];
                    loop {
                        ${statement}
                        if (x > 1e6) { break; }
                    }
                    out[0] = x;
                }` });
            const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
            const buffer = device.createBuffer({ size: 4, usage: GPUBufferUsage.STORAGE });
            const pass = encoder.beginComputePass();
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer } }] }));
            pass.dispatchWorkgroups(workgroups);
            pass.end();
        }

        """;

    private static WebGpu.SoftwareWebGpuBackend CreateUnlimitedBackend() => new() { ShaderStepBudget = long.MaxValue };

    // The next task of the event loop submits the commands: 'started' is the title of the document while they run
    private Document LoadEndlessCommands(ScriptEngine engine, string commands)
    {
        var clock = new FakeTimeProvider();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            TimeProvider = clock,
            WebGpuBackend = CreateUnlimitedBackend(),
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => "<script>(async () => {\n" + CreateDevice + EndlessCommands + $$"""
            const encoder = device.createCommandEncoder();
            endless['{{commands}}'](encoder);
            const commandBuffer = encoder.finish();
            device.lost.then(info => document.title += ',' + info.reason);
            document.title = 'ready';
            setTimeout(() => {
                document.title = 'started';
                try {
                    device.queue.submit([commandBuffer]);
                } catch {
                    document.title += ',caught';
                }

                document.title += ',continued';
            }, 1000);
            """ + "\n})();</script>");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("ready", document.Title);
        clock.Advance(TimeSpan.FromSeconds(1));
        return document;
    }

    [Theory]
    [InlineData("encoder.copyBufferToBuffer(buffer, 0, buffer2, 0, 2 ** 20);")]
    [InlineData("encoder.clearBuffer(buffer, 0, 2 ** 20);")]
    [InlineData("encoder.copyBufferToTexture({ buffer, bytesPerRow: 2048 }, { texture }, [512, 512]);")]
    [InlineData("encoder.copyTextureToBuffer({ texture }, { buffer, bytesPerRow: 2048 }, [512, 512]);")]
    [InlineData("encoder.copyTextureToTexture({ texture }, { texture: texture2 }, [512, 512]);")]
    [InlineData("encoder.beginRenderPass({ colorAttachments: [{ view, loadOp: 'clear', storeOp: 'store' }] }).end();")]
    [InlineData("encoder.beginRenderPass({ colorAttachments: [{ view, loadOp: 'load', storeOp: 'discard' }] }).end();")]
    [InlineData("const pass = encoder.beginRenderPass({ colorAttachments: [{ view, loadOp: 'load', storeOp: 'store' }] }); for (let j = 0; j < 2000; j++) pass.setStencilReference(1); pass.end();")]
    public void Submit_TheWorkOutsideOfTheShadersIsCountedInTheBudget(string command)
    {
        // Each command moves 1 MiB of memory, about 2,000 statements, or does as much other work
        var result = Run(CreateDevice + $$"""
            const usage = GPUBufferUsage.COPY_SRC | GPUBufferUsage.COPY_DST;
            const [buffer, buffer2] = [device.createBuffer({ size: 2 ** 20, usage }), device.createBuffer({ size: 2 ** 20, usage })];
            const textureUsage = GPUTextureUsage.COPY_SRC | GPUTextureUsage.COPY_DST | GPUTextureUsage.RENDER_ATTACHMENT;
            const [texture, texture2] = [0, 1].map(() => device.createTexture({ size: [512, 512], format: 'rgba8unorm', usage: textureUsage }));
            const view = texture.createView();
            const results = [];
            device.lost.then(info => results.push(info.reason));
            for (const count of [4, 30]) {
                const encoder = device.createCommandEncoder();
                for (let i = 0; i < count; i++) {
                    {{command}}
                }

                device.queue.submit([encoder.finish()]);
                await device.queue.onSubmittedWorkDone();
                results.push(count);
            }

            document.title = results.join();
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 20_000 } });

        Assert.Equal("4,unknown,30", result);
    }

    // Each entry point (or call) walks a long chain of calls
    [Theory(DisableParallelization = true)]
    [InlineData("fn f0() { }", "f${i}() { f${i - 1}(); }", "", "@compute @workgroup_size(1) fn main${i}() { last(); }", "")]
    [InlineData("requires unrestricted_pointer_parameters; @group(0) @binding(0) var<uniform> x: buffer<8>; fn f0(p: ptr<uniform, buffer>) { _ = bufferView<u32>(p, 0); }", "f${i}(p: ptr<uniform, buffer>) { f${i - 1}(p); }", "fn main() {", "last(&x);", "}")]
    public void CreateShaderModule_TheTimeoutOfTheScriptStopsTheWalksOfTheCallGraph(string start, string function, string beforeCalls, string call, string end)
    {
        const int FunctionCount = 25_000;
        const int CallCount = 50_000;
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromSeconds(3), MemoryLimit = null });
        var clock = new FakeTimeProvider();
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, TimeProvider = clock, UnhandledScriptError = (_, error) => _errors.Add(error) });
        var document = CpuTimeBudget.Run("Creating the shader module", TimeSpan.FromSeconds(15), () =>
        {
            var result = context.Navigate("https://example.com/", _ => "<script>(async () => {\n" + CreateDevice + $$"""
                const functions = Array.from({ length: {{FunctionCount}} }, (_, index) => { const i = index + 1; return `fn {{function}}`; });
                const calls = Array.from({ length: {{CallCount}} }, (_, i) => `{{call}}`.replace('last', 'f{{FunctionCount}}'));
                const code = ['{{start}}', ...functions, '{{beforeCalls}}'.replace('last', 'f{{FunctionCount}}'), ...calls, '{{end}}'].join('\n');
                document.title = 'started';
                try { device.createShaderModule({ code }); } finally { document.title += ',continued'; }
                })();</script>
                """);
            for (var i = 0; i < 10; i++)
            {
                _contexts.EventLoop.RunUntilIdle();
                clock.Advance(TimeSpan.FromMilliseconds(16));
            }

            return result;
        });

        Assert.Equal("started", document.Title);
        Assert.Equal(JsTerminationReason.Timeout, Assert.IsType<JsTerminationException>(Assert.Single(_errors).TerminationException).Reason);
    }

    [Theory]
    [InlineData("loop")]
    [InlineData("workgroups")]
    [InlineData("expression")]
    [InlineData("resolves")]
    [InlineData("primitives")]
    public void Submit_TheTimeoutOfTheScriptStopsTheCommands(string commands)
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromSeconds(2) });
        var document = LoadEndlessCommands(engine, commands);
        _contexts.EventLoop.RunUntilIdle();

        // The script is terminated: it does not catch the timeout, and the device is lost
        Assert.Equal("started,unknown", document.Title);
        Assert.Single(_errors);
    }

    [Theory]
    [InlineData("loop")]
    [InlineData("workgroups")]
    [InlineData("primitives")]
    public void Submit_TheCancellationOfTheScriptStopsTheCommands(string commands)
    {
        using var cancellation = new CancellationTokenSource();
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null, ConfigureEngine = options => options.CancellationToken = cancellation.Token });
        var document = LoadEndlessCommands(engine, commands);
        cancellation.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            _contexts.EventLoop.RunUntilIdle();
        }
        catch (JsTerminationException)
        {
        }

        Assert.StartsWith("started", document.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("continued", document.Title, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("loop")]
    [InlineData("workgroups")]
    [InlineData("resolves")]
    public async Task Submit_TheCancellationOfTheEventLoopStopsTheCommands(string commands)
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null });
        var document = LoadEndlessCommands(engine, commands);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _contexts.EventLoop.RunUntilIdleAsync(cancellation.Token));
        Assert.Equal("started,continued", document.Title);

        // The event loop can run again: the page sees the loss of its device
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("started,continued,unknown", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Submit_TheDisposalOfTheEventLoopStopsTheCommands()
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null });
        var document = LoadEndlessCommands(engine, "loop");
        var eventLoop = _contexts.EventLoop;
        var disposal = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            eventLoop.Dispose();
        }, TestContext.Current.CancellationToken);

        eventLoop.RunUntilIdle();
        await disposal;
        Assert.Equal("started,continued", document.Title);
    }

    [Fact]
    public async Task Submit_TheTerminationOfTheWorkerStopsTheCommands()
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null });
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            WebGpuBackend = CreateUnlimitedBackend(),
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var worker = "(async () => {\n" + CreateDevice + EndlessCommands + """
            const encoder = device.createCommandEncoder();
            endless.workgroups(encoder);
            const commandBuffer = encoder.finish();
            postMessage('started');
            device.queue.submit([commandBuffer]);
            postMessage(',continued');
            })();
            """;
        var document = context.Navigate("https://example.com/", _ => $$"""
            <script type="text/plain" id="source">{{worker}}</script>
            <script>
                const source = document.getElementById('source').textContent;
                const worker = new Worker(URL.createObjectURL(new Blob([source], { type: 'text/javascript' })));
                worker.onmessage = e => document.title += e.data;
            </script>
            <button onclick="worker.terminate()"></button>
            """);
        while (document.Title.Length == 0)
        {
            _contexts.EventLoop.RunUntilIdle();
            Assert.Empty(_errors);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        // The commands are running, or about to: the worker ends once they stopped
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.True(_contexts.EventLoop.HasRunningWorkers);
        ((HtmlElement)document.QuerySelector("button")!).Click();
        while (_contexts.EventLoop.HasRunningWorkers)
        {
            _contexts.EventLoop.RunUntilIdle();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal("started", document.Title);
        Assert.Empty(_errors);
    }

    // Draws 'layers' full-target triangles on 32x32 pixels, front to back unless 'layers' is negative, and reads the counter of
    // the storage buffer, the color of the pixels (0, 0) and (31, 0), and the result of an occlusion query
    private const string DrawLayers = """
        async function drawLayers(layers, { declarations = '', output = '@location(0) vec4f', body = 'return color;', depthStencil = {}, sampleCount = 1 } = {}) {
            const size = [32, 32];
            const module = device.createShaderModule({ code: `
                struct Varyings { @builtin(position) position: vec4f, @location(0) @interpolate(flat) layer: u32 }
                @group(0) @binding(0) var<storage, read_write> counter: atomic<u32>;
                ${declarations}

                @vertex fn vs(@builtin(vertex_index) i: u32, @builtin(instance_index) layer: u32) -> Varyings {
                    let depth = f32(${layers < 0 ? `${-layers}u - layer` : 'layer + 1u'}) / 64;
                    return Varyings(vec4f(f32(i & 1) * 4 - 1, f32(i >> 1) * 4 - 1, depth, 1), layer);
                }

                @fragment fn fs(in: Varyings) -> ${output} {
                    var x = f32(in.layer);
                    for (var i = 0; i < 100; i++) { x = x + sin(x); }
                    let color = vec4f(f32(in.layer + 1) * 10 / 255, select(0., 1., x > 1e9), 0, 1);
                    ${body}
                }` });
            const bindGroupLayout = device.createBindGroupLayout({ entries: [{ binding: 0, visibility: GPUShaderStage.FRAGMENT, buffer: { type: 'storage' } }] });
            const pipeline = device.createRenderPipeline({
                layout: device.createPipelineLayout({ bindGroupLayouts: [bindGroupLayout] }),
                vertex: { module },
                fragment: { module, targets: [{ format: 'rgba8unorm' }] },
                multisample: { count: sampleCount },
                depthStencil: { format: 'depth24plus-stencil8', depthCompare: 'less', depthWriteEnabled: true, ...depthStencil },
            });
            const usage = GPUTextureUsage.RENDER_ATTACHMENT;
            const color = device.createTexture({ size, format: 'rgba8unorm', usage: usage | GPUTextureUsage.COPY_SRC });
            const multisampled = sampleCount > 1 ? device.createTexture({ size, sampleCount, format: 'rgba8unorm', usage }) : null;
            const depth = device.createTexture({ size, sampleCount, format: 'depth24plus-stencil8', usage });
            const buffer = device.createBuffer({ size: 4, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
            const querySet = device.createQuerySet({ type: 'occlusion', count: 1 });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({
                occlusionQuerySet: querySet,
                colorAttachments: [{ view: (multisampled ?? color).createView(), resolveTarget: multisampled ? color.createView() : undefined, loadOp: 'clear', storeOp: 'store' }],
                depthStencilAttachment: { view: depth.createView(), depthClearValue: 1, depthLoadOp: 'clear', depthStoreOp: 'store', stencilLoadOp: 'clear', stencilStoreOp: 'store' },
            });
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, device.createBindGroup({ layout: bindGroupLayout, entries: [{ binding: 0, resource: { buffer } }] }));
            pass.beginOcclusionQuery(0);
            pass.draw(3, Math.abs(layers));
            pass.endOcclusionQuery();
            pass.end();

            const readback = device.createBuffer({ size: 256 * 34, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const queries = device.createBuffer({ size: 256, usage: GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC });
            encoder.resolveQuerySet(querySet, 0, 1, queries, 0);
            encoder.copyTextureToBuffer({ texture: color }, { buffer: readback, bytesPerRow: 256 }, size);
            encoder.copyBufferToBuffer(buffer, 0, readback, 256 * 32, 4);
            encoder.copyBufferToBuffer(queries, 0, readback, 256 * 33, 4);
            device.queue.submit([encoder.finish()]);
            await readback.mapAsync(GPUMapMode.READ);
            const bytes = new Uint8Array(readback.getMappedRange());
            const words = new Uint32Array(bytes.buffer);
            return [words[64 * 32], bytes[0] / 10, bytes[31 * 4] / 10, words[64 * 33]].join('/');
        }

        """;

    [Theory]
    [InlineData("{}", "0/1/1/1024")]
    [InlineData("{ sampleCount: 4 }", "0/1/1/4096")]
    [InlineData("{ depthStencil: { depthCompare: 'never' } }", "0/0/0/0")]
    [InlineData("{ depthStencil: { depthCompare: 'always', stencilFront: { compare: 'not-equal' }, stencilBack: { compare: 'not-equal' } } }", "0/0/0/0")]
    public void Render_TheFragmentsHiddenByTheDepthAndStencilTestsAreNotShaded(string options, string expected)
    {
        // A layer runs about 300,000 statements, and 16 layers are drawn front to back
        var result = Run(CreateDevice + DrawLayers + $"document.title = await drawLayers(16, {options});", options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 600_000 } });

        Assert.Equal(expected, result);
    }

    [Theory]

    // The invocations of the hidden fragments write the storage buffer
    [InlineData("{ body: 'atomicAdd(&counter, 1); return color;' }", "4096/1/1/1024")]

    // The first layer discards the fragments on the right: it does not hide the second one there
    [InlineData("{ body: 'if (in.layer == 0 && in.position.x > 16) { discard; } return color;' }", "0/1/2/1024")]

    // The depth written by the shader hides the layers in the reverse order
    [InlineData("{ declarations: 'struct Output { @location(0) color: vec4f, @builtin(frag_depth) depth: f32 }', output: 'Output', body: 'return Output(color, 0.9 - f32(in.layer) / 10);' }", "0/4/4/4096")]

    // The first layer writes no sample on the right
    [InlineData("{ declarations: 'struct Output { @location(0) color: vec4f, @builtin(sample_mask) mask: u32 }', output: 'Output', body: 'return Output(color, select(1u, 0u, in.layer == 0 && in.position.x > 16));' }", "0/1/2/1024")]
    public void Render_TheEffectsOfTheFragmentShaderPrecedeTheDepthTest(string options, string expected)
    {
        var result = Run(CreateDevice + DrawLayers + $"document.title = await drawLayers(4, {options});");

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Render_TheLayersDrawnBackToFrontAreShaded()
    {
        var result = Run(CreateDevice + DrawLayers + "document.title = await drawLayers(-4);");

        Assert.Equal("0/4/4/4096", result);
    }

    [Fact]
    public void Render_TheWorkOfAPrimitiveDependsOnItsPixels()
    {
        // The bounding box of each primitive is the target: 100 primitives would visit 26 million quads, and they need about
        // 1,000 statements each for their rows
        var result = Run(CreateDevice + """
            const module = device.createShaderModule({ code: `
                @vertex fn vs(@builtin(vertex_index) i: u32) -> @builtin(position) vec4f {
                    let x = select(-0.99, 0.99, i % 3 == 1) + select(0., 1e-3, i % 3 == 2);
                    return vec4f(x, select(-0.99, 0.99, i % 3 == 1), 0, 1);
                }

                @fragment fn fs() -> @location(0) vec4f { return vec4f(1); }` });
            const target = device.createTexture({ size: [1024, 1024], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            const results = [];
            device.lost.then(info => results.push(info.reason));
            for (const topology of ['triangle-list', 'line-strip']) {
                const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, primitive: { topology }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
                const encoder = device.createCommandEncoder();
                const pass = encoder.beginRenderPass({ colorAttachments: [{ view: target.createView(), loadOp: 'clear', storeOp: 'store' }] });
                pass.setPipeline(pipeline);
                pass.draw(300);
                pass.end();
                device.queue.submit([encoder.finish()]);
                await device.queue.onSubmittedWorkDone();
                results.push(topology);
            }

            document.title = results.join();
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 5_000_000 } });

        Assert.Equal("triangle-list,line-strip", result);
    }

    [Fact]
    public void Render_TheAllocationsOfADrawDoNotDependOnItsPixels()
    {
        Assert.Equal("ready", Run(CreateDevice + """
            const module = device.createShaderModule({ code: `
                struct Varyings { @builtin(position) position: vec4f, @location(0) uv: vec2f }

                @vertex fn vs(@builtin(vertex_index) i: u32) -> Varyings {
                    let position = vec2f(f32(i & 1) * 4 - 1, f32(i >> 1) * 4 - 1);
                    return Varyings(vec4f(position, 0.5, 1), position);
                }

                @fragment fn fs(in: Varyings) -> @location(0) vec4f {
                    var color = vec4f(fract(in.uv), 0, 1);
                    for (var i = 0; i < 3; i++) {
                        if (in.uv.x > 0 && in.uv.y > f32(i) / 4) { color.z += 0.25; } else { continue; }
                    }

                    return color;
                }` });
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
            for (const [id, size] of [['small', 16], ['large', 512]]) {
                const target = device.createTexture({ size: [size, size], format: 'rgba8unorm', usage: GPUTextureUsage.RENDER_ATTACHMENT });
                const createCommands = () => {
                    const encoder = device.createCommandEncoder();
                    const pass = encoder.beginRenderPass({ colorAttachments: [{ view: target.createView(), loadOp: 'clear', storeOp: 'store' }] });
                    pass.setPipeline(pipeline);
                    pass.draw(3);
                    pass.end();
                    return encoder.finish();
                };

                // The memory of the target is allocated by the first draw
                device.queue.submit([createCommands()]);
                const commands = createCommands();
                const button = document.body.appendChild(document.createElement('button'));
                button.id = id;
                button.onclick = () => device.queue.submit([commands]);
            }

            document.title = 'ready';
            """));

        long Measure(string id)
        {
            var button = (HtmlElement)_document!.GetElementById(id)!;
            var before = GC.GetAllocatedBytesForCurrentThread();
            button.Click();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // 260,000 pixels: an object per pixel is megabytes
        var small = Measure("small");
        Assert.InRange(Measure("large"), 0, small + 100_000);
        Assert.Empty(_errors);
    }

    // Each function declares 16000 bytes of function variables: the program has 64 KiB of memory per invocation
    private const string ManyFunctionVariables = """
        function createCode(count) {
            const functions = Array.from({ length: count }, (_, i) => `
                fn f${i}(x: u32) -> u32 {
                    var a: array<u32, 4000>;
                    a[x] = x + ${i}u;
                    return a[x];
                }`).join('');
            const calls = Array.from({ length: count }, (_, i) => `f${i}(id.x)`).join(' + ');
            return `
                @group(0) @binding(0) var<storage, read_write> out: array<u32>;
                ${functions}

                @compute @workgroup_size(256)
                fn main(@builtin(global_invocation_id) id: vec3u) {
                    if (id.x < 2u) { out[id.x] = ${calls}; }
                }`;
        }

        """;

    [Fact]
    public void Compute_RunsTheFunctionsWithVariablesThatFitTheMemoryOfAnInvocation()
    {
        var result = Run(CreateDevice + RunCompute + ManyFunctionVariables + """
            document.title = Array.from(new Uint32Array(await runCompute(createCode(4), 8, 1))).join();
            """);

        Assert.Equal("6,10", result);
    }

    [Fact]
    public void Compute_LosesTheDeviceWhenTheFunctionVariablesExceedTheMemoryOfAnInvocation()
    {
        var result = Run(CreateDevice + RunCompute + ManyFunctionVariables + """
            const lost = runCompute(createCode(5), 8, 4).then(() => 'mapped', e => e.name);
            const info = await device.lost;
            document.title = [info.reason, info.message, await lost].join();
            """);

        Assert.Equal("unknown,The private and function variables of the shader use more than 65536 bytes per invocation.,AbortError", result);
    }

    // Creates the shader modules, submits the commands (a validation error rejects) and reads the pixels of an rgba8unorm texture
    private const string Render = """
        async function createModule(code) {
            const module = device.createShaderModule({ code });
            const info = await module.getCompilationInfo();
            if (info.messages.length > 0) throw new Error(info.messages.map(m => m.message).join('; '));
            return module;
        }

        async function submit(encoder) {
            device.pushErrorScope('validation');
            device.queue.submit([encoder.finish()]);
            const error = await device.popErrorScope();
            if (error) throw new Error(error.message);
        }

        function createTarget(size, sampleCount = 1) {
            return device.createTexture({ size: [size, size], format: 'rgba8unorm', sampleCount, usage: GPUTextureUsage.RENDER_ATTACHMENT | (sampleCount === 1 ? GPUTextureUsage.COPY_SRC : 0) });
        }

        async function readPixels(texture) {
            const buffer = device.createBuffer({ size: 256 * texture.height, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            encoder.copyTextureToBuffer({ texture }, { buffer, bytesPerRow: 256 }, [texture.width, texture.height]);
            await submit(encoder);
            await buffer.mapAsync(GPUMapMode.READ);
            const data = new Uint8Array(buffer.getMappedRange().slice(0));
            return (x, y) => Array.from(data.subarray((y * 256) + (x * 4), (y * 256) + (x * 4) + 4)).join(' ');
        }

        function attachment(view, resolveTarget) {
            return { view, resolveTarget, loadOp: 'clear', storeOp: 'store', clearValue: [0, 0, 0, 0] };
        }

        """;

    [Fact]
    public void Render_DrawsTheTrianglesWithTheVertexBuffers()
    {
        var result = Run(CreateDevice + Render + """
            const module = await createModule(`
                struct Output { @builtin(position) position: vec4f, @location(0) color: vec3f }

                @vertex
                fn vs(@location(0) position: vec2f, @location(1) color: vec3f) -> Output {
                    return Output(vec4f(position, 0, 1), color);
                }

                @fragment
                fn fs(input: Output, @builtin(front_facing) front: bool) -> @location(0) vec4f {
                    return vec4f(input.color, select(0.0, 1.0, front));
                }`);
            const pipeline = device.createRenderPipeline({
                layout: 'auto',
                vertex: { module, buffers: [{ arrayStride: 20, attributes: [{ shaderLocation: 0, offset: 0, format: 'float32x2' }, { shaderLocation: 1, offset: 8, format: 'float32x3' }] }] },
                fragment: { module, targets: [{ format: 'rgba8unorm' }] },
                primitive: { cullMode: 'back' },
            });

            // A counter-clockwise triangle on the bottom left, a clockwise one on the top right (culled)
            const vertices = new Float32Array([
                -1, -1, 1, 0, 0, 1, -1, 0, 1, 0, -1, 1, 0, 0, 1,
                1, 1, 1, 1, 1, 1, -1, 1, 1, 1, -1, 1, 1, 1, 1,
            ]);
            const buffer = device.createBuffer({ size: vertices.byteLength, usage: GPUBufferUsage.VERTEX | GPUBufferUsage.COPY_DST });
            device.queue.writeBuffer(buffer, 0, vertices);
            const target = createTarget(8);
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView())] });
            pass.setPipeline(pipeline);
            pass.setVertexBuffer(0, buffer);
            pass.draw(6);
            pass.end();
            await submit(encoder);
            const pixel = await readPixels(target);
            document.title = [pixel(0, 7), pixel(2, 5), pixel(7, 0), pixel(5, 2)].join();
            """);

        Assert.Equal("223 16 16 255,96 80 80 255,0 0 0 0,0 0 0 0", result);
    }

    [Theory]
    [InlineData("20, 20, 60, 60", 20, 20, 80, 80)]
    [InlineData("0, 0, 200, 200", 0, 0, 200, 200)]
    [InlineData("-50, -50, 150, 150", 0, 0, 100, 100)]
    [InlineData("150, 150, 100, 100", 150, 150, 200, 200)]
    // The center of a pixel is in the viewport
    [InlineData("20.25, 20.75, 60, 60", 20, 21, 80, 81)]
    [InlineData("20.5, 20.5, 60, 60", 20, 20, 80, 80)]
    public void Render_TheTrianglesAreClippedToTheViewport(string viewport, int left, int top, int right, int bottom)
    {
        // The triangle covers more than the viewport, which has no scissor rectangle
        var result = Run(CreateDevice + Render + $$"""
            const module = await createModule(`
                @vertex
                fn vs(@builtin(vertex_index) vertex: u32) -> @builtin(position) vec4f {
                    return vec4f(vec2f(f32((vertex << 1u) & 2u), f32(vertex & 2u)) * 2 - 1, 0, 1);
                }

                @fragment
                fn fs() -> @location(0) vec4f {
                    return vec4f(1, 0, 0, 1);
                }`);
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
            const target = createTarget(200);
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView())] });
            pass.setPipeline(pipeline);
            pass.setViewport({{viewport}}, 0, 1);
            pass.draw(3);
            pass.end();
            const buffer = device.createBuffer({ size: 1024 * 200, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            encoder.copyTextureToBuffer({ texture: target }, { buffer, bytesPerRow: 1024 }, [200, 200]);
            await submit(encoder);
            await buffer.mapAsync(GPUMapMode.READ);
            const data = new Uint8Array(buffer.getMappedRange());
            let [left, top, right, bottom, count] = [200, 200, 0, 0, 0];
            for (let y = 0; y < 200; y++) {
                for (let x = 0; x < 200; x++) {
                    if (data[(y * 1024) + (x * 4)] === 0) continue;
                    count++;
                    [left, top, right, bottom] = [Math.min(left, x), Math.min(top, y), Math.max(right, x + 1), Math.max(bottom, y + 1)];
                }
            }
            document.title = [left, top, right, bottom, count].join();
            """);

        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"{left},{top},{right},{bottom},{(right - left) * (bottom - top)}"), result);
    }

    [Fact]
    public void Render_TestsTheDepthAndBlendsTheColors()
    {
        var result = Run(CreateDevice + Render + """
            const module = await createModule(`
                struct Output { @builtin(position) position: vec4f, @location(0) @interpolate(flat) color: vec4f }

                const depths = array(0.5, 0.75, 0.25);
                const colors = array(vec4f(1, 0, 0, 1), vec4f(0, 1, 0, 1), vec4f(0, 0, 1, 0.25));

                @vertex
                fn vs(@builtin(vertex_index) vertex: u32, @builtin(instance_index) instance: u32) -> Output {
                    let uv = vec2f(f32((vertex << 1u) & 2u), f32(vertex & 2u));
                    return Output(vec4f(uv * 2 - 1, depths[instance], 1), colors[instance]);
                }

                @fragment
                fn fs(input: Output) -> @location(0) vec4f {
                    return input.color;
                }`);
            const pipeline = device.createRenderPipeline({
                layout: 'auto',
                vertex: { module },
                fragment: { module, targets: [{ format: 'rgba8unorm', blend: { color: { srcFactor: 'src-alpha', dstFactor: 'one-minus-src-alpha' }, alpha: { srcFactor: 'one', dstFactor: 'zero' } } }] },
                depthStencil: { format: 'depth24plus', depthWriteEnabled: true, depthCompare: 'less' },
            });
            const target = createTarget(4);
            const depth = device.createTexture({ size: [4, 4], format: 'depth24plus', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({
                colorAttachments: [attachment(target.createView())],
                depthStencilAttachment: { view: depth.createView(), depthClearValue: 1, depthLoadOp: 'clear', depthStoreOp: 'store' },
            });
            pass.setPipeline(pipeline);
            pass.draw(3, 3);
            pass.end();
            await submit(encoder);
            const pixel = await readPixels(target);
            document.title = [pixel(0, 0), pixel(3, 3)].join();
            """);

        Assert.Equal("191 0 64 64,191 0 64 64", result);
    }

    [Fact]
    public void Render_DrawsTheTriangleStripsOfManyVertices()
    {
        // The draws are long enough for the vertices to be processed in several parts: a quad at the end of a strip keeps its winding
        var result = Run(CreateDevice + Render + """
            async function drawStrip(quadStart, count, indices) {
                const module = await createModule(`
                    const corners = array(vec2f(-1, -1), vec2f(1, -1), vec2f(-1, 1), vec2f(1, 1));

                    @vertex
                    fn vs(@builtin(vertex_index) vertex: u32) -> @builtin(position) vec4f {
                        if (vertex < ${quadStart}u) { return vec4f(-1, -1, 0, 1); }
                        return vec4f(corners[min(vertex - ${quadStart}u, 3u)], 0, 1);
                    }

                    @fragment
                    fn fs(@builtin(front_facing) front: bool) -> @location(0) vec4f {
                        return select(vec4f(0, 1, 0, 1), vec4f(1, 0, 0, 1), front);
                    }`);
                const pipeline = device.createRenderPipeline({
                    layout: 'auto',
                    vertex: { module },
                    fragment: { module, targets: [{ format: 'rgba8unorm' }] },
                    primitive: { topology: 'triangle-strip', stripIndexFormat: indices ? 'uint32' : undefined },
                });
                const target = createTarget(2);
                const encoder = device.createCommandEncoder();
                const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView())] });
                pass.setPipeline(pipeline);
                if (indices) {
                    const buffer = device.createBuffer({ size: indices.byteLength, usage: GPUBufferUsage.INDEX | GPUBufferUsage.COPY_DST });
                    device.queue.writeBuffer(buffer, 0, indices);
                    pass.setIndexBuffer(buffer, 'uint32');
                    pass.drawIndexed(indices.length);
                } else {
                    pass.draw(count);
                }

                pass.end();
                await submit(encoder);
                const pixel = await readPixels(target);
                return [pixel(1, 0), pixel(0, 1)].map(p => p === '255 0 0 255' ? 'front' : p === '0 255 0 255' ? 'back' : p).join(' ');
            }

            const length = 49152;
            const results = [];
            for (let quadStart = length - 4; quadStart <= length; quadStart++) {
                results.push(await drawStrip(quadStart, quadStart + 4));
            }

            // A restart starts a new strip: its first triangle is front-facing
            const indices = new Uint32Array(length + 1).map((_, i) => i);
            indices[length - 4] = 0xFFFFFFFF;
            results.push(await drawStrip(length - 3, 0, indices));
            document.title = results.join();
            """);

        Assert.Equal("front front,back back,front front,back back,front front,front front", result);
    }

    [Fact]
    public void Render_LosesTheDeviceWhenADrawOfManyVerticesRunsTooLong()
    {
        var result = Run(CreateDevice + Render + """
            const module = await createModule(`
                @vertex
                fn vs() -> @builtin(position) vec4f {
                    return vec4f(0, 0, 0, 1);
                }

                @fragment
                fn fs() -> @location(0) vec4f {
                    return vec4f(1);
                }`);
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
            const target = createTarget(2);
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView())] });
            pass.setPipeline(pipeline);
            pass.draw(0xFFFFFFFF);
            pass.end();
            device.queue.submit([encoder.finish()]);
            const info = await device.lost;
            document.title = info.reason;
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 2_000 } });

        Assert.Equal("unknown", result);
    }

    [Fact]
    public void Render_TheRasterizationIsCountedInTheBudget()
    {
        // A triangle that covers a 512x512 depth target, without fragment stage: its vertices run few statements, but each
        // instance visits 65,536 quads
        var result = Run(CreateDevice + Render + """
            const module = await createModule(`
                @vertex
                fn vs(@builtin(vertex_index) index: u32) -> @builtin(position) vec4f {
                    return vec4f(select(-1.0, 3.0, index == 1u), select(-1.0, 3.0, index == 2u), 0.5, 1);
                }`);
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, depthStencil: { format: 'depth32float', depthWriteEnabled: true, depthCompare: 'always' } });
            const depth = device.createTexture({ size: [512, 512], format: 'depth32float', usage: GPUTextureUsage.RENDER_ATTACHMENT });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [], depthStencilAttachment: { view: depth.createView(), depthLoadOp: 'clear', depthStoreOp: 'store', depthClearValue: 1 } });
            pass.setPipeline(pipeline);
            pass.draw(3, 4);
            pass.end();
            device.queue.submit([encoder.finish()]);
            const info = await device.lost;
            document.title = info.reason;
            """, options => options with { WebGpuBackend = new WebGpu.SoftwareWebGpuBackend { ShaderStepBudget = 100_000 } });

        Assert.Equal("unknown", result);
    }

    [Fact]
    public void Render_SamplesTheTextures()
    {
        var result = Run(CreateDevice + Render + """
            const module = await createModule(`
                @group(0) @binding(0) var source: texture_2d<f32>;
                @group(0) @binding(1) var linear: sampler;

                @vertex
                fn vs(@builtin(vertex_index) vertex: u32) -> @builtin(position) vec4f {
                    let uv = vec2f(f32((vertex << 1u) & 2u), f32(vertex & 2u));
                    return vec4f(uv * 2 - 1, 0, 1);
                }

                @fragment
                fn fs(@builtin(position) position: vec4f) -> @location(0) vec4f {
                    let sampled = textureSample(source, linear, position.xy / 4);
                    let loaded = textureLoad(source, vec2u(position.xy) / 2u, 0);
                    return select(sampled, loaded, position.y > 2);
                }`);
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
            const texture = device.createTexture({ size: [2, 2], format: 'rgba8unorm', usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST });
            device.queue.writeTexture({ texture }, new Uint8Array([255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255]), { bytesPerRow: 8 }, [2, 2]);
            const bindGroup = device.createBindGroup({
                layout: pipeline.getBindGroupLayout(0),
                entries: [{ binding: 0, resource: texture.createView() }, { binding: 1, resource: device.createSampler({ magFilter: 'linear', minFilter: 'linear' }) }],
            });
            const target = createTarget(4);
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView())] });
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, bindGroup);
            pass.draw(3);
            pass.end();
            await submit(encoder);
            const pixel = await readPixels(target);
            document.title = [pixel(0, 0), pixel(1, 0), pixel(1, 1), pixel(3, 3)].join();
            """);

        Assert.Equal("255 0 0 255,191 64 0 255,159 64 64 255,255 255 255 255", result);
    }

    [Fact]
    public void Render_ClampsTheBiasWrapsTheCubeEdgesAndSwizzlesTheComparisons()
    {
        var result = Run("""
            const device = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['texture-component-swizzle'] });

            """ + Render + """
            const module = await createModule(`
                @group(0) @binding(0) var mips: texture_2d<f32>;
                @group(0) @binding(1) var nearest: sampler;
                @group(0) @binding(2) var cube: texture_cube<f32>;
                @group(0) @binding(3) var depth: texture_depth_2d;
                @group(0) @binding(4) var zeros: texture_depth_2d;
                @group(0) @binding(5) var alphas: texture_depth_2d;
                @group(0) @binding(6) var greater: sampler_comparison;

                @vertex
                fn vs(@builtin(vertex_index) vertex: u32) -> @builtin(position) vec4f {
                    let uv = vec2f(f32((vertex << 1u) & 2u), f32(vertex & 2u));
                    return vec4f(uv * 2 - 1, 0, 1);
                }

                @fragment
                fn fs(@builtin(position) position: vec4f) -> @location(0) vec4f {
                    // The level of the derivatives is -18: with the bias clamped to 15.99, the level 0 is sampled
                    let biased = textureSampleBias(mips, nearest, position.xy / 1048576, 25).r;
                    // Two texels of the footprint are on the -z face
                    let gathered = textureGather(0, cube, nearest, vec3f(1, 0, -0.99));
                    let compared = vec3f(textureSampleCompare(depth, greater, vec2f(0.5), 0.5), textureSampleCompare(zeros, greater, vec2f(0.5), 0.5), textureSampleCompare(alphas, greater, vec2f(0.5), 0.5));
                    return select(gathered, vec4f(biased, compared), position.x < 1);
                }`);
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba8unorm' }] } });
            const mips = device.createTexture({ size: [4, 4], mipLevelCount: 3, format: 'r8unorm', usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST });
            device.queue.writeTexture({ texture: mips, mipLevel: 2 }, new Uint8Array([255]), { bytesPerRow: 1 }, [1, 1]);
            const cube = device.createTexture({ size: [2, 2, 6], format: 'r8unorm', usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST });
            device.queue.writeTexture({ texture: cube }, new Uint8Array([51, 102, 153, 204, 0, 255].flatMap(value => [value, value, value, value])), { bytesPerRow: 2, rowsPerImage: 2 }, [2, 2, 6]);
            const depth = device.createTexture({ size: [1, 1], format: 'depth32float', usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.RENDER_ATTACHMENT });
            const clear = device.createCommandEncoder();
            clear.beginRenderPass({ colorAttachments: [], depthStencilAttachment: { view: depth.createView(), depthClearValue: 0.25, depthLoadOp: 'clear', depthStoreOp: 'store' } }).end();
            await submit(clear);
            const bindGroup = device.createBindGroup({
                layout: pipeline.getBindGroupLayout(0),
                entries: [
                    { binding: 0, resource: mips.createView() },
                    { binding: 1, resource: device.createSampler() },
                    { binding: 2, resource: cube.createView({ dimension: 'cube' }) },
                    { binding: 3, resource: depth.createView() },
                    { binding: 4, resource: depth.createView({ swizzle: '0000' }) },
                    { binding: 5, resource: depth.createView({ swizzle: 'aaaa' }) },
                    { binding: 6, resource: device.createSampler({ compare: 'greater' }) },
                ],
            });
            const target = createTarget(2);
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView())] });
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, bindGroup);
            pass.draw(3);
            pass.end();
            await submit(encoder);
            const pixel = await readPixels(target);
            document.title = [pixel(0, 0), pixel(1, 0)].join();
            """);

        Assert.Equal("0 255 0 255,51 255 255 51", result);
    }

    [Fact]
    public void Render_ResolvesTheMultisampledTarget()
    {
        var result = Run(CreateDevice + Render + """
            const module = await createModule(`
                @vertex
                fn vs(@builtin(vertex_index) vertex: u32) -> @builtin(position) vec4f {
                    let positions = array(vec2f(-1, -1), vec2f(1, -1), vec2f(-1, 1));
                    return vec4f(positions[vertex], 0, 1);
                }

                @fragment
                fn fs() -> @location(0) vec4f {
                    return vec4f(0.8, 0.4, 0, 0.8);
                }`);
            const pipeline = device.createRenderPipeline({
                layout: 'auto',
                vertex: { module },
                fragment: { module, targets: [{ format: 'rgba8unorm' }] },
                multisample: { count: 4 },
            });
            const target = createTarget(4, 4);
            const resolved = createTarget(4);
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView(), resolved.createView())] });
            pass.setPipeline(pipeline);
            pass.draw(3);
            pass.end();
            await submit(encoder);
            const pixel = await readPixels(resolved);
            document.title = [pixel(0, 3), pixel(1, 1), pixel(2, 2), pixel(3, 0)].join();
            """);

        Assert.Equal("204 102 0 204,102 51 0 102,102 51 0 102,0 0 0 0", result);
    }

    [Fact]
    public void Render_DrawsTheIndexedIndirectCommandsAndCountsTheOcclusion()
    {
        var result = Run(CreateDevice + Render + """
            const module = await createModule(`
                @vertex
                fn vs(@location(0) position: vec2f) -> @builtin(position) vec4f {
                    return vec4f(position, 0, 1);
                }

                @fragment
                fn fs() -> @location(0) vec4f {
                    return vec4f(0, 1, 0, 1);
                }`);
            const pipeline = device.createRenderPipeline({
                layout: 'auto',
                vertex: { module, buffers: [{ arrayStride: 8, attributes: [{ shaderLocation: 0, offset: 0, format: 'float32x2' }] }] },
                fragment: { module, targets: [{ format: 'rgba8unorm' }] },
            });
            function createBuffer(data, usage) {
                const buffer = device.createBuffer({ size: Math.max(4, data.byteLength + 3 & ~3), usage: usage | GPUBufferUsage.COPY_DST });
                device.queue.writeBuffer(buffer, 0, data.buffer, 0, data.byteLength + 3 & ~3);
                return buffer;
            }

            // A quad on the right half of the target
            const vertices = createBuffer(new Float32Array([0, -1, 1, -1, 0, 1, 1, 1]), GPUBufferUsage.VERTEX);
            const indices = createBuffer(new Uint16Array([0, 1, 2, 2, 1, 3]), GPUBufferUsage.INDEX);
            const indirect = createBuffer(new Uint32Array([6, 1, 0, 0, 0]), GPUBufferUsage.INDIRECT);
            const querySet = device.createQuerySet({ type: 'occlusion', count: 1 });
            const queryBuffer = device.createBuffer({ size: 256, usage: GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC });
            const readback = device.createBuffer({ size: 8, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const target = createTarget(4);
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [attachment(target.createView())], occlusionQuerySet: querySet });
            pass.setPipeline(pipeline);
            pass.setVertexBuffer(0, vertices);
            pass.setIndexBuffer(indices, 'uint16');
            pass.beginOcclusionQuery(0);
            pass.drawIndexedIndirect(indirect, 0);
            pass.endOcclusionQuery();
            pass.end();
            encoder.resolveQuerySet(querySet, 0, 1, queryBuffer, 0);
            encoder.copyBufferToBuffer(queryBuffer, 0, readback, 0, 8);
            await submit(encoder);
            await readback.mapAsync(GPUMapMode.READ);
            const occlusion = new BigUint64Array(readback.getMappedRange())[0];
            const pixel = await readPixels(target);
            document.title = [pixel(1, 1), pixel(2, 0), pixel(3, 3), occlusion > 0n].join();
            """);

        Assert.Equal("0 0 0 0,0 255 0 255,0 255 0 255,true", result);
    }

    [Fact]
    public void TimestampQueries_AreQuantizedAndRelativeToTheDevice()
    {
        var result = Run("""
            const adapter = await navigator.gpu.requestAdapter();
            const device = await adapter.requestDevice({ requiredFeatures: ['timestamp-query'] });
            const querySet = device.createQuerySet({ type: 'timestamp', count: 4 });
            const queryBuffer = device.createBuffer({ size: 32, usage: GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC });
            const readback = device.createBuffer({ size: 32, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            encoder.beginComputePass({ timestampWrites: { querySet, beginningOfPassWriteIndex: 0, endOfPassWriteIndex: 1 } }).end();
            encoder.beginComputePass({ timestampWrites: { querySet, beginningOfPassWriteIndex: 2, endOfPassWriteIndex: 3 } }).end();
            encoder.resolveQuerySet(querySet, 0, 4, queryBuffer, 0);
            encoder.copyBufferToBuffer(queryBuffer, 0, readback, 0, 32);
            device.queue.submit([encoder.finish()]);
            await readback.mapAsync(GPUMapMode.READ);
            const values = Array.from(new BigUint64Array(readback.getMappedRange()));
            document.title = [
                values.every(value => value % 100000n === 0n),
                values.every((value, i) => i === 0 || value >= values[i - 1]),
                values[3] < 60_000_000_000n,
            ].join();
            """);

        Assert.Equal("true,true,true", result);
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

    [Fact]
    public void Render_WritesTheIntegerOutputsExactly()
    {
        var result = Run(CreateDevice + """
            const storage = device.createTexture({ format: 'r32uint', dimension: '1d', size: [4, 1, 1], usage: GPUTextureUsage.COPY_DST | GPUTextureUsage.STORAGE_BINDING });
            device.queue.writeTexture({ texture: storage }, new Uint32Array([998277249, 16777217, 4294967295, 7]), { bytesPerRow: 16 }, [4, 1, 1]);
            const module = device.createShaderModule({ code: `
              @group(0) @binding(0) var t: texture_storage_1d<r32uint, read>;

              struct Varyings {
                @builtin(position) position: vec4f,
                @location(0) @interpolate(flat) value: i32,
              }

              @vertex fn vs(@builtin(vertex_index) i: u32) -> Varyings {
                var pos = array(vec2f(-1.0, 3.0), vec2f(3.0, -1.0), vec2f(-1.0, -1.0));
                return Varyings(vec4f(pos[i], 0.0, 1.0), -16777217);
              }

              @fragment fn fs(v: Varyings) -> @location(0) vec4u {
                return vec4u(textureLoad(t, u32(v.position.x)).x, bitcast<u32>(v.value), 0u, 0u);
              }` });
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba32uint' }] } });
            const bindGroup = device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: storage.createView() }] });
            const target = device.createTexture({ format: 'rgba32uint', size: [4, 1], usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_SRC });
            const output = device.createBuffer({ size: 64, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [{ view: target.createView(), loadOp: 'clear', storeOp: 'store' }] });
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, bindGroup);
            pass.draw(3);
            pass.end();
            encoder.copyTextureToBuffer({ texture: target }, { buffer: output, bytesPerRow: 256 }, [4, 1]);
            device.queue.submit([encoder.finish()]);
            await output.mapAsync(GPUMapMode.READ);
            const values = new Uint32Array(output.getMappedRange());
            document.title = [values[0], values[4], values[8], values[12], new Int32Array(values.buffer)[1]].join();
            """);

        Assert.Equal("998277249,16777217,4294967295,7,-16777217", result);
    }

    [Fact]
    public void Compute_RunsTheSubgroupOperations()
    {
        // The subgroups have 32 invocations: the invocation 37 is the invocation 5 of the subgroup 1, half of whose invocations are odd
        var result = Run("""
            const device = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['subgroups'] });

            """ + RunCompute + """
            const code = `
                enable subgroups;
                diagnostic(off, subgroup_uniformity);
                @group(0) @binding(0) var<storage, read_write> out: array<u32>;

                @compute @workgroup_size(64)
                fn main(@builtin(local_invocation_index) i: u32, @builtin(subgroup_invocation_id) id: u32, @builtin(subgroup_size) size: u32, @builtin(subgroup_id) group: u32, @builtin(num_subgroups) count: u32) {
                    var odd = 0u;
                    if (i % 2u == 1u) {
                        odd = subgroupAdd(1u);
                    }

                    let base = i * 8u;
                    out[base] = id + group * 1000u;
                    out[base + 1u] = size * 100u + count;
                    out[base + 2u] = subgroupAdd(i);
                    out[base + 3u] = subgroupExclusiveAdd(i);
                    out[base + 4u] = subgroupBallot(i % 3u == 0u).x;
                    out[base + 5u] = subgroupShuffleXor(i, 5u) + quadSwapY(i) * 1000u;
                    out[base + 6u] = select(0u, 1u, subgroupElect()) + subgroupBroadcastFirst(i) * 10u;
                    out[base + 7u] = odd;
                }`;
            const values = new Uint32Array(await runCompute(code, 64 * 8 * 4, 1));
            document.title = [Array.from(values.slice(0, 8)).join(' '), Array.from(values.slice(37 * 8, 38 * 8)).join(' ')].join();
            """);

        Assert.Equal("0 3202 496 0 1227133513 2005 1 0,1005 3202 1520 170 2454267026 39032 320 16", result);
    }

    [Fact]
    public void Compute_UsesTheSubgroupSizeOfThePipeline()
    {
        var result = Run("""
            const device = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['subgroup-size-control'] });

            """ + RunCompute + """
            const results = [device.features.has('subgroups')];
            const code = `
                enable subgroup_size_control;
                @group(0) @binding(0) var<storage, read_write> out: array<u32>;
                override S: u32 = 4;
                override W: u32 = 8;

                @compute @workgroup_size(W) @subgroup_size(S)
                fn main(@builtin(local_invocation_index) i: u32, @builtin(subgroup_size) size: u32, @builtin(num_subgroups) count: u32) {
                    out[i] = size * 100u + count * 10u + subgroupAdd(1u);
                }`;
            const module = device.createShaderModule({ code });
            for (const constants of [{ S: 6 }, { S: 4, W: 6 }, { S: 256, W: 256 }, { S: 8 }]) {
                device.pushErrorScope('validation');
                device.createComputePipeline({ layout: 'auto', compute: { module, constants } });
                results.push((await device.popErrorScope()) ? 'error' : 'ok');
            }

            results.push(new Uint32Array(await runCompute(code, 32, 1))[7]);
            document.title = results.join();
            """);

        Assert.Equal("true,error,error,error,ok,424", result);
    }

    [Fact]
    public void Render_RunsTheSubgroupOperationsOnTheQuads()
    {
        // A subgroup holds 8 quads: 2 rows of a target of 16 pixels. The triangle covers the target and is not split by the clipping.
        var result = Run("""
            const device = await (await navigator.gpu.requestAdapter()).requestDevice({ requiredFeatures: ['subgroups'] });
            const module = device.createShaderModule({ code: `
              enable subgroups;

              @vertex fn vs(@builtin(vertex_index) i: u32) -> @builtin(position) vec4f {
                const vertices = array(vec2(-2, 4), vec2(-2, -4), vec2(2, 0));
                return vec4f(vec2f(vertices[i]), 0, 1);
              }

              @fragment fn fs(@builtin(position) position: vec4f, @builtin(subgroup_size) size: u32) -> @location(0) vec4u {
                let linear = u32(position.x) + u32(position.y) * 16u;
                return vec4u(subgroupBroadcastFirst(linear), quadSwapX(linear), size, subgroupBallot(true).x);
              }` });
            const pipeline = device.createRenderPipeline({ layout: 'auto', vertex: { module }, fragment: { module, targets: [{ format: 'rgba32uint' }] } });
            const target = device.createTexture({ format: 'rgba32uint', size: [16, 16], usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_SRC });
            const output = device.createBuffer({ size: 256 * 16, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
            const encoder = device.createCommandEncoder();
            const pass = encoder.beginRenderPass({ colorAttachments: [{ view: target.createView(), loadOp: 'clear', storeOp: 'store' }] });
            pass.setPipeline(pipeline);
            pass.draw(3);
            pass.end();
            encoder.copyTextureToBuffer({ texture: target }, { buffer: output, bytesPerRow: 256 }, [16, 16]);
            device.queue.submit([encoder.finish()]);
            await output.mapAsync(GPUMapMode.READ);
            const values = new Uint32Array(output.getMappedRange());
            const pixel = (x, y) => Array.from(values.slice((y * 64) + (x * 4), (y * 64) + (x * 4) + 4)).join(' ');
            document.title = [pixel(5, 3), pixel(15, 14)].join();
            """);

        Assert.Equal("32 52 32 4294967295,224 238 32 4294967295", result);
    }
}
