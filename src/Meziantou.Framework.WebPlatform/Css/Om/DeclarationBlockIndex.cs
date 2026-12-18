namespace Meziantou.Framework.WebPlatform.Css.Om;

/// <summary>
/// The positions of the declarations of a block by property name, while the parser adds declarations to it (see
/// <see cref="CssStyleDeclaration.AddDeclaration"/>): a declaration of the same property is found without a scan of the
/// block, so a block of many distinct properties (e.g. custom properties) is parsed in linear time. A replaced declaration is
/// removed by <see cref="Complete"/>, once the block is parsed.
/// </summary>
internal sealed class DeclarationBlockIndex
{
    // The small blocks are scanned: the index is created when the block has more declarations
    private const int MinIndexedCount = 16;

    private Dictionary<string, int>? _positions;
    private bool _hasRemovedDeclarations;

    /// <summary>
    /// Adds a declaration, as <see cref="CssStyleDeclaration.AddDeclaration"/>: it replaces the declaration of the same property,
    /// which is moved to the end of the block, unless that declaration is important and the added one is not.
    /// </summary>
    public void Add(List<CssDeclarationEntry> declarations, CssDeclarationEntry declaration)
    {
        if (_positions is null)
        {
            if (declarations.Count < MinIndexedCount)
            {
                CssStyleDeclaration.AddDeclaration(declarations, declaration);
                return;
            }

            _positions = new Dictionary<string, int>(declarations.Count * 2, StringComparer.Ordinal);
            for (var i = 0; i < declarations.Count; i++)
            {
                _positions[declarations[i].Name] = i;
            }
        }

        if (_positions.TryGetValue(declaration.Name, out var position))
        {
            // An important declaration is not overridden by a later normal declaration
            if (declarations[position].Important && !declaration.Important)
                return;

            declarations[position] = null!;
            _hasRemovedDeclarations = true;
        }

        _positions[declaration.Name] = declarations.Count;
        declarations.Add(declaration);
    }

    /// <summary>Removes the replaced declarations from the block.</summary>
    public void Complete(List<CssDeclarationEntry> declarations)
    {
        if (_hasRemovedDeclarations)
        {
            declarations.RemoveAll(static declaration => declaration is null);
            _hasRemovedDeclarations = false;
        }

        _positions = null;
    }
}