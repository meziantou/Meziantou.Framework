using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Json.Internals;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Json.Syntax.InternalSyntax;

/// <summary>An object: braces around a comma-separated list of members.</summary>
internal sealed class JsonObjectSyntax : JsonValueSyntax
{
    private readonly GreenNode _openBraceToken;
    private readonly GreenNode? _members;
    private readonly GreenNode _closeBraceToken;

    public JsonObjectSyntax(GreenNode openBraceToken, GreenNode? members, GreenNode closeBraceToken)
        : this(openBraceToken, members, closeBraceToken, diagnostics: null, annotations: null)
    {
    }

    private JsonObjectSyntax(GreenNode openBraceToken, GreenNode? members, GreenNode closeBraceToken, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(SyntaxKind.JsonObject, diagnostics, annotations)
    {
        SlotCount = 3;
        AdjustFlagsAndWidth(openBraceToken);
        _openBraceToken = openBraceToken;
        AdjustFlagsAndWidth(members);
        _members = members;
        AdjustFlagsAndWidth(closeBraceToken);
        _closeBraceToken = closeBraceToken;
    }

    internal override GreenNode? GetSlot(int index) => index switch
    {
        0 => _openBraceToken,
        1 => _members,
        2 => _closeBraceToken,
        _ => null,
    };

    internal override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots) => new JsonObjectSyntax(RequiredSlot(slots[0]), slots[1], RequiredSlot(slots[2]), GetDiagnostics(), GetAnnotations());

    internal override bool IsSeparatedListSlot(int index) => index is 1;
    internal override bool CanContain(int index, GreenNode child) => index is 1 && child is JsonMemberSyntax;

    /// <summary>Whether a name is already used depends on the other members, so it is worked out again when one changes.</summary>
    internal override SyntaxDiagnosticInfo[] RefreshDiagnostics(SyntaxDiagnosticInfo[] diagnostics)
    {
        var duplicates = FindDuplicateNames(GreenNodeList.ToArray(_members), _openBraceToken.FullWidth);
        if (duplicates is null && !Array.Exists(diagnostics, IsDuplicateName))
            return diagnostics;

        var result = diagnostics.Where(diagnostic => !IsDuplicateName(diagnostic)).ToList();
        foreach (var (position, nameToken) in duplicates ?? [])
        {
            result.Add(new SyntaxDiagnosticInfo(position, nameToken.Text.Length, JsonDiagnosticDescriptors.DuplicatePropertyName, nameToken.ValueText));
        }

        return [.. result.OrderBy(diagnostic => diagnostic.Offset)];

        static bool IsDuplicateName(SyntaxDiagnosticInfo diagnostic) => ReferenceEquals(diagnostic.Descriptor, JsonDiagnosticDescriptors.DuplicatePropertyName);
    }

    /// <summary>Finds every member whose name an earlier member of the same object already has.</summary>
    /// <remarks>
    /// RFC 8259 only says names should be unique, and readers disagree on which of two values they keep, so this is a
    /// warning rather than an error. The positions are worked out from the widths of the members, which is why a
    /// member taken from the previous tree is checked like any other.
    /// </remarks>
    /// <param name="members">The members and the commas between them.</param>
    /// <param name="membersStart">The position of the first member.</param>
    /// <returns>The names, with their positions, or <see langword="null"/> when there are none.</returns>
    public static List<(int Position, GreenToken NameToken)>? FindDuplicateNames(ReadOnlySpan<GreenNode?> members, int membersStart)
    {
        var memberCount = (members.Length + 1) / 2;
        if (memberCount < 2)
            return null;

        // Comparing each name with the ones before it costs nothing for the small objects most documents are made of.
        HashSet<string>? seen = memberCount > 8 ? new(StringComparer.Ordinal) : null;
        List<(int Position, GreenToken NameToken)>? result = null;
        var position = membersStart;
        for (var i = 0; i < members.Length; i++)
        {
            var item = members[i];
            if (i % 2 == 0 && GetNameToken(item) is { } nameToken)
            {
                var name = nameToken.ValueText;
                if (seen is null ? IsNameUsedBefore(members, i, name) : !seen.Add(name))
                {
                    (result ??= []).Add((position + nameToken.GetLeadingTriviaWidth(), nameToken));
                }
            }

            position += item?.FullWidth ?? 0;
        }

        return result;

        static bool IsNameUsedBefore(ReadOnlySpan<GreenNode?> members, int index, string name)
        {
            for (var i = 0; i < index; i += 2)
            {
                if (GetNameToken(members[i]) is { } other && string.Equals(other.ValueText, name, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

    }

    /// <summary>Determines whether a member has the name of one of the members at <paramref name="indexes"/>.</summary>
    /// <param name="members">The members and the commas between them.</param>
    /// <param name="indexes">Where the members to look for are in <paramref name="members"/>.</param>
    public static bool HasDuplicateNameOf(ReadOnlySpan<GreenNode?> members, ReadOnlySpan<int> indexes)
    {
        foreach (var index in indexes)
        {
            if (GetNameToken(members[index]) is not { } nameToken)
                continue;

            var name = nameToken.ValueText;
            for (var i = 0; i < members.Length; i += 2)
            {
                if (i != index && GetNameToken(members[i]) is { } other && string.Equals(other.ValueText, name, StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    /// <summary>Gets the token whose value is the name of a member, or <see langword="null"/> when it has no reliable one.</summary>
    /// <remarks>A name that is missing, or too broken to have a reliable value, is already reported for that.</remarks>
    private static GreenToken? GetNameToken(GreenNode? member)
        => member is JsonMemberSyntax && member.GetSlot(0) is GreenToken { IsMissing: false } token && token.GetDiagnostics().Length == 0 ? token : null;

    internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new JsonObjectSyntax(_openBraceToken, _members, _closeBraceToken, diagnostics, GetAnnotations());
    internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new JsonObjectSyntax(_openBraceToken, _members, _closeBraceToken, GetDiagnostics(), annotations);
    internal override SyntaxNode CreateRed(SyntaxNode? parent, int position) => new Json.JsonObjectSyntax(this, parent, position);
}
