using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// Encodes one folder with the BCJ2 filter, which has 4 outputs, each with its own coders. The main stream is written as it
/// is encoded. The other ones are much smaller: they are kept in memory, and written after it when the folder is complete.
/// </summary>
/// <remarks>The coders are in the order of 7-Zip, the only one that the decoder of the LZMA SDK supports: those of the jumps, of the calls and of the main stream, then BCJ2.</remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Complete and Abandon dispose the encoders")]
internal sealed class SevenZipBcj2FolderEncoder : ISevenZipFolderEncoder
{
    private readonly Stream _output;
    private readonly SevenZipEncoderChain _main;
    private readonly SideStream _call;
    private readonly SideStream _jump;
    private readonly SideStream _rangeCoded;
    private readonly CountingWriteStream _bcj2;

    /// <summary>The filters applied before BCJ2.</summary>
    private readonly SevenZipEncoderChain? _filters;

    /// <param name="output">The archive.</param>
    /// <param name="filterSpecs">The filters applied before BCJ2.</param>
    /// <param name="mainSpecs">The coders of the main stream.</param>
    /// <param name="addressSpecs">The coders of the stream of the calls, and of the one of the jumps.</param>
    /// <param name="rangeCodedSpecs">The coders of the range-coded stream: it cannot be compressed, so there are none without encryption.</param>
    public SevenZipBcj2FolderEncoder(Stream output, IReadOnlyList<SevenZipEncoderSpec> filterSpecs, IReadOnlyList<SevenZipEncoderSpec> mainSpecs, IReadOnlyList<SevenZipEncoderSpec> addressSpecs, IReadOnlyList<SevenZipEncoderSpec> rangeCodedSpecs)
    {
        _output = output;
        _main = new SevenZipEncoderChain(output, mainSpecs);
        _call = new SideStream(addressSpecs);
        _jump = new SideStream(addressSpecs);
        _rangeCoded = new SideStream(rangeCodedSpecs);
        _bcj2 = new CountingWriteStream(new Bcj2EncoderStream(_main.Input, _call.Input, _jump.Input, _rangeCoded.Input), leaveOpen: false);
        if (filterSpecs.Count > 0)
        {
            _filters = new SevenZipEncoderChain(_bcj2, filterSpecs, outputOffset: 0);
        }
    }

    public Stream Input => _filters?.Input ?? _bcj2;

    public long UnpackedLength => _filters?.UnpackedLength ?? _bcj2.Count;

    public void Abandon()
    {
        _filters?.Abandon();
        try
        {
            _bcj2.Dispose();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or OutOfMemoryException)
        {
            // The filter cannot write the end of its data
        }

        _main.Abandon();
        _call.Abandon();
        _jump.Abandon();
        _rangeCoded.Abandon();
    }

    public SevenZipFolder Complete()
    {
        try
        {
            var filters = _filters?.Complete();
            _bcj2.Dispose();

            // The packed streams are in the order of 7-Zip too
            var main = _main.Complete();
            var rangeCoded = _rangeCoded.Complete(_output);
            var call = _call.Complete(_output);
            var jump = _jump.Complete(_output);

            var builder = new Builder();
            var jumpIndex = builder.Add(jump);
            var callIndex = builder.Add(call);
            var mainIndex = builder.Add(main);
            var rangeCodedIndex = builder.Add(rangeCoded);
            var bcj2Index = builder.AddCoder(new SevenZipCoder(SevenZipMethodId.Bcj2, [], inStreamCount: 4), _bcj2.Count);
            var bcj2InStream = builder.InStreamCount - 4;
            if (filters is not null)
            {
                // The coders of a chain are linked to the next one, and the last one reads the output of BCJ2
                builder.Add(filters);
                builder.Bind(builder.InStreamCount - 1, bcj2Index);
            }

            // The packed stream of a chain is the input of its last coder, and the one of a stream without coder is the input of BCJ2
            var packedStreams = new int[4];
            packedStreams[0] = Connect(bcj2InStream, mainIndex, main);
            packedStreams[1] = Connect(bcj2InStream + 3, rangeCodedIndex, rangeCoded);
            packedStreams[2] = Connect(bcj2InStream + 1, callIndex, call);
            packedStreams[3] = Connect(bcj2InStream + 2, jumpIndex, jump);
            return builder.Create(packedStreams, [main, rangeCoded, call, jump]);

            int Connect(int inStream, int firstCoder, SevenZipFolder folder)
            {
                if (folder.Coders.Length is 0)
                    return inStream;

                builder.Bind(inStream, firstCoder);

                // The coders before BCJ2 have 1 input each: the index of an input is the index of its coder
                return firstCoder + folder.PackedStreams[0];
            }
        }
        catch
        {
            // The main stream is already complete, or its output rejects the writes
            Abandon();
            throw;
        }
    }

    /// <summary>An output of the filter kept in memory, once encoded.</summary>
    private sealed class SideStream
    {
        private readonly SegmentedBuffer _buffer = new();
        private readonly SevenZipEncoderChain? _chain;

        public SideStream(IReadOnlyList<SevenZipEncoderSpec> specs)
        {
            if (specs.Count > 0)
            {
                _chain = new SevenZipEncoderChain(_buffer, specs, outputOffset: 0);
            }
        }

        public Stream Input => _chain?.Input ?? _buffer;

        public void Abandon()
        {
            _chain?.Abandon();
            _buffer.Dispose();
        }

        /// <summary>Writes the stream to the archive.</summary>
        public SevenZipFolder Complete(Stream output)
        {
            var folder = _chain?.Complete() ?? new SevenZipFolder { Coders = [], BindPairs = [], PackedStreams = [] };
            folder.PackOffsets = [output.Position];
            folder.PackSizes = [_buffer.Length];
            _buffer.WriteTo(output);
            _buffer.Dispose();
            return folder;
        }
    }

    /// <summary>Puts the coders of several folders in one.</summary>
    private sealed class Builder
    {
        private readonly List<SevenZipCoder> _coders = [];
        private readonly List<long> _unpackSizes = [];
        private readonly List<SevenZipBindPair> _bindPairs = [];

        public int InStreamCount { get; private set; }

        /// <summary>Adds the coders of a chain, which have 1 input each, and the links between them.</summary>
        /// <returns>The index of the first coder.</returns>
        public int Add(SevenZipFolder folder)
        {
            var firstCoder = _coders.Count;
            var firstInStream = InStreamCount;
            for (var i = 0; i < folder.Coders.Length; i++)
            {
                AddCoder(folder.Coders[i], folder.UnpackSizes[i]);
            }

            foreach (var pair in folder.BindPairs)
            {
                Bind(firstInStream + pair.InIndex, firstCoder + pair.OutIndex);
            }

            return firstCoder;
        }

        public int AddCoder(SevenZipCoder coder, long unpackSize)
        {
            _coders.Add(coder);
            _unpackSizes.Add(unpackSize);
            InStreamCount += coder.InStreamCount;
            return _coders.Count - 1;
        }

        public void Bind(int inIndex, int outIndex) => _bindPairs.Add(new SevenZipBindPair(inIndex, outIndex));

        /// <param name="packedStreams">The input that reads each packed stream.</param>
        /// <param name="packs">The folders that give the position of each packed stream.</param>
        public SevenZipFolder Create(int[] packedStreams, SevenZipFolder[] packs)
        {
            return new SevenZipFolder
            {
                Coders = [.. _coders],
                BindPairs = [.. _bindPairs],
                PackedStreams = packedStreams,
                UnpackSizes = [.. _unpackSizes],
                PackOffsets = [.. packs.Select(pack => pack.PackOffsets[0])],
                PackSizes = [.. packs.Select(pack => pack.PackSizes[0])],
            };
        }
    }
}
