using System.Diagnostics;
using Meziantou.Framework.DiffEngine;

#if MEZIANTOU_INLINE_SNAPSHOT_TESTING
using SnapshotException = Meziantou.Framework.InlineSnapshotTesting.InlineSnapshotException;

namespace Meziantou.Framework.InlineSnapshotTesting.MergeTools;
#else
namespace Meziantou.Framework.SnapshotTesting.MergeTools;
#endif

internal sealed class DiffEngineTool(DiffTool tool) : MergeTool
{
    public override MergeToolResult? Start(string currentFilePath, string newFilePath) => Start(currentFilePath, newFilePath, waitForMerge: false);

    internal override MergeToolResult? Start(string currentFilePath, string newFilePath, bool waitForMerge)
    {
        if (!DiffTools.TryFindByName(tool, out var resolvedTool))
            return null;

        return Start(resolvedTool, currentFilePath, newFilePath, waitForMerge);
    }

    internal static MergeToolResult? Start(ResolvedTool resolvedTool, string currentFilePath, string newFilePath, bool waitForMerge)
    {
        // Most launchers of an IDE hand the files over to the running instance and exit right away. VS Code and Cursor
        // can be asked to wait until the diff is closed; the other tools give no such guarantee.
        var waitsForMerge = waitForMerge && resolvedTool.Tool is DiffTool.VisualStudioCode or DiffTool.Cursor;
        var startInfo = resolvedTool.CreateStartInfo(newFilePath, currentFilePath, waitsForMerge ? ["--wait"] : []);

        Process? process = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is not null)
                return new ProcessMergeToolResult(process, waitsForMerge);

            throw new SnapshotException($"Failed to launch diff tool: {startInfo.FileName} {startInfo.Arguments}");
        }
        catch (Exception exception)
        {
            process?.Dispose();
            throw new SnapshotException($"Failed to launch diff tool: {startInfo.FileName} {startInfo.Arguments}", exception);
        }
    }

    public override string ToString() => tool.ToString();
}
