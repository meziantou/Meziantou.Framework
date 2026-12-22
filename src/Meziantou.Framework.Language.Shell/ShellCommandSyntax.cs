using System.Collections.Immutable;
namespace Meziantou.Framework.Language.Shell;

/// <summary>Represents a simple command: optional assignments, a command name, arguments, and redirections.</summary>
/// <remarks>
/// <see cref="Elements"/> keeps the parts in source order, so a command such as <c>echo &gt;out hi</c> round-trips
/// exactly. Use <see cref="Name"/>, <see cref="Arguments"/>, <see cref="Assignments"/>, and <see cref="Redirections"/>
/// to read the parts by role.
/// </remarks>
public sealed partial class ShellCommandSyntax
{
    // Read once: a loop over an index would otherwise build the array at each step.
    private ImmutableArray<ShellWordSyntax> _arguments;
    private ImmutableArray<ShellAssignmentSyntax> _assignments;
    private ImmutableArray<ShellRedirectionSyntax> _redirections;

    /// <summary>The command name, or <see langword="null"/> for an assignment-only or redirection-only command.</summary>
    public ShellWordSyntax? Name => Elements.OfType<ShellWordSyntax>().FirstOrDefault();

    /// <summary>Every word after the command name.</summary>
    public ImmutableArray<ShellWordSyntax> Arguments => GetOrCreate(ref _arguments, static command => command.Elements.OfType<ShellWordSyntax>().Skip(1));

    /// <summary>The assignments that prefix the command, as in <c>FOO=bar cmd</c>.</summary>
    public ImmutableArray<ShellAssignmentSyntax> Assignments => GetOrCreate(ref _assignments, static command => command.Elements.OfType<ShellAssignmentSyntax>());

    public ImmutableArray<ShellRedirectionSyntax> Redirections => GetOrCreate(ref _redirections, static command => command.Elements.OfType<ShellRedirectionSyntax>());

    private ImmutableArray<T> GetOrCreate<T>(ref ImmutableArray<T> field, Func<ShellCommandSyntax, IEnumerable<T>> read)
    {
        if (field.IsDefault)
        {
            ImmutableInterlocked.InterlockedInitialize(ref field, [.. read(this)]);
        }

        return field;
    }

    /// <summary>Replaces the arguments while keeping the command name, assignments, and redirections in place.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="arguments"/> is <see langword="null"/>.</exception>
    public ShellCommandSyntax WithArguments(IEnumerable<ShellWordSyntax> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        // A word built by SyntaxFactory carries no trivia, so without a separator it would run into the command name
        // or the word before it. Words that bring their own leading trivia keep the spacing they were given.
        var replacements = arguments.Select(SyntaxFactory.WithLeadingSpace).ToArray();

        var elements = new List<ShellSyntaxNode>(Elements.Count);
        var seenName = false;
        var inserted = false;
        foreach (var child in Elements)
        {
            if (child is not ShellWordSyntax)
            {
                elements.Add(child);
                continue;
            }

            if (!seenName)
            {
                seenName = true;
                elements.Add(child);
                continue;
            }

            if (!inserted)
            {
                inserted = true;
                elements.AddRange(replacements);
            }
        }

        if (!inserted)
        {
            elements.AddRange(replacements);
        }

        return WithElements(new SyntaxList<ShellSyntaxNode>(elements));
    }

    /// <summary>The command name with quotes and escapes resolved, or <see langword="null"/> when it needs runtime expansion.</summary>
    /// <remarks>
    /// The PowerShell call operator is a word of the command: the name of <c>&amp; "iex" x</c> is <c>&amp;</c>. Use
    /// <see cref="InvokedNameValue"/> to find out which command runs.
    /// </remarks>
    public string? NameValue => Name?.Value;

    /// <summary>
    /// The PowerShell operator that runs the command, <c>&amp;</c> or <c>.</c>, or an absent token when the command has none.
    /// </summary>
    public SyntaxToken InvocationOperator
        => Name?.Parts is [ShellLiteralWordPartSyntax { TextToken: var token }] && token.Kind() is SyntaxKind.AmpersandToken or SyntaxKind.DotToken ? token : default;

    /// <summary>
    /// The word that names what the command runs: the one after <see cref="InvocationOperator"/> when there is an operator,
    /// and <see cref="Name"/> otherwise.
    /// </summary>
    public ShellWordSyntax? InvokedName
        => InvocationOperator.IsPresent() ? Elements.OfType<ShellWordSyntax>().Skip(1).FirstOrDefault() : Name;

    /// <summary>
    /// The value of <see cref="InvokedName"/>, or <see langword="null"/> when it needs runtime expansion: <c>iex</c> for
    /// <c>iex x</c>, <c>&amp; 'iex' x</c>, and <c>. iex x</c>.
    /// </summary>
    public string? InvokedNameValue => InvokedName?.Value;
}
