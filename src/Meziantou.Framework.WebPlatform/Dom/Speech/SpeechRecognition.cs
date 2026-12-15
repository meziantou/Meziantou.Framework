using System.Collections;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The error of a speech recognition (https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionerrorcode).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionerrorcode"/>
[IdlInterface("SpeechRecognitionErrorCode", "https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionerrorcode")]
public enum SpeechRecognitionErrorCode
{
    /// <summary>No speech was detected.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-no-speech"/>
    [IdlMember("no-speech", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-no-speech")]
    NoSpeech,

    /// <summary>The recognition was aborted.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-aborted"/>
    [IdlMember("aborted", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-aborted")]
    Aborted,

    /// <summary>The audio capture failed.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-audio-capture"/>
    [IdlMember("audio-capture", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-audio-capture")]
    AudioCapture,

    /// <summary>The network communication failed.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-network"/>
    [IdlMember("network", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-network")]
    Network,

    /// <summary>The user agent does not allow any speech input.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-not-allowed"/>
    [IdlMember("not-allowed", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-not-allowed")]
    NotAllowed,

    /// <summary>The user agent does not allow the speech service, or has none.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-service-not-allowed"/>
    [IdlMember("service-not-allowed", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-service-not-allowed")]
    ServiceNotAllowed,

    /// <summary>The language is not supported.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-language-not-supported"/>
    [IdlMember("language-not-supported", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-language-not-supported")]
    LanguageNotSupported,

    /// <summary>The contextual biasing is not supported.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-phrases-not-supported"/>
    [IdlMember("phrases-not-supported", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorcode-phrases-not-supported")]
    PhrasesNotSupported,
}

/// <summary>The availability of a speech recognition (https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionavailabilitystatus).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionavailabilitystatus"/>
[IdlInterface("SpeechRecognitionAvailabilityStatus", "https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionavailabilitystatus")]
public enum SpeechRecognitionAvailabilityStatus
{
    /// <summary>The recognition of the language is not available.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-unavailable"/>
    [IdlMember("unavailable", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-unavailable")]
    Unavailable,

    /// <summary>The language pack can be downloaded.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-downloadable"/>
    [IdlMember("downloadable", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-downloadable")]
    Downloadable,

    /// <summary>The language pack is being downloaded.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-downloading"/>
    [IdlMember("downloading", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-downloading")]
    Downloading,

    /// <summary>The recognition of the language is available.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-available"/>
    [IdlMember("available", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionavailabilitystatus-available")]
    Available,
}

/// <summary>The quality of an on-device speech recognition (https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionquality).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionquality"/>
[IdlInterface("SpeechRecognitionQuality", "https://webaudio.github.io/web-speech-api/#enumdef-speechrecognitionquality")]
public enum SpeechRecognitionQuality
{
    /// <summary>The recognition of short commands.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionquality-command"/>
    [IdlMember("command", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionquality-command")]
    Command,

    /// <summary>The recognition of a continuous dictation.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionquality-dictation"/>
    [IdlMember("dictation", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionquality-dictation")]
    Dictation,

    /// <summary>The recognition of a conversation between several speakers.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionquality-conversation"/>
    [IdlMember("conversation", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionquality-conversation")]
    Conversation,
}

/// <summary>The parameters of <see cref="SpeechRecognition.Available"/> and <see cref="SpeechRecognition.Install"/> (https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitionoptions).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitionoptions"/>
[IdlInterface("SpeechRecognitionOptions", "https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitionoptions")]
public sealed class SpeechRecognitionOptions
{
    /// <summary>Gets the BCP 47 tags of the languages.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionoptions-langs"/>
    [IdlMember("langs", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionoptions-langs")]
    public required IReadOnlyList<string> Langs { get; init; }

    /// <summary>Gets whether the recognition must be done on the device.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionoptions-processlocally"/>
    [IdlMember("processLocally", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionoptions-processlocally")]
    public bool ProcessLocally { get; init; }

    /// <summary>Gets the minimum quality of the recognition.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionoptions-quality"/>
    [IdlMember("quality", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionoptions-quality")]
    public SpeechRecognitionQuality Quality { get; init; }
}

/// <summary>A phrase that the speech recognition is more likely to recognize (https://webaudio.github.io/web-speech-api/#speechrecognitionphrase).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechrecognitionphrase"/>
[IdlInterface("SpeechRecognitionPhrase", "https://webaudio.github.io/web-speech-api/#speechrecognitionphrase")]
public sealed class SpeechRecognitionPhrase
{
    /// <summary>Creates a phrase. A <c>SyntaxError</c> <see cref="DomException"/> is thrown when the phrase is empty or when the boost is not between 0 and 10.</summary>
    /// <param name="phrase">The text of the phrase.</param>
    /// <param name="boost">The approximately natural logarithm of how many times more likely the phrase is.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionphrase-speechrecognitionphrase"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionphrase-speechrecognitionphrase")]
    public SpeechRecognitionPhrase(string phrase, double boost = 1)
    {
        ArgumentNullException.ThrowIfNull(phrase);
        if (phrase.Length == 0 || boost is not (>= 0 and <= 10))
            throw new DomException("The phrase is empty or the boost is not between 0 and 10", "SyntaxError");

        Phrase = phrase;
        Boost = boost;
    }

    /// <summary>Gets the text of the phrase.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionphrase-phrase"/>
    [IdlMember("phrase", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionphrase-phrase")]
    public string Phrase { get; }

    /// <summary>Gets the boost of the phrase.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionphrase-boost"/>
    [IdlMember("boost", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionphrase-boost")]
    public double Boost { get; }
}

/// <summary>A transcript of a <see cref="SpeechRecognitionResult"/> (https://webaudio.github.io/web-speech-api/#speechrecognitionalternative).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechrecognitionalternative"/>
[IdlInterface("SpeechRecognitionAlternative", "https://webaudio.github.io/web-speech-api/#speechrecognitionalternative")]
public sealed class SpeechRecognitionAlternative
{
    /// <summary>Creates a transcript (see <see cref="SpeechOptions.Recognize"/>).</summary>
    /// <param name="transcript">The words that the user spoke.</param>
    /// <param name="confidence">The estimated probability, between 0 and 1, that the transcript is correct.</param>
    [NotInIdl("The results are created by the host")]
    public SpeechRecognitionAlternative(string transcript, double confidence = 1)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        Transcript = transcript;
        Confidence = confidence;
    }

    /// <summary>Gets the words that the user spoke.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionalternative-transcript"/>
    [IdlMember("transcript", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionalternative-transcript")]
    public string Transcript { get; }

    /// <summary>Gets the estimated probability, between 0 and 1, that the transcript is correct.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionalternative-confidence"/>
    [IdlMember("confidence", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionalternative-confidence")]
    public double Confidence { get; }
}

/// <summary>A result of a speech recognition: its transcripts, the most likely first (https://webaudio.github.io/web-speech-api/#speechrecognitionresult).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechrecognitionresult"/>
[IdlInterface("SpeechRecognitionResult", "https://webaudio.github.io/web-speech-api/#speechrecognitionresult")]
public sealed class SpeechRecognitionResult : IReadOnlyList<SpeechRecognitionAlternative>
{
    private readonly SpeechRecognitionAlternative[] _alternatives;

    /// <summary>Creates a result (see <see cref="SpeechOptions.Recognize"/>).</summary>
    /// <param name="alternatives">The transcripts, the most likely first.</param>
    [NotInIdl("The results are created by the host")]
    public SpeechRecognitionResult(params ReadOnlySpan<SpeechRecognitionAlternative> alternatives) => _alternatives = alternatives.ToArray();

    /// <summary>Gets the number of transcripts.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-length"/>
    [IdlMember("length", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-length")]
    public int Length => _alternatives.Length;

    /// <summary>Returns the transcript at an index, or null when the index is out of range.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-item"/>
    [IdlMember("item", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-item")]
    public SpeechRecognitionAlternative? Item(uint index) => index < (uint)_alternatives.Length ? _alternatives[index] : null;

    /// <summary>Gets whether the result is final: always true, the interim results are not supported.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-isfinal"/>
    [IdlMember("isFinal", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-isfinal")]
    public bool IsFinal => true;

    /// <summary>Gets the start of the speech, in milliseconds.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-speechstarttime"/>
    [IdlMember("speechStartTime", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-speechstarttime")]
    public double SpeechStartTime { get; init; }

    /// <summary>Gets the end of the speech, in milliseconds.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-speechendtime"/>
    [IdlMember("speechEndTime", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresult-speechendtime")]
    public double SpeechEndTime { get; init; }

    int IReadOnlyCollection<SpeechRecognitionAlternative>.Count => _alternatives.Length;

    /// <summary>Gets the transcript at an index.</summary>
    [NotInIdl("The .NET indexer (the IDL getter is item)")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public SpeechRecognitionAlternative this[int index] => _alternatives[index];

    /// <summary>Enumerates the transcripts.</summary>
    [NotInIdl(".NET enumeration")]
    public IEnumerator<SpeechRecognitionAlternative> GetEnumerator() => ((IEnumerable<SpeechRecognitionAlternative>)_alternatives).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal SpeechRecognitionResult Truncate(int maxAlternatives)
        => _alternatives.Length <= maxAlternatives ? this : new SpeechRecognitionResult(_alternatives.AsSpan(0, maxAlternatives)) { SpeechStartTime = SpeechStartTime, SpeechEndTime = SpeechEndTime };
}

/// <summary>The results of a speech recognition (https://webaudio.github.io/web-speech-api/#speechrecognitionresultlist).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechrecognitionresultlist"/>
[IdlInterface("SpeechRecognitionResultList", "https://webaudio.github.io/web-speech-api/#speechrecognitionresultlist")]
public sealed class SpeechRecognitionResultList : IReadOnlyList<SpeechRecognitionResult>
{
    private readonly SpeechRecognitionResult[] _results;

    internal SpeechRecognitionResultList(SpeechRecognitionResult[] results) => _results = results;

    /// <summary>Gets the number of results.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresultlist-length"/>
    [IdlMember("length", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresultlist-length")]
    public int Length => _results.Length;

    /// <summary>Returns the result at an index, or null when the index is out of range.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresultlist-item"/>
    [IdlMember("item", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionresultlist-item")]
    public SpeechRecognitionResult? Item(uint index) => index < (uint)_results.Length ? _results[index] : null;

    int IReadOnlyCollection<SpeechRecognitionResult>.Count => _results.Length;

    /// <summary>Gets the result at an index.</summary>
    [NotInIdl("The .NET indexer (the IDL getter is item)")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public SpeechRecognitionResult this[int index] => _results[index];

    /// <summary>Enumerates the results.</summary>
    [NotInIdl(".NET enumeration")]
    public IEnumerator<SpeechRecognitionResult> GetEnumerator() => ((IEnumerable<SpeechRecognitionResult>)_results).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The initialization dictionary of <see cref="SpeechRecognitionEvent"/> (https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitioneventinit).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitioneventinit"/>
[IdlInterface("SpeechRecognitionEventInit", "https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitioneventinit")]
public sealed class SpeechRecognitionEventInit : EventInit
{
    /// <summary>Gets the index of the first result that changed.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitioneventinit-resultindex"/>
    [IdlMember("resultIndex", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitioneventinit-resultindex")]
    public uint ResultIndex { get; init; }

    /// <summary>Gets the results of the session.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitioneventinit-results"/>
    [IdlMember("results", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitioneventinit-results")]
    public required SpeechRecognitionResultList Results { get; init; }
}

/// <summary>The <c>result</c> event of a speech recognition (https://webaudio.github.io/web-speech-api/#speechrecognitionevent).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechrecognitionevent"/>
[IdlInterface("SpeechRecognitionEvent", "https://webaudio.github.io/web-speech-api/#speechrecognitionevent")]
public sealed class SpeechRecognitionEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionevent-speechrecognitionevent"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionevent-speechrecognitionevent")]
    public SpeechRecognitionEvent(string type, SpeechRecognitionEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(eventInitDict);
        ResultIndex = eventInitDict.ResultIndex;
        Results = eventInitDict.Results;
    }

    /// <summary>Gets the index of the first result that changed.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionevent-resultindex"/>
    [IdlMember("resultIndex", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionevent-resultindex")]
    public uint ResultIndex { get; }

    /// <summary>Gets the results of the session.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionevent-results"/>
    [IdlMember("results", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionevent-results")]
    public SpeechRecognitionResultList Results { get; }
}

/// <summary>The initialization dictionary of <see cref="SpeechRecognitionErrorEvent"/> (https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitionerroreventinit).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitionerroreventinit"/>
[IdlInterface("SpeechRecognitionErrorEventInit", "https://webaudio.github.io/web-speech-api/#dictdef-speechrecognitionerroreventinit")]
public sealed class SpeechRecognitionErrorEventInit : EventInit
{
    /// <summary>Gets the error.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerroreventinit-error"/>
    [IdlMember("error", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerroreventinit-error")]
    public required SpeechRecognitionErrorCode Error { get; init; }

    /// <summary>Gets the description of the error.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerroreventinit-message"/>
    [IdlMember("message", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerroreventinit-message")]
    public string Message { get; init; } = "";
}

/// <summary>The <c>error</c> event of a speech recognition (https://webaudio.github.io/web-speech-api/#speechrecognitionerrorevent).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechrecognitionerrorevent"/>
[IdlInterface("SpeechRecognitionErrorEvent", "https://webaudio.github.io/web-speech-api/#speechrecognitionerrorevent")]
public sealed class SpeechRecognitionErrorEvent : Event
{
    /// <summary>Creates an event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorevent-speechrecognitionerrorevent"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorevent-speechrecognitionerrorevent")]
    public SpeechRecognitionErrorEvent(string type, SpeechRecognitionErrorEventInit eventInitDict)
        : base(type, eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Error = eventInitDict.Error;
        Message = eventInitDict.Message;
    }

    /// <summary>Gets the error.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorevent-error"/>
    [IdlMember("error", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorevent-error")]
    public SpeechRecognitionErrorCode Error { get; }

    /// <summary>Gets the description of the error.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorevent-message"/>
    [IdlMember("message", "https://webaudio.github.io/web-speech-api/#dom-speechrecognitionerrorevent-message")]
    public string Message { get; }
}

/// <summary>
/// A speech recognition (https://webaudio.github.io/web-speech-api/#speechrecognition), which the host does with <see cref="SpeechOptions.Recognize"/>: without host
/// recognizer, <see cref="Start()"/> fires an <c>error</c> event (<see cref="SpeechRecognitionErrorCode.ServiceNotAllowed"/>).
/// </summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechrecognition"/>
[IdlInterface("SpeechRecognition", "https://webaudio.github.io/web-speech-api/#speechrecognition")]
public sealed class SpeechRecognition : EventTarget
{
    private readonly Window? _window;
    private CancellationTokenSource? _cancellation;

    /// <summary>Creates a speech recognition for the window of the running script.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-speechrecognition"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-speechrecognition")]
    public SpeechRecognition()
        : this(GlobalScope.Current as Window)
    {
    }

    /// <summary>Creates a speech recognition for a window.</summary>
    /// <param name="window">The window; null when the recognition is never started.</param>
    [NotInIdl("The .NET constructor whose global object is explicit")]
    public SpeechRecognition(Window? window) => _window = window;

    internal override GlobalScope? RelevantGlobal => _window;

    /// <summary>Gets or sets the grammars, which have no effect.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-grammars"/>
    [IdlMember("grammars", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-grammars")]
    public SpeechGrammarList Grammars { get; set; } = new();

    /// <summary>Gets or sets the BCP 47 tag of the language; the empty string is the language of the document.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-lang"/>
    [IdlMember("lang", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-lang")]
    public string Lang { get; set; } = "";

    /// <summary>Gets or sets whether the recognition returns several results.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-continuous"/>
    [IdlMember("continuous", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-continuous")]
    public bool Continuous { get; set; }

    /// <summary>Gets or sets whether the interim results are wanted; they are not supported.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-interimresults"/>
    [IdlMember("interimResults", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-interimresults")]
    public bool InterimResults { get; set; }

    /// <summary>Gets or sets whether the punctuation that is not spoken is added to the transcripts.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-unspokenpunctuation"/>
    [IdlMember("unspokenPunctuation", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-unspokenpunctuation")]
    public bool UnspokenPunctuation { get; set; }

    /// <summary>Gets or sets the maximum number of transcripts of each result.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-maxalternatives"/>
    [IdlMember("maxAlternatives", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-maxalternatives")]
    public uint MaxAlternatives { get; set; } = 1;

    /// <summary>Gets or sets whether the recognition must be done on the device.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-processlocally"/>
    [IdlMember("processLocally", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-processlocally")]
    public bool ProcessLocally { get; set; }

    /// <summary>Gets or sets the phrases that are more likely to be recognized.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-phrases"/>
    [IdlMember("phrases", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-phrases")]
    public IReadOnlyList<SpeechRecognitionPhrase> Phrases { get; set; } = [];

    /// <summary>Gets the audio track to recognize (see <see cref="Start(MediaStreamTrack)"/>), or null for the microphone.</summary>
    [NotInIdl("The audio source of the recognition, for the host")]
    public MediaStreamTrack? AudioTrack { get; private set; }

    /// <summary>Gets or sets the event handler of the <c>audiostart</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onaudiostart"/>
    [IdlMember("onaudiostart", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onaudiostart")]
    public Action<Event>? OnAudioStart
    {
        get => GetEventHandler("audiostart");
        set => SetEventHandler("audiostart", value);
    }

    /// <summary>Gets or sets the event handler of the <c>soundstart</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onsoundstart"/>
    [IdlMember("onsoundstart", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onsoundstart")]
    public Action<Event>? OnSoundStart
    {
        get => GetEventHandler("soundstart");
        set => SetEventHandler("soundstart", value);
    }

    /// <summary>Gets or sets the event handler of the <c>speechstart</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onspeechstart"/>
    [IdlMember("onspeechstart", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onspeechstart")]
    public Action<Event>? OnSpeechStart
    {
        get => GetEventHandler("speechstart");
        set => SetEventHandler("speechstart", value);
    }

    /// <summary>Gets or sets the event handler of the <c>speechend</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onspeechend"/>
    [IdlMember("onspeechend", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onspeechend")]
    public Action<Event>? OnSpeechEnd
    {
        get => GetEventHandler("speechend");
        set => SetEventHandler("speechend", value);
    }

    /// <summary>Gets or sets the event handler of the <c>soundend</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onsoundend"/>
    [IdlMember("onsoundend", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onsoundend")]
    public Action<Event>? OnSoundEnd
    {
        get => GetEventHandler("soundend");
        set => SetEventHandler("soundend", value);
    }

    /// <summary>Gets or sets the event handler of the <c>audioend</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onaudioend"/>
    [IdlMember("onaudioend", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onaudioend")]
    public Action<Event>? OnAudioEnd
    {
        get => GetEventHandler("audioend");
        set => SetEventHandler("audioend", value);
    }

    /// <summary>Gets or sets the event handler of the <c>result</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onresult"/>
    [IdlMember("onresult", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onresult")]
    public Action<Event>? OnResult
    {
        get => GetEventHandler("result");
        set => SetEventHandler("result", value);
    }

    /// <summary>Gets or sets the event handler of the <c>nomatch</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onnomatch"/>
    [IdlMember("onnomatch", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onnomatch")]
    public Action<Event>? OnNoMatch
    {
        get => GetEventHandler("nomatch");
        set => SetEventHandler("nomatch", value);
    }

    /// <summary>Gets or sets the event handler of the <c>error</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onerror"/>
    [IdlMember("onerror", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onerror")]
    public Action<Event>? OnError
    {
        get => GetEventHandler("error");
        set => SetEventHandler("error", value);
    }

    /// <summary>Gets or sets the event handler of the <c>start</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onstart"/>
    [IdlMember("onstart", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onstart")]
    public Action<Event>? OnStart
    {
        get => GetEventHandler("start");
        set => SetEventHandler("start", value);
    }

    /// <summary>Gets or sets the event handler of the <c>end</c> event.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onend"/>
    [IdlMember("onend", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-onend")]
    public Action<Event>? OnEnd
    {
        get => GetEventHandler("end");
        set => SetEventHandler("end", value);
    }

    /// <summary>
    /// Starts the recognition of the microphone (https://webaudio.github.io/web-speech-api/#dom-speechrecognition-start). An <c>InvalidStateError</c>
    /// <see cref="DomException"/> is thrown when the recognition is already started, or when the document is not fully active.
    /// </summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-start"/>
    [IdlMember("start", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-start")]
    public void Start() => StartCore(audioTrack: null);

    /// <summary>
    /// Starts the recognition of an audio track (https://webaudio.github.io/web-speech-api/#dom-speechrecognition-start-audiotrack-audiotrack). An
    /// <c>InvalidStateError</c> <see cref="DomException"/> is thrown when the track is not a live audio track.
    /// </summary>
    /// <param name="audioTrack">The audio track.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-start-audiotrack-audiotrack"/>
    [IdlMember("start", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-start-audiotrack-audiotrack")]
    public void Start(MediaStreamTrack audioTrack)
    {
        ArgumentNullException.ThrowIfNull(audioTrack);
        if (audioTrack.Kind != "audio" || audioTrack.ReadyState != MediaStreamTrackState.Live)
            throw DomException.InvalidState("The track is not a live audio track");

        StartCore(audioTrack);
    }

    /// <summary>Stops to listen to the audio: the host returns what it recognized (the token of <see cref="SpeechOptions.Recognize"/> is canceled).</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-stop"/>
    [IdlMember("stop", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-stop")]
    public void Stop() => _cancellation?.Cancel();

    /// <summary>Aborts the recognition without events: the document is no longer fully active.</summary>
    internal void AbortWithoutEvents()
    {
        var cancellation = _cancellation;
        SetCancellation(null);
        cancellation?.Cancel();
    }

    private void SetCancellation(CancellationTokenSource? cancellation)
    {
        _cancellation = cancellation;
        if (cancellation is null)
        {
            _window?.StartedSpeechRecognitions.Remove(this);
        }
        else
        {
            _window?.StartedSpeechRecognitions.Add(this);
        }
    }

    /// <summary>Stops the recognition without result: an <c>error</c> event (<see cref="SpeechRecognitionErrorCode.Aborted"/>) is fired.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-abort"/>
    [IdlMember("abort", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-abort")]
    public void Abort()
    {
        if (_cancellation is not { } cancellation)
            return;

        SetCancellation(null);
        cancellation.Cancel();
        _window!.QueueGlobalTask(() => EndWithError(SpeechRecognitionErrorCode.Aborted, "The recognition was aborted"));
    }

    /// <summary>
    /// Returns the availability of the recognition of languages (https://webaudio.github.io/web-speech-api/#dom-speechrecognition-available): available when the host
    /// has a recognizer, except on the device.
    /// </summary>
    /// <param name="options">The languages.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-available"/>
    [IdlMember("available", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-available")]
    public static Task<SpeechRecognitionAvailabilityStatus> Available(SpeechRecognitionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (GlobalScope.Current is Window { Document.IsFullyActive: false })
            return Task.FromException<SpeechRecognitionAvailabilityStatus>(DomException.InvalidState("The document is not fully active"));

        return Task.FromResult(!options.ProcessLocally && GlobalScope.Current is Window { Options.Speech.Recognize: not null } ? SpeechRecognitionAvailabilityStatus.Available : SpeechRecognitionAvailabilityStatus.Unavailable);
    }

    /// <summary>Installs the language packs of the recognition on the device (https://webaudio.github.io/web-speech-api/#dom-speechrecognition-install): the result is always false, there are none.</summary>
    /// <param name="options">The languages.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechrecognition-install"/>
    [IdlMember("install", "https://webaudio.github.io/web-speech-api/#dom-speechrecognition-install")]
    public static Task<bool> Install(SpeechRecognitionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (GlobalScope.Current is Window { Document.IsFullyActive: false })
            return Task.FromException<bool>(DomException.InvalidState("The document is not fully active"));

        return Task.FromResult(false);
    }

    private void StartCore(MediaStreamTrack? audioTrack)
    {
        if (_window is not { Document.IsFullyActive: true } window)
            throw DomException.InvalidState("The document is not fully active");

        if (_cancellation is not null)
            throw DomException.InvalidState("The recognition is already started");

        AudioTrack = audioTrack;
        var cancellation = new CancellationTokenSource();
        SetCancellation(cancellation);
        window.QueueGlobalTask(() =>
        {
            if (!ReferenceEquals(_cancellation, cancellation))
                return;

            if (window.Options.Speech?.Recognize is not { } recognize)
            {
                SetCancellation(null);
                EndWithError(SpeechRecognitionErrorCode.ServiceNotAllowed, "There is no speech recognition service");
                return;
            }

            FireEvent(new Event("start"));
            Task<IReadOnlyList<SpeechRecognitionResult>> task;
            try
            {
                task = recognize(CallbackContext.For(window), this, cancellation.Token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                task = Task.FromException<IReadOnlyList<SpeechRecognitionResult>>(ex);
            }

            // The results are reported by a task of the event loop
            _ = task.ContinueWith(
                completed => window.QueueGlobalTask(() => OnRecognized(cancellation, completed)),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        });
    }

    private void OnRecognized(CancellationTokenSource cancellation, Task<IReadOnlyList<SpeechRecognitionResult>> task)
    {
        // The recognition was aborted
        if (!ReferenceEquals(_cancellation, cancellation))
            return;

        SetCancellation(null);
        if (task.IsFaulted)
        {
            EndWithError(SpeechRecognitionErrorCode.Network, "The speech recognition service failed");
            return;
        }

        var maxAlternatives = (int)Math.Clamp(MaxAlternatives, 1, int.MaxValue);
        SpeechRecognitionResult[] results = task.IsCanceled ? [] : [.. task.Result.Where(static result => result.Length > 0).Take(Continuous ? int.MaxValue : 1).Select(result => result.Truncate(maxAlternatives))];
        if (results.Length > 0)
        {
            FireEvent(new SpeechRecognitionEvent("result", new SpeechRecognitionEventInit { Results = new SpeechRecognitionResultList(results) }));
        }
        else
        {
            FireEvent(new Event("nomatch"));
        }

        FireEvent(new Event("end"));
    }

    private void EndWithError(SpeechRecognitionErrorCode error, string message)
    {
        FireEvent(new SpeechRecognitionErrorEvent("error", new SpeechRecognitionErrorEventInit { Error = error, Message = message }));
        FireEvent(new Event("end"));
    }
}
