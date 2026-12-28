using System.Buffers;
using System.Security.Cryptography;

namespace Meziantou.Framework.NuGetPackageValidation.Rules;

/// <summary>The hashes of a source file: as it was downloaded, and with its line endings replaced by <c>CRLF</c> and by <c>LF</c>.
/// The line endings of the repository and the ones of the build machine can differ.</summary>
internal sealed class SourceFileHashes
{
    private readonly byte[][] _sha1;
    private readonly byte[][] _sha256;

    public SourceFileHashes(ReadOnlySpan<byte> content)
    {
        using var builder = new Builder();
        builder.Append(content);
        (_sha1, _sha256) = builder.GetHashes();
    }

    private SourceFileHashes(Builder builder)
    {
        (_sha1, _sha256) = builder.GetHashes();
    }

    /// <summary>Computes the hashes of a file without keeping its content in memory.</summary>
    /// <exception cref="InvalidDataException">The file is larger than <paramref name="maxSize"/>.</exception>
    public static async Task<SourceFileHashes> ComputeAsync(Stream stream, int maxSize, CancellationToken cancellationToken, int bufferSize = 32 * 1024)
    {
        using var builder = new Builder();
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            long size = 0;
            while (await stream.ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false) is > 0 and var read)
            {
                size += read;
                if (size > maxSize)
                    throw NuGetPackageValidationRule.CreateTooLargeException("The response", maxSize);

                builder.Append(buffer.AsSpan(0, read));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return new SourceFileHashes(builder);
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

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "SHA1 is not used for crypto")]
    private sealed class Builder : IDisposable
    {
        // As downloaded, with CRLF, with LF
        private readonly IncrementalHash[] _sha1 = [CreateHash(HashAlgorithmName.SHA1), CreateHash(HashAlgorithmName.SHA1), CreateHash(HashAlgorithmName.SHA1)];
        private readonly IncrementalHash[] _sha256 = [CreateHash(HashAlgorithmName.SHA256), CreateHash(HashAlgorithmName.SHA256), CreateHash(HashAlgorithmName.SHA256)];

        // The last character of the previous data is a CR, which can be the start of a CRLF
        private bool _hasPendingCarriageReturn;

        public void Append(ReadOnlySpan<byte> content)
        {
            if (content.IsEmpty)
                return;

            Append(0, content);
            AppendWithLineEndings(1, content, "\r\n"u8);
            AppendWithLineEndings(2, content, "\n"u8);
            _hasPendingCarriageReturn = content[^1] is (byte)'\r';
        }

        public (byte[][] Sha1, byte[][] Sha256) GetHashes()
        {
            if (_hasPendingCarriageReturn)
            {
                Append(1, "\r"u8);
                Append(2, "\r"u8);
                _hasPendingCarriageReturn = false;
            }

            return (Array.ConvertAll(_sha1, static hash => hash.GetHashAndReset()), Array.ConvertAll(_sha256, static hash => hash.GetHashAndReset()));
        }

        private void Append(int index, ReadOnlySpan<byte> content)
        {
            _sha1[index].AppendData(content);
            _sha256[index].AppendData(content);
        }

        private void AppendWithLineEndings(int index, ReadOnlySpan<byte> content, ReadOnlySpan<byte> newLine)
        {
            // Each byte can be a line feed, and there can be a pending CR
            var buffer = ArrayPool<byte>.Shared.Rent((content.Length * newLine.Length) + 1);
            var length = 0;
            if (_hasPendingCarriageReturn && content[0] is not (byte)'\n')
            {
                buffer[length++] = (byte)'\r';
            }

            while (content.IndexOf((byte)'\n') is >= 0 and var lineLength)
            {
                Write(content[..(lineLength > 0 && content[lineLength - 1] is (byte)'\r' ? lineLength - 1 : lineLength)], buffer, ref length);
                Write(newLine, buffer, ref length);
                content = content[(lineLength + 1)..];
            }

            Write(content is [.. var start, (byte)'\r'] ? start : content, buffer, ref length);
            Append(index, buffer.AsSpan(0, length));
            ArrayPool<byte>.Shared.Return(buffer);

            static void Write(ReadOnlySpan<byte> value, byte[] buffer, ref int length)
            {
                value.CopyTo(buffer.AsSpan(length));
                length += value.Length;
            }
        }

        private static IncrementalHash CreateHash(HashAlgorithmName name) => IncrementalHash.CreateHash(name);

        public void Dispose()
        {
            foreach (var hash in _sha1.Concat(_sha256))
            {
                hash.Dispose();
            }
        }
    }
}
