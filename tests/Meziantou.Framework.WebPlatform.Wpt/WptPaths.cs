namespace Meziantou.Framework.WebPlatform.Wpt;

internal static class WptPaths
{
    public static string Root { get; } = FullPath.FromPath(AppContext.BaseDirectory).FindRequiredGitRepositoryRoot();

    public static string SpecData(params string[] path) => Path.Combine([Root, "tests", "Meziantou.Framework.WebPlatform.SpecData", .. path]);

    /// <summary>The root of the web-platform-tests checkout. Run 'eng/webplatform/fetch-tests.sh' to download it.</summary>
    public static string Wpt { get; } = Path.Combine(Root, "tests", "Meziantou.Framework.WebPlatform.External", "wpt");

    public static string Expectations { get; } = Path.Combine(Root, "tests", "Meziantou.Framework.WebPlatform.Wpt", "expectations");

    /// <summary>
    /// The prebuilt WebGPU conformance test suite (the out-wpt folder of the gh-pages branch of gpuweb/cts), served at /webgpu/:
    /// the webgpu folder of the web-platform-tests is empty, the browsers pin their own copy of the suite.
    /// </summary>
    public static string WebGpuCts { get; } = Path.Combine(Root, "tests", "Meziantou.Framework.WebPlatform.External", "webgpu-cts", "out-wpt");

    /// <summary>The test suites served in a folder of the web-platform-tests, instead of the files of the folder.</summary>
    private static readonly (string Folder, string Directory)[] Mounts = [("webgpu", WebGpuCts)];

    /// <summary>The file of a path of the server (relative to the root of the web-platform-tests, with or without a leading slash).</summary>
    public static string GetFile(string path)
    {
        path = path.TrimStart('/');
        foreach (var (folder, directory) in Mounts)
        {
            if (path == folder)
                return directory;

            if (path.StartsWith(folder + "/", StringComparison.Ordinal))
                return Path.Combine(directory, path[(folder.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
        }

        return Path.Combine(Wpt, path.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>The path of a file on the server, relative to the root of the web-platform-tests (the reverse of <see cref="GetFile"/>).</summary>
    public static string GetRelativePath(string file)
    {
        foreach (var (folder, directory) in Mounts)
        {
            var relative = Path.GetRelativePath(directory, file);
            if (relative == ".")
                return folder;

            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                return folder + "/" + relative.Replace(Path.DirectorySeparatorChar, '/');
        }

        return Path.GetRelativePath(Wpt, file).Replace(Path.DirectorySeparatorChar, '/');
    }
}
