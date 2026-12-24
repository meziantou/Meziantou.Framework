using System.Globalization;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>
/// The edits made to a source file. The versions of the file are identified by the hash of their content, and the PDB gives
/// the hash of the compiled file, so a process knows where its calls are even when another process edited the file: the
/// processes share the edits in the lock file of the source file. The instances are used under the lock of the file.
/// </summary>
internal sealed class SourceFileHistory
{
    private const string Header = "edits-v1 ";
    private const int GenerationLength = 32;

    /// <summary>The size from which the edits of the previous runs are discarded.</summary>
    internal const long MaximumLength = 4 * 1024 * 1024;

    private static readonly TimeSpan MaximumAge = TimeSpan.FromDays(1);

    private readonly Dictionary<string, List<Entry>> _entriesByOldHash = new(StringComparer.Ordinal);
    private string? _firstHash;
    private string? _generation;
    private long _position;

    /// <summary>Reads the edits the other processes added since the last call.</summary>
    /// <param name="stream">The lock file, which this process has locked.</param>
    /// <param name="lastWriteTimeUtc">The last time a process added an edit.</param>
    public void Load(Stream stream, DateTime lastWriteTimeUtc)
    {
        if (_generation is null && (stream.Length > MaximumLength || DateTime.UtcNow - lastWriteTimeUtc > MaximumAge))
        {
            stream.SetLength(0);
        }

        // The file has a new generation each time it is cleared, so a process that is still running knows it must read it again
        var header = new byte[Header.Length + GenerationLength + 1];
        stream.Position = 0;
        var generation = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length ? Encoding.ASCII.GetString(header) : null;
        if (generation is null || !generation.StartsWith(Header, StringComparison.Ordinal) || generation[^1] is not '\n')
        {
            generation = Header + Guid.NewGuid().ToString("N") + "\n";
            stream.SetLength(0);
            stream.Position = 0;
            stream.Write(Encoding.ASCII.GetBytes(generation));
        }

        if (generation != _generation)
        {
            _generation = generation;
            _position = header.Length;
        }

        stream.Position = _position;
        var content = new byte[stream.Length - _position];
        stream.ReadExactly(content);

        // A process that was killed may have written a part of a line
        if (content.Length > 0 && content[^1] is not (byte)'\n')
        {
            stream.Write("\n"u8);
        }

        _position = stream.Length;
        foreach (var line in Encoding.ASCII.GetString(content).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Entry.TryParse(line, out var entry))
            {
                AddEntry(entry);
            }
        }
    }

    /// <summary>Adds an edit, and shares it with the other processes.</summary>
    public void Add(Stream stream, string oldHash, string newHash, SourceFileEdit edit)
    {
        var entry = new Entry(oldHash, newHash, edit);
        if (!AddEntry(entry))
            return;

        stream.Position = stream.Length;
        stream.Write(Encoding.ASCII.GetBytes(entry.ToString() + "\n"));
        _position = stream.Length;
    }

    /// <summary>Returns the positions, in the current version of the file, of the calls of the compiled version.</summary>
    /// <param name="compiledHash">The hash of the version that was compiled, or <see langword="null"/> when it is unknown.</param>
    /// <param name="currentHash">The hash of the current version.</param>
    public SourceFileLineMap GetLineMap(string? compiledHash, string currentHash)
    {
        _firstHash ??= currentHash;
        if (FindEdits(compiledHash ?? _firstHash, currentHash) is not { } edits)
            return SourceFileLineMap.Unknown;

        return new SourceFileLineMap(compiledHash is null ? SourceFileLineMapAccuracy.Assumed : SourceFileLineMapAccuracy.Exact, edits);
    }

    private bool AddEntry(Entry entry)
    {
        if (!_entriesByOldHash.TryGetValue(entry.OldHash, out var entries))
        {
            entries = [];
            _entriesByOldHash.Add(entry.OldHash, entries);
        }

        // The file can go back and forth between two versions, for instance when the user discards the changes
        if (entries.Exists(existing => existing.NewHash == entry.NewHash))
            return false;

        entries.Add(entry);
        return true;
    }

    /// <summary>Returns the shortest list of edits between two versions of the file.</summary>
    private List<SourceFileEdit>? FindEdits(string oldHash, string newHash)
    {
        if (oldHash == newHash)
            return [];

        var previousEntries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(oldHash);
        while (queue.TryDequeue(out var hash))
        {
            if (!_entriesByOldHash.TryGetValue(hash, out var entries))
                continue;

            foreach (var entry in entries)
            {
                if (entry.NewHash == oldHash || !previousEntries.TryAdd(entry.NewHash, entry))
                    continue;

                if (entry.NewHash == newHash)
                {
                    var result = new List<SourceFileEdit>();
                    for (var current = newHash; current != oldHash; current = previousEntries[current].OldHash)
                    {
                        result.Add(previousEntries[current].Edit);
                    }

                    result.Reverse();
                    return result;
                }

                queue.Enqueue(entry.NewHash);
            }
        }

        return null;
    }

    private sealed record Entry(string OldHash, string NewHash, SourceFileEdit Edit)
    {
        public override string ToString()
        {
            return string.Create(CultureInfo.InvariantCulture, $"{OldHash} {NewHash} {Edit.Start.Line} {Edit.Start.Character} {Edit.OldEnd.Line} {Edit.OldEnd.Character} {Edit.NewEnd.Line} {Edit.NewEnd.Character}");
        }

        public static bool TryParse(string value, [NotNullWhen(true)] out Entry? entry)
        {
            entry = null;
            var parts = value.Split(' ');
            if (parts.Length != 8)
                return false;

            Span<int> numbers = stackalloc int[6];
            for (var i = 0; i < numbers.Length; i++)
            {
                if (!int.TryParse(parts[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                    return false;
            }

            var edit = new SourceFileEdit(new(numbers[0], numbers[1]), new(numbers[2], numbers[3]), new(numbers[4], numbers[5]));
            if (edit.Start > edit.OldEnd || edit.Start > edit.NewEnd)
                return false;

            entry = new Entry(parts[0], parts[1], edit);
            return true;
        }
    }
}
