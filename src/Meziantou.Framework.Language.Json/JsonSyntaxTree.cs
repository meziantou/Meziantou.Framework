using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Green = Meziantou.Framework.Language.Json.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Json;

/// <summary>A parsed JSON document.</summary>
/// <remarks>
/// <para>
/// Parsing never throws and never gives up: whatever the text says, the tree reproduces it exactly, and anything wrong
/// with it is reported through <see cref="GetDiagnostics()"/>. Comments and trailing commas are accepted and kept.
/// </para>
/// <para>
/// A tree made from a root with <see cref="Create(JsonDocumentSyntax, string?)"/> or <see cref="WithRoot"/> keeps its nodes, but
/// reports the diagnostics of its text, which it parses again the first time it is asked: an edit can put together nodes that
/// are not valid JSON, such as a second value.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Json.Tests/JsonSyntaxTreeTests.cs" ref:region="JsonSyntaxTree_ParseText" ref:dedent="true">
/// var tree = JsonSyntaxTree.ParseText("""{ "name": "value" }""");
/// var name = ((JsonObjectSyntax)tree.GetRoot().Value!).GetMember("name");
/// Assert.Equal("value", ((JsonStringSyntax)name!.Value).Value);
/// </code>
/// </example>
public sealed class JsonSyntaxTree : SyntaxTree
{
    private readonly SourceText _text;
    private readonly JsonDocumentSyntax _root;

    /// <summary>Whether <see cref="_root"/> is what parsing <see cref="_text"/> gave, rather than a root the tree was made from.</summary>
    private readonly bool _isParsed;

    private Diagnostic[]? _diagnostics;

    private JsonSyntaxTree(SourceText text, Green.JsonDocumentSyntax green, string? path, bool isParsed, int reusedNodeCount = 0)
    {
        _text = text;
        _isParsed = isParsed;
        FilePath = path;
        ReusedNodeCount = reusedNodeCount;
        _root = (JsonDocumentSyntax)green.CreateRed();
        _root.AttachToTree(this);
    }

    public override string? FilePath { get; }

    /// <summary>Gets how many nodes this tree took from the one it was derived from rather than parsing again.</summary>
    internal int ReusedNodeCount { get; }

    public override SourceText GetText() => _text;

    /// <summary>Gets the root of the tree.</summary>
    public new JsonDocumentSyntax GetRoot() => _root;

    /// <summary>Parses <paramref name="text"/>.</summary>
    /// <param name="text">The JSON to read.</param>
    /// <param name="path">Where the text came from, for the diagnostics to refer to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static JsonSyntaxTree ParseText([StringSyntax(StringSyntaxAttribute.Json)] string text, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        return ParseText(SourceText.From(text), path);
    }

    /// <summary>Parses <paramref name="text"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static JsonSyntaxTree ParseText(SourceText text, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new JsonSyntaxTree(text, new Green.LanguageParser(text).ParseDocument(), path, isParsed: true);
    }

    /// <summary>Creates a tree over <paramref name="root"/>, taking its text from the root itself.</summary>
    /// <remarks>
    /// The nodes are kept, but the diagnostics are those of the text, which is parsed again the first time they are asked for.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is <see langword="null"/>.</exception>
    public static JsonSyntaxTree Create(JsonDocumentSyntax root, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        return new JsonSyntaxTree(SourceText.From(root.ToFullString()), (Green.JsonDocumentSyntax)root.Green, path, isParsed: false);
    }

    /// <summary>Gets every diagnostic in the tree, in source order.</summary>
    public override ImmutableArray<Diagnostic> GetDiagnostics() => ImmutableCollectionsMarshal.AsImmutableArray(_diagnostics ??= ComputeDiagnostics());

    /// <summary>Gets the diagnostics at or below <paramref name="node"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    public override IEnumerable<Diagnostic> GetDiagnostics(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return _isParsed ? base.GetDiagnostics(node) : Within(GetDiagnostics(), node.FullSpan);
    }

    /// <summary>Gets the diagnostics on <paramref name="token"/> and the trivia around it.</summary>
    public override IEnumerable<Diagnostic> GetDiagnostics(SyntaxToken token)
        => _isParsed ? base.GetDiagnostics(token) : Within(GetDiagnostics(), token.FullSpan);

    /// <summary>Gets the diagnostics on <paramref name="trivia"/>.</summary>
    public override IEnumerable<Diagnostic> GetDiagnostics(SyntaxTrivia trivia)
        => _isParsed ? base.GetDiagnostics(trivia) : Within(GetDiagnostics(), trivia.FullSpan);

    private Diagnostic[] ComputeDiagnostics()
    {
        // The nodes of a tree made from a root may not be what their text reads as, so the text is what is checked.
        if (!_isParsed)
            return [.. ParseText(_text, FilePath).GetDiagnostics()];

        return [.. base.GetDiagnostics()];
    }

    /// <summary>Gets the diagnostics of <paramref name="diagnostics"/>, which are in source order, that lie within <paramref name="span"/>.</summary>
    /// <remarks>A binary search finds the first one, so asking every node of a tree for its diagnostics stays linear.</remarks>
    private static List<Diagnostic> Within(ImmutableArray<Diagnostic> diagnostics, TextSpan span)
    {
        var low = 0;
        var high = diagnostics.Length;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (diagnostics[middle].Location.SourceSpan.Start < span.Start)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var result = new List<Diagnostic>();
        for (var i = low; i < diagnostics.Length && diagnostics[i].Location.SourceSpan.Start <= span.End; i++)
        {
            if (span.Contains(diagnostics[i].Location.SourceSpan))
            {
                result.Add(diagnostics[i]);
            }
        }

        return result;
    }

    /// <summary>Returns a tree over <paramref name="newText"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="newText"/> is <see langword="null"/>.</exception>
    public new JsonSyntaxTree WithChangedText(SourceText newText) => (JsonSyntaxTree)base.WithChangedText(newText);

    /// <summary>Returns a tree over this text with <paramref name="changes"/> applied.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="changes"/> is <see langword="null"/>.</exception>
    public JsonSyntaxTree WithChanges(params TextChange[] changes) => WithChanges((IEnumerable<TextChange>)changes);

    /// <summary>Returns a tree over this text with <paramref name="changes"/> applied.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="changes"/> is <see langword="null"/>.</exception>
    public JsonSyntaxTree WithChanges(IEnumerable<TextChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        return WithChangedText(_text.WithChanges(changes));
    }

    /// <summary>Returns a tree whose root is <paramref name="root"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is <see langword="null"/>.</exception>
    public JsonSyntaxTree WithRoot(JsonDocumentSyntax root) => Create(root, FilePath);

    /// <summary>Describes how <paramref name="oldTree"/> would have to change to become this one.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="oldTree"/> is <see langword="null"/>.</exception>
    public ImmutableArray<TextChange> GetChanges(JsonSyntaxTree oldTree) => base.GetChanges(oldTree);

    /// <summary>Determines whether the two trees have the same structure and text.</summary>
    public bool IsEquivalentTo(JsonSyntaxTree? other) => base.IsEquivalentTo(other);

    protected override SyntaxNode GetRootCore() => _root;

    /// <summary>
    /// Reparses <paramref name="newText"/>, keeping the parts of this tree the edit did not reach.
    /// </summary>
    /// <remarks>
    /// The change is worked out from the two texts rather than taken from the caller, so the result is a function of
    /// the texts alone and no mistake in a list of edits can produce a tree that does not match its own text.
    /// </remarks>
    protected override SyntaxTree WithChangedTextCore(SourceText newText)
    {
        var changes = newText.GetChangeRanges(_text);
        if (changes.Length == 0)
            return this;

        // Reusing needs somewhere to reuse from, and a document that was mostly rewritten has nothing worth keeping. The nodes
        // of a tree made from a root may not be what their text reads as.
        var change = changes[0];
        if (!_isParsed || _text.Length == 0 || newText.Length == 0 || change.Span.Length > _text.Length * 4 / 5)
            return ParseText(newText, FilePath);

        var blender = new Green.Blender(_text, newText, change, _root.Green);
        var green = new Green.LanguageParser(newText, blender).ParseDocument();

        return new JsonSyntaxTree(newText, green, FilePath, isParsed: true, blender.ReusedNodeCount);
    }

    protected override SyntaxTree WithRootCore(SyntaxNode root)
        => Create(root as JsonDocumentSyntax ?? throw new ArgumentException($"The root of a JSON tree is a {nameof(JsonDocumentSyntax)}, not a {root.GetType().Name}.", nameof(root)), FilePath);
}
