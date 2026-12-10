using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Css.Syntax.InternalSyntax;

internal sealed partial class LanguageParser
{
    /// <summary>The lists that collect the children of a node, reused once the node is built since the node copies them.</summary>
    private readonly Stack<List<GreenNode?>> _listPool = new();

    /// <summary>Gets an empty list from the pool, or a new one when the pool is empty.</summary>
    private List<GreenNode?> RentList() => _listPool.TryPop(out var list) ? list : [];

    /// <summary>Clears <paramref name="list"/> and puts it back in the pool. Nothing may use it afterward.</summary>
    private void ReturnList(List<GreenNode?> list)
    {
        list.Clear();
        _listPool.Push(list);
    }

    /// <summary>Builds the list node of <paramref name="list"/>, as <see cref="SyntaxFactory.List(List{GreenNode?})"/> does, and returns the list to the pool.</summary>
    private GreenNode? PooledList(List<GreenNode?> list)
    {
        var node = SyntaxFactory.List(list);
        ReturnList(list);
        return node;
    }

    /// <summary>Builds the list node of <paramref name="list"/>, as <see cref="SyntaxFactory.TokenList(List{GreenNode?})"/> does, and returns the list to the pool.</summary>
    private GreenNode? PooledTokenList(List<GreenNode?> list)
    {
        var node = SyntaxFactory.TokenList(list);
        ReturnList(list);
        return node;
    }
}
