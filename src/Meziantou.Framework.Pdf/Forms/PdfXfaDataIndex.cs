using System.Xml.Linq;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The children of the data nodes by their names, built once for each node a path goes through: the paths of a
/// synchronization find their nodes in time proportional to the size of the data, not to its square.
/// </summary>
internal sealed class PdfXfaDataIndex
{
    private static readonly XNamespace DataNamespace = PdfXfaXml.DataNamespace;

    private readonly Dictionary<XElement, Dictionary<string, List<XElement>>> _children = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets the children of a node that have a name, in their order; the elements of the XFA data namespace are not data nodes.</summary>
    public List<XElement> GetChildren(XElement parent, string name)
    {
        if (!_children.TryGetValue(parent, out var byName))
        {
            byName = new Dictionary<string, List<XElement>>(StringComparer.Ordinal);
            foreach (var child in parent.Elements())
            {
                if (child.Name.Namespace == DataNamespace)
                    continue;

                if (!byName.TryGetValue(child.Name.LocalName, out var list))
                {
                    list = [];
                    byName.Add(child.Name.LocalName, list);
                }

                list.Add(child);
            }

            _children.Add(parent, byName);
        }

        if (!byName.TryGetValue(name, out var children))
        {
            children = [];
            byName.Add(name, children);
        }

        return children;
    }
}
