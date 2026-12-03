using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>Web Neural Network API (https://webmachinelearning.github.io/webnn/): the graphs are computed on the CPU.</summary>
public sealed class WebNNTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private string Run(string script)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        context.Navigate("https://example.com/", _ => "<script>" + script + "</script>");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return context.Document.Title;
    }

    [Fact]
    public void Graph_ComputesTheOperators()
    {
        var title = Run("""
            (async () => {
              const context = await navigator.ml.createContext();
              const builder = new MLGraphBuilder(context);
              const a = builder.input('a', { dataType: 'float32', shape: [2, 2] });
              const b = builder.constant({ dataType: 'float32', shape: [2, 2] }, new Float32Array([1, 2, 3, 4]));
              const sum = builder.add(a, b);
              const product = builder.matmul(sum, b);
              const relu = builder.relu(builder.sub(product, builder.constant('float32', 20)));
              const graph = await builder.build({ product, relu, max: builder.reduceMax(product, { axes: [1] }) });
              const tensor = descriptor => context.createTensor({ ...descriptor, readable: true, writable: true });
              const input = await tensor({ dataType: 'float32', shape: [2, 2] });
              const outputs = { product: await tensor({ dataType: 'float32', shape: [2, 2] }), relu: await tensor({ dataType: 'float32', shape: [2, 2] }), max: await tensor({ dataType: 'float32', shape: [2] }) };
              context.writeTensor(input, new Float32Array([1, 1, 1, 1]));
              context.dispatch(graph, { a: input }, outputs);
              const read = async t => Array.from(new Float32Array(await context.readTensor(t))).join(',');
              document.title = [await read(outputs.product), await read(outputs.relu), await read(outputs.max)].join('|');
            })();
            """);

        Assert.Equal("11,16,19,28|0,0,0,8|16,28", title);
    }

    [Fact]
    public void Graph_IntegerAndDataMovementOperators()
    {
        var title = Run("""
            (async () => {
              const context = await navigator.ml.createContext();
              const builder = new MLGraphBuilder(context);
              const x = builder.constant({ dataType: 'int32', shape: [2, 3] }, new Int32Array([1, 2, 3, 4, 5, 6]));
              const graph = await builder.build({
                transpose: builder.transpose(x),
                slice: builder.slice(x, [0, 1], [2, 2]),
                gather: builder.gather(x, builder.constant({ dataType: 'int32', shape: [1] }, new Int32Array([-1])), { axis: 1 }),
                argMax: builder.argMax(x, 1),
                cast: builder.cast(builder.constant({ dataType: 'float32', shape: [3] }, new Float32Array([1.9, -1.9, 3e10])), 'int32'),
              });
              const outputs = {
                transpose: await context.createTensor({ dataType: 'int32', shape: [3, 2], readable: true }),
                slice: await context.createTensor({ dataType: 'int32', shape: [2, 2], readable: true }),
                gather: await context.createTensor({ dataType: 'int32', shape: [2, 1], readable: true }),
                argMax: await context.createTensor({ dataType: 'int32', shape: [2], readable: true }),
                cast: await context.createTensor({ dataType: 'int32', shape: [3], readable: true }),
              };
              context.dispatch(graph, {}, outputs);
              const results = [];
              for (const name of Object.keys(outputs)) results.push(Array.from(new Int32Array(await context.readTensor(outputs[name]))).join(','));
              document.title = results.join('|');
            })();
            """);

        Assert.Equal("1,4,2,5,3,6|2,3,5,6|3,6|2,2|1,-1,2147483647", title);
    }

    [Fact]
    public void Builder_InvalidOperands_ThrowTypeErrorWithTheLabel()
    {
        var title = Run("""
            (async () => {
              const context = await navigator.ml.createContext();
              const builder = new MLGraphBuilder(context);
              const a = builder.input('a', { dataType: 'float32', shape: [2, 3] });
              const b = builder.input('b', { dataType: 'float32', shape: [4] });
              const results = [];
              try { builder.add(a, b, { label: 'my-add' }); } catch (e) { results.push(e.name + ':' + e.message.includes('[my-add]')); }
              const duplicate = builder.input('a', { dataType: 'float32', shape: [2, 3] });
              await builder.build({ out: builder.add(a, duplicate) }).catch(e => results.push(e.name));
              await builder.build({ out: builder.abs(a) });
              try { builder.abs(a); } catch (e) { results.push(e.name); }
              document.title = results.join('|');
            })();
            """);

        Assert.Equal("TypeError:true|TypeError|InvalidStateError", title);
    }

    [Fact]
    public void Context_Destroy_RejectsThePendingReads()
    {
        var title = Run("""
            (async () => {
              const context = await navigator.ml.createContext();
              const tensor = await context.createTensor({ dataType: 'float32', shape: [1], readable: true });
              const read = context.readTensor(tensor).then(() => 'resolved', e => e.name);
              context.destroy();
              const lost = await context.lost;
              document.title = (await read) + '|' + typeof lost.message;
            })();
            """);

        Assert.Equal("InvalidStateError|string", title);
    }

    [Fact]
    public void Context_OpSupportLimits_ListsTheDataTypes()
    {
        var title = Run("""
            (async () => {
              const context = await navigator.ml.createContext();
              const limits = context.opSupportLimits();
              document.title = [limits.input.dataTypes.length, limits.add.a.dataTypes.includes('float32'), limits.equal.output.dataTypes.join()].join('|');
            })();
            """);

        Assert.Equal("8|true|uint8", title);
    }

    [Fact]
    public async Task Host_ComputesAGraph()
    {
        #region WebPlatform_WebNN
        using var engine = new JavaScriptScriptEngine();
        using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });
        await context.NavigateAsync("https://example.com/", _ => """
            <script>
              (async () => {
                const ml = await navigator.ml.createContext();
                const builder = new MLGraphBuilder(ml);
                const x = builder.input('x', { dataType: 'float32', shape: [3] });
                const graph = await builder.build({ y: builder.sigmoid(builder.mul(x, builder.constant('float32', 2))) });
                const input = await ml.createTensor({ dataType: 'float32', shape: [3], writable: true });
                const output = await ml.createTensor({ dataType: 'float32', shape: [3], readable: true });
                ml.writeTensor(input, new Float32Array([-1, 0, 1]));
                ml.dispatch(graph, { x: input }, { y: output });
                const y = new Float32Array(await ml.readTensor(output));
                document.title = Array.from(y, v => v.toFixed(3)).join(' ');
              })();
            </script>
            """);
        await context.EventLoop.RunUntilIdleAsync();

        Assert.Equal("0.119 0.500 0.881", context.Document.Title);
        #endregion
    }
}
