using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Serialization;

// A token of a captured value, with its decoded values
[StructLayout(LayoutKind.Auto)]
internal readonly struct TomlReaderToken
{
    public TomlReaderToken(
        TomlTokenType tokenType,
        TomlSourceSpan? span,
        string? rawText,
        TomlTriviaMetadata[]? leadingTrivia,
        TomlTriviaMetadata[]? trailingTrivia,
        string? propertyName,
        string? stringValue,
        long data,
        Utf8TomlTokenFlags flags,
        bool isInline,
        TomlDateTime dateTime,
        bool hasDateTime)
    {
        TokenType = tokenType;
        Span = span;
        RawText = rawText;
        LeadingTrivia = leadingTrivia;
        TrailingTrivia = trailingTrivia;
        PropertyName = propertyName;
        StringValue = stringValue;
        Data = data;
        Flags = flags;
        IsInline = isInline;
        DateTime = dateTime;
        HasDateTime = hasDateTime;
    }

    public TomlTokenType TokenType { get; }

    public TomlSourceSpan? Span { get; }

    public string? RawText { get; }

    public TomlTriviaMetadata[]? LeadingTrivia { get; }

    public TomlTriviaMetadata[]? TrailingTrivia { get; }

    public string? PropertyName { get; }

    public string? StringValue { get; }

    public long Data { get; }

    public Utf8TomlTokenFlags Flags { get; }

    public bool IsInline { get; }

    public TomlDateTime DateTime { get; }

    public bool HasDateTime { get; }
}
