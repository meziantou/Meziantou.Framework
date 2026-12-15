using System.Collections;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>A grammar of the speech recognition (https://webaudio.github.io/web-speech-api/#speechgrammar); the grammars have no effect on the recognition.</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechgrammar"/>
[IdlInterface("SpeechGrammar", "https://webaudio.github.io/web-speech-api/#speechgrammar")]
public sealed class SpeechGrammar
{
    internal SpeechGrammar(string src, double weight)
    {
        Src = src;
        Weight = weight;
    }

    /// <summary>Gets or sets the URL of the grammar.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechgrammar-src"/>
    [IdlMember("src", "https://webaudio.github.io/web-speech-api/#dom-speechgrammar-src")]
    public string Src { get; set; }

    /// <summary>Gets or sets the weight of the grammar.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechgrammar-weight"/>
    [IdlMember("weight", "https://webaudio.github.io/web-speech-api/#dom-speechgrammar-weight")]
    public double Weight { get; set; }
}

/// <summary>A list of grammars (https://webaudio.github.io/web-speech-api/#speechgrammarlist).</summary>
/// <seealso href="https://webaudio.github.io/web-speech-api/#speechgrammarlist"/>
[IdlInterface("SpeechGrammarList", "https://webaudio.github.io/web-speech-api/#speechgrammarlist")]
public sealed class SpeechGrammarList : IReadOnlyList<SpeechGrammar>
{
    private readonly List<SpeechGrammar> _grammars = [];

    /// <summary>Creates an empty list.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-speechgrammarlist"/>
    [IdlMember("constructor", "https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-speechgrammarlist")]
    public SpeechGrammarList()
    {
    }

    /// <summary>Gets the number of grammars.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-length"/>
    [IdlMember("length", "https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-length")]
    public int Length => _grammars.Count;

    /// <summary>Returns the grammar at an index, or null when the index is out of range.</summary>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-item"/>
    [IdlMember("item", "https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-item")]
    public SpeechGrammar? Item(uint index) => index < (uint)_grammars.Count ? _grammars[(int)index] : null;

    /// <summary>Appends the grammar of a URL.</summary>
    /// <param name="src">The URL of the grammar, which is resolved against the URL of the document.</param>
    /// <param name="weight">The weight of the grammar.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-addfromuri"/>
    [IdlMember("addFromUri", "https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-addfromuri")]
    public void AddFromUri(string src, double weight = 1)
    {
        ArgumentNullException.ThrowIfNull(src);
        var url = GlobalScope.Current is Window window ? Html.Reflection.EncodingParseAndSerializeUrl(window.Document, src) : null;
        _grammars.Add(new SpeechGrammar(url ?? src, weight));
    }

    /// <summary>Appends a grammar.</summary>
    /// <param name="grammar">The content of the grammar.</param>
    /// <param name="weight">The weight of the grammar.</param>
    /// <seealso href="https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-addfromstring"/>
    [IdlMember("addFromString", "https://webaudio.github.io/web-speech-api/#dom-speechgrammarlist-addfromstring")]
    public void AddFromString(string grammar, double weight = 1)
    {
        ArgumentNullException.ThrowIfNull(grammar);
        _grammars.Add(new SpeechGrammar("data:application/xml," + Uri.EscapeDataString(grammar), weight));
    }

    int IReadOnlyCollection<SpeechGrammar>.Count => _grammars.Count;

    /// <summary>Gets the grammar at an index.</summary>
    [NotInIdl("The .NET indexer (the IDL getter is item)")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public SpeechGrammar this[int index] => _grammars[index];

    /// <summary>Enumerates the grammars.</summary>
    [NotInIdl(".NET enumeration")]
    public IEnumerator<SpeechGrammar> GetEnumerator() => _grammars.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
