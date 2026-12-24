using System.Security.Cryptography;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>The content of a version of a source file.</summary>
/// <param name="Hash">The hash of the file, comparable with the one of the PDB.</param>
/// <param name="Text">The decoded text, which gives back the same bytes when it is encoded.</param>
/// <param name="Preamble">The byte order mark of the file, or an empty value when it has none.</param>
internal sealed record SourceFileContent(string Hash, SourceText Text, ReadOnlyMemory<byte> Preamble)
{
    /// <summary>Decodes a source file, and checks that writing it back does not change the characters that are not edited.</summary>
    /// <param name="fileEncoding">The encoding of the file when it has no byte order mark, or <see langword="null"/> for UTF-8.</param>
    /// <exception cref="InlineSnapshotException">The file does not use the encoding.</exception>
    public static SourceFileContent Create(FullPath path, byte[] bytes, Encoding? fileEncoding)
    {
        SourceText text;
        byte[] encoded;
        try
        {
            text = SourceText.From(bytes, bytes.Length, fileEncoding);
            encoded = GetEncoding(text).GetBytes(text.ToString());
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException)
        {
            throw CreateInvalidEncodingException(path, fileEncoding ?? Encoding.UTF8, ex);
        }

        // The compiler falls back to the code page of the system or to <CodePage> for a file that is not valid UTF-8, so the
        // project builds. The decoder replaces the invalid bytes, and they would be lost.
        var encoding = GetEncoding(text);
        if (!bytes.AsSpan().EndsWith(encoded))
            throw CreateInvalidEncodingException(path, encoding, innerException: null);

        var preamble = bytes.AsMemory(0, bytes.Length - encoded.Length);
        if (!preamble.IsEmpty && !preamble.Span.SequenceEqual(encoding.GetPreamble()))
            throw CreateInvalidEncodingException(path, encoding, innerException: null);

        return new SourceFileContent(ComputeHash(bytes), text, preamble);
    }

    public static string ComputeHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>Encodes a new text of the source file, with the encoding and the byte order mark that the file already has.</summary>
    /// <exception cref="InlineSnapshotException">The encoding cannot represent the text.</exception>
    public byte[] Encode(FullPath path, string text)
    {
        // The default behavior of an encoding is to replace the characters it does not support, such as with '?'
        var encoding = (Encoding)GetEncoding(Text).Clone();
        encoding.EncoderFallback = EncoderFallback.ExceptionFallback;
        try
        {
            return [.. Preamble.Span, .. encoding.GetBytes(text)];
        }
        catch (EncoderFallbackException ex)
        {
            var character = ex.CharUnknownHigh != default ? char.ConvertToUtf32(ex.CharUnknownHigh, ex.CharUnknownLow) : ex.CharUnknown;
            throw new InlineSnapshotException($"""
                Cannot update '{path}': the encoding '{encoding.WebName}' cannot represent the character U+{character:X4}, so the file is not modified.
                Convert the file to an encoding that supports the snapshot, such as UTF-8, and set '{nameof(InlineSnapshotSettings)}.{nameof(InlineSnapshotSettings.FileEncoding)}' accordingly.
                """, ex);
        }
    }

    private static Encoding GetEncoding(SourceText text) => text.Encoding ?? Encoding.UTF8;

    private static InlineSnapshotException CreateInvalidEncodingException(FullPath path, Encoding encoding, Exception? innerException) => new($"""
        Cannot update '{path}': the file cannot be read as '{encoding.WebName}' without losing characters, so it is not modified.
        Set '{nameof(InlineSnapshotSettings)}.{nameof(InlineSnapshotSettings.FileEncoding)}' to the encoding of the source file, or convert the file to UTF-8.
        """, innerException);
}
