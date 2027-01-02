namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The content of an archive at one of its versions.</summary>
internal sealed class ZpaqIndex
{
    private readonly List<ZpaqDataBlock> _blocks = [];

    /// <summary>Gets the versions of the archive, including the ones that follow the version whose files are read.</summary>
    public List<ZpaqArchiveVersion> Versions { get; } = [];

    /// <summary>Gets or sets the version whose files are read, or <see langword="null"/> when the archive has no version at the requested date.</summary>
    public ZpaqArchiveVersion? Version { get; set; }

    /// <summary>Gets the blocks that contain the fragments, in the order of the identifiers of their fragments.</summary>
    public IReadOnlyList<ZpaqDataBlock> Blocks => _blocks;

    /// <summary>Gets the files and the directories, sorted by the position of their content. The ones without content come first.</summary>
    public List<ZpaqFileItem> Files { get; } = [];

    /// <summary>Gets or sets a value indicating whether the archive has no fragment: it is the index of another archive.</summary>
    public bool IsIndex { get; set; }

    /// <summary>Gets or sets a value indicating whether the archive has files that are not in a version: a streaming archive.</summary>
    public bool IsStreaming { get; set; }

    /// <summary>Gets or sets the position of the end of the last complete version.</summary>
    public long EndPosition { get; set; }

    /// <summary>Gets the identifier of the next fragment.</summary>
    public long NextFragment => _blocks.Count is 0 ? 1 : _blocks[^1].FirstFragment + _blocks[^1].FragmentCount;

    public void AddBlock(ZpaqDataBlock block)
    {
        if (block.FirstFragment < NextFragment)
            throw new InvalidDataException("The fragments of the ZPAQ archive are not in order.");

        _blocks.Add(block);
    }

    /// <summary>Finds the block that contains a fragment.</summary>
    /// <param name="fragment">The identifier of the fragment.</param>
    /// <param name="index">The index of the fragment in the block.</param>
    /// <returns>The block, or <see langword="null"/> when no block contains the fragment.</returns>
    public ZpaqDataBlock? FindBlock(uint fragment, out int index)
    {
        var low = 0;
        var high = _blocks.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var block = _blocks[middle];
            if (fragment < block.FirstFragment)
            {
                high = middle - 1;
            }
            else if (fragment - block.FirstFragment >= block.FragmentCount)
            {
                low = middle + 1;
            }
            else
            {
                index = (int)(fragment - block.FirstFragment);
                return block;
            }
        }

        index = 0;
        return null;
    }
}
