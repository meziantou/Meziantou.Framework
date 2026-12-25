namespace Meziantou.Framework.WasmEngine.Text;

// The encoding of the core types of a component (the core type definitions and the declarations of the core module types)
internal sealed partial class WatParser
{
    /// <summary>Creates a parser that encodes core types: the type indices are resolved in <paramref name="typeSpace"/>, where the new types are added.</summary>
    public static WatParser ForCoreTypes(IndexSpace typeSpace, CancellationToken cancellationToken) => new(typeSpace, info: null, cancellationToken);

    /// <summary>
    /// Encodes a type definition <c>(type $id? ...)</c> or a recursion group <c>(rec (type ...)*)</c>, and adds its types to the
    /// index space. In a type definition of a component, a non-final sub type is prefixed by <c>0x00</c> to distinguish it from a
    /// module type (<paramref name="prefixNonFinalSubType"/>).
    /// </summary>
    public void EncodeCoreTypes(SNode node, ByteWriter writer, bool prefixNonFinalSubType)
    {
        if (node.IsListOf("rec"))
        {
            var items = node.Items!;
            for (var i = 1; i < items.Count; i++)
            {
                if (!items[i].IsListOf("type"))
                    throw new WatException("expected a type definition", items[i].Position);

                DeclareType(items[i]);
            }

            writer.Byte(0x4E);
            writer.U32((uint)_types.Count);
        }
        else
        {
            DeclareType(node);
            if (prefixNonFinalSubType && !_types[0].Final)
            {
                writer.Byte(0x00);
            }
        }

        foreach (var type in _types)
        {
            EncodeTypeDefinition(type, writer);
        }

        // The types are only needed for their encoding
        _types.Clear();
    }

    /// <summary>
    /// Reads the signature of a function type, <c>(param ...)* (result ...)*</c>, and moves after it. The returned text is the
    /// same for two signatures only when they have the same types.
    /// </summary>
    public string ReadCoreSignature(List<SNode> items, ref int index) => ReadSignature(items, ref index, allowNames: true).Key;

    public void EncodeCoreValueType(SNode node, ByteWriter writer) => WriteValType(node, writer);

    public void EncodeCoreTableType(List<SNode> items, ref int index, ByteWriter writer) => WriteTableType(items, ref index, writer);

    public static void EncodeCoreMemoryType(List<SNode> items, ref int index, ByteWriter writer) => WriteMemoryType(items, ref index, writer);

    public void EncodeCoreGlobalType(SNode node, ByteWriter writer) => WriteGlobalType(node, writer);
}
