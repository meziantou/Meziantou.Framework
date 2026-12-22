using System.Buffers.Binary;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>Builds the decoders of a folder: each coder reads the packed streams or the outputs of the coders bound to it.</summary>
internal static class SevenZipFolderDecoder
{
    private const int PackBufferSize = 64 * 1024;

    /// <summary>
    /// The size of the buffers of the decoders, which do not depend on the archive, that is not counted in
    /// <see cref="ArchiveReaderOptions.MaxMemoryUsage"/>: a small limit still reads the archives that use a small dictionary.
    /// </summary>
    private const long UncountedBufferSize = 8 * 1024 * 1024;

    /// <summary>The size of the output of the inner coders that is accepted whatever the size of the folder is.</summary>
    private const long MinInnerOutputSize = 1024 * 1024;

    /// <summary>Opens the output of a folder, limited to its unpack size. Nothing is decoded before the first read.</summary>
    /// <param name="archive">The stream that contains the packed streams.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="context">The password and the limits.</param>
    /// <param name="sourceLock">The lock to hold to use <paramref name="archive"/>, or <see langword="null"/> when no other thread uses it.</param>
    /// <param name="memoryPool">The pool that keeps the memory of the PPMd model of the previous folder, or <see langword="null"/>.</param>
    /// <exception cref="InvalidDataException">The folder exceeds a limit, or the properties of a coder are invalid.</exception>
    public static Stream Open(Stream archive, SevenZipFolder folder, SevenZipDecoderContext context, Lock? sourceLock = null, PpmdMemoryPool? memoryPool = null)
    {
        CheckMemoryUsage(folder, context.MaxMemoryUsage);
        CheckInnerOutputs(folder);
        memoryPool?.Trim(GetLargestPpmdModelSize(folder));
        return OpenCoder(archive, folder, folder.MainOutStream, context, sourceLock, memoryPool);
    }

    /// <summary>Gets the size of the largest PPMd model of a folder, or 0.</summary>
    private static uint GetLargestPpmdModelSize(SevenZipFolder folder)
    {
        var result = 0u;
        foreach (var coder in folder.Coders)
        {
            if (coder.MethodId is SevenZipMethodId.Ppmd && coder.Properties.Length >= 5)
            {
                result = Math.Max(result, BinaryPrimitives.ReadUInt32LittleEndian(coder.Properties.AsSpan(1)));
            }
        }

        return result;
    }

    /// <summary>Gets the memory that all the decoders of a folder allocate: the dictionaries and the models, and the buffers.</summary>
    public static (long Dictionaries, long Buffers) GetMemoryUsage(SevenZipFolder folder)
    {
        long dictionaries = 0;
        long buffers = 0;
        for (var i = 0; i < folder.Coders.Length; i++)
        {
            var usage = SevenZipCoders.GetMemoryUsage(folder.Coders[i], folder.UnpackSizes[i]);
            dictionaries += usage.Dictionary;
            buffers += usage.Buffers + (2L * PackBufferSize * folder.Coders[i].InStreamCount);
        }

        return (dictionaries, buffers);
    }

    /// <summary>
    /// Rejects a folder whose decoders need more memory than <see cref="ArchiveReaderOptions.MaxMemoryUsage"/> together. The
    /// decoders allocate the dictionary as the output grows, so a dictionary larger than the output only uses the size of
    /// the output.
    /// </summary>
    private static void CheckMemoryUsage(SevenZipFolder folder, long maxMemoryUsage)
    {
        var (dictionaries, buffers) = GetMemoryUsage(folder);
        var total = dictionaries + Math.Max(0, buffers - UncountedBufferSize);
        if (total > maxMemoryUsage)
            throw new InvalidDataException($"The coders of a folder of the 7z archive need {total} bytes of memory, more than the {maxMemoryUsage} bytes allowed by MaxMemoryUsage.");
    }

    /// <summary>
    /// Rejects a folder whose inner coders (the ones whose output is the input of another coder) decode much more data than
    /// the folder has. Their output is compressed or filtered data, about as large as the content at most. The sizes of the
    /// entries do not show it: a chain of coders could decode any amount of data for an entry of 1 byte.
    /// </summary>
    private static void CheckInnerOutputs(SevenZipFolder folder)
    {
        if (folder.Coders.Length is 1)
            return;

        var expected = 2 * ((decimal)folder.UnpackSize + folder.TotalPackSize);
        decimal total = 0;
        for (var i = 0; i < folder.Coders.Length; i++)
        {
            if (i != folder.MainOutStream)
            {
                total += folder.UnpackSizes[i];
            }
        }

        if (total > MinInnerOutputSize + (expected * (folder.Coders.Length - 1)))
            throw new InvalidDataException($"The inner coders of a folder of the 7z archive decode {total} bytes, for a content of {folder.UnpackSize} bytes.");
    }

    private static SevenZipLimitedStream OpenCoder(Stream archive, SevenZipFolder folder, int coderIndex, SevenZipDecoderContext context, Lock? sourceLock, PpmdMemoryPool? memoryPool)
    {
        var coder = folder.Coders[coderIndex];
        var inputs = new Stream[coder.InStreamCount];
        var lengths = new long[inputs.Length];
        PrefetchingReadStream[] buffers = [];
        try
        {
            var first = folder.GetFirstInStream(coderIndex);
            for (var i = 0; i < inputs.Length; i++)
            {
                var inIndex = first + i;
                var pairIndex = Array.FindIndex(folder.BindPairs, pair => pair.InIndex == inIndex);
                if (pairIndex >= 0)
                {
                    var innerIndex = folder.BindPairs[pairIndex].OutIndex;
                    inputs[i] = OpenCoder(archive, folder, innerIndex, context, sourceLock, memoryPool);
                    lengths[i] = folder.UnpackSizes[innerIndex];
                }
                else
                {
                    var packIndex = Array.IndexOf(folder.PackedStreams, inIndex);
                    inputs[i] = new BufferedStream(new SevenZipPackedStream(archive, folder.PackOffsets[packIndex], folder.PackSizes[packIndex], sourceLock), PackBufferSize);
                    lengths[i] = folder.PackSizes[packIndex];
                }
            }

            var unpackSize = folder.UnpackSizes[coderIndex];
            Stream decoder;
            if (SevenZipCoders.GetInputProfile(coder.MethodId) is { } profile)
            {
                buffers = Array.ConvertAll(inputs, input => new PrefetchingReadStream(input));
                decoder = new SevenZipPrefetchingDecoderStream(SevenZipCoders.CreateDecoder(coder, buffers, unpackSize, context, memoryPool), inputs, buffers, lengths, profile);
            }
            else
            {
                decoder = SevenZipCoders.CreateDecoder(coder, inputs, unpackSize, context, memoryPool);
            }

            return new SevenZipLimitedStream(decoder, unpackSize);
        }
        catch
        {
            foreach (var stream in buffers.Concat(inputs))
            {
                stream?.Dispose();
            }

            throw;
        }
    }
}
