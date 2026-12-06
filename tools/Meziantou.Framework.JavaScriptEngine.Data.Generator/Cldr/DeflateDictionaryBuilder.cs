using System.Buffers.Binary;

namespace Meziantou.Framework.JavaScriptEngine.Data.Generator.Cldr;

/// <summary>
/// Builds a preset dictionary for Deflate from samples, with the COVER algorithm of zstd (Liao, Petri, Moffat, Wirth,
/// "Effective Construction of Relative Lempel-Ziv Dictionaries"), simplified: the segments of the samples whose 8-byte
/// substrings occur in the most samples, chosen greedily; a substring counts once in the dictionary. The best segments
/// are at the end of the dictionary, the closest to the data, where Deflate encodes the distances in fewer bits.
/// </summary>
internal static class DeflateDictionaryBuilder
{
    private const int SubstringLength = 8;
    private const int SegmentLength = 256;
    private const int SegmentStep = 64;

    public static byte[] Build(IReadOnlyList<byte[]> samples, int maxLength)
    {
        // The number of samples that contain each substring
        var frequencies = new Dictionary<ulong, int>();
        var seen = new HashSet<ulong>();
        foreach (var sample in samples)
        {
            seen.Clear();
            for (var i = 0; i + SubstringLength <= sample.Length; i++)
            {
                var substring = BinaryPrimitives.ReadUInt64LittleEndian(sample.AsSpan(i));
                if (seen.Add(substring))
                {
                    frequencies[substring] = frequencies.GetValueOrDefault(substring) + 1;
                }
            }
        }

        // Lazy greedy selection: a score can only decrease when a segment is selected, so a candidate whose updated score
        // is still the best one is selected
        var queue = new PriorityQueue<(int Sample, int Start), (long Score, int Order)>(Comparer<(long Score, int Order)>.Create((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Order.CompareTo(b.Order)));
        var order = 0;
        for (var sample = 0; sample < samples.Count; sample++)
        {
            for (var start = 0; start + SubstringLength <= samples[sample].Length; start += SegmentStep)
            {
                var score = Score(samples[sample], start);
                if (score > 0)
                {
                    queue.Enqueue((sample, start), (score, order++));
                }
            }
        }

        var segments = new List<byte[]>();
        var length = 0;
        while (length < maxLength && queue.TryDequeue(out var candidate, out var priority))
        {
            var score = Score(samples[candidate.Sample], candidate.Start);
            if (score <= 0)
                continue;

            if (score < priority.Score)
            {
                queue.Enqueue(candidate, (score, priority.Order));
                continue;
            }

            var segment = GetSegment(samples[candidate.Sample], candidate.Start);
            segments.Add(segment.ToArray());
            length += segment.Length;
            for (var i = 0; i + SubstringLength <= segment.Length; i++)
            {
                frequencies[BinaryPrimitives.ReadUInt64LittleEndian(segment[i..])] = 0;
            }
        }

        segments.Reverse();
        var result = segments.SelectMany(segment => segment).ToArray();
        return result.Length > maxLength ? result[^maxLength..] : result;

        long Score(byte[] sample, int start)
        {
            var segment = GetSegment(sample, start);
            seen.Clear();
            long score = 0;
            for (var i = 0; i + SubstringLength <= segment.Length; i++)
            {
                var substring = BinaryPrimitives.ReadUInt64LittleEndian(segment[i..]);
                if (seen.Add(substring) && frequencies.TryGetValue(substring, out var frequency) && frequency > 1)
                {
                    score += frequency;
                }
            }

            return score;
        }

        static ReadOnlySpan<byte> GetSegment(byte[] sample, int start) => sample.AsSpan(start, Math.Min(SegmentLength, sample.Length - start));
    }
}
