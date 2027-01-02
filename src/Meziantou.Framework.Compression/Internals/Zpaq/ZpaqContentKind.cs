using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>What is known of the content of a block, to choose how it is compressed.</summary>
/// <param name="Redundancy">The estimated redundancy, from 0 for noise to 255.</param>
/// <param name="IsText">Whether a large part of the content is text.</param>
/// <param name="IsX86">Whether a large part of the content is x86 code.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ZpaqContentKind(int Redundancy, bool IsText, bool IsX86);
