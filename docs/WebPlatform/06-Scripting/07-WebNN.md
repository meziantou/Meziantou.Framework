---
title: Running neural networks (WebNN)
description: Build and compute the graphs of the Web Neural Network API on the CPU, from the scripts of a page.
---

The [Web Neural Network API](https://webmachinelearning.github.io/webnn/) (WebNN) lets a page build a graph of tensor
operations with `MLGraphBuilder`, compile it with `build()`, and compute it with `MLContext.dispatch()`. The library
exposes `navigator.ml` in the windows and in the workers, and computes the graphs on the CPU: there is no GPU or NPU, and
`MLContext.accelerated` is `false`. The `webnn` permissions policy feature (default allowlist `'self'`) controls
`navigator.ml.createContext()` in the documents: it rejects with a `SecurityError` in a document that is not allowed to use it.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/WebNNTests.cs;region=WebPlatform_WebNN;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

## Supported operators

`MLContext.opSupportLimits()` returns the data types and the ranks that each operator supports: the ones the
specification requires every implementation to support. The library implements:

- the element-wise binary operators (`add`, `sub`, `mul`, `div`, `max`, `min`, `pow`), with broadcasting;
- the comparisons (`equal`, `notEqual`, `greater`, `greaterOrEqual`, `lesser`, `lesserOrEqual`), the logical operators,
  `isNaN` and `isInfinite`, which return `uint8` tensors;
- the element-wise unary operators (`abs`, `ceil`, `cos`, `erf`, `exp`, `floor`, `identity`, `log`, `neg`, `reciprocal`,
  `roundEven`, `sin`, `sign`, `sqrt`, `tan`) and `cast`;
- the activations (`clamp`, `elu`, `gelu`, `hardSigmoid`, `hardSwish`, `leakyRelu`, `linear`, `prelu`, `relu`,
  `sigmoid`, `softmax`, `softplus`, `softsign`, `tanh`);
- the reductions (`reduceL1`, `reduceL2`, `reduceLogSum`, `reduceLogSumExp`, `reduceMax`, `reduceMean`, `reduceMin`,
  `reduceProduct`, `reduceSum`, `reduceSumSquare`), `argMin`, `argMax` and `cumulativeSum`;
- the data movement operators (`concat`, `expand`, `gather`, `gatherElements`, `gatherND`, `pad`, `reshape`, `reverse`,
  `slice`, `split`, `tile`, `transpose`, `triangular`, `where`);
- the matrix products (`matmul`, `gemm`).

The convolutions, the pooling, the normalizations, `resample2d`, the recurrent networks (`gru`, `lstm`), the scatter
operators and the quantization operators are not implemented: the scripts that test for them find them missing.

## Precision

The `float32` and `float16` values are computed in double precision and rounded to their type after each operator; the
64-bit integers are exact. The integer operators wrap on overflow, an integer division by zero returns zero, and `cast`
truncates the floating-point values and saturates them to the range of the integer type.
