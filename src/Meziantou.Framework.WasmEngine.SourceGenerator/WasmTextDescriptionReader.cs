using System.Collections.Generic;
using System.Threading;
using Meziantou.Framework.WasmEngine.Text;

namespace Meziantou.Framework.WasmEngine.SourceGeneration;

/// <summary>
/// Converts a module of the text format to the binary format, as the engine does (<c>WasmRuntime.WatToWasm</c>), and reads
/// its exports. The names of the parameters, which the binary format does not keep, are the ones of the text.
/// </summary>
internal static class WasmTextDescriptionReader
{
    /// <summary>Reads a module.</summary>
    /// <param name="text">The text of the module.</param>
    /// <param name="bytes">The module in the binary format.</param>
    /// <param name="cancellationToken">The token that cancels the conversion.</param>
    /// <returns>The exports of the module, or null when the text is a component.</returns>
    /// <exception cref="WasmDescriptionException">The text is malformed, or the module is malformed.</exception>
    public static WasmModuleDescription? Read(string text, out byte[] bytes, CancellationToken cancellationToken)
    {
        var info = new WatModuleInfo();
        try
        {
            var nodes = SExpressionReader.Parse(text, cancellationToken);
            if (nodes.Count == 1 && nodes[0].IsListOf("component"))
            {
                bytes = [];
                return null;
            }

            bytes = WatParser.ParseModule(nodes, info, cancellationToken);
        }
        catch (WatException ex)
        {
            throw new WasmDescriptionException(ex.Reason, ex.Position);
        }

        try
        {
            return WasmBinaryDescriptionReader.Read(bytes, info.FunctionParameterNames);
        }
        catch (WasmDescriptionException ex)
        {
            // The position is an offset of the bytes: only the position of an export is known in the text
            var position = ex.ExportIndex is { } index && index < info.Exports.Count ? info.Exports[index].Position : 0;
            throw new WasmDescriptionException(ex.Reason, position);
        }
    }
}
