using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email;

/// <summary>An email address and its display name, such as <c>"Alice" &lt;alice@example.com&gt;</c> ([RFC 5322] 3.4).</summary>
public sealed class MailboxAddress : IEquatable<MailboxAddress>
{
    /// <summary>Initializes a new instance of the <see cref="MailboxAddress"/> class.</summary>
    /// <param name="name">The display name, or <see langword="null"/>.</param>
    /// <param name="address">The address, such as <c>alice@example.com</c>.</param>
    public MailboxAddress(string? name, string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        Name = string.IsNullOrEmpty(name) ? null : name;
        Address = address;
    }

    /// <summary>Gets the display name, or <see langword="null"/>.</summary>
    public string? Name { get; }

    /// <summary>Gets the address, without angle brackets, comments and spaces between its tokens. A local part that is a quoted string keeps its quotes, such as <c>"john doe"@example.com</c>, as they are part of the address.</summary>
    public string Address { get; }

    /// <summary>Parses a list of addresses, such as the value of a To header. The groups are flattened, and the entries that have no address, or several words after the <c>@</c>, are skipped.</summary>
    /// <param name="value">The value, with its encoded words.</param>
    /// <returns>The addresses.</returns>
    public static IReadOnlyList<MailboxAddress> ParseList(string? value)
    {
        var result = new List<MailboxAddress>();
        ParseTo(value, result);
        return result;
    }

    /// <summary>Parses a list of addresses and adds them to <paramref name="result"/>.</summary>
    internal static void ParseTo(string? value, List<MailboxAddress> result)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var tokenizer = new MimeTokenizer(value);
        while (!tokenizer.IsAtEnd)
        {
            tokenizer.SkipCfws();
            if (tokenizer.IsAtEnd)
            {
                break;
            }

            if (tokenizer.Current is ',' or ';')
            {
                tokenizer.Position++;
                continue;
            }

            var start = tokenizer.Position;
            if (tokenizer.TryReadAddress(inAngleBrackets: false, out var bareAddress))
            {
                // A comment after a bare address is used as its display name, as most clients do: alice@example.com (Alice)
                result.Add(new MailboxAddress(GetLastComment(value.AsSpan(start, tokenizer.Position - start)), bareAddress));
                continue;
            }

            var phrase = tokenizer.ReadPhrase("<,:;");
            if (tokenizer.IsAtEnd || tokenizer.Current is ',' or ';')
            {
                // An invalid bare address, possibly with spaces in its local part. The words after the @ are not joined: the
                // domain would be one that the header does not have.
                var at = phrase.IndexOf('@', StringComparison.Ordinal);
                var address = phrase.Replace(" ", "", StringComparison.Ordinal);
                if (address.Length > 0 && (at < 0 || !phrase.AsSpan(at).Contains(' ')))
                {
                    result.Add(new MailboxAddress(GetLastComment(value.AsSpan(start, tokenizer.Position - start)), address));
                }

                continue;
            }

            if (tokenizer.Current == ':')
            {
                // A group: the phrase is its name, the mailboxes follow until ';'
                tokenizer.Position++;
                continue;
            }

            // name <address>
            tokenizer.Position++;
            if (tokenizer.TryReadAddress(inAngleBrackets: true, out var angleAddress))
            {
                result.Add(new MailboxAddress(MimeEncoding.DecodeHeaderValue(phrase), angleAddress));
                continue;
            }

            var angle = tokenizer.ReadUntilClosingAngleBracket().ToString();

            // An obsolete route (@a,@b:local@domain) precedes the address
            var colon = angle.LastIndexOf(':', StringComparison.Ordinal);
            if (colon >= 0 && angle.StartsWith('@', StringComparison.Ordinal))
            {
                angle = angle[(colon + 1)..];
            }

            angle = angle.Trim();
            if (angle.Length > 0 || tokenizer.Position > start)
            {
                result.Add(new MailboxAddress(MimeEncoding.DecodeHeaderValue(phrase), angle));
            }
        }
    }

    private static string? GetLastComment(ReadOnlySpan<char> text) =>
        MimeTokenizer.GetLastComment(text)?.Trim() is { Length: > 0 } comment ? MimeEncoding.DecodeHeaderValue(comment) : null;

    /// <summary>Parses an address.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The address, or <see langword="null"/> when the value has none.</returns>
    public static MailboxAddress? Parse(string? value) => ParseList(value) is [var first, ..] ? first : null;

    /// <summary>Formats a list of addresses as the value of a header, with the display names encoded when they are not ASCII.</summary>
    /// <param name="addresses">The addresses.</param>
    /// <returns>The value of the header.</returns>
    public static string FormatList(IEnumerable<MailboxAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return string.Join(", ", addresses.Where(address => address.CanBeWritten).Select(address => address.ToHeaderValue()));
    }

    /// <summary>Formats a list of addresses as a text that <see cref="ParseList"/> reads: the display names are quoted when they need it, and not encoded.</summary>
    internal static string FormatDecodedList(IEnumerable<MailboxAddress> addresses)
    {
        return string.Join(", ", addresses.Where(address => address.CanBeWritten).Select(Format));

        static string Format(MailboxAddress address)
        {
            if (address.Name?.ReplaceLineEndings(" ") is not { } name)
            {
                return address.ToHeaderValue();
            }

            if (name.Contains("=?", StringComparison.Ordinal))
            {
                // It would be read as an encoded word
                name = MimeEncoding.EncodeHeaderText(name);
            }
            else if (name.AsSpan().ContainsAny("()<>[]:;@\\,.\"") || name.Split(' ').Any(word => word.Length == 0 || word.Any(char.IsWhiteSpace)))
            {
                name = "\"" + name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
            }

            return name + " <" + address.GetWritableAddress() + ">";
        }
    }

    /// <summary>Returns the address as the value of a header: the display name, encoded when it is not ASCII, and the address.</summary>
    /// <returns>The value of the header.</returns>
    public string ToHeaderValue()
    {
        var address = GetWritableAddress();
        // The reader removes the whitespace of a bare address: char.IsWhiteSpace, such as U+00A0 or U+2003, not only the spaces and tabs
        var needsAngleBrackets = address.AsSpan().IndexOfAny(",;:()\"[]") >= 0 || address.Any(char.IsWhiteSpace);
        if (Name is null)
        {
            return needsAngleBrackets ? "<" + address + ">" : address;
        }

        var name = MimeEncoding.NeedsEncodedWords(Name) ? MimeEncoding.EncodeHeaderText(Name) : MimeTokenizer.Quote(Name, "()<>[]:;@\\,.\"");
        return name + " <" + address + ">";
    }

    /// <summary>Gets whether the address is not empty once the characters a header cannot contain are removed; a header cannot contain an empty address.</summary>
    internal bool CanBeWritten => GetWritableAddress().Length > 0;

    /// <summary>Returns the address as it is written, without its angle brackets: the characters that end it are quoted or removed.</summary>
    private string GetWritableAddress() => GetWritableAddress(Address);

    private static string GetWritableAddress(string address)
    {
        if (IsValidAddress(address))
        {
            return address;
        }

        if (address.AsSpan().IndexOfAny("<>\r\n") >= 0)
        {
            address = string.Concat(address.Where(c => c is not ('<' or '>' or '\r' or '\n')));
        }

        // A header is written on one line: its other line breaks, such as U+0085, are replaced the same way (MimeHeader)
        address = address.ReplaceLineEndings(" ");

        // In angle brackets, an address that starts with @ and contains a colon is read as an obsolete route followed by the
        // address after the last colon (<@a,@b:local@domain>): only that part can be written
        address = address.Trim();
        var colon = address.LastIndexOf(':', StringComparison.Ordinal);
        if (colon >= 0 && address.StartsWith('@', StringComparison.Ordinal) && !IsValidAddress(address))
        {
            address = address[(colon + 1)..].Trim();
        }

        // The local part is quoted when it has a character that an atom cannot contain, such as the ones of "john doe"@example.com
        var at = address.LastIndexOf('@', StringComparison.Ordinal);
        if (at > 0 && !IsValidAddress(address) && address.Take(at).Any(c => c != '.' && !MimeTokenizer.IsAtomCharacter(c)))
        {
            var quoted = "\"" + address[..at].Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" + address[at..];
            if (IsValidAddress(quoted))
            {
                return quoted;
            }
        }

        // A comment in the domain cannot be quoted, and a reader skips it: the address is written as it is read
        var tokenizer = new MimeTokenizer(address + ">");
        if (tokenizer.TryReadAddress(inAngleBrackets: true, out var result) && tokenizer.IsAtEnd)
        {
            return result;
        }

        // A comment or a quoted string that does not end would contain the closing angle bracket and the next addresses
        if (address.AsSpan().IndexOfAny("()\"") >= 0)
        {
            return GetWritableAddress(string.Concat(address.Where(c => c is not ('(' or ')' or '"'))));
        }

        return address;
    }

    /// <summary>Returns whether an address follows the syntax of [RFC 5322] 3.4.1, without whitespace or comments between its tokens.</summary>
    private static bool IsValidAddress(string address)
    {
        var tokenizer = new MimeTokenizer(address);
        return tokenizer.TryReadAddress(inAngleBrackets: false, out var result) && tokenizer.IsAtEnd && result == address;
    }

    /// <summary>Returns the display name and the address.</summary>
    /// <returns>The display name and the address.</returns>
    public override string ToString() => Name is null ? Address : Name + " <" + Address + ">";

    /// <inheritdoc />
    public bool Equals([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] MailboxAddress? other) => other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal) && string.Equals(Address, other.Address, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override bool Equals([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] object? obj) => Equals(obj as MailboxAddress);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name is null ? 0 : StringComparer.Ordinal.GetHashCode(Name), StringComparer.OrdinalIgnoreCase.GetHashCode(Address));
}
