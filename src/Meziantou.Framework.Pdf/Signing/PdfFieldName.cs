namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// The fully qualified name of a field (ISO 32000-2, 12.7.4.2): its partial name after the name of its parent. The text is
/// made when it is asked: the names of the fields of a parent, which all start with its name, are not all kept.
/// </summary>
internal sealed class PdfFieldName(PdfFieldName? parent, string partialName)
{
    private readonly PdfFieldName? _parent = parent;
    private readonly string _partialName = partialName;

    public override string ToString()
    {
        if (_parent is null)
            return _partialName;

        // The stack enumerates the last name pushed first: the name of the field at the top of the hierarchy
        var names = new Stack<string>();
        for (var name = this; name is not null; name = name._parent)
        {
            names.Push(name._partialName);
        }

        return string.Join('.', names);
    }
}
