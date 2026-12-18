#if !MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS
#pragma warning disable
#endif
#nullable enable
using System;
using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Roslyn;

// Based on https://github.com/dotnet/roslyn/blob/542d71d29d5417c9bd8910eebed4f9ff6acdd402/src/Workspaces/SharedUtilitiesAndExtensions/Compiler/Core/EmbeddedLanguages/VirtualChars/VirtualCharSequence.cs (MIT license)

/// <summary>
/// The characters of the value of a string or character literal, each with the span of the source text that produces it.
/// </summary>
/// <remarks>
/// The <see langword="default"/> value represents a literal that could not be converted, see <see cref="IsDefault"/>.
/// </remarks>
#if !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE
[Microsoft.CodeAnalysis.Embedded]
#endif
internal readonly struct VirtualCharSequence
{
    /// <summary>
    /// When not <see langword="null"/>, the characters are the ones of this text, from <see cref="_start"/>: each one is
    /// produced by a single character of the source text, at <see cref="_textPosition"/> plus its index in the text.
    /// </summary>
    private readonly string? _text;
    private readonly int _textPosition;
    private readonly ImmutableArray<VirtualChar> _chars;
    private readonly int _start;

    private VirtualCharSequence(string text, int textPosition, int start, int length)
    {
        _text = text;
        _textPosition = textPosition;
        _chars = default;
        _start = start;
        Length = length;
    }

    private VirtualCharSequence(ImmutableArray<VirtualChar> chars, int start, int length)
    {
        _text = null;
        _textPosition = 0;
        _chars = chars;
        _start = start;
        Length = length;
    }

    /// <summary>Gets an empty sequence.</summary>
    public static VirtualCharSequence Empty => new(ImmutableArray<VirtualChar>.Empty, 0, 0);

    /// <summary>Gets the number of characters of the sequence.</summary>
    public int Length { get; }

    /// <summary>Gets a value indicating whether the sequence is the <see langword="default"/> value, which represents a literal that could not be converted.</summary>
    public bool IsDefault => _text is null && _chars.IsDefault;

    /// <summary>Gets a value indicating whether the sequence has no characters.</summary>
    public bool IsEmpty => Length == 0;

    /// <summary>Gets a value indicating whether the sequence is the <see langword="default"/> value or has no characters.</summary>
    public bool IsDefaultOrEmpty => IsDefault || IsEmpty;

    /// <summary>Gets the character at the specified index.</summary>
    /// <param name="index">The index of the character in the sequence.</param>
    public VirtualChar this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Length)
                throw new ArgumentOutOfRangeException(nameof(index));

            if (_text is not null)
                return new VirtualChar(_text[_start + index], new TextSpan(_textPosition + _start + index, 1));

            return _chars[_start + index];
        }
    }

    /// <summary>
    /// Creates a sequence from characters ordered by their spans.
    /// </summary>
    public static VirtualCharSequence Create(ImmutableArray<VirtualChar> chars)
    {
        if (chars.IsDefault)
            throw new ArgumentException("The array cannot be the default value.", nameof(chars));

        return new VirtualCharSequence(chars, 0, chars.Length);
    }

    /// <summary>
    /// Creates a sequence from a text whose characters each map to one character of the source text.
    /// </summary>
    /// <param name="position">The position of the first character of <paramref name="text"/> in the source text.</param>
    /// <param name="text">The text.</param>
    public static VirtualCharSequence Create(int position, string text)
    {
        return new VirtualCharSequence(text, position, 0, text.Length);
    }

    /// <summary>
    /// Gets the characters of the sequence at the specified indices.
    /// </summary>
    /// <param name="span">The indices of the characters in this sequence (not positions in the source text).</param>
    public VirtualCharSequence GetSubSequence(TextSpan span)
    {
        if (IsDefault)
            throw new InvalidOperationException("The sequence is the default value.");

        if (span.End > Length)
            throw new ArgumentOutOfRangeException(nameof(span));

        if (_text is not null)
            return new VirtualCharSequence(_text, _textPosition, _start + span.Start, span.Length);

        return new VirtualCharSequence(_chars, _start + span.Start, span.Length);
    }

    /// <summary>
    /// Finds the character whose span contains a position of the source text.
    /// </summary>
    /// <param name="position">The position in the source text.</param>
    /// <returns>The character whose span contains <paramref name="position"/>, or <see langword="null"/> if there is none.</returns>
    public VirtualChar? Find(int position)
    {
        var low = 0;
        var high = Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) >> 1);
            var ch = this[middle];
            if (position < ch.Span.Start)
            {
                high = middle - 1;
            }
            else if (position >= ch.Span.End)
            {
                low = middle + 1;
            }
            else
            {
                return ch;
            }
        }

        return null;
    }

    /// <summary>
    /// Creates the string made of the characters of the sequence.
    /// </summary>
    public string CreateString()
    {
        if (_text is not null)
            return _text.Substring(_start, Length);

        var sb = new StringBuilder(Length);
        foreach (var ch in this)
        {
            sb.Append(ch.Value);
        }

        return sb.ToString();
    }

    /// <summary>Returns an enumerator over the characters of the sequence.</summary>
    public Enumerator GetEnumerator() => new(this);

    /// <summary>Enumerates the characters of a <see cref="VirtualCharSequence"/>.</summary>
    public struct Enumerator
    {
        private readonly VirtualCharSequence _sequence;
        private int _index;

        internal Enumerator(VirtualCharSequence sequence)
        {
            _sequence = sequence;
            _index = -1;
        }

        /// <summary>Gets the current character.</summary>
        public readonly VirtualChar Current => _sequence[_index];

        /// <summary>Advances to the next character.</summary>
        public bool MoveNext() => ++_index < _sequence.Length;
    }
}
