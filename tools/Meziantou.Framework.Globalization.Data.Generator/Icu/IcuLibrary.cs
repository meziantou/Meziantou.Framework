using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization.Data.Generator.Icu;

/// <summary>The C API of a release of ICU4C, loaded from the binaries of the release: the names of its functions end with its major version.</summary>
internal sealed class IcuLibrary
{
    // UErrorCode: the negative values are warnings, such as the use of the data of a parent locale
    private const int BufferOverflow = 15;

    private readonly string _suffix;
    private readonly nint _common;
    private readonly nint _i18n;
    private readonly Dictionary<Type, Delegate> _functions = [];

    private IcuLibrary(nint common, nint i18n, string majorVersion)
    {
        _common = common;
        _i18n = i18n;
        _suffix = "_" + majorVersion;
    }

    /// <summary>Gets the name of the binaries of the current platform in data-versions.json.</summary>
    public static string GetPlatformName()
    {
        if (RuntimeInformation.ProcessArchitecture is Architecture.X64)
        {
            if (OperatingSystem.IsWindows())
                return "windows";

            if (OperatingSystem.IsLinux())
                return "linux";
        }

        throw new PlatformNotSupportedException("The expected texts of ICU are generated on Windows or Linux (x64), with the binaries of the release of ICU");
    }

    /// <summary>Loads the libraries of the archive of a release for the current platform, extracted in a directory.</summary>
    public static IcuLibrary Load(byte[] archive, string version, FullPath directory)
    {
        var majorVersion = version.Split('.')[0];
        Directory.CreateDirectory(directory);

        // In the order of their dependencies: a library already loaded is found by its name
        string[] fileNames;
        if (OperatingSystem.IsWindows())
        {
            fileNames = [$"icudt{majorVersion}.dll", $"icuuc{majorVersion}.dll", $"icuin{majorVersion}.dll"];
            using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
            foreach (var fileName in fileNames)
            {
                zip.Entries.Single(entry => entry.Name == fileName).ExtractToFile(directory / fileName, overwrite: true);
            }
        }
        else
        {
            fileNames = [$"libicudata.so.{version}", $"libicuuc.so.{version}", $"libicui18n.so.{version}"];
            using var gzip = new GZipStream(new MemoryStream(archive), CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && fileNames.Contains(Path.GetFileName(entry.Name), StringComparer.Ordinal))
                {
                    entry.ExtractToFile(directory / Path.GetFileName(entry.Name), overwrite: true);
                }
            }
        }

        NativeLibrary.Load(directory / fileNames[0]);
        var common = NativeLibrary.Load(directory / fileNames[1]);
        return new IcuLibrary(common, NativeLibrary.Load(directory / fileNames[2]), majorVersion);
    }

    /// <summary>Gets the function that has the name of a delegate type.</summary>
    public T Get<T>()
        where T : Delegate
    {
        if (!_functions.TryGetValue(typeof(T), out var function))
        {
            var name = typeof(T).Name + _suffix;
            if (!NativeLibrary.TryGetExport(_common, name, out var address))
            {
                address = NativeLibrary.GetExport(_i18n, name);
            }

            // SAFETY: the address is the one of the function that has the name of the delegate, whose signature is the one of the headers of ICU
            unsafe
            {
                function = Marshal.GetDelegateForFunctionPointer<T>(address);
            }

            _functions.Add(typeof(T), function);
        }

        return (T)function;
    }

    /// <summary>Reads a text of ICU: UTF-16 with its length, or ASCII with a null terminator when the length is null.</summary>
    public static string ReadText(nint text, int? length)
    {
        // SAFETY: the text comes from a function of ICU, and its owner is not closed yet
        unsafe
        {
            return (length is { } value ? Marshal.PtrToStringUni(text, value) : Marshal.PtrToStringAnsi(text)) ?? throw new InvalidOperationException("ICU returned no text");
        }
    }

    public static void Check(int status, string description)
    {
        if (status > 0)
            throw new InvalidOperationException($"ICU failed with the error {status}: {description}");
    }

    public delegate int WriteText(char[] buffer, int capacity, ref int status);

    /// <summary>Calls a function that writes a text in a buffer.</summary>
    public static string GetText(string description, WriteText write)
    {
        var buffer = new char[256];
        while (true)
        {
            var status = 0;
            var length = write(buffer, buffer.Length, ref status);
            if (status == BufferOverflow)
            {
                buffer = new char[length + 1];
                continue;
            }

            Check(status, description);
            return new string(buffer, 0, length);
        }
    }
}
