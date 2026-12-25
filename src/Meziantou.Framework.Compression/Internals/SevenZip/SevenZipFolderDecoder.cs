using System.Buffers.Binary;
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
    /// <param name="maxDictionaryMemory">The memory that the dictionaries can use, when other folders are decoded at the same time: at least their size.</param>
    /// <exception cref="InvalidDataException">The folder exceeds a limit, or the properties of a coder are invalid.</exception>
    public static Stream Open(Stream archive, SevenZipFolder folder, SevenZipDecoderContext context, Lock? sourceLock = null, PpmdMemoryPool? memoryPool = null, long maxDictionaryMemory = long.MaxValue)
    {
        var growthMemory = GetGrowthMemory(folder, context.MaxMemoryUsage, maxDictionaryMemory);
        CheckInnerOutputs(folder);
        CheckKeys(folder);
        memoryPool?.Trim(GetLargestPpmdModelSize(folder));
        return OpenCoder(archive, folder, folder.MainOutStream, context, growthMemory, sourceLock, memoryPool);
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

    /// <summary>Gets the memory that all the decoders of a folder allocate.</summary>
    public static SevenZipMemoryUsage GetMemoryUsage(SevenZipFolder folder)
    {
        var result = default(SevenZipMemoryUsage);
        for (var i = 0; i < folder.Coders.Length; i++)
        {
            result += SevenZipCoders.GetMemoryUsage(folder.Coders[i], folder.UnpackSizes[i]);
            result += new SevenZipMemoryUsage(0, 0, Buffers: 2L * PackBufferSize * folder.Coders[i].InStreamCount, 0);
        }

        return result;
    }

    /// <summary>
    /// Rejects a folder whose decoders need more memory than <see cref="ArchiveReaderOptions.MaxMemoryUsage"/> together. The
    /// decoders allocate the dictionary as the output grows, so a dictionary larger than the output only uses the size of
    /// the output.
    /// </summary>
    /// <returns>The part of the memory that is left for each dictionary that grows: it is then in larger arrays, or in two arrays.</returns>
    private static long GetGrowthMemory(SevenZipFolder folder, long maxMemoryUsage, long maxDictionaryMemory)
    {
        var usage = GetMemoryUsage(folder);
        var countedBuffers = Math.Max(0, usage.Buffers - UncountedBufferSize);
        var total = usage.Dictionaries + countedBuffers;
        if (total > maxMemoryUsage)
            throw new InvalidDataException($"The coders of a folder of the 7z archive need {total} bytes of memory, more than the {maxMemoryUsage} bytes allowed by MaxMemoryUsage.");

        var available = Math.Min(maxMemoryUsage - countedBuffers, maxDictionaryMemory) - usage.Dictionaries;
        return available / Math.Max(1, usage.GrowingDictionaryCount);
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

    /// <summary>
    /// Rejects a folder whose AES coders do not use the same key. 7-Zip encrypts the 4 streams of BCJ2 with one key, and
    /// deriving a key per coder would only make a small archive slow to open.
    /// </summary>
    private static void CheckKeys(SevenZipFolder folder)
    {
        (int CyclesPower, byte[] Salt)? first = null;
        foreach (var coder in folder.Coders)
        {
            if (coder.MethodId is not SevenZipMethodId.Aes)
                continue;

            var (cyclesPower, salt, _) = SevenZipAes.ParseProperties(coder.Properties);
            if (first is { } key && (key.CyclesPower != cyclesPower || !key.Salt.AsSpan().SequenceEqual(salt)))
                throw new InvalidDataException("The AES coders of a folder of the 7z archive use several keys.");

            first ??= (cyclesPower, salt);
        }
    }

    private static SevenZipLimitedStream OpenCoder(Stream archive, SevenZipFolder folder, int coderIndex, SevenZipDecoderContext context, long growthMemory, Lock? sourceLock, PpmdMemoryPool? memoryPool)
    {
        var coder = folder.Coders[coderIndex];
        var inputs = new Stream[coder.InStreamCount];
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
                    inputs[i] = OpenCoder(archive, folder, innerIndex, context, growthMemory, sourceLock, memoryPool);
                }
                else
                {
                    var packIndex = Array.IndexOf(folder.PackedStreams, inIndex);
                    inputs[i] = new BufferedStream(new SevenZipPackedStream(archive, folder.PackOffsets[packIndex], folder.PackSizes[packIndex], sourceLock), PackBufferSize);
                }
            }

            var unpackSize = folder.UnpackSizes[coderIndex];
            var decoder = SevenZipCoders.CreateDecoder(coder, inputs, unpackSize, context, growthMemory, memoryPool);
            return new SevenZipLimitedStream(decoder, unpackSize);
        }
        catch
        {
            foreach (var stream in inputs)
            {
                stream?.Dispose();
            }

            throw;
        }
    }
}
