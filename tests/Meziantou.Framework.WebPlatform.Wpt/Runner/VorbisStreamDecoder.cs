using System.Buffers.Binary;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// A Vorbis decoder (https://xiph.org/vorbis/doc/Vorbis_I_spec.html), for the small files of the tests: the floors of type 1
/// (no encoder writes the floors of type 0), the residues of the three types, and a direct inverse MDCT.
/// </summary>
internal sealed class VorbisStreamDecoder
{
    private const int MaxCodewordLength = 32;

    private readonly int[] _blockSizes = new int[2];
    private readonly float[][] _windows = new float[2][];
    private readonly Codebook[] _codebooks;
    private readonly Floor[] _floors;
    private readonly Residue[] _residues;
    private readonly Mapping[] _mappings;
    private readonly (bool IsLong, int Mapping)[] _modes;

    // The second half of the last block, per channel
    private float[][]? _previous;

    /// <param name="description">The three header packets in the Xiph extradata format: the number of packets minus 1, the laced sizes of the first two, the packets.</param>
    public VorbisStreamDecoder(byte[] description)
    {
        var packets = SplitPackets(description);
        var identification = packets[0].Span;
        if (identification.Length < 30 || identification[0] != 1 || !identification[1..].StartsWith("vorbis"u8))
            throw new InvalidDataException("The Vorbis stream has no identification header");

        Channels = identification[11];
        SampleRate = BinaryPrimitives.ReadInt32LittleEndian(identification[12..]);
        _blockSizes[0] = 1 << (identification[28] & 15);
        _blockSizes[1] = 1 << (identification[28] >> 4);
        if (Channels == 0 || SampleRate <= 0 || _blockSizes[0] < 64 || _blockSizes[0] > _blockSizes[1] || _blockSizes[1] > 8192)
            throw new InvalidDataException("The Vorbis identification header is invalid");

        for (var i = 0; i < 2; i++)
        {
            // The slope of the windows (section 4.3.1)
            var length = _blockSizes[i] / 2;
            _windows[i] = new float[length];
            for (var j = 0; j < length; j++)
            {
                var sine = Math.Sin((j + 0.5) / length * Math.PI / 2);
                _windows[i][j] = (float)Math.Sin(Math.PI / 2 * sine * sine);
            }
        }

        // The setup header (section 4.2.4)
        var setup = packets[2];
        if (setup.Length < 7 || setup.Span[0] != 5 || !setup.Span[1..].StartsWith("vorbis"u8))
            throw new InvalidDataException("The Vorbis stream has no setup header");

        var reader = new BitReader(setup[7..]);
        _codebooks = ReadArray(reader.Read(8) + 1, () => new Codebook(reader));
        for (var count = reader.Read(6) + 1; count > 0; count--)
        {
            if (reader.Read(16) != 0)
                throw new InvalidDataException("The time domain transform of the Vorbis stream is invalid");
        }

        _floors = ReadArray(reader.Read(6) + 1, () => new Floor(reader));
        _residues = ReadArray(reader.Read(6) + 1, () => new Residue(reader, _codebooks));
        _mappings = ReadArray(reader.Read(6) + 1, () => new Mapping(reader, Channels));
        _modes = ReadArray(reader.Read(6) + 1, () =>
        {
            var isLong = reader.Read(1) != 0;
            if (reader.Read(16) != 0 || reader.Read(16) != 0)
                throw new InvalidDataException("The mode of the Vorbis stream is invalid");

            return (isLong, reader.Read(8));
        });
        if (reader.Read(1) != 1 || reader.IsEndOfPacket)
            throw new InvalidDataException("The Vorbis setup header is truncated");
    }

    public int Channels { get; }

    public int SampleRate { get; }

    /// <summary>The number of samples of the last block: half of it overlaps the next block.</summary>
    public int LastBlockSize { get; private set; }

    /// <summary>Forgets the last block: the next packet outputs no audio.</summary>
    public void Reset()
    {
        _previous = null;
        LastBlockSize = 0;
    }

    /// <summary>Decodes an audio packet (section 4.3), and returns the interleaved samples that it completes.</summary>
    public float[] DecodePacket(ReadOnlySpan<byte> data)
    {
        var reader = new BitReader(data.ToArray());
        if (data.IsEmpty || reader.Read(1) != 0)
            throw new InvalidDataException("The Vorbis packet is not an audio packet");

        var modeIndex = reader.Read(BitOperations.Log2((uint)(_modes.Length - 1) * 2 + 1));
        if (modeIndex >= _modes.Length)
            throw new InvalidDataException("The mode of the Vorbis packet is invalid");

        var (isLong, mappingIndex) = _modes[modeIndex];
        var size = _blockSizes[isLong ? 1 : 0];
        var isPreviousLong = isLong && reader.Read(1) != 0;
        var isNextLong = isLong && reader.Read(1) != 0;
        if (reader.IsEndOfPacket)
            throw new InvalidDataException("The Vorbis packet is truncated");

        // The floor curves, the residue vectors, and the inverse of the channel coupling
        var mapping = _mappings[mappingIndex];
        var floors = new int[]?[Channels];
        for (var channel = 0; channel < Channels; channel++)
        {
            floors[channel] = _floors[mapping.SubmapFloors[mapping.Multiplex[channel]]].Read(reader, _codebooks);
        }

        var unused = Array.ConvertAll(floors, floor => floor is null);
        foreach (var (magnitude, angle) in mapping.Couplings)
        {
            if (!unused[magnitude] || !unused[angle])
            {
                unused[magnitude] = unused[angle] = false;
            }
        }

        var vectors = new float[Channels][];
        for (var channel = 0; channel < Channels; channel++)
        {
            vectors[channel] = new float[size / 2];
        }

        for (var submap = 0; submap < mapping.SubmapResidues.Length; submap++)
        {
            var channels = Enumerable.Range(0, Channels).Where(channel => mapping.Multiplex[channel] == submap).ToArray();
            _residues[mapping.SubmapResidues[submap]].Read(reader, _codebooks, Array.ConvertAll(channels, channel => vectors[channel]), Array.ConvertAll(channels, channel => unused[channel]));
        }

        for (var i = mapping.Couplings.Length - 1; i >= 0; i--)
        {
            Decouple(vectors[mapping.Couplings[i].Magnitude], vectors[mapping.Couplings[i].Angle]);
        }

        // The audio of the block, windowed, overlaps the second half of the last block
        var left = isLong && !isPreviousLong ? 0 : isLong ? 1 : 0;
        var right = isLong && isNextLong ? 1 : 0;
        var current = new float[Channels][];
        for (var channel = 0; channel < Channels; channel++)
        {
            if (floors[channel] is { } floor)
            {
                _floors[mapping.SubmapFloors[mapping.Multiplex[channel]]].Apply(floor, vectors[channel]);
            }
            else
            {
                vectors[channel].AsSpan().Clear();
            }

            current[channel] = InverseMdct(vectors[channel]);
            ApplyWindow(current[channel], _blockSizes[left], _windows[left], _blockSizes[right], _windows[right]);
        }

        var previous = _previous;
        _previous = Array.ConvertAll(current, samples => samples[(size / 2)..]);
        var previousSize = LastBlockSize;
        LastBlockSize = size;
        if (previous is null)
            return [];

        // The center of the last block to the center of this one
        var frames = (previousSize / 4) + (size / 4);
        var output = new float[frames * Channels];
        for (var channel = 0; channel < Channels; channel++)
        {
            for (var i = 0; i < frames; i++)
            {
                var sample = i < previous[channel].Length ? previous[channel][i] : 0;
                var position = i - (previousSize / 4) + (size / 4);
                sample += position >= 0 ? current[channel][position] : 0;
                output[(i * Channels) + channel] = sample;
            }
        }

        return output;
    }

    private static ReadOnlyMemory<byte>[] SplitPackets(byte[] description)
    {
        if (description.Length < 3 || description[0] != 2)
            throw new InvalidDataException("The description of the Vorbis stream has no header packets");

        var offset = 1;
        var sizes = new int[2];
        for (var i = 0; i < 2; i++)
        {
            byte value;
            do
            {
                if (offset >= description.Length)
                    throw new InvalidDataException("The description of the Vorbis stream is truncated");

                value = description[offset++];
                sizes[i] += value;
            }
            while (value == 255);
        }

        if (sizes[0] + sizes[1] > description.Length - offset)
            throw new InvalidDataException("The description of the Vorbis stream is truncated");

        var data = description.AsMemory(offset);
        return [data[..sizes[0]], data.Slice(sizes[0], sizes[1]), data[(sizes[0] + sizes[1])..]];
    }

    private static T[] ReadArray<T>(int count, Func<T> read)
    {
        var result = new T[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = read();
        }

        return result;
    }

    /// <summary>Section 4.3.5: the magnitude and the angle of two channels to their samples.</summary>
    private static void Decouple(float[] magnitudes, float[] angles)
    {
        for (var i = 0; i < magnitudes.Length; i++)
        {
            var (magnitude, angle) = (magnitudes[i], angles[i]);
            (magnitudes[i], angles[i]) = (magnitude > 0, angle > 0) switch
            {
                (true, true) => (magnitude, magnitude - angle),
                (true, false) => (magnitude + angle, magnitude),
                (false, true) => (magnitude, magnitude + angle),
                (false, false) => (magnitude - angle, magnitude),
            };
        }
    }

    /// <summary>The inverse MDCT of n / 2 values: n samples, by the definition of the transform.</summary>
    private static float[] InverseMdct(float[] input)
    {
        var half = input.Length;
        var size = half * 2;

        // The cosines have a period of 4 size samples
        var cosines = new float[size * 4];
        for (var i = 0; i < cosines.Length; i++)
        {
            cosines[i] = (float)Math.Cos(Math.PI * i / (size * 2));
        }

        var output = new float[size];
        for (var n = 0; n < size; n++)
        {
            var sum = 0f;
            for (var k = 0; k < half; k++)
            {
                sum += input[k] == 0 ? 0 : input[k] * cosines[(long)((2 * n) + 1 + half) * ((2 * k) + 1) % cosines.Length];
            }

            output[n] = sum;
        }

        return output;
    }

    private static void ApplyWindow(float[] samples, int leftSize, float[] leftWindow, int rightSize, float[] rightWindow)
    {
        var leftStart = (samples.Length / 4) - (leftSize / 4);
        var rightStart = (samples.Length * 3 / 4) - (rightSize / 4);
        samples.AsSpan(0, leftStart).Clear();
        for (var i = 0; i < leftSize / 2; i++)
        {
            samples[leftStart + i] *= leftWindow[i];
        }

        for (var i = 0; i < rightSize / 2; i++)
        {
            samples[rightStart + i] *= rightWindow[(rightSize / 2) - 1 - i];
        }

        samples.AsSpan(rightStart + (rightSize / 2)).Clear();
    }

    /// <summary>Section 3: a Huffman tree, and the vectors of its entries.</summary>
    private sealed class Codebook
    {
        private readonly Dictionary<(int Length, uint Codeword), int> _entries = [];
        private readonly float[]? _vectors;

        public Codebook(BitReader reader)
        {
            if (reader.Read(24) != 0x564342)
                throw new InvalidDataException("The Vorbis codebook has no sync pattern");

            Dimensions = reader.Read(16);
            var entries = reader.Read(24);
            var lengths = ReadLengths(reader, entries);
            AssignCodewords(lengths);

            // The vectors of the entries
            var lookupType = reader.Read(4);
            if (lookupType == 0)
                return;

            if (lookupType > 2)
                throw new InvalidDataException("The lookup of the Vorbis codebook is reserved");

            var minimum = ReadFloat(reader);
            var delta = ReadFloat(reader);
            var valueBits = reader.Read(4) + 1;
            var isSequence = reader.Read(1) != 0;
            var valueCount = lookupType == 1 ? GetLookupValueCount(entries, Dimensions) : entries * Dimensions;
            var multiplicands = ReadArray(valueCount, () => reader.Read(valueBits));
            _vectors = new float[entries * Dimensions];
            for (var entry = 0; entry < entries; entry++)
            {
                var last = 0f;
                var divisor = 1L;
                for (var i = 0; i < Dimensions; i++)
                {
                    var offset = lookupType == 1 ? (int)(entry / divisor % valueCount) : (entry * Dimensions) + i;
                    var value = (multiplicands[offset] * delta) + minimum + last;
                    _vectors[(entry * Dimensions) + i] = value;
                    last = isSequence ? value : 0;
                    divisor = Math.Min(divisor * valueCount, int.MaxValue);
                }
            }
        }

        public int Dimensions { get; }

        /// <summary>Reads an entry, or returns -1 at the end of the packet.</summary>
        public int ReadEntry(BitReader reader)
        {
            var codeword = 0u;
            for (var length = 1; length <= MaxCodewordLength; length++)
            {
                codeword = (codeword << 1) | (uint)reader.Read(1);
                if (reader.IsEndOfPacket)
                    return -1;

                if (_entries.TryGetValue((length, codeword), out var entry))
                    return entry;
            }

            throw new InvalidDataException("The Vorbis codeword is not in the codebook");
        }

        /// <summary>Reads the vector of an entry, or returns an empty vector at the end of the packet.</summary>
        public ReadOnlySpan<float> ReadVector(BitReader reader)
        {
            var entry = ReadEntry(reader);
            if (_vectors is null)
                throw new InvalidDataException("The Vorbis codebook has no vectors");

            return entry < 0 ? default : _vectors.AsSpan(entry * Dimensions, Dimensions);
        }

        private static int[] ReadLengths(BitReader reader, int entries)
        {
            var lengths = new int[entries];
            if (reader.Read(1) != 0)
            {
                // The entries are ordered by length
                var length = reader.Read(5) + 1;
                for (var entry = 0; entry < entries;)
                {
                    var count = reader.Read(BitOperations.Log2((uint)(entries - entry)) + 1);
                    if (count > entries - entry || length > MaxCodewordLength || reader.IsEndOfPacket)
                        throw new InvalidDataException("The Vorbis codebook is invalid");

                    lengths.AsSpan(entry, count).Fill(length++);
                    entry += count;
                }

                return lengths;
            }

            var isSparse = reader.Read(1) != 0;
            for (var entry = 0; entry < entries; entry++)
            {
                lengths[entry] = !isSparse || reader.Read(1) != 0 ? reader.Read(5) + 1 : 0;
                if (reader.IsEndOfPacket)
                    throw new InvalidDataException("The Vorbis codebook is truncated");
            }

            return lengths;
        }

        /// <summary>Section 3.2.1: each entry takes the lowest codeword of its length that is available.</summary>
        private void AssignCodewords(int[] lengths)
        {
            // The available codeword of each length (left-aligned)
            var available = new uint?[MaxCodewordLength + 1];
            var isFirst = true;
            for (var entry = 0; entry < lengths.Length; entry++)
            {
                var length = lengths[entry];
                if (length == 0)
                    continue;

                if (isFirst)
                {
                    isFirst = false;
                    _entries.Add((length, 0), entry);
                    for (var i = 1; i <= length; i++)
                    {
                        available[i] = 1u << (32 - i);
                    }

                    continue;
                }

                var parent = length;
                while (parent > 0 && available[parent] is null)
                {
                    parent--;
                }

                if (available[parent] is not { } codeword)
                    throw new InvalidDataException("The Vorbis codebook has too many codewords");

                available[parent] = null;
                _entries.Add((length, codeword >> (32 - length)), entry);
                for (var i = length; i > parent; i--)
                {
                    available[i] = codeword + (1u << (32 - i));
                }
            }
        }

        /// <summary>Section 9.2.2: a number with a mantissa of 21 bits.</summary>
        private static float ReadFloat(BitReader reader)
        {
            var value = unchecked((uint)reader.Read(32));
            double mantissa = value & 0x1FFFFF;
            return (float)Math.ScaleB((value & 0x80000000) != 0 ? -mantissa : mantissa, (int)((value & 0x7FE00000) >> 21) - 788);
        }

        /// <summary>Section 9.2.3: the greatest integer whose power is at most the number of entries.</summary>
        private static int GetLookupValueCount(int entries, int dimensions)
        {
            var result = 0;
            while (Math.Pow(result + 1, dimensions) <= entries)
            {
                result++;
            }

            return result;
        }
    }

    /// <summary>Section 7: the spectral envelope, a curve made of lines.</summary>
    private sealed class Floor
    {
        private readonly int[] _partitionClasses;
        private readonly (int Dimensions, int SubclassBits, int MasterBook, int[] SubclassBooks)[] _classes;
        private readonly int _multiplier;
        private readonly int _rangeBits;
        private readonly int[] _positions;

        public Floor(BitReader reader)
        {
            if (reader.Read(16) != 1)
                throw new InvalidDataException("The floor of the Vorbis stream is not supported");

            _partitionClasses = ReadArray(reader.Read(5), () => reader.Read(4));
            _classes = ReadArray(_partitionClasses.Length == 0 ? 0 : _partitionClasses.Max() + 1, () =>
            {
                var dimensions = reader.Read(3) + 1;
                var subclassBits = reader.Read(2);
                var masterBook = subclassBits == 0 ? 0 : reader.Read(8);
                return (dimensions, subclassBits, masterBook, ReadArray(1 << subclassBits, () => reader.Read(8) - 1));
            });
            _multiplier = reader.Read(2) + 1;
            _rangeBits = reader.Read(4);
            List<int> positions = [0, 1 << _rangeBits];
            foreach (var partition in _partitionClasses)
            {
                for (var i = 0; i < _classes[partition].Dimensions; i++)
                {
                    positions.Add(reader.Read(_rangeBits));
                }
            }

            _positions = [.. positions];
        }

        /// <summary>Reads the heights of the curve of a channel, or returns null when the channel has no audio.</summary>
        public int[]? Read(BitReader reader, Codebook[] codebooks)
        {
            if (reader.Read(1) == 0 || reader.IsEndOfPacket)
                return null;

            var bits = BitOperations.Log2((uint)GetRange() - 1) + 1;
            var values = new int[_positions.Length];
            values[0] = reader.Read(bits);
            values[1] = reader.Read(bits);
            var index = 2;
            foreach (var partition in _partitionClasses)
            {
                var (dimensions, subclassBits, masterBook, subclassBooks) = _classes[partition];
                var subclasses = subclassBits == 0 ? 0 : codebooks[masterBook].ReadEntry(reader);
                for (var i = 0; i < dimensions; i++)
                {
                    var book = subclassBooks[subclasses & ((1 << subclassBits) - 1)];
                    subclasses >>= subclassBits;
                    values[index++] = book >= 0 ? codebooks[book].ReadEntry(reader) : 0;
                    if (reader.IsEndOfPacket)
                        return null;
                }
            }

            return GetHeights(values);
        }

        /// <summary>Multiplies the residue of a channel by its curve (section 7.2.4).</summary>
        public void Apply(int[] heights, float[] vector)
        {
            // The heights that are not used are negative
            var (x, y) = (0, heights[0] * _multiplier);
            foreach (var index in Enumerable.Range(0, _positions.Length).OrderBy(i => _positions[i]).Skip(1))
            {
                if (heights[index] < 0)
                    continue;

                var (nextX, nextY) = (_positions[index], heights[index] * _multiplier);
                for (var i = x; i < Math.Min(nextX, vector.Length); i++)
                {
                    vector[i] *= FromDecibels(RenderPoint(x, y, nextX, nextY, i));
                }

                (x, y) = (nextX, nextY);
            }

            for (var i = x; i < vector.Length; i++)
            {
                vector[i] *= FromDecibels(y);
            }

            // The values of the table of section 10.1 are a geometric progression from 1.0649863e-07 to 1
            static float FromDecibels(int value) => (float)Math.Pow(1.0649863e-07, (255 - Math.Clamp(value, 0, 255)) / 255.0);
        }

        private int GetRange() => _multiplier switch { 1 => 256, 2 => 128, 3 => 86, _ => 64 };

        private int[] GetHeights(int[] values)
        {
            var range = GetRange();
            var heights = new int[values.Length];
            var isUsed = new bool[values.Length];
            heights[0] = values[0];
            heights[1] = values[1];
            isUsed[0] = isUsed[1] = true;
            for (var i = 2; i < values.Length; i++)
            {
                // The line between the two neighbors that are already known predicts the height
                var (low, high) = (-1, -1);
                for (var j = 0; j < i; j++)
                {
                    if (_positions[j] < _positions[i] && (low < 0 || _positions[j] > _positions[low]))
                    {
                        low = j;
                    }

                    if (_positions[j] > _positions[i] && (high < 0 || _positions[j] < _positions[high]))
                    {
                        high = j;
                    }
                }

                if (low < 0 || high < 0)
                    throw new InvalidDataException("The positions of the Vorbis floor are invalid");

                var predicted = RenderPoint(_positions[low], heights[low], _positions[high], heights[high], _positions[i]);
                var value = values[i];
                var highRoom = range - predicted;
                var room = Math.Min(highRoom, predicted) * 2;
                heights[i] = predicted;
                if (value == 0)
                    continue;

                isUsed[low] = isUsed[high] = isUsed[i] = true;
                heights[i] = value >= room
                    ? (highRoom > predicted ? value : predicted - value + highRoom - 1)
                    : value % 2 == 1 ? predicted - ((value + 1) / 2) : predicted + (value / 2);
            }

            for (var i = 0; i < heights.Length; i++)
            {
                heights[i] = isUsed[i] ? heights[i] : -1;
            }

            return heights;
        }

        private static int RenderPoint(int x0, int y0, int x1, int y1, int x)
        {
            var offset = Math.Abs(y1 - y0) * (x - x0) / (x1 - x0);
            return y1 < y0 ? y0 - offset : y0 + offset;
        }
    }

    /// <summary>Section 8: the fine structure of the spectrum.</summary>
    private sealed class Residue
    {
        private readonly int _type;
        private readonly int _begin;
        private readonly int _end;
        private readonly int _partitionSize;
        private readonly int _classBook;
        private readonly int _classifications;
        private readonly int[][] _books;

        public Residue(BitReader reader, Codebook[] codebooks)
        {
            _type = reader.Read(16);
            if (_type > 2)
                throw new InvalidDataException("The residue of the Vorbis stream is reserved");

            _begin = reader.Read(24);
            _end = reader.Read(24);
            _partitionSize = reader.Read(24) + 1;
            _classifications = reader.Read(6) + 1;
            _classBook = reader.Read(8);
            var cascades = ReadArray(_classifications, () =>
            {
                var low = reader.Read(3);
                return (reader.Read(1) != 0 ? reader.Read(5) << 3 : 0) | low;
            });
            _books = Array.ConvertAll(cascades, cascade => ReadBooks(8, pass => (cascade & (1 << pass)) != 0 ? reader.Read(8) : -1));
            if (_classBook >= codebooks.Length || Array.Exists(_books, books => books.Max() >= codebooks.Length))
                throw new InvalidDataException("The codebook of the Vorbis residue is invalid");

            static int[] ReadBooks(int count, Func<int, int> read)
            {
                var result = new int[count];
                for (var i = 0; i < count; i++)
                {
                    result[i] = read(i);
                }

                return result;
            }
        }

        public void Read(BitReader reader, Codebook[] codebooks, float[][] vectors, bool[] unused)
        {
            if (vectors.Length == 0 || Array.TrueForAll(unused, value => value))
                return;

            // A residue of type 2 is one vector, in which the channels are interleaved
            if (_type == 2)
            {
                var interleaved = new float[vectors[0].Length * vectors.Length];
                ReadPartitions(reader, codebooks, [interleaved], [false]);
                for (var i = 0; i < interleaved.Length; i++)
                {
                    vectors[i % vectors.Length][i / vectors.Length] = interleaved[i];
                }
            }
            else
            {
                ReadPartitions(reader, codebooks, vectors, unused);
            }
        }

        private void ReadPartitions(BitReader reader, Codebook[] codebooks, float[][] vectors, bool[] unused)
        {
            var begin = Math.Min(_begin, vectors[0].Length);
            var partitions = (Math.Min(_end, vectors[0].Length) - begin) / _partitionSize;
            var classBook = codebooks[_classBook];
            var classes = Array.ConvertAll(vectors, _ => new int[partitions + classBook.Dimensions]);
            for (var pass = 0; pass < 8; pass++)
            {
                for (var partition = 0; partition < partitions;)
                {
                    for (var channel = 0; pass == 0 && channel < vectors.Length; channel++)
                    {
                        if (unused[channel])
                            continue;

                        var entry = classBook.ReadEntry(reader);
                        if (entry < 0)
                            return;

                        for (var i = classBook.Dimensions - 1; i >= 0; i--)
                        {
                            classes[channel][partition + i] = entry % _classifications;
                            entry /= _classifications;
                        }
                    }

                    for (var i = 0; i < classBook.Dimensions && partition < partitions; i++, partition++)
                    {
                        for (var channel = 0; channel < vectors.Length; channel++)
                        {
                            var book = unused[channel] ? -1 : _books[classes[channel][partition]][pass];
                            if (book >= 0 && !ReadPartition(reader, codebooks[book], vectors[channel].AsSpan(begin + (partition * _partitionSize), _partitionSize)))
                                return;
                        }
                    }
                }
            }
        }

        private bool ReadPartition(BitReader reader, Codebook codebook, Span<float> target)
        {
            // The values of a vector are spread over the partition (type 0), or follow each other
            var step = _type == 0 ? _partitionSize / codebook.Dimensions : 1;
            for (var i = 0; _type == 0 ? i < step : i < _partitionSize; i += _type == 0 ? 1 : codebook.Dimensions)
            {
                var vector = codebook.ReadVector(reader);
                if (vector.IsEmpty)
                    return false;

                for (var j = 0; j < vector.Length; j++)
                {
                    target[i + (j * step)] += vector[j];
                }
            }

            return true;
        }
    }

    /// <summary>The floors, the residues and the coupling of the channels of a block.</summary>
    private sealed class Mapping
    {
        public Mapping(BitReader reader, int channels)
        {
            if (reader.Read(16) != 0)
                throw new InvalidDataException("The mapping of the Vorbis stream is reserved");

            var submaps = reader.Read(1) != 0 ? reader.Read(4) + 1 : 1;
            var channelBits = channels == 1 ? 0 : BitOperations.Log2((uint)channels - 1) + 1;
            Couplings = reader.Read(1) == 0 ? [] : ReadArray(reader.Read(8) + 1, () => (reader.Read(channelBits), reader.Read(channelBits)));
            if (reader.Read(2) != 0 || Array.Exists(Couplings, coupling => coupling.Magnitude == coupling.Angle || coupling.Magnitude >= channels || coupling.Angle >= channels))
                throw new InvalidDataException("The mapping of the Vorbis stream is invalid");

            Multiplex = submaps > 1 ? ReadArray(channels, () => reader.Read(4)) : new int[channels];
            SubmapFloors = new int[submaps];
            SubmapResidues = new int[submaps];
            for (var i = 0; i < submaps; i++)
            {
                reader.Read(8);
                SubmapFloors[i] = reader.Read(8);
                SubmapResidues[i] = reader.Read(8);
            }
        }

        public (int Magnitude, int Angle)[] Couplings { get; }

        public int[] Multiplex { get; }

        public int[] SubmapFloors { get; }

        public int[] SubmapResidues { get; }
    }

    /// <summary>Reads the bits of a packet, from the least significant one of each byte; the bits after its end are zeros.</summary>
    private sealed class BitReader(ReadOnlyMemory<byte> data)
    {
        private long _position;

        /// <summary>Whether bits were read after the end of the packet.</summary>
        public bool IsEndOfPacket => _position > data.Length * 8L;

        public int Read(int bits)
        {
            var value = 0u;
            for (var i = 0; i < bits; i++, _position++)
            {
                var index = (int)(_position >> 3);
                if (index < data.Length && (data.Span[index] & (1 << (int)(_position & 7))) != 0)
                {
                    value |= 1u << i;
                }
            }

            return unchecked((int)value);
        }
    }
}
