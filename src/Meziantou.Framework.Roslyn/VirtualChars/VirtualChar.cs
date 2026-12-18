#if !MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS
#pragma warning disable
#endif
#nullable enable
using System;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Roslyn;

// Based on https://github.com/dotnet/roslyn/blob/542d71d29d5417c9bd8910eebed4f9ff6acdd402/src/Workspaces/SharedUtilitiesAndExtensions/Compiler/Core/EmbeddedLanguages/VirtualChars/VirtualChar.cs (MIT license)

/// <summary>
/// A character of the value of a string or character literal, with the span of the source text that produces it.
/// For example, in the C# literal <c>"a\tb"</c>, the tab character is produced by the two characters <c>\t</c>.
/// </summary>
/// <remarks>
/// A character outside the Basic Multilingual Plane is two <see cref="VirtualChar"/>s, one for each UTF-16 code unit.
/// When it is written as an escape sequence such as <c>\U0001F600</c>, the high surrogate maps to the first 6 characters
/// of the escape sequence and the low surrogate to its last 4 characters.
/// </remarks>
#if !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE
[Microsoft.CodeAnalysis.Embedded]
#endif
internal readonly struct VirtualChar : IEquatable<VirtualChar>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VirtualChar"/> struct.
    /// </summary>
    /// <param name="value">The UTF-16 code unit of the value of the literal.</param>
    /// <param name="span">The span of the source text that produces the character. It cannot be empty.</param>
    public VirtualChar(char value, TextSpan span)
    {
        if (span.IsEmpty)
            throw new ArgumentException("The span cannot be empty.", nameof(span));

        Value = value;
        Span = span;
    }

    /// <summary>Gets the UTF-16 code unit of the value of the literal.</summary>
    public char Value { get; }

    /// <summary>Gets the span of the source text that produces the character.</summary>
    public TextSpan Span { get; }

    public static bool operator ==(VirtualChar left, VirtualChar right) => left.Equals(right);

    public static bool operator !=(VirtualChar left, VirtualChar right) => !left.Equals(right);

    public static bool operator ==(VirtualChar left, char right) => left.Value == right;

    public static bool operator !=(VirtualChar left, char right) => left.Value != right;

    public bool Equals(VirtualChar other) => Value == other.Value && Span == other.Span;

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is VirtualChar other && Equals(other);

    public override int GetHashCode() => (Value * 397) ^ Span.GetHashCode();

    public override string ToString() => Value.ToString();
}
