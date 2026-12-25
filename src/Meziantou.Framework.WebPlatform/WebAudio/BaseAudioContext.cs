using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.WebAudio.Decoding;
using Meziantou.Framework.WebPlatform.WebAudio.Rendering;
using Meziantou.Framework.WebPlatform.WebCodecs;
using AudioDecoder = Meziantou.Framework.WebPlatform.WebAudio.Decoding.AudioDecoder;

namespace Meziantou.Framework.WebPlatform.WebAudio;

/// <summary>The callback of a successful <see cref="BaseAudioContext.DecodeAudioDataArray"/> (https://webaudio.github.io/web-audio-api/#callbackdef-decodesuccesscallback).</summary>
/// <param name="decodedData">The decoded audio.</param>
/// <seealso href="https://webaudio.github.io/web-audio-api/#callbackdef-decodesuccesscallback"/>
[IdlInterface("DecodeSuccessCallback", "https://webaudio.github.io/web-audio-api/#callbackdef-decodesuccesscallback")]
public delegate void DecodeSuccessCallback(AudioBuffer decodedData);

/// <summary>The callback of a failed <see cref="BaseAudioContext.DecodeAudioDataArray"/> (https://webaudio.github.io/web-audio-api/#callbackdef-decodeerrorcallback).</summary>
/// <param name="error">The error.</param>
/// <seealso href="https://webaudio.github.io/web-audio-api/#callbackdef-decodeerrorcallback"/>
[IdlInterface("DecodeErrorCallback", "https://webaudio.github.io/web-audio-api/#callbackdef-decodeerrorcallback")]
public delegate void DecodeErrorCallback(DomException error);

/// <summary>
/// The base of the audio contexts (https://webaudio.github.io/web-audio-api/#BaseAudioContext): a graph of
/// <see cref="AudioNode"/> objects rendered in blocks of sample frames (render quanta) to its
/// <see cref="Destination"/>, with a time that starts at 0 and advances as the graph is rendered.
/// </summary>
/// <remarks>
/// The graph is rendered on the thread of the event loop of the window of the context, never concurrently with its
/// scripts. A context created by .NET code without window renders when its methods are called.
/// </remarks>
/// <seealso href="https://webaudio.github.io/web-audio-api/#BaseAudioContext"/>
[IdlInterface("BaseAudioContext", "https://webaudio.github.io/web-audio-api/#BaseAudioContext")]
public abstract class BaseAudioContext : EventTarget
{
    /// <summary>The default render quantum size (https://webaudio.github.io/web-audio-api/#render-quantum-size).</summary>
    internal const int DefaultRenderQuantumSize = 128;

    // The number of render quanta between two searches of the nodes that no longer need to be rendered
    private const int IdleNodesCheckInterval = 64;

    // The nodes that can have an effect on the rendering: the ones that have connections or that must be processed, without the
    // suspended ones. They are in the order of their creation, or sorted by the next update of the rendering order.
    private readonly List<AudioNode> _nodes = [];
    private bool _nodesNeedSort;

    // The samples that the rendering of the nodes allocates when they have this number of channels, or null when they must be
    // counted (see EnsureCanAllocateRenderingBuffers)
    private long? _estimatedSamples;
    private int _estimatedChannels;
    private readonly Stack<AudioNode> _propagatedNodes = [];
    private long _nextNodeIndex;
    private long _nextConnectionIndex;
    private int _quantaUntilIdleNodesCheck = IdleNodesCheckInterval;

    // The panners compute the values of the parameters of the listener. The context does it for the suspended ones, and for the
    // ones that have no connection when a node is connected to the listener.
    private int _suspendedPannerCount;
    private bool _hasPanner;
    private bool _graphChanged = true;

    // The total delay, in seconds, beyond which the delay lines of a graph use much more memory than its other objects: they are
    // counted whatever the render quantum. A graph with a few common delays is not counted.
    private const double MaxUncountedDelayTime = 10;

    // The sum of the maximum delays of the nodes added to the nodes to render (it does not decrease when a node is removed)
    private double _delayTime;
    private AudioNode[] _order = [];
    private AudioNode[] _splitNodes = [];
    private AudioContextState _state = AudioContextState.Suspended;
    private AudioWorklet? _audioWorklet;

    // The time after which a task that decodes a file lets the other tasks run
    private static readonly TimeSpan DecodingSliceDuration = TimeSpan.FromMilliseconds(50);
    private readonly Queue<Decoding> _decodings = new();

    private protected BaseAudioContext(float sampleRate, int renderQuantumSize, uint destinationChannelCount, uint maxChannelCount, bool isOffline)
    {
        Window = GlobalScope.Current as Window;
        SampleRate = sampleRate;
        RenderQuantumSizeInternal = renderQuantumSize;
        Destination = new AudioDestinationNode(this, destinationChannelCount, maxChannelCount, isOffline);
        Listener = new AudioListener(this);
        AddToRendering(Destination);
    }

    /// <summary>The window of the context (the relevant global object), or null for a context created by .NET code.</summary>
    internal Window? Window { get; }

    /// <summary>The number of sample frames of a render quantum.</summary>
    internal int RenderQuantumSizeInternal { get; }

    /// <summary>The number of sample frames rendered so far.</summary>
    internal long CurrentFrame { get; private protected set; }

    /// <summary>Gets the node to which the audio of the graph is rendered.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-destination"/>
    [IdlMember("destination", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-destination")]
    public AudioDestinationNode Destination { get; }

    /// <summary>Gets the sample rate of the context in Hz.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-samplerate"/>
    [IdlMember("sampleRate", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-samplerate")]
    public float SampleRate { get; }

    /// <summary>Gets the time of the context in seconds: the time of the next sample frame to render.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-currenttime"/>
    [IdlMember("currentTime", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-currenttime")]
    public double CurrentTime => CurrentFrame / (double)SampleRate;

    /// <summary>Gets the listener of the spatialization of the <see cref="PannerNode"/> objects.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-listener"/>
    [IdlMember("listener", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-listener")]
    public AudioListener Listener { get; }

    /// <summary>Gets the state of the context.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-state"/>
    [IdlMember("state", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-state")]
    public AudioContextState State => _state;

    /// <summary>Gets the number of sample frames of a render quantum.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-renderquantumsize"/>
    [IdlMember("renderQuantumSize", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-renderquantumsize")]
    public uint RenderQuantumSize => (uint)RenderQuantumSizeInternal;

    /// <summary>Gets the worklet of the <see cref="AudioWorkletProcessor"/> classes of the context.</summary>
    /// <exception cref="InvalidOperationException">The context was created by .NET code without window: there is no script engine.</exception>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-audioworklet"/>
    [IdlMember("audioWorklet", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-audioworklet")]
    public AudioWorklet AudioWorklet => _audioWorklet ??= new AudioWorklet(this, Window?.Document ?? throw new InvalidOperationException("The audio worklet of a context needs the document of a window"));

    /// <summary>The node name to parameter descriptor map (https://webaudio.github.io/web-audio-api/#node-name-to-parameter-descriptor-map).</summary>
    internal Dictionary<string, IReadOnlyList<AudioParamDescriptor>> ProcessorParameterDescriptors { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the event handler of the <c>statechange</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-onstatechange"/>
    [IdlMember("onstatechange", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-onstatechange")]
    public Action<Event>? OnStateChange
    {
        get => GetEventHandler("statechange");
        set => SetEventHandler("statechange", value);
    }

    internal override GlobalScope? RelevantGlobal => Window ?? base.RelevantGlobal;

    /// <summary>Whether the document of the window of the context is fully active (always true without window).</summary>
    internal bool IsDocumentFullyActive => Window is not { } window || window.Document.IsFullyActive;

    /// <summary>Creates a node that provides the time-domain and frequency-domain data of its input.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createanalyser"/>
    [IdlMember("createAnalyser", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createanalyser")]
    public AnalyserNode CreateAnalyser() => new(this);

    /// <summary>Creates a second-order filter.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createbiquadfilter"/>
    [IdlMember("createBiquadFilter", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createbiquadfilter")]
    public BiquadFilterNode CreateBiquadFilter() => new(this);

    /// <summary>Creates a buffer of silence.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createbuffer"/>
    [IdlMember("createBuffer", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createbuffer")]
    public AudioBuffer CreateBuffer(uint numberOfChannels, uint length, float sampleRate) => new(numberOfChannels, length, sampleRate);

    /// <summary>Creates a node that plays an <see cref="AudioBuffer"/>.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createbuffersource"/>
    [IdlMember("createBufferSource", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createbuffersource")]
    public AudioBufferSourceNode CreateBufferSource() => new(this);

    /// <summary>Creates a node that combines its inputs into the channels of its output.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createchannelmerger"/>
    [IdlMember("createChannelMerger", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createchannelmerger")]
    public ChannelMergerNode CreateChannelMerger(uint numberOfInputs = 6) => new(this, new ChannelMergerOptions { NumberOfInputs = numberOfInputs });

    /// <summary>Creates a node whose outputs are the channels of its input.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createchannelsplitter"/>
    [IdlMember("createChannelSplitter", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createchannelsplitter")]
    public ChannelSplitterNode CreateChannelSplitter(uint numberOfOutputs = 6) => new(this, new ChannelSplitterOptions { NumberOfOutputs = numberOfOutputs });

    /// <summary>Creates a node that outputs a constant value.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createconstantsource"/>
    [IdlMember("createConstantSource", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createconstantsource")]
    public ConstantSourceNode CreateConstantSource() => new(this);

    /// <summary>Creates a node that convolves its input with an impulse response.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createconvolver"/>
    [IdlMember("createConvolver", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createconvolver")]
    public ConvolverNode CreateConvolver() => new(this);

    /// <summary>Creates a node that delays its input.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createdelay"/>
    [IdlMember("createDelay", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createdelay")]
    public DelayNode CreateDelay(double maxDelayTime = 1) => new(this, new DelayOptions { MaxDelayTime = maxDelayTime });

    /// <summary>Creates a dynamics compressor.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createdynamicscompressor"/>
    [IdlMember("createDynamicsCompressor", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createdynamicscompressor")]
    public DynamicsCompressorNode CreateDynamicsCompressor() => new(this);

    /// <summary>Creates a node that multiplies its input by a gain.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-creategain"/>
    [IdlMember("createGain", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-creategain")]
    public GainNode CreateGain() => new(this);

    /// <summary>Creates a general infinite impulse response filter.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createiirfilter"/>
    [IdlMember("createIIRFilter", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createiirfilter")]
    public IIRFilterNode CreateIIRFilter(IReadOnlyList<double> feedforward, IReadOnlyList<double> feedback) => new(this, new IIRFilterOptions { Feedforward = feedforward, Feedback = feedback });

    /// <summary>Creates a source of a periodic waveform.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createoscillator"/>
    [IdlMember("createOscillator", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createoscillator")]
    public OscillatorNode CreateOscillator() => new(this);

    /// <summary>Creates a node that spatializes its input relative to the listener.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createpanner"/>
    [IdlMember("createPanner", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createpanner")]
    public PannerNode CreatePanner() => new(this);

    /// <summary>Creates a periodic waveform from the coefficients of its Fourier series.</summary>
    /// <exception cref="DomException">The arrays have different lengths, or a length less than 2 (an <c>IndexSizeError</c>).</exception>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createperiodicwave"/>
    [IdlMember("createPeriodicWave", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createperiodicwave")]
    public PeriodicWave CreatePeriodicWave(IReadOnlyList<float> real, IReadOnlyList<float> imag, PeriodicWaveConstraints? constraints = null)
    {
        ArgumentNullException.ThrowIfNull(real);
        ArgumentNullException.ThrowIfNull(imag);
        if (real.Count != imag.Count)
            throw new DomException($"The real ({real.Count}) and imaginary ({imag.Count}) coefficients have different lengths", "IndexSizeError");

        return new PeriodicWave(this, new PeriodicWaveOptions { Real = real, Imag = imag, DisableNormalization = constraints?.DisableNormalization ?? false });
    }

    /// <summary>Creates a node that processes its input with the <c>audioprocess</c> events (deprecated).</summary>
    /// <param name="bufferSize">The number of frames of the buffers of the events (a power of two from 256 to 16384), or 0 to let the implementation choose.</param>
    /// <param name="numberOfInputChannels">The number of channels of the input.</param>
    /// <param name="numberOfOutputChannels">The number of channels of the output.</param>
    /// <exception cref="DomException">An argument is out of its range (an <c>IndexSizeError</c>), or the buffer size is not a multiple of the render quantum size (a <c>NotSupportedError</c>).</exception>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createscriptprocessor"/>
    [IdlMember("createScriptProcessor", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createscriptprocessor")]
    public ScriptProcessorNode CreateScriptProcessor(uint bufferSize = 0, uint numberOfInputChannels = 2, uint numberOfOutputChannels = 2)
    {
        var size = ScriptProcessorNode.ValidateArguments(this, bufferSize, numberOfInputChannels, numberOfOutputChannels);
        return new ScriptProcessorNode(this, size, (int)numberOfInputChannels, (int)numberOfOutputChannels);
    }

    /// <summary>Creates a node that pans its input in a stereo image.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createstereopanner"/>
    [IdlMember("createStereoPanner", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createstereopanner")]
    public StereoPannerNode CreateStereoPanner() => new(this);

    /// <summary>Creates a node that applies a distortion curve to its input.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createwaveshaper"/>
    [IdlMember("createWaveShaper", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-createwaveshaper")]
    public WaveShaperNode CreateWaveShaper() => new(this);

    /// <summary>Decodes an audio file (WAV, FLAC, or a format of <see cref="BrowsingContextOptions.MediaCodecs"/>) for the scripts, and detaches its <c>ArrayBuffer</c>: use <see cref="DecodeAudioData(ReadOnlyMemory{byte})"/> in .NET code.</summary>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-decodeaudiodata"/>
    [IdlMember("decodeAudioData", "https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-decodeaudiodata")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Task<AudioBuffer> DecodeAudioDataArray(object audioData, DecodeSuccessCallback? successCallback = null, DecodeErrorCallback? errorCallback = null)
    {
        // 1. The document must be fully active
        if (!IsDocumentFullyActive)
            return Task.FromException<AudioBuffer>(new DomException("The document is not fully active", "InvalidStateError"));

        // 3. The data is detached, so that the scripts cannot modify it during the decoding; 4. a detached buffer is a DataCloneError
        if (audioData is not JsBufferSource source || source.IsDetached)
            return RejectDecoding(new DomException("The ArrayBuffer is detached", "DataCloneError"), errorCallback);

        var data = source.Bytes.ToArray();
        if (source.Value is not null && !source.TryDetach())
            return RejectDecoding(new DomException("The ArrayBuffer cannot be detached", "DataCloneError"), errorCallback);

        return Decode(data, successCallback, errorCallback);
    }

    /// <summary>
    /// Decodes an audio file to an <see cref="AudioBuffer"/> at the sample rate of the context: WAV (integer PCM of 8 to 32
    /// bits, floats, A-law and µ-law) or FLAC; and, when the browsing context has codecs
    /// (<see cref="BrowsingContextOptions.MediaCodecs"/>), the files whose container the library demuxes (MP3, ADTS, MP4,
    /// WebM, Ogg) and whose codec the codecs decode.
    /// </summary>
    /// <returns>A task completed with the buffer, or failed with a <see cref="DomException"/>: an <c>EncodingError</c> when the file cannot be decoded, an <c>InvalidStateError</c> when the document is not fully active.</returns>
    /// <seealso href="https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-decodeaudiodata"/>
    [NotInIdl("The decoding for the .NET code: the decodeAudioData operation is DecodeAudioDataArray")]
    public Task<AudioBuffer> DecodeAudioData(ReadOnlyMemory<byte> audioData)
    {
        if (!IsDocumentFullyActive)
            return Task.FromException<AudioBuffer>(new DomException("The document is not fully active", "InvalidStateError"));

        return Decode(audioData, successCallback: null, errorCallback: null);
    }

    private Task<AudioBuffer> RejectDecoding(DomException error, DecodeErrorCallback? errorCallback)
    {
        if (errorCallback is not null)
        {
            QueueMediaElementTask(() => InvokeCallback(() => errorCallback(error)));
        }

        return Task.FromException<AudioBuffer>(error);
    }

    /// <summary>
    /// The decoding operation (https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-decodeaudiodata), run in media
    /// element tasks of the event loop: the other tasks run between two parts of the decoding of a long file. The files are
    /// decoded one after the other, in the order of the calls.
    /// </summary>
    private Task<AudioBuffer> Decode(ReadOnlyMemory<byte> data, DecodeSuccessCallback? successCallback, DecodeErrorCallback? errorCallback)
    {
#pragma warning disable CA2000 // The decoding is disposed when it ends (see RunDecoding), or when the document is destroyed
        var decoding = new Decoding(this, data, successCallback, errorCallback);
#pragma warning restore CA2000
        _decodings.Enqueue(decoding);
        QueueMediaElementTask(RunDecoding);
        return decoding.Completion.Task;
    }

    /// <summary>A task of the decodings: decodes the first file, for a limited time.</summary>
    private void RunDecoding()
    {
#pragma warning disable CA2000 // The decoding stays in the queue, and is not disposed, when it is paused
        if (!_decodings.TryPeek(out var decoding))
#pragma warning restore CA2000
            return;

        AudioBuffer? buffer = null;
        DomException? error = null;
        var isPaused = false;
        try
        {
            var startTimestamp = Stopwatch.GetTimestamp();
            DecodedAudio? decoded;
            while (!decoding.TryGetResult(out decoded))
            {
                if (Window is not null && Stopwatch.GetElapsedTime(startTimestamp) >= DecodingSliceDuration)
                {
                    isPaused = true;
                    QueueMediaElementTask(RunDecoding);
                    return;
                }
            }

            buffer = new AudioBuffer(decoded.Channels, decoded.SampleRate);
        }
        catch (Exception ex) when (ex is InvalidDataException or OutOfMemoryException)
        {
            error = new DomException($"The audio data cannot be decoded: {ex.Message}", "EncodingError");
        }
        finally
        {
            if (!isPaused)
            {
                _decodings.Dequeue();
                decoding.Dispose();
            }
        }

        if (buffer is not null)
        {
            decoding.Completion.SetResult(buffer);
            if (decoding.SuccessCallback is { } successCallback)
            {
                InvokeCallback(() => successCallback(buffer));
            }
        }
        else if (error is not null)
        {
            decoding.Completion.SetException(error);
            if (decoding.ErrorCallback is { } errorCallback)
            {
                InvokeCallback(() => errorCallback(error));
            }
        }
    }

    /// <summary>A file being decoded. It owns the codec that decodes it, which is also disposed when the document is destroyed before the end.</summary>
    private sealed class Decoding : IMediaCodecOwner, IDisposable
    {
        private readonly IEnumerator<DecodedAudio?> _steps;

        public Decoding(BaseAudioContext context, ReadOnlyMemory<byte> data, DecodeSuccessCallback? successCallback, DecodeErrorCallback? errorCallback)
        {
            var global = context.RelevantGlobal;
            _steps = AudioDecoder.DecodeInSteps(
                data,
                context.SampleRate,
                global?.Options.MediaCodecs,
                global?.Options.MaxDecodedAudioSize ?? AudioDecoder.DefaultMaxDecodedSize,
                global is null ? null : (global.MediaCodecs, this)).GetEnumerator();
            SuccessCallback = successCallback;
            ErrorCallback = errorCallback;
        }

        public TaskCompletionSource<AudioBuffer> Completion { get; } = new();

        public DecodeSuccessCallback? SuccessCallback { get; }

        public DecodeErrorCallback? ErrorCallback { get; }

        /// <summary>Runs a step of the decoding. Returns whether it was the last one.</summary>
        /// <exception cref="InvalidDataException">The file cannot be decoded.</exception>
        public bool TryGetResult([NotNullWhen(true)] out DecodedAudio? result)
        {
            result = _steps.MoveNext() ? _steps.Current : throw new InvalidDataException("The decoding was interrupted");
            return result is not null;
        }

        public void Dispose() => _steps.Dispose();

        void IMediaCodecOwner.OnGlobalDestroyed() => Dispose();
    }

    /// <summary>Invokes a callback of the scripts, and reports its exceptions.</summary>
    private void InvokeCallback(Action callback)
    {
        try
        {
            callback();
        }
#pragma warning disable CA1031 // The exceptions of the callbacks are reported
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (RelevantGlobal is { } global)
            {
                Scripting.ScriptErrors.Report(ex, global);
            }
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // State
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Sets the state of the context and queues a task that fires <c>statechange</c>
    /// (https://webaudio.github.io/web-audio-api/#dom-baseaudiocontext-onstatechange).
    /// </summary>
    private protected void SetState(AudioContextState state)
    {
        if (_state == state)
            return;

        _state = state;
        QueueMediaElementTask(() => FireEvent(new Event("statechange")));
    }

    /// <summary>Sets the state without firing <c>statechange</c> (e.g. from a task that fires it itself).</summary>
    private protected void SetStateSilently(AudioContextState state) => _state = state;

    /// <summary>Queues a media element task (https://html.spec.whatwg.org/multipage/media.html#queue-a-media-element-task) on the event loop of the window, or runs it at once without window.</summary>
    internal void QueueMediaElementTask(Action task)
    {
        if (Window is { } window)
        {
            window.QueueGlobalTask(task);
        }
        else
        {
            task();
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Rendering
    // ----------------------------------------------------------------------------------------------------------------

    internal long GetNextNodeIndex() => _nextNodeIndex++;

    internal long GetNextConnectionIndex() => _nextConnectionIndex++;

    /// <summary>Called when a panner is created: the parameters of the listener have an effect.</summary>
    internal void OnPannerCreated() => _hasPanner = true;

    /// <summary>Whether a node is connected to a parameter of the listener. All the panners read this node.</summary>
    internal bool IsListenerConnected => Listener.Parameters.Any(parameter => parameter.Inputs.Count > 0);

    /// <summary>The number of nodes that the context references to render them.</summary>
    internal int RenderedNodeCount => _nodes.Count;

    /// <summary>Adds a node to the nodes to render, before it is connected or started. The nodes that read a suspended node are added too.</summary>
    internal void AddToRendering(AudioNode node)
    {
        if (node.IsInRendering)
            return;

        var nodes = new Stack<AudioNode>();
        nodes.Push(node);
        while (nodes.TryPop(out var current))
        {
            if (current.IsInRendering)
                continue;

            current.IsInRendering = true;
            _nodesNeedSort |= _nodes.Count > 0 && _nodes[^1].CreationIndex > current.CreationIndex;
            _nodes.Add(current);
            _delayTime += current is DelayNode delayNode ? delayNode.MaxDelayTime : 0;
            if (_estimatedSamples is { } samples)
            {
                _estimatedSamples = current.MaxIntrinsicOutputChannels > _estimatedChannels ? null : samples + EstimateSamples(current);
            }

            if (current.IsSuspended)
            {
                _suspendedPannerCount -= current is PannerNode ? 1 : 0;
                current.RestoreConnections(nodes);
            }

            if (_estimatedSamples is not null)
            {
                UpdateChannels(current);
            }
        }

        _graphChanged = true;
    }

    /// <summary>Throws when the memory limit of the running script does not allow an allocation of samples.</summary>
    internal static void EnsureCanAllocateSamples(long count)
    {
        // The engine checks the small allocations by itself
        const int MinimumCount = 16384;
        if (count >= MinimumCount)
        {
            Scripting.RunningScript.EnsureCanAllocate(count * sizeof(float));
        }
    }

    /// <summary>
    /// Throws when the memory limit of the running script does not allow the rendering of the graph: the nodes allocate a part
    /// of their buffers when they process their first render quantum, outside of the script. It is called before the steps of
    /// the script that make the rendering use more buffers: the rendering must not allocate them when the script is stopped.
    /// </summary>
    /// <param name="node">The node that the script connects or starts, which is already added to the rendering.</param>
    /// <param name="otherNode">The other node of the connection.</param>
    /// <param name="connectsInput">Whether the script connects <paramref name="node"/> to an input of <paramref name="otherNode"/>, else to one of its parameters.</param>
    internal void EnsureCanAllocateRenderingBuffers(AudioNode? node = null, AudioNode? otherNode = null, bool connectsInput = false)
    {
        // The buffers of a render quantum of the default size are not larger than the other objects of a node, except the long
        // delay lines
        if (RenderQuantumSizeInternal <= DefaultRenderQuantumSize && _delayTime <= MaxUncountedDelayTime)
            return;

        // The nodes and the channels added since the last estimate are already counted: a script that connects many nodes does not
        // read all of them each time. The estimate does not decrease when nodes are disconnected: it is computed again before the
        // script is stopped.
        if (_estimatedSamples is not null)
        {
            AddNewConnection();
            if (Scripting.RunningScript.CanAllocate(_estimatedSamples.GetValueOrDefault() * sizeof(float)))
                return;
        }

        RemoveUnusedNodes(node, otherNode);
        EstimateSamples();
        AddNewConnection();
        EnsureCanAllocateSamples(_estimatedSamples.GetValueOrDefault());

        void AddNewConnection()
        {
            if (connectsInput)
            {
                RaiseInputChannels(otherNode!, otherNode!.ComputeNumberOfChannels(node!.EstimatedOutputChannels));
            }
        }
    }

    /// <summary>
    /// Counts the samples of all the nodes to render. The delay lines are the largest buffers, and most of them do not have the
    /// largest number of channels of the graph: they are counted with the channels of the nodes that can reach their input.
    /// </summary>
    private void EstimateSamples()
    {
        _estimatedChannels = 1;
        foreach (var current in _nodes)
        {
            _estimatedChannels = Math.Max(_estimatedChannels, current.MaxIntrinsicOutputChannels);
            current.EstimatedInputChannels = current.MinInputChannels;
        }

        var samples = 0L;
        foreach (var current in _nodes)
        {
            samples += EstimateSamples(current);
        }

        _estimatedSamples = samples;
        foreach (var current in _nodes)
        {
            PropagateOutputChannels(current);
        }
    }

    private long EstimateSamples(AudioNode node) => node.EstimateRenderingSamples(_estimatedChannels) + (node.EstimatedInputChannels * (long)node.DelayLineLength);

    /// <summary>Updates the estimate when an input of a node may have more channels, and the nodes that its outputs reach.</summary>
    private void RaiseInputChannels(AudioNode node, int channels)
    {
        if (RaiseInputChannelsCore(node, channels) && node.PassesInputChannels)
        {
            PropagateOutputChannels(node);
        }
    }

    private bool RaiseInputChannelsCore(AudioNode node, int channels)
    {
        if (channels <= node.EstimatedInputChannels)
            return false;

        if (node.IsInRendering)
        {
            _estimatedSamples += (channels - node.EstimatedInputChannels) * (long)node.DelayLineLength;
        }

        node.EstimatedInputChannels = channels;
        return true;
    }

    /// <summary>
    /// Updates the estimate of the nodes that the outputs of a node reach. The number of channels of a node only increases: a node is
    /// visited again at most once for each number of channels.
    /// </summary>
    private void PropagateOutputChannels(AudioNode node)
    {
        var nodes = _propagatedNodes;
        nodes.Push(node);
        while (nodes.TryPop(out var current))
        {
            var channels = current.EstimatedOutputChannels;
            foreach (var reader in current.OutputNodes)
            {
                if (RaiseInputChannelsCore(reader, reader.ComputeNumberOfChannels(channels)) && reader.PassesInputChannels)
                {
                    nodes.Push(reader);
                }
            }
        }
    }

    /// <summary>Updates the estimate after a node was added to the nodes to render, or after its number of channels changed.</summary>
    private void UpdateChannels(AudioNode node)
    {
        var channels = 1;
        foreach (var input in node.InputNodes)
        {
            channels = Math.Max(channels, input.EstimatedOutputChannels);
        }

        RaiseInputChannelsCore(node, Math.Max(node.MinInputChannels, node.ComputeNumberOfChannels(channels)));
        PropagateOutputChannels(node);
    }

    /// <summary>
    /// Checks the memory limit of the running script after the number of channels of a node changed (see
    /// <see cref="EnsureCanAllocateRenderingBuffers"/>): the caller restores the number of channels when it throws.
    /// </summary>
    internal void OnChannelsChanged(AudioNode node)
    {
        if (!node.IsInRendering)
            return;

        if (node.MaxIntrinsicOutputChannels > _estimatedChannels)
        {
            _estimatedSamples = null;
        }
        else if (_estimatedSamples is not null)
        {
            UpdateChannels(node);
        }

        EnsureCanAllocateRenderingBuffers(node);
    }

    /// <summary>Removes the nodes without connections, which output silence, except those that must run (e.g. a started source).</summary>
    private void RemoveUnusedNodes(AudioNode? keptNode = null, AudioNode? otherKeptNode = null)
    {
        _nodes.RemoveAll(node =>
        {
            node.IsInRendering = node == Destination || node == keptNode || node == otherKeptNode || node.HasConnections || node.RequiresProcessing;
            return !node.IsInRendering;
        });
    }

    /// <summary>Called when a connection is added or removed, or when a node starts or stops requiring the rendering.</summary>
    internal void OnGraphChanged() => _graphChanged = true;

    /// <summary>
    /// Renders a render quantum of the graph (https://webaudio.github.io/web-audio-api/#rendering-loop): the nodes are
    /// processed in dependency order, and the time of the context advances. Returns the output of the destination.
    /// </summary>
    internal AudioBus RenderQuantum()
    {
        if (_graphChanged)
        {
            UpdateOrder();
        }
        else if (--_quantaUntilIdleNodesCheck <= 0)
        {
            SuspendIdleNodes();
        }

        var startFrame = CurrentFrame;
        var length = RenderQuantumSizeInternal;

        // The calls of the processors of the audio worklet perform a microtask checkpoint after the render quantum
        var worklet = _audioWorklet?.GlobalScope is { IsTerminated: false } scope && scope.ProcessorConstructors.Count > 0 ? scope : null;
        var processorClass = worklet?.ProcessorConstructors.Values.First();
        processorClass?.EnterRenderQuantum();
        try
        {
            foreach (var node in _order)
            {
                node.RenderQuantum(startFrame, length);
            }

            foreach (var node in _splitNodes)
            {
                node.RenderCycleInput(startFrame, length);
            }
        }
        finally
        {
            processorClass?.ExitRenderQuantum(worklet!);
        }

        if (_suspendedPannerCount > 0 || (_hasPanner && IsListenerConnected))
        {
            foreach (var parameter in Listener.Parameters)
            {
                parameter.Compute(startFrame);
            }
        }

        CurrentFrame = startFrame + length;
        foreach (var node in _order)
        {
            if (node is AudioScheduledSourceNode source)
            {
                source.CheckEnded(CurrentFrame);
            }
        }

        OnQuantumRendered();
        return Destination.GetOutputBus(0);
    }

    /// <summary>
    /// The unloading document cleanup steps (https://webaudio.github.io/web-audio-api/#unloading-a-document): the
    /// <c>AudioContext</c> and <c>OfflineAudioContext</c> objects of the document are closed, without <c>statechange</c> event.
    /// </summary>
    internal virtual void OnDocumentDestroyed() => SetStateSilently(AudioContextState.Closed);

    /// <summary>Called when a source node is started (an <c>AudioContext</c> that is allowed to start then starts rendering).</summary>
    internal virtual void OnSourceStarted()
    {
    }

    /// <summary>Called after each render quantum (e.g. to fire the ended events of the sources).</summary>
    private protected virtual void OnQuantumRendered()
    {
    }

    private void UpdateOrder()
    {
        _graphChanged = false;

        RemoveUnusedNodes();
        if (_nodesNeedSort)
        {
            _nodesNeedSort = false;
            _nodes.Sort(static (left, right) => left.CreationIndex.CompareTo(right.CreationIndex));
        }

        (_order, _splitNodes) = AudioGraph.ComputeOrder(_nodes);
        SuspendIdleNodes();
    }

    /// <summary>
    /// Suspends the nodes that output silence, and whose parameters do not change, until a script changes them: the cost of the
    /// rendering and the memory of a context do not depend on the number of sounds that it played.
    /// </summary>
    private void SuspendIdleNodes()
    {
        _quantaUntilIdleNodesCheck = IdleNodesCheckInterval;

        // The nodes are after the ones they read. The nodes of a cycle are not idle.
        HashSet<AudioNode>? idleNodes = null;
        foreach (var node in _order)
        {
            if (node.IsIdle(CurrentFrame, RenderQuantumSizeInternal) && node.GetUpstreamNodes().All(upstream => idleNodes?.Contains(upstream) == true))
            {
                (idleNodes ??= []).Add(node);
            }
        }

        if (idleNodes is null)
            return;

        var changedLists = new List<AudioConnectionList>();
        foreach (var node in idleNodes)
        {
            node.Suspend(changedLists);
            node.IsInRendering = false;
            _suspendedPannerCount += node is PannerNode ? 1 : 0;
        }

        foreach (var list in changedLists)
        {
            list.RemoveSuspended();
        }

        _nodes.RemoveAll(node => !node.IsInRendering);
        _order = Array.FindAll(_order, node => node.IsInRendering);
    }
}
