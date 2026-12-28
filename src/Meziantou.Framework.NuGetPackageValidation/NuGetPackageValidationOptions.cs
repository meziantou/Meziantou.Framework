namespace Meziantou.Framework.NuGetPackageValidation;

/// <summary>Provides configuration options for NuGet package validation.</summary>
public sealed class NuGetPackageValidationOptions
{
    /// <summary>Gets the default validation options with all standard validation rules.</summary>
    public static NuGetPackageValidationOptions Default
    {
        get
        {
            var options = new NuGetPackageValidationOptions();
            foreach (var rule in NuGetPackageValidationRules.Default)
            {
                options.Rules.Add(rule);
            }

            return options;
        }
    }

    /// <summary>Gets the collection of validation rules to apply to the package.</summary>
    public ICollection<NuGetPackageValidationRule> Rules { get; } = new HashSet<NuGetPackageValidationRule>();

    /// <summary>Gets the collection of error codes to exclude from validation. Errors with these codes will not be reported.</summary>
    public ICollection<int> ExcludedRuleIds { get; } = new HashSet<int>();

    /// <summary>Gets the list of symbol server URLs to check for availability of PDB files.</summary>
    public IList<string> SymbolServers { get; } = new List<string>()
    {
        "https://msdl.microsoft.com/download/symbols/",
        "https://symbols.nuget.org/download/symbols/",
    };

    /// <summary>Gets or sets an optional action to configure HTTP requests made during validation, such as adding authentication headers.</summary>
    public Action<HttpRequestMessage>? ConfigureRequest { get; set; }

    /// <summary>Gets or sets the maximum number of source files that the <see cref="NuGetPackageValidationRules.Symbols"/> rule downloads for each assembly, or <see langword="null"/> to download all of them.
    /// The files of an assembly usually come from the same commit of the same repository, so when one is accessible, the others usually are too. The default value is <see langword="null"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? MaxSourceFilesPerAssembly
    {
        get;
        set
        {
            if (value is { } count)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(count, nameof(value));
            }

            field = value;
        }
    }

    /// <summary>Gets or sets the maximum size, in bytes, of a file that the rules read: an assembly or a symbol file of the package, once it is decompressed, the answer of a symbol server, and a source file.
    /// A larger file is reported as an error. The native libraries of the package can be larger, as the rules only read their headers. The default value is 256 MB (268,435,456 bytes).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public int MaxFileSize
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 256 * 1024 * 1024;

    /// <summary>Gets or sets the client that sends the HTTP requests made during validation. Tests set it to simulate network failures.</summary>
    internal HttpClient? HttpClient { get; set; }

    /// <summary>Gets or sets the delays before each new download of a source file whose server is temporarily unavailable. Tests set it to avoid waiting.</summary>
    internal IReadOnlyList<TimeSpan> SourceFileRetryDelays { get; set; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];
}
