using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// The patterns that join the items of a list in a locale. <c>{0}</c> is the text before the separator, and <c>{1}</c> the text after it.
/// </summary>
/// <param name="Two">The pattern of a list of two items: "{0} and {1}".</param>
/// <param name="Start">The pattern of the first item and the rest of the list, for a list of three items or more: "{0}, {1}".</param>
/// <param name="Middle">The pattern of an item that is not the first one or one of the last two, and the rest of the list: "{0}, {1}".</param>
/// <param name="End">The pattern of the last two items of a list of three items or more: "{0}, and {1}".</param>
/// <seealso cref="ListFormatter.Patterns"/>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ListPatterns(string Two, string Start, string Middle, string End);
