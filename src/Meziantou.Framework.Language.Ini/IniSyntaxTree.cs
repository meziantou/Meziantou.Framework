using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Green = Meziantou.Framework.Language.Ini.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Ini;

/// <summary>A parsed INI document.</summary>
/// <remarks>
/// <para>
/// Parsing never throws and never gives up: whatever the text says, the tree reproduces it exactly, and anything wrong
/// with it is reported through <see cref="GetDiagnostics()"/>.
/// </para>
/// <para>
/// What is wrong with an entry is carried by its nodes, and is what <see cref="SyntaxNode.ContainsDiagnostics"/> tells.
/// Whether a name is used twice, or a line is indented under a key without a value, depends on several entries, so the
/// tree works it out from its root the first time it is asked. A node carries none of these, and neither does a node that
/// is not part of a tree.
/// </para>
/// <para>
/// A tree made from a root with <see cref="Create(IniDocumentSyntax, IniParseOptions?, string?)"/> or
/// <see cref="WithRoot"/> reports the diagnostics of its text instead, which it parses again the first time it is asked, so
/// that they are those of the edited text rather than those of the text the nodes come from.
/// </para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Ini.Tests/IniSyntaxTreeTests.cs" ref:region="IniSyntaxTree_ParseText" ref:dedent="true">
/// var tree = IniSyntaxTree.ParseText("[server]\nport = 8080\n");
/// var port = tree.GetRoot().GetValue("server", "port");
/// Assert.Equal("8080", port);
/// </code>
/// </example>
public sealed class IniSyntaxTree : SyntaxTree
{
    private readonly SourceText _text;
    private readonly IniDocumentSyntax _root;

    /// <summary>Whether <see cref="_root"/> is what parsing <see cref="_text"/> gave, so that the nodes carry the diagnostics of the text.</summary>
    private readonly bool _isParsed;

    private Diagnostic[]? _diagnostics;
    private Diagnostic[]? _documentDiagnostics;

    private IniSyntaxTree(SourceText text, Green.IniDocumentSyntax green, string? path, bool isParsed)
    {
        _text = text;
        _isParsed = isParsed;
        Options = green.Options;
        FilePath = path;
        _root = (IniDocumentSyntax)green.CreateRed();
        _root.AttachToTree(this);
    }

    public override string? FilePath { get; }

    /// <summary>Gets the options the text was parsed with.</summary>
    public IniParseOptions Options { get; }

    public override SourceText GetText() => _text;

    /// <summary>Gets the root of the tree.</summary>
    public new IniDocumentSyntax GetRoot() => _root;

    /// <summary>Parses <paramref name="text"/> with <see cref="IniParseOptions.Default"/>.</summary>
    /// <param name="text">The INI document to read.</param>
    /// <param name="path">Where the text came from, for the diagnostics to refer to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree ParseText(string text, string? path = null) => ParseText(text, options: null, path);

    /// <summary>Parses <paramref name="text"/>.</summary>
    /// <param name="text">The INI document to read.</param>
    /// <param name="options">How to read it, or <see langword="null"/> for <see cref="IniParseOptions.Default"/>.</param>
    /// <param name="path">Where the text came from, for the diagnostics to refer to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree ParseText(string text, IniParseOptions? options, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        return ParseText(SourceText.From(text), options, path);
    }

    /// <summary>Parses <paramref name="text"/> with <see cref="IniParseOptions.Default"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree ParseText(SourceText text, string? path = null) => ParseText(text, options: null, path);

    /// <summary>Parses <paramref name="text"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree ParseText(SourceText text, IniParseOptions? options, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        options ??= IniParseOptions.Default;
        return new IniSyntaxTree(text, new Green.LanguageParser(text, options).ParseDocument(), path, isParsed: true);
    }

    /// <summary>Creates a tree over <paramref name="root"/>, taking its text and its options from the root itself.</summary>
    /// <remarks>
    /// The nodes are kept, but the diagnostics are those of the text, which is parsed again the first time they are asked for.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree Create(IniDocumentSyntax root, string? path = null) => Create(root, options: null, path);

    /// <summary>Creates a tree over <paramref name="root"/>, taking its text from the root itself.</summary>
    /// <remarks>
    /// When <paramref name="options"/> are those of <paramref name="root"/>, the nodes are kept, and the text is parsed again
    /// only for the diagnostics, the first time they are asked for. Other options read the text differently, so the text of <paramref name="root"/> is parsed
    /// again with them, and the tree has the nodes and diagnostics they give; the annotations of <paramref name="root"/>
    /// are not carried over then.
    /// </remarks>
    /// <param name="root">The root of the tree.</param>
    /// <param name="options">The options, or <see langword="null"/> for the <see cref="IniDocumentSyntax.Options"/> of <paramref name="root"/>.</param>
    /// <param name="path">Where the text came from, for the diagnostics to refer to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree Create(IniDocumentSyntax root, IniParseOptions? options, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        var green = (Green.IniDocumentSyntax)root.Green;
        var text = SourceText.From(root.ToFullString());
        if (options is null || ReferenceEquals(options, green.Options))
            return new IniSyntaxTree(text, green, path, isParsed: false);

        if (options.Equals(green.Options))
            return new IniSyntaxTree(text, green.WithOptions(options), path, isParsed: false);

        return ParseText(text, options, path);
    }

    /// <summary>Gets every diagnostic in the tree, in source order.</summary>
    public override ImmutableArray<Diagnostic> GetDiagnostics() => ImmutableCollectionsMarshal.AsImmutableArray(GetSortedDiagnostics());

    /// <summary>Gets the diagnostics at or below <paramref name="node"/>, including the names it uses again.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    public override IEnumerable<Diagnostic> GetDiagnostics(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return _isParsed ? Merge(base.GetDiagnostics(node), Within(GetDocumentDiagnostics(), node.FullSpan)) : Within(GetSortedDiagnostics(), node.FullSpan);
    }

    /// <summary>Gets the diagnostics on <paramref name="token"/> and the trivia around it, including the name it uses again.</summary>
    public override IEnumerable<Diagnostic> GetDiagnostics(SyntaxToken token)
        => _isParsed ? Merge(base.GetDiagnostics(token), Within(GetDocumentDiagnostics(), token.FullSpan)) : Within(GetSortedDiagnostics(), token.FullSpan);

    /// <summary>Gets the diagnostics on <paramref name="trivia"/>.</summary>
    public override IEnumerable<Diagnostic> GetDiagnostics(SyntaxTrivia trivia)
        => _isParsed ? base.GetDiagnostics(trivia) : Within(GetSortedDiagnostics(), trivia.FullSpan);

    private Diagnostic[] GetSortedDiagnostics() => _diagnostics ??= ComputeDiagnostics();

    private Diagnostic[] ComputeDiagnostics()
    {
        // The nodes of an edited root carry the diagnostics of the text they come from, so the edited text is what is checked.
        if (!_isParsed)
            return [.. ParseText(_text, Options, FilePath).GetDiagnostics()];

        return [.. Merge(base.GetDiagnostics(), GetDocumentDiagnostics())];
    }

    /// <summary>Gets the diagnostics that depend on several entries, in source order.</summary>
    private Diagnostic[] GetDocumentDiagnostics()
        => _documentDiagnostics ??= [.. Green.DocumentValidator.Validate((Green.IniDocumentSyntax)_root.Green).Select(info => info.ToDiagnostic(nodePosition: 0, _text))];

    /// <summary>Gets the diagnostics of <paramref name="diagnostics"/>, which are in source order, that lie within <paramref name="span"/>.</summary>
    /// <remarks>A binary search finds the first one, so asking every node of a tree for its diagnostics stays linear.</remarks>
    private static List<Diagnostic> Within(Diagnostic[] diagnostics, TextSpan span)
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

    /// <summary>Merges two lists of diagnostics that are each in source order, keeping the first list's first at the same position.</summary>
    private static IEnumerable<Diagnostic> Merge(IEnumerable<Diagnostic> first, IEnumerable<Diagnostic> second)
        => first.Concat(second).OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start);

    /// <summary>Returns a tree over <paramref name="newText"/>, parsed with the same options.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="newText"/> is <see langword="null"/>.</exception>
    public new IniSyntaxTree WithChangedText(SourceText newText) => (IniSyntaxTree)base.WithChangedText(newText);

    /// <summary>Returns a tree over this text with <paramref name="changes"/> applied.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="changes"/> is <see langword="null"/>.</exception>
    public IniSyntaxTree WithChanges(params TextChange[] changes) => WithChanges((IEnumerable<TextChange>)changes);

    /// <summary>Returns a tree over this text with <paramref name="changes"/> applied.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="changes"/> is <see langword="null"/>.</exception>
    public IniSyntaxTree WithChanges(IEnumerable<TextChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        return WithChangedText(_text.WithChanges(changes));
    }

    /// <summary>Returns a tree whose root is <paramref name="root"/>, read with the options of <paramref name="root"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="root"/> is <see langword="null"/>.</exception>
    public IniSyntaxTree WithRoot(IniDocumentSyntax root) => Create(root, options: null, FilePath);

    /// <summary>Describes how <paramref name="oldTree"/> would have to change to become this one.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="oldTree"/> is <see langword="null"/>.</exception>
    public ImmutableArray<TextChange> GetChanges(IniSyntaxTree oldTree) => base.GetChanges(oldTree);

    /// <summary>Determines whether the two trees have the same structure and text, and are read with equal options.</summary>
    /// <remarks>Trees read with different options can have the same text and structure, but not the same values.</remarks>
    public bool IsEquivalentTo([NotNullWhen(true)] IniSyntaxTree? other) => IsEquivalentTo((SyntaxTree?)other);

    /// <inheritdoc cref="IsEquivalentTo(IniSyntaxTree?)"/>
    public override bool IsEquivalentTo([NotNullWhen(true)] SyntaxTree? other)
        => other is IniSyntaxTree tree && Options.Equals(tree.Options) && base.IsEquivalentTo(other);

    protected override SyntaxNode GetRootCore() => _root;

    protected override SyntaxTree WithChangedTextCore(SourceText newText) => ParseText(newText, Options, FilePath);

    protected override SyntaxTree WithRootCore(SyntaxNode root)
        => Create(root as IniDocumentSyntax ?? throw new ArgumentException($"The root of an INI tree is a {nameof(IniDocumentSyntax)}, not a {root.GetType().Name}.", nameof(root)), options: null, FilePath);
}
