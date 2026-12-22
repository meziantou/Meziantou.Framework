using System.Collections.Immutable;
using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Syntax;

/// <summary>Works out what changed between two trees by comparing the immutable nodes behind them.</summary>
/// <remarks>
/// <para>
/// Two subtrees that are the same instance are equal without looking inside, which is what makes this proportional to
/// what changed rather than to the size of the document when the new tree was derived from the old one and so shares its
/// untouched parts. When it was parsed again and shares nothing, the tokens are compared by their text.
/// </para>
/// <para>
/// A change covers whole tokens. The trivia around them is left out when it is the same.
/// </para>
/// </remarks>
internal static class SyntaxDiffer
{
    public static ImmutableArray<TextChange> GetChanges(SyntaxNode oldRoot, SyntaxNode newRoot)
    {
        var changes = new ChangeBuilder();

        // The walk keeps its own stack rather than recursing, so the depth of the document does not become the depth of
        // the call stack.
        var stack = new Stack<(GreenNode? Old, GreenNode? New, int OldStart)>();
        stack.Push((oldRoot.Green, newRoot.Green, oldRoot.Position));
        while (stack.TryPop(out var item))
        {
            var (oldNode, newNode, oldStart) = item;
            if (ReferenceEquals(oldNode, newNode))
                continue;

            // Once the shapes differ there is no useful pairing left, so only the tokens can be compared
            if (oldNode is null || newNode is null || oldNode.IsToken || newNode.IsToken || oldNode.RawKind != newNode.RawKind || oldNode.SlotCount != newNode.SlotCount)
            {
                CompareTokens(oldNode, newNode, oldStart, changes);
                continue;
            }

            // Pushed back to front so the children come off the stack in source order
            var childEnd = oldStart + oldNode.FullWidth;
            for (var i = oldNode.SlotCount - 1; i >= 0; i--)
            {
                var oldChild = oldNode.GetSlot(i);
                childEnd -= oldChild?.FullWidth ?? 0;
                stack.Push((oldChild, newNode.GetSlot(i), childEnd));
            }
        }

        return changes.ToImmutable();
    }

    /// <summary>Reports what is between the first and the last tokens that differ.</summary>
    private static void CompareTokens(GreenNode? oldNode, GreenNode? newNode, int oldStart, ChangeBuilder changes)
    {
        var oldTokens = GetTokens(oldNode);
        var newTokens = GetTokens(newNode);
        var max = Math.Min(oldTokens.Count, newTokens.Count);
        var prefix = 0;
        while (prefix < max && HaveSameText(oldTokens[prefix], newTokens[prefix]))
        {
            oldStart += oldTokens[prefix].FullWidth;
            prefix++;
        }

        var suffix = 0;
        while (suffix < max - prefix && HaveSameText(oldTokens[^(suffix + 1)], newTokens[^(suffix + 1)]))
        {
            suffix++;
        }

        var oldEnd = oldStart;
        for (var i = prefix; i < oldTokens.Count - suffix; i++)
        {
            oldEnd += oldTokens[i].FullWidth;
        }

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        for (var i = prefix; i < newTokens.Count - suffix; i++)
        {
            newTokens[i].WriteTo(writer);
        }

        var newText = writer.ToString();
        var skippedStart = 0;
        var skippedEnd = 0;
        if (prefix + suffix < oldTokens.Count && prefix + suffix < newTokens.Count)
        {
            if (HaveSameText(oldTokens[prefix].LeadingTrivia, newTokens[prefix].LeadingTrivia))
            {
                skippedStart = oldTokens[prefix].GetLeadingTriviaWidth();
            }

            if (HaveSameText(oldTokens[^(suffix + 1)].TrailingTrivia, newTokens[^(suffix + 1)].TrailingTrivia))
            {
                skippedEnd = oldTokens[^(suffix + 1)].GetTrailingTriviaWidth();
            }
        }

        changes.Add(TextSpan.FromBounds(oldStart + skippedStart, oldEnd - skippedEnd), newText.AsSpan(skippedStart, newText.Length - skippedStart - skippedEnd));
    }

    private static List<GreenToken> GetTokens(GreenNode? node)
    {
        var result = new List<GreenToken>();
        if (node is null)
            return result;

        var stack = new Stack<GreenNode>();
        stack.Push(node);
        while (stack.TryPop(out var current))
        {
            if (current is GreenToken token)
            {
                // A token without text has nothing to compare
                if (token.FullWidth > 0)
                {
                    result.Add(token);
                }

                continue;
            }

            for (var i = current.SlotCount - 1; i >= 0; i--)
            {
                if (current.GetSlot(i) is { } child)
                {
                    stack.Push(child);
                }
            }
        }

        return result;
    }

    private static bool HaveSameText(GreenToken left, GreenToken right)
        => ReferenceEquals(left, right)
            || (left.FullWidth == right.FullWidth
                && string.Equals(left.Text, right.Text, StringComparison.Ordinal)
                && HaveSameText(left.LeadingTrivia, right.LeadingTrivia)
                && HaveSameText(left.TrailingTrivia, right.TrailingTrivia));

    private static bool HaveSameText(GreenNode? left, GreenNode? right)
    {
        if (ReferenceEquals(left, right))
            return true;

        if (left is null || right is null)
            return (left ?? right)!.FullWidth == 0;

        if (left.FullWidth != right.FullWidth)
            return false;

        // The same text can be cut in different pieces of trivia
        var leftText = left.TerminalText ?? left.ToFullString();
        var rightText = right.TerminalText ?? right.ToFullString();

        return string.Equals(leftText, rightText, StringComparison.Ordinal);
    }

    /// <summary>Collects the changes, which come in source order, and joins the ones that touch.</summary>
    private sealed class ChangeBuilder
    {
        private readonly ImmutableArray<TextChange>.Builder _changes = ImmutableArray.CreateBuilder<TextChange>();
        private readonly StringBuilder _newText = new();
        private TextSpan? _span;

        public void Add(TextSpan span, ReadOnlySpan<char> newText)
        {
            if (span.IsEmpty && newText.IsEmpty)
                return;

            if (_span is { } current && current.End == span.Start)
            {
                _span = TextSpan.FromBounds(current.Start, span.End);
            }
            else
            {
                Flush();
                _span = span;
            }

            _newText.Append(newText);
        }

        public ImmutableArray<TextChange> ToImmutable()
        {
            Flush();

            return _changes.DrainToImmutable();
        }

        private void Flush()
        {
            if (_span is { } span)
            {
                _changes.Add(new TextChange(span, _newText.ToString()));
            }

            _newText.Clear();
            _span = null;
        }
    }
}
