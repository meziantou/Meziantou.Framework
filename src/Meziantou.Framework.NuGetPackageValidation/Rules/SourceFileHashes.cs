using System.Security.Cryptography;

namespace Meziantou.Framework.NuGetPackageValidation.Rules;

/// <summary>The hashes of a source file: as it was downloaded, and with its line endings replaced by <c>CRLF</c> and by <c>LF</c>.
/// The line endings of the repository and the ones of the build machine can differ.</summary>
internal sealed class SourceFileHashes
{
    private readonly byte[][] _sha1;
    private readonly byte[][] _sha256;

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "SHA1 is not used for crypto")]
    public SourceFileHashes(ReadOnlySpan<byte> content)
    {
        if (content.Contains((byte)'\n'))
        {
            var crlf = ReplaceLineEndings(content, "\r\n"u8);
            var lf = ReplaceLineEndings(content, "\n"u8);
            _sha1 = [SHA1.HashData(content), SHA1.HashData(crlf), SHA1.HashData(lf)];
            _sha256 = [SHA256.HashData(content), SHA256.HashData(crlf), SHA256.HashData(lf)];
        }
        else
        {
            _sha1 = [SHA1.HashData(content)];
            _sha256 = [SHA256.HashData(content)];
        }
    }

    public bool MatchSha1(ReadOnlySpan<byte> expectedHash) => Match(_sha1, expectedHash);

    public bool MatchSha256(ReadOnlySpan<byte> expectedHash) => Match(_sha256, expectedHash);

    private static bool Match(byte[][] hashes, ReadOnlySpan<byte> expectedHash)
    {
        foreach (var hash in hashes)
        {
            if (expectedHash.SequenceEqual(hash))
                return true;
        }

        return false;
    }

    private static byte[] ReplaceLineEndings(ReadOnlySpan<byte> content, ReadOnlySpan<byte> newLine)
    {
        using var result = new MemoryStream(capacity: content.Length);
        while (content.IndexOf((byte)'\n') is >= 0 and var index)
        {
            var isCrlf = index > 0 && content[index - 1] == (byte)'\r';
            result.Write(content[..(isCrlf ? index - 1 : index)]);
            result.Write(newLine);
            content = content[(index + 1)..];
        }

        result.Write(content);
        return result.ToArray();
    }
}
