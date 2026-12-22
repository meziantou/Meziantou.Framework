using System.Collections.Concurrent;
using System.Text;
using Meziantou.Framework.Email.Internals.Ndb;

namespace Meziantou.Framework.Email.Internals;

/// <summary>The state shared by the objects of a file.</summary>
internal sealed class PstContext
{
    private static readonly ConcurrentDictionary<int, Encoding> Encodings = new();

    /// <summary>The folders of the hierarchy, with the folder that lists each one.</summary>
    private readonly Dictionary<uint, uint> _folderParents = new() { [Nids.RootFolder] = 0 };
    private NameToIdMap? _nameToIdMap;

    public PstContext(NdbReader reader)
    {
        Reader = reader;
        DefaultEncoding = GetEncoding(reader.Options.DefaultCodePage);
    }

    public NdbReader Reader { get; }

    public PstReadOptions Options => Reader.Options;

    public NameToIdMap NameToIdMap => _nameToIdMap ??= NameToIdMap.Read(Reader);

    /// <summary>The code page of the 8-bit strings of the objects that do not specify one.</summary>
    public Encoding DefaultEncoding { get; }

    /// <summary>
    /// Records the folder that lists a folder, and returns whether it is its parent: the first folder read that lists it.
    /// A malformed file can list a folder in several folders, or in one of its own subfolders. Each folder has one parent, so that the hierarchy is always a finite tree.
    /// </summary>
    public bool TryAddFolder(uint nid, uint parentNid)
    {
        if (_folderParents.TryGetValue(nid, out var existing))
        {
            return existing == parentNid;
        }

        _folderParents.Add(nid, parentNid);
        return true;
    }

    public static Encoding GetEncoding(int codePage)
    {
        return Encodings.GetOrAdd(codePage, value =>
        {
            if (value is 1200)
            {
                return Encoding.Unicode;
            }

            if (value is 65001)
            {
                return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }

            try
            {
                return CodePagesEncodingProvider.Instance.GetEncoding(value) ?? Encoding.GetEncoding(value);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;
            }
        });
    }
}
