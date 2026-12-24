using System.Xml;
using Meziantou.Framework.NuGetPackageValidation.Rules;
using NuGet.Packaging.Core;

namespace Meziantou.Framework.NuGetPackageValidation;

/// <summary>Provides methods to validate NuGet packages against a set of rules to ensure they follow best practices and contain required metadata.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Framework.NuGetPackageValidation.Samples/Examples.cs" ref:region="NuGetPackageValidator_Example" ref:dedent="true">
/// // Validate a package with default rules
/// var packagePath = FullPath.FromPath("MyPackage.1.0.0.nupkg");
/// var result = await NuGetPackageValidator.ValidateAsync(packagePath);
/// if (!result.IsValid)
/// {
///     foreach (var error in result.Errors)
///     {
///         Console.WriteLine($"{error.ErrorCode}: {error.Message}");
///     }
/// }
///
/// // Validate with specific rules
/// var options = new NuGetPackageValidationOptions();
/// options.Rules.Add(NuGetPackageValidationRules.LicenseMustBeSet);
/// options.Rules.Add(NuGetPackageValidationRules.AuthorMustBeSet);
/// var customResult = await NuGetPackageValidator.ValidateAsync(packagePath, options);
/// </code>
/// </example>
public static class NuGetPackageValidator
{
    /// <summary>Validates a NuGet package using the default set of validation rules.</summary>
    /// <param name="packagePath">The path to the NuGet package file (.nupkg) to validate.</param>
    /// <param name="cancellationToken">A token to cancel the validation operation.</param>
    /// <returns>A task that represents the asynchronous validation operation. The task result contains the validation result with any errors found.</returns>
    public static Task<NuGetPackageValidationResult> ValidateAsync(FullPath packagePath, CancellationToken cancellationToken = default)
    {
        return ValidateAsync(packagePath, NuGetPackageValidationOptions.Default, cancellationToken);
    }

    /// <summary>Validates a NuGet package using a custom set of validation rules.</summary>
    /// <param name="packagePath">The path to the NuGet package file (.nupkg) to validate.</param>
    /// <param name="rules">The collection of validation rules to apply.</param>
    /// <param name="cancellationToken">A token to cancel the validation operation.</param>
    /// <returns>A task that represents the asynchronous validation operation. The task result contains the validation result with any errors found.</returns>
    public static Task<NuGetPackageValidationResult> ValidateAsync(FullPath packagePath, IEnumerable<NuGetPackageValidationRule> rules, CancellationToken cancellationToken = default)
    {
        var options = new NuGetPackageValidationOptions();
        foreach (var rule in rules)
        {
            options.Rules.Add(rule);
        }

        return ValidateAsync(packagePath, options, cancellationToken);
    }

    /// <summary>Validates a NuGet package using custom validation options.</summary>
    /// <param name="packagePath">The path to the NuGet package file (.nupkg) to validate.</param>
    /// <param name="options">The validation options that specify which rules to apply and other configuration settings.</param>
    /// <param name="cancellationToken">A token to cancel the validation operation.</param>
    /// <returns>A task that represents the asynchronous validation operation. The task result contains the validation result with any errors found.</returns>
    public static async Task<NuGetPackageValidationResult> ValidateAsync(FullPath packagePath, NuGetPackageValidationOptions options, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath))
            return CreateResult(options, ErrorCodes.FileNotFound, $"NuGet package '{packagePath}' not found");

        return await ValidateAsync(() => new NuGetPackageValidationContext(packagePath, options, cancellationToken), packagePath, options).ConfigureAwait(false);
    }

    /// <summary>Validates a package that is not on the disk. The fuzz targets use it.</summary>
    internal static Task<NuGetPackageValidationResult> ValidateAsync(Stream package, Stream? symbolPackage, NuGetPackageValidationOptions options, CancellationToken cancellationToken = default)
    {
        return ValidateAsync(() => new NuGetPackageValidationContext(package, symbolPackage, options, cancellationToken), "stream", options);
    }

    private static async Task<NuGetPackageValidationResult> ValidateAsync(Func<NuGetPackageValidationContext> createContext, string packageName, NuGetPackageValidationOptions options)
    {
        NuGetPackageValidationContext? context = null;
        try
        {
            try
            {
                context = createContext();

                // The nuspec is read on its first use. Every package has one, with a valid id and version.
                // NuGet throws an ArgumentException when the id is missing or when the version is not valid.
                _ = context.Package.NuspecReader.GetIdentity();
            }
            catch (Exception ex) when (ex is InvalidDataException or PackagingException or XmlException or ArgumentException)
            {
                return CreateResult(options, ErrorCodes.InvalidPackage, GetInvalidPackageMessage(packageName, ex));
            }

            foreach (var rule in options.Rules)
            {
                try
                {
                    await rule.ExecuteAsync(context).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidDataException or PackagingException)
                {
                    // A file or a metadata of the package is corrupted. The rules that do not read it still run,
                    // and the ones that read it report the same error.
                    var message = GetInvalidPackageMessage(packageName, ex);
                    if (!context.Errors.Any(error => error.ErrorCode == ErrorCodes.InvalidPackage && error.Message == message))
                    {
                        context.ReportError(ErrorCodes.InvalidPackage, message);
                    }
                }
            }

            return new NuGetPackageValidationResult(context.Errors);
        }
        finally
        {
            context?.Dispose();
        }
    }

    private static string GetInvalidPackageMessage(string packageName, Exception exception)
    {
        return $"NuGet package '{packageName}' cannot be read: {exception.Message}";
    }

    private static NuGetPackageValidationResult CreateResult(NuGetPackageValidationOptions options, int errorCode, string message)
    {
        if (options.ExcludedRuleIds.Contains(errorCode))
            return new NuGetPackageValidationResult([]);

        return new NuGetPackageValidationResult([new NuGetPackageValidationError(errorCode, message, helpText: null)]);
    }
}
