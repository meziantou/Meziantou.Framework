using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Optimization;

/// <summary>
/// Reads the dictionaries that a viewer can find where a file has another object: some viewers read the dictionary of a
/// stream where a dictionary is expected, so what the optimizer removes is searched there too.
/// </summary>
internal static class LenientDictionaries
{
    /// <summary>Gets an entry when it is a dictionary, or the dictionary of a stream.</summary>
    public static PdfDictionary? GetDictionary(this PdfDictionary dictionary, PdfName key) => AsDictionary(dictionary.GetResolved(key));

    /// <summary>Gets an object that is a dictionary, or the dictionary of a stream.</summary>
    /// <param name="value">The object, not a reference.</param>
    public static PdfDictionary? AsDictionary(PdfObject? value) => value switch
    {
        PdfDictionary dictionary => dictionary,
        PdfStream stream => stream.Dictionary,
        _ => null,
    };

    /// <summary>Gets the dictionaries of an object: the one of a dictionary or of a stream, or those of an array, whatever its depth.</summary>
    /// <param name="value">The object, not a reference.</param>
    public static IReadOnlyList<PdfDictionary> GetDictionaries(PdfObject? value)
    {
        if (AsDictionary(value) is { } single)
            return [single];

        if (value is not PdfArray root)
            return [];

        // An array can contain itself in a broken file
        var result = new List<PdfDictionary>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance) { root };
        var pending = new Stack<PdfArray>();
        pending.Push(root);
        while (pending.TryPop(out var array))
        {
            for (var i = 0; i < array.Count; i++)
            {
                var item = array.GetResolved(i);
                if (AsDictionary(item) is { } dictionary)
                {
                    if (visited.Add(dictionary))
                    {
                        result.Add(dictionary);
                    }
                }
                else if (item is PdfArray child && visited.Add(child))
                {
                    pending.Push(child);
                }
            }
        }

        return result;
    }
}
