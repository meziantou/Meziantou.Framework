using System.Xml.Linq;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The XFA form of an interactive form (<c>/XFA</c> of the interactive form dictionary, ISO 32000-2, 12.7.9): the
/// packets of an XDP document (XML Forms Architecture 3.3), and the values of its <c>datasets</c> packet.
/// <see cref="PdfInteractiveForm.Xfa"/> returns it.
/// </summary>
/// <remarks>
/// Only the data is read and written: the template, the scripts and the layout of the form are not interpreted. A
/// document whose form is XFA only (a dynamic form) has no fields of its own for the values: a viewer that does not
/// support XFA shows the pages of the document, not the form.
/// </remarks>
public sealed class PdfXfaForm
{
    internal static readonly PdfName XfaName = PdfName.Create("XFA");
    private static readonly PdfName NeedsRenderingName = PdfName.Create("NeedsRendering");
    private const int MaxPackets = 4096;

    private static readonly XNamespace DataNamespace = PdfXfaXml.DataNamespace;
    private static readonly XNamespace XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    private readonly PdfDictionary _dictionary;

    internal PdfXfaForm(PdfInteractiveForm form, PdfDictionary dictionary)
    {
        Form = form;
        _dictionary = dictionary;
    }

    /// <summary>Gets the interactive form the XFA form belongs to.</summary>
    public PdfInteractiveForm Form { get; }

    /// <summary>
    /// Gets a value indicating whether <c>/XFA</c> is one stream that holds the whole XDP document; otherwise it is an
    /// array of packets, a name followed by a stream for each. The packets are written back in the same shape.
    /// </summary>
    public bool IsSingleStream => _dictionary.GetResolved(XfaName) is PdfStream;

    /// <summary>Gets the packets, in the order of the document.</summary>
    /// <exception cref="InvalidPdfContentException"><c>/XFA</c> is one stream that is not a well-formed XML document.</exception>
    /// <exception cref="InvalidOperationException">The XFA form was removed from the document.</exception>
    public IReadOnlyList<PdfXfaPacket> Packets
    {
        get
        {
            var result = new List<PdfXfaPacket>();
            var source = new PdfXfaPacketSource();
            switch (_dictionary.GetResolved(XfaName))
            {
                case PdfStream:
                    var root = source.LoadSingleStream(this).Root;
                    if (root is not null)
                    {
                        var index = 0;
                        foreach (var element in root.Elements())
                        {
                            if (result.Count >= MaxPackets)
                                break;

                            result.Add(new PdfXfaPacket(this, source, element.Name.LocalName, index++));
                        }
                    }

                    break;

                case PdfArray array:
                    for (var i = 0; i + 1 < array.Count && result.Count < MaxPackets; i += 2)
                    {
                        if (array.GetResolved(i) is PdfString name && array.GetResolved(i + 1) is PdfStream stream)
                        {
                            result.Add(new PdfXfaPacket(this, source, name.ToText(), stream));
                        }
                    }

                    break;

                default:
                    throw new InvalidOperationException("The XFA form was removed from the document");
            }

            return result;
        }
    }

    /// <summary>Finds a packet by its name, such as <c>template</c> or <c>datasets</c>.</summary>
    /// <param name="name">The name of the packet.</param>
    /// <returns>The first packet of this name, or <see langword="null"/>.</returns>
    /// <exception cref="InvalidPdfContentException"><c>/XFA</c> is one stream that is not a well-formed XML document.</exception>
    public PdfXfaPacket? FindPacket(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Packets.FirstOrDefault(packet => string.Equals(packet.Name, name, StringComparison.Ordinal));
    }

    /// <summary>
    /// Reads the data of the form: the <c>xfa:data</c> element of the <c>datasets</c> packet, whose children are the
    /// values the fields of the form are bound to. Each call reads it again; <see cref="SaveData(XElement)"/> writes the
    /// changes made to it.
    /// </summary>
    /// <returns>The <c>xfa:data</c> element, in its <c>xfa:datasets</c> document; an empty one when the form has no data.</returns>
    /// <exception cref="InvalidPdfContentException">The <c>datasets</c> packet is not a well-formed XML document.</exception>
    public XElement LoadData() => LoadData(LoadXdp());

    /// <summary>Reads the XDP document when <c>/XFA</c> is one stream, so that the methods that take it do not parse it again for each packet; <see langword="null"/> when each packet is a stream.</summary>
    internal XDocument? LoadXdp() => IsSingleStream ? LoadSingleStream() : null;

    /// <summary>Reads a packet as a document of its own, a copy, from the XDP document <see cref="LoadXdp"/> returned.</summary>
    internal XDocument? LoadPacket(string name, XDocument? xdp)
    {
        if (xdp is null)
            return FindPacket(name)?.Load();

        return FindPacketElement(xdp, name) is { } element ? new XDocument(PdfXfaXml.Detach(element)) : null;
    }

    /// <summary>Reads the data of the form: see <see cref="LoadData()"/>.</summary>
    internal XElement LoadData(XDocument? xdp)
    {
        var document = LoadPacket("datasets", xdp);
        if (document?.Root is not { } datasets)
        {
            datasets = new XElement(DataNamespace + "datasets", new XAttribute(XNamespace.Xmlns + "xfa", PdfXfaXml.DataNamespace));
            document = new XDocument(datasets);
        }

        if (datasets.Elements().FirstOrDefault(element => element.Name.LocalName == "data") is { } data)
            return data;

        data = new XElement(DataNamespace + "data");
        datasets.AddFirst(data);
        return data;
    }

    /// <summary>Writes the document of a data element that <see cref="LoadData()"/> returned to the <c>datasets</c> packet, which is created when the form has none.</summary>
    /// <param name="data">The <c>xfa:data</c> element.</param>
    /// <exception cref="ArgumentException">The element is not in a document.</exception>
    public void SaveData(XElement data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Document is null)
            throw new ArgumentException("The data element is not in a document", nameof(data));

        SaveData(data, LoadXdp());
    }

    /// <summary>Writes the document of a data element to the <c>datasets</c> packet, and to the XDP document <see cref="LoadXdp"/> returned.</summary>
    internal void SaveData(XElement data, XDocument? xdp)
    {
        var document = data.Document!;
        if (xdp is not null)
        {
            var copy = new XElement(document.Root!);
            if (FindPacketElement(xdp, "datasets") is { } element)
            {
                element.ReplaceWith(copy);
            }
            else
            {
                xdp.Root!.Add(copy);
            }

            SaveSingleStream(xdp);
        }
        else if (FindPacket("datasets") is { } packet)
        {
            packet.Save(document);
        }
        else
        {
            AddPacket("datasets", document);
        }
    }

    /// <summary>
    /// Gets the value of a node of the data, found by a path of names separated by periods, each with an optional index
    /// among the nodes of the same name, such as <c>form1.Customer.Name</c> or <c>form1.Items.Item[2].Price</c>.
    /// </summary>
    /// <param name="path">
    /// The path, from the <c>xfa:data</c> element; <c>$data.</c> or <c>xfa.datasets.data.</c> may start it, and
    /// <c>$record.</c> starts it at the record (the first element of the data).
    /// </param>
    /// <returns>The text of the node: empty when it is empty, <see langword="null"/> when the data has no such node, when it is a group of nodes (<c>xfa:dataNode="dataGroup"</c> or a node with children), or when it is null (<c>xsi:nil="true"</c>).</returns>
    /// <exception cref="ArgumentException">The path is not a path of names and indexes (the other SOM expressions are not supported).</exception>
    /// <exception cref="InvalidPdfContentException">The <c>datasets</c> packet is not a well-formed XML document.</exception>
    public string? GetValue(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parsed = PdfXfaPath.Parse(path, nameof(path));
        var node = Find(LoadData(), parsed, create: false, new PdfXfaDataIndex(), out _);
        return node is null || IsGroup(node) || IsNil(node) ? null : node.Value;
    }

    /// <summary>Sets the value of a node of the data, and writes the <c>datasets</c> packet. The nodes of the path that the data does not have are created.</summary>
    /// <param name="path">The path, as <see cref="GetValue(string)"/> takes it.</param>
    /// <param name="value">The text; <see langword="null"/> or empty makes the node empty. The characters XML cannot hold are written as U+FFFD. A value removes the <c>xsi:nil</c> marker of a null node.</param>
    /// <exception cref="ArgumentException">The path is not a path of names and indexes, or one of its indexes is after the next node of its name.</exception>
    /// <exception cref="InvalidOperationException">The node is a group of nodes, not a value.</exception>
    /// <exception cref="InvalidPdfContentException">The <c>datasets</c> packet is not a well-formed XML document.</exception>
    public void SetValue(string path, string? value)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parsed = PdfXfaPath.Parse(path, nameof(path));
        var xdp = LoadXdp();
        var data = LoadData(xdp);
        var node = Find(data, parsed, create: true, new PdfXfaDataIndex(), out var error) ?? throw new ArgumentException(error, nameof(path));
        if (IsGroup(node))
            throw new InvalidOperationException($"The data node '{path}' is a group of nodes, not a value");

        SetNodeValue(node, value);
        SaveData(data, xdp);
    }

    /// <summary>
    /// Removes the XFA form from the document (<c>/XFA</c>) and the <c>/NeedsRendering</c> flag of the catalog: the
    /// fields of the interactive form are kept, and viewers show them.
    /// </summary>
    public void RemoveFromDocument() => Remove(Form.Document.Catalog, _dictionary);

    /// <summary>Removes the XFA form of an interactive form dictionary and the <c>/NeedsRendering</c> flag of the catalog.</summary>
    internal static bool Remove(PdfDictionary catalog, PdfDictionary dictionary)
    {
        catalog.Remove(NeedsRenderingName);
        return dictionary.Remove(XfaName);
    }

    /// <summary>
    /// Gets a value indicating whether a data node is a group of nodes: <c>xfa:dataNode="dataGroup"</c>, or a node with
    /// children that is not rich text (XFA 3.3, the data DOM).
    /// </summary>
    internal static bool IsGroup(XElement node) => node.Attribute(DataNamespace + "dataNode")?.Value switch
    {
        "dataGroup" => true,
        "dataValue" => false,
        _ => node.HasElements && node.Attribute(DataNamespace + "contentType") is null,
    };

    /// <summary>Gets a value indicating whether a data node is null: <c>xsi:nil="true"</c> (XML Schema, 2.6.2).</summary>
    internal static bool IsNil(XElement node) => node.Attribute(XsiNamespace + "nil")?.Value.Trim() is "true" or "1";

    internal static void SetNodeValue(XElement node, string? value)
    {
        node.RemoveNodes();
        node.Attribute(DataNamespace + "contentType")?.Remove();
        if (!string.IsNullOrEmpty(value))
        {
            // A node that has a value is not null anymore
            node.Attribute(XsiNamespace + "nil")?.Remove();
            node.Add(new XText(PdfFormData.ToXmlText(value)));
        }
    }

    /// <summary>
    /// Finds the node of a path, and creates the nodes it does not have when <paramref name="create"/> is set: a node of
    /// an index after the next one is not created. The children of the nodes are found with <paramref name="index"/>,
    /// which a batch of paths shares.
    /// </summary>
    internal static XElement? Find(XElement data, PdfXfaPath path, bool create, PdfXfaDataIndex index, out string? error)
    {
        error = null;
        var current = data;
        if (path.FromRecord)
        {
            current = data.Elements().FirstOrDefault();
            if (current is null)
            {
                error = "The data has no record";
                return null;
            }
        }

        List<XElement>? firstCreatedSiblings = null;
        XElement? firstCreated = null;
        foreach (var (name, position) in path.Segments)
        {
            var children = index.GetChildren(current, name);
            XElement found;
            if (position < children.Count)
            {
                found = children[position];
            }
            else
            {
                if (!create || position != children.Count)
                {
                    // The nodes created for the path are removed: the data does not change
                    if (firstCreated is not null)
                    {
                        firstCreated.Remove();
                        firstCreatedSiblings!.RemoveAt(firstCreatedSiblings.Count - 1);
                    }

                    error = $"The data has no node '{name}[{position}]', nor the node of the previous index";
                    return null;
                }

                // The data nodes are in the namespace of their parent, the record and the nodes of the data element in none
                found = new XElement((ReferenceEquals(current, data) ? XNamespace.None : current.Name.Namespace) + name);
                current.Add(found);
                children.Add(found);
                if (firstCreated is null)
                {
                    firstCreated = found;
                    firstCreatedSiblings = children;
                }
            }

            current = found;
        }

        return current;
    }

    internal XDocument LoadSingleStream() => PdfXfaXml.Load(GetSingleStream().GetDecodedData());

    /// <summary>Gets the stream of the XDP document.</summary>
    /// <exception cref="InvalidOperationException">The packets are streams of their own, or the form was removed.</exception>
    internal PdfStream GetSingleStream() => _dictionary.GetResolved(XfaName) as PdfStream ?? throw new InvalidOperationException("The XFA form is not one stream");

    internal void SaveSingleStream(XDocument document)
    {
        GetSingleStream().SetData(PdfXfaXml.Serialize(document));
    }

    internal static XElement? GetPacketElement(XDocument xdp, int index) => xdp.Root?.Elements().ElementAtOrDefault(index);

    /// <summary>Finds the element of a packet, the first of its name, among the packets <see cref="Packets"/> lists.</summary>
    private static XElement? FindPacketElement(XDocument xdp, string name) => xdp.Root?.Elements().Take(MaxPackets).FirstOrDefault(element => string.Equals(element.Name.LocalName, name, StringComparison.Ordinal));

    /// <summary>Adds a packet to an array of packets: a stream before the <c>postamble</c> packet.</summary>
    private void AddPacket(string name, XDocument document)
    {
        if (_dictionary.GetResolved(XfaName) is not PdfArray array)
            throw new InvalidOperationException("The XFA form was removed from the document");

        var stream = new PdfStream();
        stream.SetData(PdfXfaXml.Serialize(document));
        var position = array.Count & ~1;
        for (var i = 0; i + 1 < array.Count; i += 2)
        {
            if (array.GetResolved(i) is PdfString { } packetName && packetName.ToText() == "postamble")
            {
                position = i;
                break;
            }
        }

        array.Insert(position, PdfString.FromText(name));
        array.Insert(position + 1, Form.Document.Objects.Add(stream));
    }
}
