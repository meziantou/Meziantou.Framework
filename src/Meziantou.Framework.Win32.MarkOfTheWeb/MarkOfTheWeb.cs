using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.System.Com.Urlmon;

namespace Meziantou.Framework.Win32;

/// <summary>
/// Provides methods to interact with the Mark of the Web (MOTW) security feature in Windows.
/// MOTW helps protect users from potentially unsafe content downloaded from the internet by storing
/// the origin zone information in an Alternate Data Stream (ADS) named "Zone.Identifier".
/// </summary>
/// <example>
/// Add, read, and remove the Mark of the Web of a file:
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Win32.MarkOfTheWeb.Tests/MarkOfTheWebTests.cs" ref:region="MarkOfTheWeb_SetGetRemove" ref:dedent="true">
/// var path = Path.GetTempFileName();
///
/// // Add the Mark of the Web to a file
/// MarkOfTheWeb.SetFileZone(path, UrlZone.Internet);
///
/// // Get the zone of a file
/// var zone = MarkOfTheWeb.GetFileZone(path);
/// Assert.Equal(UrlZone.Internet, zone);
///
/// // Remove the Mark of the Web from a file
/// MarkOfTheWeb.RemoveFileZone(path);
/// Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
/// </code>
/// </example>
[SupportedOSPlatform("windows")]
public static class MarkOfTheWeb
{
    private const string ZoneIdentifierStreamSuffix = ":Zone.Identifier";
    private const string ExtendedPathPrefix = @"\\?\";
    private const string ExtendedUncPathPrefix = @"\\?\UNC\";

    // The stream comes with the file, so its size is not trusted. A stream holds a few hundred bytes, and this limit
    // leaves room for very long URLs.
    internal const int MaximumZoneIdentifierLength = 1024 * 1024;

    private static readonly UTF8Encoding ZoneIdentifierEncoding = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Removes the Mark of the Web zone information from a file by deleting the Zone.Identifier alternate data stream.</summary>
    /// <param name="filePath">The path to the file from which to remove the zone information.</param>
    /// <remarks>
    /// Does nothing when the file carries no zone information, or when the file or its directory does not exist.
    /// The zone information of a read-only file is removed too, and the file stays read-only.
    /// </remarks>
    public static void RemoveFileZone(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        filePath = Path.GetFullPath(filePath);
        try
        {
            ChangeZoneIdentifierStream(filePath, File.Delete);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
        }
    }

    /// <summary>Gets the security zone of a file using the Windows Security Manager COM API.</summary>
    /// <param name="filePath">The path to the file to query.</param>
    /// <returns>
    /// The <see cref="UrlZone"/> of the file, or <see cref="UrlZone.Invalid"/> if the zone cannot be determined.
    /// Windows can also report a custom zone, numbered 1000 and above, that has no named <see cref="UrlZone"/> member.
    /// </returns>
    /// <remarks>The zone of a symbolic link is the zone of the file it points to, or <see cref="UrlZone.Invalid"/> if this file cannot be found.</remarks>
    public static UrlZone GetFileZone(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);

        if (!File.Exists(filePath))
            return UrlZone.Invalid;

        filePath = Path.GetFullPath(filePath);

        try
        {
            using var comScope = ComInitializationScope.Enter();
            var securityManager = unsafe(CreateSecurityManager());
            if (securityManager is null)
                return UrlZone.Invalid;

            try
            {
                if (!TryGetPathToEvaluate(filePath, out var path))
                    return UrlZone.Invalid;

                // Without this flag, Windows can skip the zone information of a file stored on a network share
                // and report the zone of the share instead.
                return (UrlZone)unsafe(MapFileToZone(securityManager, path, PInvoke.MUTZ_REQUIRESAVEDFILECHECK));
            }
            finally
            {
                _ = unsafe(securityManager->Release());
            }
        }
        catch (Exception exception) when (IsEvaluationFailure(exception))
        {
            // The security manager could not answer for this path. Anything else is a real failure
            // and is left to propagate rather than being reported as an undeterminable zone.
        }

        return UrlZone.Invalid;
    }

    /// <summary>Gets the raw content of the Zone.Identifier alternate data stream from a file.</summary>
    /// <param name="filePath">The path to the file to read.</param>
    /// <returns>The content of the Zone.Identifier stream, or <see langword="null"/> if the file does not have zone information, or if the file or its directory does not exist.</returns>
    /// <remarks>
    /// Windows and web browsers write the stream as ASCII. A byte order mark, if present, takes precedence,
    /// so streams written as UTF-16 by earlier versions of this library are still decoded correctly.
    /// </remarks>
    /// <exception cref="InvalidDataException">The stream is larger than 1 MB. The stream comes with the file, so its size is not trusted.</exception>
    public static string? GetFileZoneContent(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);

        filePath = Path.GetFullPath(filePath);
        var adsPath = filePath + ZoneIdentifierStreamSuffix;

        try
        {
            using var stream = new FileStream(adsPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
            var content = ReadZoneIdentifierStream(stream, filePath);

            // The reader honors a byte order mark when there is one and falls back to the requested
            // encoding otherwise. UTF-8 is a superset of the ASCII that Windows writes.
            using var reader = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
        }

        return null;
    }

    private static MemoryStream ReadZoneIdentifierStream(FileStream stream, string filePath)
    {
        // The stream can grow while it is read, so its length only gives the initial size of the buffer.
        // The last byte of the buffer is there to detect the end of the stream.
        var buffer = new byte[(int)Math.Min(stream.Length, MaximumZoneIdentifierLength) + 1];
        var count = 0;
        while (true)
        {
            var read = stream.Read(buffer, count, buffer.Length - count);
            if (read is 0)
                return new MemoryStream(buffer, 0, count, writable: false);

            count += read;
            if (count > MaximumZoneIdentifierLength)
                throw new InvalidDataException($"The Zone.Identifier stream of '{filePath}' is larger than {MaximumZoneIdentifierLength} bytes");

            if (count == buffer.Length)
            {
                Array.Resize(ref buffer, Math.Min(count * 2, MaximumZoneIdentifierLength + 1));
            }
        }
    }

    /// <summary>Gets the zone information stored in the Zone.Identifier alternate data stream of a file.</summary>
    /// <param name="filePath">The path to the file to read.</param>
    /// <returns>The parsed content of the Zone.Identifier stream, or <see langword="null"/> if the file does not have zone information, or if the file or its directory does not exist.</returns>
    /// <remarks>
    /// This reports what the stream records, not the zone Windows assigns to the file.
    /// Use <see cref="GetFileZone(string)"/> or <see cref="IsUntrusted(string)"/> to make a security decision.
    /// </remarks>
    /// <exception cref="InvalidDataException">The stream is larger than 1 MB. The stream comes with the file, so its size is not trusted.</exception>
    public static ZoneIdentifier? GetFileZoneIdentifier(string filePath)
    {
        var content = GetFileZoneContent(filePath);
        if (content is null)
            return null;

        return ZoneIdentifier.Parse(content);
    }

    /// <summary>Sets the Mark of the Web zone information for a file by writing to the Zone.Identifier alternate data stream.</summary>
    /// <param name="filePath">The path to the file to mark.</param>
    /// <param name="zone">The security zone to assign to the file.</param>
    /// <param name="referrerUrl">Optional URL of the page that linked to the file. An empty string is treated as no URL.</param>
    /// <param name="hostUrl">Optional URL of the host from which the file was downloaded. An empty string is treated as no URL.</param>
    /// <remarks>The zone information of a read-only file is set too, and the file stays read-only.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="zone"/> is not one of <see cref="UrlZone.LocalMachine"/>, <see cref="UrlZone.Intranet"/>, <see cref="UrlZone.Trusted"/>, <see cref="UrlZone.Internet"/>, or <see cref="UrlZone.Untrusted"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="referrerUrl"/> or <paramref name="hostUrl"/> contains a carriage return, a line feed, or a null character.</exception>
    /// <exception cref="FileNotFoundException"><paramref name="filePath"/> does not point to an existing file. A directory is not a file.</exception>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings")]
    public static void SetFileZone(string filePath, UrlZone zone, string? referrerUrl = null, string? hostUrl = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);

        // Validates the zone and the URLs before touching the file
        var content = ZoneIdentifier.CreateContent(zone, referrerUrl, hostUrl);

        // Creating a stream on a missing file creates the file, so a mistyped path would silently
        // leave behind an empty file carrying the mark.
        if (!File.Exists(filePath))
            throw new FileNotFoundException("File not found", filePath);

        filePath = Path.GetFullPath(filePath);

        // Windows and web browsers write the stream as ASCII. UTF-8 without a byte order mark produces
        // the same bytes for the ASCII that URLs are normally made of, while still preserving the rest.
        ChangeZoneIdentifierStream(filePath, adsPath => File.WriteAllText(adsPath, content, ZoneIdentifierEncoding));
    }

    /// <summary>
    /// Determines whether a file is from an untrusted source based on its security zone.
    /// Files outside of the Local Machine, Trusted, and Intranet zones are considered untrusted.
    /// </summary>
    /// <param name="filePath">The path to the file to check.</param>
    /// <returns>
    /// <see langword="true"/> if the file is from an untrusted zone (Internet or Restricted), or if Windows cannot evaluate its zone;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// A symbolic link is as trusted as the file it points to. It is untrusted when this file cannot be found.
    /// </remarks>
    /// <exception cref="FileNotFoundException"><paramref name="filePath"/> does not point to an existing file. A directory is not a file.</exception>
    public static bool IsUntrusted(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);

        // Answering "not untrusted" for a path that was never examined would let a typo pass a gate
        // written as: if (MarkOfTheWeb.IsUntrusted(path)) return;
        if (!File.Exists(filePath))
            throw new FileNotFoundException("File not found", filePath);

        filePath = Path.GetFullPath(filePath);

        using var comScope = ComInitializationScope.Enter();

        var securityManager = unsafe(CreateSecurityManager());
        if (securityManager is null)
            return true;

        try
        {
            if (!TryGetPathToEvaluate(filePath, out var path))
                return true;

            if (unsafe(MapFileToZone(securityManager, path, PInvoke.MUTZ_NOSAVEDFILECHECK)) >= (uint)UrlZone.Internet)
                return true;

            // For files currently stored in trusted locations, ensure we also look for any MotW storing the original source location
            return unsafe(MapFileToZone(securityManager, path, PInvoke.MUTZ_REQUIRESAVEDFILECHECK)) >= (uint)UrlZone.Internet;
        }
        catch (Exception exception) when (IsEvaluationFailure(exception))
        {
            // The security manager could not evaluate the path, for example because it is longer than a URL can be,
            // or the target of a link could not be resolved.
            // A file whose origin cannot be established is not a trusted one.
            return true;
        }
        finally
        {
            _ = unsafe(securityManager->Release());
        }
    }

    // MapUrlToZone reports an error as an HRESULT, which becomes an exception whose type depends on its value.
    // The IO exceptions also come from the resolution of the symbolic links.
    private static bool IsEvaluationFailure(Exception exception)
    {
        return exception is COMException or ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException;
    }

    /// <summary>Gets the path of the file that opening <paramref name="fullPath"/> opens, in a form that MapUrlToZone accepts.</summary>
    /// <remarks>
    /// MapUrlToZone evaluates a symbolic link itself, not its target. A link carries no mark, so a marked file would be
    /// trusted when it is reached through a link. The links in the directories of the path are followed to find the mark,
    /// but not to find the location: a file of a network share would be in the zone of the local computer.
    /// </remarks>
    /// <returns><see langword="false"/> when the path is a link whose target is not an existing file.</returns>
    private static bool TryGetPathToEvaluate(string fullPath, [NotNullWhen(true)] out string? path)
    {
        // The final target of a link is only correct for a network path when the path of the link has the prefix
        path = AddExtendedPathPrefix(fullPath);

        // The final target of a link has no link in its own directories, so only the link closest to the file is resolved
        var rootLength = Path.GetPathRoot(path.AsSpan()).Length;
        for (var current = path; current is not null && current.Length > rootLength; current = Path.GetDirectoryName(current))
        {
            // Resolving a path that is not a link fails when the user cannot list its directory, so check the attributes first
            var isDirectory = current.Length < path.Length;
            if (!(isDirectory ? IsDirectoryReparsePoint(current) : File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)))
                continue;

            var target = isDirectory ? Directory.ResolveLinkTarget(current, returnFinalTarget: true) : File.ResolveLinkTarget(current, returnFinalTarget: true);

            // The other reparse points, such as the files of a cloud storage, are not links
            if (target is null)
                continue;

            if (!target.Exists)
            {
                path = null;
                return false;
            }

            path = isDirectory ? Path.Join(target.FullName, path.AsSpan(current.Length + 1)) : target.FullName;
            break;
        }

        path = RemoveExtendedPathPrefix(path);
        return true;
    }

    private static bool IsDirectoryReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A user can open a file without being allowed to read the attributes of all its directories. Windows can still
            // evaluate the path as it is.
            return false;
        }
    }

    private static string AddExtendedPathPrefix(string fullPath)
    {
        if (fullPath.StartsWith(ExtendedPathPrefix, StringComparison.Ordinal))
            return fullPath;

        if (fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
            return string.Concat(ExtendedPathPrefix, fullPath.AsSpan(4));

        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return string.Concat(ExtendedUncPathPrefix, fullPath.AsSpan(2));

        return ExtendedPathPrefix + fullPath;
    }

    /// <summary>Removes the prefix that MapUrlToZone rejects.</summary>
    /// <remarks>
    /// The prefix turns the normalization of the path off: "\\?\C:\file.txt." and "C:\file.txt." are different files. The path
    /// keeps its prefix when removing it would evaluate another file. MapUrlToZone then rejects it, so the file is not trusted.
    /// </remarks>
    internal static string RemoveExtendedPathPrefix(string path)
    {
        string result;
        if (path.StartsWith(ExtendedUncPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            result = string.Concat(@"\\", path.AsSpan(ExtendedUncPathPrefix.Length));
        }
        else if (path.StartsWith(ExtendedPathPrefix, StringComparison.Ordinal))
        {
            result = path[ExtendedPathPrefix.Length..];
        }
        else
        {
            return path;
        }

        return Path.IsPathFullyQualified(result) && Path.GetFullPath(result) == result ? result : path;
    }

    private static unsafe IInternetSecurityManager* CreateSecurityManager()
    {
        unsafe
        {
            IInternetSecurityManager* securityManager;
            var hr = PInvoke.CoInternetCreateSecurityManager(pSP: null, &securityManager, dwReserved: 0);
            return hr.Failed ? null : securityManager;
        }
    }

    private static unsafe uint MapFileToZone(IInternetSecurityManager* securityManager, string fullPath, uint flags)
    {
        unsafe
        {
            // MapUrlToZone expects a URL. Without these flags, a '%' in a file name is decoded as an escape sequence
            // and a '#' starts a fragment, so Windows would evaluate a different path than the file being checked.
            // Windows also keeps the zones for the lifetime of the process: a file that is marked, or replaced by a marked
            // file, after a first evaluation would stay trusted.
            securityManager->MapUrlToZone(fullPath, out var zone, flags | PInvoke.MUTZ_ISFILE | PInvoke.MUTZ_DONT_UNESCAPE | PInvoke.MUTZ_DONT_USE_CACHE);
            return zone;
        }
    }

    // The read-only attribute applies to every stream of a file, so it also prevents changing Zone.Identifier.
    // The mark describes where the file came from rather than its content, so clear the attribute for the
    // duration of the change and restore it afterwards.
    private static void ChangeZoneIdentifierStream(string fullPath, Action<string> change)
    {
        var adsPath = fullPath + ZoneIdentifierStreamSuffix;
        try
        {
            change(adsPath);
        }
        catch (UnauthorizedAccessException) when (TryGetReadOnlyAttributes(fullPath, out var attributes))
        {
            File.SetAttributes(fullPath, attributes & ~FileAttributes.ReadOnly);
            try
            {
                change(adsPath);
            }
            finally
            {
                File.SetAttributes(fullPath, attributes);
            }
        }
    }

    private static bool TryGetReadOnlyAttributes(string fullPath, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(fullPath);
            return attributes.HasFlag(FileAttributes.ReadOnly);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            attributes = default;
            return false;
        }
    }
}
