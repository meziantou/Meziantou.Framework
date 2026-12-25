using System.Runtime.Versioning;

namespace Meziantou.Framework;

/// <summary>Computes the paths of the socket that the first instance listens on, on Linux and macOS.</summary>
[UnsupportedOSPlatform("windows")]
internal static class UnixSocketPath
{
    private const UnixFileMode PrivateFolderMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // The path must fit in sockaddr_un with its null terminator: 104 bytes on macOS, 108 on Linux
    private const int MaxPathLength = 103;

    /// <summary>Gets the paths that can be used, by order of preference. There is none when they are all too long.</summary>
    public static IReadOnlyList<string> GetCandidates(string fileName)
    {
        return GetCandidates(
            fileName,
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.GetTempPath());
    }

    internal static IReadOnlyList<string> GetCandidates(string fileName, string? runtimeFolder, string homeFolder, string temporaryFolder)
    {
        var result = new List<string>(capacity: 3);

        // .NET creates the file of the named mutexes in the runtime folder or in the home folder, in this order. The same
        // order gives a single socket to the instances that share a mutex.
        // The name of the folder is short because of the maximum length of the path.
        AddPrivatePath(runtimeFolder, "single-instance");
        AddPrivatePath(homeFolder, Path.Combine(".local", "state", "single-instance"));

        // On Linux all the users share this folder, so another user can create the file first and prevent the first instance
        // from listening. It is only used when there is no other choice, as in some containers. This is also the path that
        // .NET gives to a pipe with this name, where the versions of this library up to 3.1.4 listen.
        AddPath(Path.Combine(temporaryFolder, "CoreFxPipe_" + fileName));
        return result;

        void AddPrivatePath(string? parentFolder, string folderName)
        {
            if (parentFolder is null || !Path.IsPathFullyQualified(parentFolder))
                return;

            var folder = Path.Combine(parentFolder, folderName);
            if (TryCreatePrivateFolder(folder))
            {
                AddPath(Path.Combine(folder, fileName));
            }
        }

        void AddPath(string path)
        {
            if (Encoding.UTF8.GetByteCount(path) <= MaxPathLength)
            {
                result.Add(path);
            }
        }
    }

    /// <summary>Creates a folder that only the user can access.</summary>
    private static bool TryCreatePrivateFolder(string folder)
    {
        try
        {
            _ = Directory.CreateDirectory(folder, PrivateFolderMode);

            // The folder may exist already. Changing its mode also checks that it belongs to the user.
            File.SetUnixFileMode(folder, PrivateFolderMode);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
