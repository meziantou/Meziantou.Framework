using System.ComponentModel;
using System.Diagnostics;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>
/// Starts the programs of the PATH only. A program that is not in the PATH fails to start: its name alone could also start
/// a file of the current directory, which can be the repository to update.
/// </summary>
internal sealed class PathProcessFactory(IProcessFactory processFactory) : IProcessFactory
{
    public IProcessHandle Create(ProcessStartInfo startInfo)
    {
        // ProcessWrapper gives the full path of the program that it finds, which can come from a relative entry of the PATH
        var name = Path.GetFileName(startInfo.FileName);
        startInfo.FileName = ExecutableFinder.GetFullExecutablePathFromAbsoluteDirectories(name)
            ?? throw new Win32Exception(2, $"Cannot find '{name}' in the PATH");
        return processFactory.Create(startInfo);
    }
}
