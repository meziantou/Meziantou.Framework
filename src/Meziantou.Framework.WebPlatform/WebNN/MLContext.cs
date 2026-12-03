using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>
/// The entry point of the Web Neural Network API (https://webmachinelearning.github.io/webnn/#ml, <c>navigator.ml</c>): it
/// creates the contexts. The contexts of the library compute the graphs on the CPU, in .NET code.
/// </summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#ml"/>
[IdlInterface("ML", "https://webmachinelearning.github.io/webnn/#ml")]
public sealed class ML
{
    private readonly GlobalScope _global;

    internal ML(GlobalScope global) => _global = global;

    /// <summary>Creates a context (https://webmachinelearning.github.io/webnn/#dom-ml-createcontext).</summary>
    /// <param name="options">The options of the context: the library ignores the power preference.</param>
    /// <returns>A task that completes with the context.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-ml-createcontext"/>
    [IdlMember("createContext", "https://webmachinelearning.github.io/webnn/#dom-ml-createcontext")]
    public Task<MLContext> CreateContext(MLContextOptions? options = null)
    {
        options ??= new MLContextOptions();
        if (_global is Window window && !PermissionsPolicyAlgorithms.IsAllowedToUse(window.Document, PolicyControlledFeature.WebNN))
            return Task.FromException<MLContext>(new DomException("The document is not allowed to use the webnn feature", "SecurityError"));

        var context = new MLContext(_global, options.PowerPreference);
        var completion = new TaskCompletionSource<MLContext>();
        _global.QueueGlobalTask(() => completion.TrySetResult(context));
        return completion.Task;
    }
}

/// <summary>
/// A context of the Web Neural Network API (https://webmachinelearning.github.io/webnn/#mlcontext): it creates the tensors,
/// and computes the graphs built by <see cref="MLGraphBuilder"/>. The graphs are computed on the CPU when they are dispatched.
/// </summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#mlcontext"/>
[IdlInterface("MLContext", "https://webmachinelearning.github.io/webnn/#mlcontext")]
public sealed class MLContext
{
    private readonly GlobalScope _global;
    private readonly TaskCompletionSource<MLContextLostInfo> _lost = new();
    private readonly List<PendingRead> _pendingReads = [];

    internal MLContext(GlobalScope global, MLPowerPreference powerPreference)
    {
        _global = global;
        PowerPreference = powerPreference;
    }

    internal MLPowerPreference PowerPreference { get; }

    internal GlobalScope Global => _global;

    internal bool IsLost => _lost.Task.IsCompleted;

    /// <summary>Gets whether the context computes on an accelerated device: false, the library computes on the CPU.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-accelerated"/>
    [IdlMember("accelerated", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-accelerated")]
    public bool Accelerated => false;

    /// <summary>Gets a task that completes when the context is lost (destroyed).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-lost"/>
    [IdlMember("lost", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-lost")]
    public Task<MLContextLostInfo> Lost => _lost.Task;

    /// <summary>Returns the data types and the ranks supported by the operators (https://webmachinelearning.github.io/webnn/#dom-mlcontext-opsupportlimits).</summary>
    /// <returns>The limits.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-opsupportlimits"/>
    [IdlMember("opSupportLimits", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-opsupportlimits")]
    public MLOpSupportLimits OpSupportLimits() => MLOpSupportLimits.Create();

    /// <summary>Destroys the context (https://webmachinelearning.github.io/webnn/#dom-mlcontext-destroy): it is lost, and its pending reads are rejected.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-destroy"/>
    [IdlMember("destroy", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-destroy")]
    public void Destroy()
    {
        if (IsLost)
            return;

        _lost.TrySetResult(new MLContextLostInfo { Message = "The context is destroyed" });
        foreach (var read in _pendingReads.ToArray())
        {
            read.Fail(CreateLostError());
        }

        _pendingReads.Clear();
    }

    /// <summary>Creates a tensor whose content is zeros (https://webmachinelearning.github.io/webnn/#dom-mlcontext-createtensor).</summary>
    /// <param name="descriptor">The data type, the shape and the usages of the tensor.</param>
    /// <returns>A task that completes with the tensor, or fails with a <see cref="TypeErrorException"/> for an invalid descriptor.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-createtensor"/>
    [IdlMember("createTensor", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-createtensor")]
    public Task<MLTensor> CreateTensor(MLTensorDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (IsLost)
            return Task.FromException<MLTensor>(CreateLostError());

        if (!WebNNValidation.TryValidateDescriptor(descriptor, WebNNLimits.Global, out var shape, out var byteLength, out var error))
            return Task.FromException<MLTensor>(new TypeErrorException("Invalid tensor descriptor: " + error));

        var tensor = new MLTensor(this, descriptor.DataType, shape, descriptor.Readable, descriptor.Writable, constant: false, new byte[byteLength]);
        return Resolve(tensor);
    }

    /// <summary>Creates a constant tensor with a content (https://webmachinelearning.github.io/webnn/#dom-mlcontext-createconstanttensor).</summary>
    /// <param name="descriptor">The data type and the shape of the tensor.</param>
    /// <param name="inputData">The content: a buffer source whose size is the size of the tensor.</param>
    /// <returns>A task that completes with the tensor, or fails with a <see cref="TypeErrorException"/> for an invalid descriptor or content.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-createconstanttensor"/>
    [IdlMember("createConstantTensor", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-createconstanttensor")]
    public Task<MLTensor> CreateConstantTensor(MLOperandDescriptor descriptor, object inputData)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (IsLost)
            return Task.FromException<MLTensor>(CreateLostError());

        if (!WebNNValidation.TryValidateDescriptor(descriptor, WebNNLimits.Global, out var shape, out var byteLength, out var error))
            return Task.FromException<MLTensor>(new TypeErrorException("Invalid tensor descriptor: " + error));

        var bytes = WebNNBuffers.GetBytes(inputData);
        if (bytes.Length != byteLength)
            return Task.FromException<MLTensor>(new TypeErrorException("The size of the data does not match the size of the tensor"));

        var tensor = new MLTensor(this, descriptor.DataType, shape, readable: false, writable: false, constant: true, bytes.ToArray());
        return Resolve(tensor);
    }

    /// <summary>Writes the content of a tensor (https://webmachinelearning.github.io/webnn/#dom-mlcontext-writetensor).</summary>
    /// <param name="tensor">A writable tensor of the context.</param>
    /// <param name="inputData">The content: a buffer source whose size is the size of the tensor.</param>
    /// <exception cref="TypeErrorException">The tensor is not a writable tensor of the context, or the size of the data does not match.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the context is lost or the tensor is destroyed.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-writetensor"/>
    [IdlMember("writeTensor", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-writetensor")]
    public void WriteTensor(MLTensor tensor, object inputData)
    {
        ArgumentNullException.ThrowIfNull(tensor);
        if (IsLost)
            throw CreateLostError();

        if (tensor.Context != this)
            throw new TypeErrorException("The tensor is not a tensor of the context");

        if (tensor.IsDestroyed)
            throw new DomException("The tensor is destroyed", "InvalidStateError");

        if (!tensor.Writable)
            throw new TypeErrorException("The tensor is not writable");

        var bytes = WebNNBuffers.GetBytes(inputData).Span;
        if (bytes.Length != tensor.Data.Length)
            throw new TypeErrorException("The size of the data does not match the size of the tensor");

        bytes.CopyTo(tensor.Data);
    }

    /// <summary>Reads the content of a tensor (https://webmachinelearning.github.io/webnn/#dom-mlcontext-readtensor).</summary>
    /// <param name="tensor">A readable tensor of the context.</param>
    /// <returns>A task that completes with a copy of the content.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-readtensor"/>
    [IdlMember("readTensor", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-readtensor")]
    public Task<byte[]> ReadTensor(MLTensor tensor)
    {
        ArgumentNullException.ThrowIfNull(tensor);
        if (ValidateRead(tensor) is { } error)
            return Task.FromException<byte[]>(error);

        // The content is the one of the tensor when the read is queued: the dispatches that follow do not change it
        var content = tensor.Data.ToArray();
        var result = new TaskCompletionSource<byte[]>();
        QueueRead(tensor, () => result.TrySetResult(content), result.TrySetException);
        return result.Task;
    }

    /// <summary>Reads the content of a tensor into a buffer (https://webmachinelearning.github.io/webnn/#dom-mlcontext-readtensor-tensor-outputdata).</summary>
    /// <param name="tensor">A readable tensor of the context.</param>
    /// <param name="outputData">The buffer source that receives the content: it is at least as large as the tensor.</param>
    /// <returns>A task that completes when the content is copied.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-readtensor-tensor-outputdata"/>
    [IdlMember("readTensor", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-readtensor-tensor-outputdata")]
    public Task ReadTensor(MLTensor tensor, object outputData)
    {
        ArgumentNullException.ThrowIfNull(tensor);
        if (ValidateRead(tensor) is { } error)
            return Task.FromException(error);

        if (WebNNBuffers.GetBytes(outputData).Length < tensor.Data.Length)
            return Task.FromException(new TypeErrorException("The buffer is smaller than the tensor"));

        var content = tensor.Data.ToArray();
        var result = new TaskCompletionSource();
        QueueRead(tensor, () =>
        {
            var destination = WebNNBuffers.GetWritableBytes(outputData);
            if (destination.Length < content.Length)
            {
                result.TrySetException(new TypeErrorException("The buffer is detached or smaller than the tensor"));
                return;
            }

            content.CopyTo(destination.Span);
            result.TrySetResult();
        }, result.TrySetException);
        return result.Task;
    }

    /// <summary>
    /// Computes a graph (https://webmachinelearning.github.io/webnn/#dom-mlcontext-dispatch): the content of the input tensors
    /// is read, and the outputs are written to the output tensors.
    /// </summary>
    /// <param name="graph">A graph built for the context.</param>
    /// <param name="inputs">The tensor of each input of the graph, by name.</param>
    /// <param name="outputs">The tensor of each output of the graph, by name.</param>
    /// <exception cref="TypeErrorException">The tensors do not match the inputs and the outputs of the graph.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the context is lost or the graph is destroyed.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontext-dispatch"/>
    [IdlMember("dispatch", "https://webmachinelearning.github.io/webnn/#dom-mlcontext-dispatch")]
    public void Dispatch(MLGraph graph, IEnumerable<KeyValuePair<string, MLTensor>> inputs, IEnumerable<KeyValuePair<string, MLTensor>> outputs)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(outputs);
        if (IsLost)
            throw CreateLostError();

        if (graph.Context != this)
            throw new TypeErrorException("The graph is not a graph of the context");

        if (graph.IsDestroyed)
            throw new DomException("The graph is destroyed", "InvalidStateError");

        var inputList = inputs.ToList();
        var outputList = outputs.ToList();
        var allTensors = new HashSet<MLTensor>();
        var inputTensors = new Dictionary<string, MLTensor>(StringComparer.Ordinal);
        if (inputList.Count != graph.Inputs.Count)
            throw new TypeErrorException("The number of inputs does not match the inputs of the graph");

        foreach (var (name, tensor) in inputList)
        {
            if (!graph.Inputs.TryGetValue(name, out var operand))
                throw new TypeErrorException($"The graph has no input named '{name}'");

            ValidateDispatchTensor(tensor, operand, name, allTensors);
            inputTensors[name] = tensor;
        }

        if (outputList.Count != graph.Outputs.Count)
            throw new TypeErrorException("The number of outputs does not match the outputs of the graph");

        var outputTensors = new List<(MLOperand Operand, MLTensor Tensor)>();
        foreach (var (name, tensor) in outputList)
        {
            var index = -1;
            for (var i = 0; i < graph.Outputs.Count; i++)
            {
                if (graph.Outputs[i].Key == name)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
                throw new TypeErrorException($"The graph has no output named '{name}'");

            var operand = graph.Outputs[index].Value;
            ValidateDispatchTensor(tensor, operand, name, allTensors);
            outputTensors.Add((operand, tensor));
        }

        // The graph is computed now: the timeline of the context is the order of the calls
        var values = WebNNEvaluator.Evaluate(graph, name => WebNNTensorData.FromBytes(inputTensors[name].DataType, inputTensors[name].InternalShape, inputTensors[name].Data), outputTensors.ConvertAll(o => o.Operand));
        for (var i = 0; i < outputTensors.Count; i++)
        {
            values[i].WriteBytes(outputTensors[i].Tensor.Data);
        }
    }

    internal void RejectPendingReads(MLTensor tensor)
    {
        for (var i = _pendingReads.Count - 1; i >= 0; i--)
        {
            if (_pendingReads[i].Tensor == tensor)
            {
                var read = _pendingReads[i];
                _pendingReads.RemoveAt(i);
                read.Fail(new DomException("The tensor is destroyed", "InvalidStateError"));
            }
        }
    }

    internal static DomException CreateLostError() => new("The context is lost", "InvalidStateError");

    private void ValidateDispatchTensor(MLTensor tensor, MLOperand operand, string name, HashSet<MLTensor> allTensors)
    {
        if (tensor.Context != this)
            throw new TypeErrorException($"The tensor '{name}' is not a tensor of the context");

        if (tensor.IsDestroyed)
            throw new TypeErrorException($"The tensor '{name}' is destroyed");

        if (tensor.Constant)
            throw new TypeErrorException($"The tensor '{name}' is a constant tensor");

        if (!tensor.HasDescriptor(operand.DataType, operand.InternalShape))
            throw new TypeErrorException($"The data type or the shape of the tensor '{name}' does not match the graph");

        if (!allTensors.Add(tensor))
            throw new TypeErrorException($"The tensor '{name}' is used more than once");
    }

    private Exception? ValidateRead(MLTensor tensor)
    {
        if (IsLost)
            return CreateLostError();

        if (tensor.Context != this)
            return new TypeErrorException("The tensor is not a tensor of the context");

        if (tensor.IsDestroyed)
            return new DomException("The tensor is destroyed", "InvalidStateError");

        if (!tensor.Readable)
            return new TypeErrorException("The tensor is not readable");

        return null;
    }

    /// <summary>Completes a read in a task of the event loop, unless the tensor is destroyed or the context is lost before.</summary>
    private void QueueRead(MLTensor tensor, Action complete, Func<Exception, bool> fail)
    {
        var read = new PendingRead(tensor, exception => fail(exception));
        _pendingReads.Add(read);
        _global.QueueGlobalTask(() =>
        {
            if (_pendingReads.Remove(read))
            {
                complete();
            }
        });
    }

    private sealed class PendingRead(MLTensor tensor, Action<Exception> fail)
    {
        public MLTensor Tensor { get; } = tensor;

        public Action<Exception> Fail { get; } = fail;
    }

    private Task<T> Resolve<T>(T value)
    {
        var completion = new TaskCompletionSource<T>();
        _global.QueueGlobalTask(() =>
        {
            if (IsLost)
            {
                completion.TrySetException(CreateLostError());
            }
            else
            {
                completion.TrySetResult(value);
            }
        });
        return completion.Task;
    }
}

/// <summary>The buffer sources given to the contexts and the graph builders.</summary>
internal static class WebNNBuffers
{
    /// <summary>Returns the bytes of a buffer source (empty when its buffer is detached).</summary>
    /// <exception cref="TypeErrorException">The value is not a buffer source.</exception>
    public static ReadOnlyMemory<byte> GetBytes(object? data) => GetWritableBytes(data);

    public static Memory<byte> GetWritableBytes(object? data) => data switch
    {
        JsBufferSource source => source.CurrentBytes,
        byte[] array => array,
        Memory<byte> memory => memory,
        ArraySegment<byte> segment => segment,
        _ => throw new TypeErrorException("The data is not a buffer source"),
    };

    /// <summary>Returns the kind of the JavaScript object of a buffer source, or null for the bytes of .NET code.</summary>
    public static JsBufferKind? GetKind(object? data) => data is JsBufferSource source ? source.Kind : null;
}
