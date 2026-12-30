namespace Meziantou.Framework.WebPlatform.Html.Parsing;

internal static partial class NamedCharacterReferences
{
    // For each first character, 128 bits for the second characters of the names (all the names have at least two characters)
    private static readonly ulong[] SecondCharacters = CreateSecondCharacters();

    /// <summary>Whether the names of some character references start with two characters.</summary>
    public static bool IsNameStart(char first, char second)
    {
        var secondCharacters = SecondCharacters;
        var index = (first * 2) + (second >> 6);
        return second < 128 && (uint)index < (uint)secondCharacters.Length && ((secondCharacters[index] >> second) & 1) != 0;
    }

    private static ulong[] CreateSecondCharacters()
    {
        var result = new ulong[256];
        for (var child = 0; child < NodeChildCount[0]; child++)
        {
            var node = NodeFirstChild[0] + child;
            for (var grandchild = 0; grandchild < NodeChildCount[node]; grandchild++)
            {
                var second = NodeCharacter[NodeFirstChild[node] + grandchild];
                result[(NodeCharacter[node] * 2) + (second >> 6)] |= 1UL << second;
            }
        }

        return result;
    }
}
