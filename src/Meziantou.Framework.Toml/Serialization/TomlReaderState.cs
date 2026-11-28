using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Serialization;

/// <summary>
/// The position of a <see cref="TomlReader"/> on a token, returned by <see cref="TomlReader.CurrentState"/>. Getting it does
/// not compute the location of the token in the document: <see cref="Span"/> computes it when it is read, for example to
/// report an error.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct TomlReaderState : IEquatable<TomlReaderState>
{
    private readonly TomlSourceSpan? _span;
    private readonly TomlReader? _reader;
    private readonly int _row;
    private readonly TomlReader.TokenSource _source;

    internal TomlReaderState(TomlTokenType tokenType, int position, TomlReader reader, int row, TomlReader.TokenSource source)
    {
        TokenType = tokenType;
        Position = position;
        _reader = reader;
        _row = row;
        _source = source;
        _span = null;
    }

    internal TomlReaderState(TomlTokenType tokenType, TomlSourceSpan? span, int position, TomlReader reader)
    {
        TokenType = tokenType;
        Position = position;
        _reader = reader;
        _row = -1;
        _source = TomlReader.TokenSource.Document;
        _span = span;
    }

    /// <summary>Gets the type of the token.</summary>
    public TomlTokenType TokenType { get; }

    /// <summary>Gets the location of the token in the document, or <see langword="null"/> when it is unknown. It is computed each time it is read.</summary>
    public TomlSourceSpan? Span => _row >= 0 && _reader is not null ? _reader.ComputeSpan(_row, _source) : _span;

    internal int Position { get; }

    internal TomlReader? Reader => _reader;

    /// <summary>Determines whether two states are the same token of the same reader.</summary>
    public static bool operator ==(TomlReaderState left, TomlReaderState right) => left.Equals(right);

    /// <summary>Determines whether two states are not the same token of the same reader.</summary>
    public static bool operator !=(TomlReaderState left, TomlReaderState right) => !left.Equals(right);

    /// <summary>Determines whether the state is the same token of the same reader.</summary>
    public bool Equals(TomlReaderState other) => ReferenceEquals(_reader, other._reader) && Position == other.Position && TokenType == other.TokenType;

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is TomlReaderState other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_reader is null ? 0 : RuntimeHelpers.GetHashCode(_reader), Position, TokenType);
}
