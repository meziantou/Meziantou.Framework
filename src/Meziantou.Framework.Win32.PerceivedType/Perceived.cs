using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Windows.Win32;

namespace Meziantou.Framework.Win32;

/// <summary>Defines a file's perceived type based on its extension.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Win32.PerceivedType.Tests/PerceivedTests.cs" ref:region="Perceived_GetPerceivedType" ref:dedent="true">
/// // Get perceived type for a file
/// var perceived = Perceived.GetPerceivedType(".txt");
/// Assert.Equal(PerceivedType.Text, perceived.PerceivedType);
/// Assert.NotEqual(PerceivedTypeSource.Undefined, perceived.PerceivedTypeSource); // e.g. SoftCoded, NativeSupport
///
/// // Add custom perceived types
/// Perceived.AddPerceived(".myext", PerceivedType.Text);
/// Assert.Equal(PerceivedType.Text, Perceived.GetPerceivedType("file.myext").PerceivedType);
///
/// // Add default perceived types for common development file extensions
/// Perceived.AddDefaultPerceivedTypes();
/// Assert.Equal(PerceivedType.Text, Perceived.GetPerceivedType("Program.cs").PerceivedType);
/// </code>
/// </example>
public sealed class Perceived
{
    private static readonly ConcurrentDictionary<string, Perceived> PerceivedTypes = new(StringComparer.OrdinalIgnoreCase);

    // The cache is keyed by a value derived from the caller's argument, and file names often come from untrusted
    // sources. Without these limits a process that classifies arbitrary file names grows the cache forever.
    private const int MaximumCachedExtensionLength = 24;
    private const int MaximumCacheSize = 4096;

    // ConcurrentDictionary.Count acquires all the locks of the dictionary, which is slow and blocks the other threads,
    // so the entries are counted separately. The extensions registered through AddPerceived are not counted.
    private static int s_cachedExtensionCount;

    private Perceived(string extension, PerceivedType perceivedType, PerceivedTypeSource perceivedTypeSource)
    {
        Extension = extension;
        PerceivedType = perceivedType;
        PerceivedTypeSource = perceivedTypeSource;
    }

    /// <summary>Adds default perceived types for common development file extensions such as .cs, .html, .xaml, .sln, etc.</summary>
    public static void AddDefaultPerceivedTypes()
    {
        AddPerceived(".appxmanifest", PerceivedType.Text);
        AddPerceived(".asax", PerceivedType.Text);
        AddPerceived(".ascx", PerceivedType.Text);
        AddPerceived(".ashx", PerceivedType.Text);
        AddPerceived(".asmx", PerceivedType.Text);
        AddPerceived(".bat", PerceivedType.Text);
        AddPerceived(".class", PerceivedType.Application);
        AddPerceived(".cmd", PerceivedType.Text);
        AddPerceived(".cs", PerceivedType.Text);
        AddPerceived(".cshtml", PerceivedType.Text);
        AddPerceived(".css", PerceivedType.Text);
        AddPerceived(".cfxproj", PerceivedType.Text);
        AddPerceived(".config", PerceivedType.Text);
        AddPerceived(".csproj", PerceivedType.Text);
        AddPerceived(".dll", PerceivedType.Application);
        AddPerceived(".exe", PerceivedType.Application);
        AddPerceived(".htm", PerceivedType.Text);
        AddPerceived(".html", PerceivedType.Text);
        AddPerceived(".iqy", PerceivedType.Text);
        AddPerceived(".js", PerceivedType.Text);
        AddPerceived(".master", PerceivedType.Text);
        AddPerceived(".manifest", PerceivedType.Text);
        AddPerceived(".rdl", PerceivedType.Text);
        AddPerceived(".reg", PerceivedType.Text);
        AddPerceived(".resx", PerceivedType.Text);
        AddPerceived(".rtf", PerceivedType.Text);
        AddPerceived(".rzt", PerceivedType.Text);
        AddPerceived(".sln", PerceivedType.Text);
        AddPerceived(".sql", PerceivedType.Text);
        AddPerceived(".sqlproj", PerceivedType.Text);
        AddPerceived(".snippet", PerceivedType.Text);
        AddPerceived(".svc", PerceivedType.Text);
        AddPerceived(".tpl", PerceivedType.Text);
        AddPerceived(".tplxaml", PerceivedType.Text);
        AddPerceived(".vb", PerceivedType.Text);
        AddPerceived(".vbhtml", PerceivedType.Text);
        AddPerceived(".vbproj", PerceivedType.Text);
        AddPerceived(".vbs", PerceivedType.Text);
        AddPerceived(".vdproj", PerceivedType.Text);
        AddPerceived(".wsdl", PerceivedType.Text);
        AddPerceived(".wxi", PerceivedType.Text);
        AddPerceived(".wxl", PerceivedType.Text);
        AddPerceived(".wxs", PerceivedType.Text);
        AddPerceived(".wixlib", PerceivedType.Text);
        AddPerceived(".xaml", PerceivedType.Text);
        AddPerceived(".xsd", PerceivedType.Text);
        AddPerceived(".xsl", PerceivedType.Text);
        AddPerceived(".xslt", PerceivedType.Text);
    }

    /// <summary>Adds a perceived instance to the list.</summary>
    /// <param name="extension">The file extension. May not be null.</param>
    /// <param name="type">The perceived type.</param>
    public static Perceived AddPerceived(string extension, PerceivedType type)
    {
        ArgumentNullException.ThrowIfNull(extension);

        var perceived = new Perceived(extension, type, PerceivedTypeSource.HardCoded);
        PerceivedTypes[perceived.Extension] = perceived;

        return perceived;
    }

    /// <summary>Gets the file's extension.</summary>
    /// <value>The file's extension.</value>
    public string Extension { get; }

    /// <summary>Indicates the normalized perceived type.</summary>
    /// <value>The normalized perceived type.</value>
    public PerceivedType PerceivedType { get; }

    /// <summary>Indicates the source of the perceived type information.</summary>
    /// <value>the source of the perceived type information.</value>
    public PerceivedTypeSource PerceivedTypeSource { get; }

    /// <summary>Gets a file's perceived type based on its extension.</summary>
    /// <param name="fileName">The file name. May not be null.</param>
    /// <returns>An instance of the PerceivedType type.</returns>
    [SupportedOSPlatform("windows5.1.2600")]
    public static Perceived GetPerceivedType(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        var extension = Path.GetExtension(fileName);
        if (PerceivedTypes.TryGetValue(extension, out var ptype))
            return ptype;

        if (!IsSupportedPlatform())
            throw new PlatformNotSupportedException("PerceivedType is only supported on Windows");

        var hr = PInvoke.AssocGetPerceivedType(extension, out var perceivedType, out var flag);
        var perceived = hr.Failed
            ? new Perceived(extension, PerceivedType.Unspecified, PerceivedTypeSource.Undefined)
            : new Perceived(extension, (PerceivedType)perceivedType, (PerceivedTypeSource)flag);

        if (!TryReserveCacheEntry(extension, ref s_cachedExtensionCount))
            return perceived;

        var cached = PerceivedTypes.GetOrAdd(extension, perceived);
        if (!ReferenceEquals(cached, perceived))
        {
            // Another thread added the extension first
            Interlocked.Decrement(ref s_cachedExtensionCount);
        }

        return cached;
    }

    /// <summary>
    /// Returns a <see cref="string"/> that represents the current <see cref="object"/>.
    /// </summary>
    /// <returns>
    /// A <see cref="string"/> that represents the current <see cref="object"/>.
    /// </returns>
    public override string ToString()
    {
        return Extension + ":" + PerceivedType + " (" + PerceivedTypeSource + ")";
    }

    private static bool IsSupportedPlatform()
    {
        return OperatingSystem.IsWindows();
    }

    /// <summary>Determines whether a type resolved through the operating system is worth remembering, and counts it when it is.</summary>
    /// <remarks>
    /// Extensions registered explicitly through <see cref="AddPerceived(string, PerceivedType)"/> are never subject
    /// to these limits. Refusing to cache only makes a later lookup slower; it never changes the result.
    /// </remarks>
    internal static bool TryReserveCacheEntry(string extension, ref int cachedExtensionCount)
    {
        // Once the cache is full, every lookup of an unknown extension gets here: only read the counter in that case,
        // so the threads do not compete to write it.
        if (extension.Length > MaximumCachedExtensionLength || Volatile.Read(ref cachedExtensionCount) >= MaximumCacheSize)
            return false;

        if (Interlocked.Increment(ref cachedExtensionCount) <= MaximumCacheSize)
            return true;

        Interlocked.Decrement(ref cachedExtensionCount);
        return false;
    }

    internal static bool IsExtensionCached(string extension)
    {
        return PerceivedTypes.ContainsKey(extension);
    }
}
