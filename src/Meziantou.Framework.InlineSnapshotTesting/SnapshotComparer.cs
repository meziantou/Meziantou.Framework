using System.Buffers;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>Provides methods for comparing and normalizing snapshot values.</summary>
public abstract class SnapshotComparer
{
    /// <summary>Gets the default snapshot comparer that normalizes whitespace and compares line by line.</summary>
    public static SnapshotComparer Default { get; } = new DefaultSnapshotComparer();

    /// <summary>
    /// Gets a snapshot comparer that compares the values exactly, using an ordinal comparison, without normalizing
    /// line endings, tabs or whitespace-only lines.
    /// </summary>
    public static SnapshotComparer Ordinal { get; } = new OrdinalSnapshotComparer();

    /// <summary>Normalizes a snapshot value before comparison. The default implementation returns the value unchanged.</summary>
    /// <param name="value">The value to normalize.</param>
    /// <returns>The normalized value.</returns>
    public virtual string? NormalizeValue(string? value) => value;

    /// <summary>Determines whether two snapshot values are equal.</summary>
    /// <param name="actual">The actual snapshot value.</param>
    /// <param name="expected">The expected snapshot value.</param>
    /// <returns>true if the values are equal; otherwise, false.</returns>
    public abstract bool AreEqual(string? actual, string? expected);

    private sealed class OrdinalSnapshotComparer : SnapshotComparer
    {
        public override bool AreEqual(string? actual, string? expected) => string.Equals(actual, expected, StringComparison.Ordinal);
    }

    private sealed class DefaultSnapshotComparer : SnapshotComparer
    {
        // The tabs, and the line breaks other than \n, as StringUtils.EnumerateLines splits the lines
        private static readonly SearchValues<char> NonNormalizedCharacters = SearchValues.Create("\t\r\f\u0085\u2028\u2029");

        public override string? NormalizeValue(string? value)
        {
            if (value is null)
                return null;

            if (IsAlreadyNormalized(value))
                return value;

            var sb = new StringBuilder(value.Length);
            foreach (var (line, eol) in StringUtils.EnumerateLines(value))
            {
                if (!line.IsWhiteSpace())
                {
                    if (!line.Contains('\t'))
                    {
                        sb.Append(line);
                    }
                    else
                    {
                        foreach (var c in line)
                        {
                            if (c == '\t')
                            {
                                sb.Append("    ");
                            }
                            else
                            {
                                sb.Append(c);
                            }
                        }
                    }
                }

                if (!eol.IsEmpty)
                {
                    sb.Append('\n');
                }
            }

            return sb.ToString();
        }

        public override bool AreEqual(string? actual, string? expected) => actual == expected;

        /// <summary>
        /// Reports whether normalizing would hand back the value unchanged, which is the common case: the
        /// serializers emit LF-separated text with no tabs and no whitespace-only lines, and the compiler
        /// has already stripped the indentation of a raw string literal. Scanning costs nothing, while
        /// normalizing builds a string as large as the snapshot for both the actual and the expected value
        /// on every assertion.
        /// </summary>
        private static bool IsAlreadyNormalized(string value)
        {
            var remaining = value.AsSpan();
            if (remaining.ContainsAny(NonNormalizedCharacters))
                return false;

            // Without any other line break, the lines are separated by \n only
            while (true)
            {
                var endOfLine = remaining.IndexOf('\n');
                var line = endOfLine < 0 ? remaining : remaining[..endOfLine];
                if (!line.IsEmpty && line.IsWhiteSpace())
                    return false;

                if (endOfLine < 0)
                    return true;

                remaining = remaining[(endOfLine + 1)..];
            }
        }
    }
}
