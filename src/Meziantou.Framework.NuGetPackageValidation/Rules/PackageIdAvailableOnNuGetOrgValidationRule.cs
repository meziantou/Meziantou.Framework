using System.Net;

namespace Meziantou.Framework.NuGetPackageValidation.Rules;

internal sealed class PackageIdAvailableOnNuGetOrgValidationRule : NuGetPackageValidationRule
{
    public override async Task ExecuteAsync(NuGetPackageValidationContext context)
    {
        var packageIdentity = await context.Package.GetIdentityAsync(context.CancellationToken).ConfigureAwait(false);
        var packageId = packageIdentity.Id;

        // The registration index is the documented way to check if a package id is registered.
        // The package page (https://www.nuget.org/packages/<id>) answers 404 to HEAD requests whether or not the package exists.
        // Only the semver2 index (RegistrationsBaseUrl/3.6.0) contains the packages whose versions are all SemVer 2.0.0 versions, such as 1.0.0-preview.1.
        // https://learn.microsoft.com/en-us/nuget/api/registration-base-url-resource?WT.mc_id=DT-MVP-5003978
        var url = "https://api.nuget.org/v3/registration5-gz-semver2/" + Uri.EscapeDataString(packageId.ToLowerInvariant()) + "/index.json";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await context.SendHttpRequestAsync(request, context.CancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                context.ReportError(ErrorCodes.PackageIdExistsOnNuGetOrg, $"The package '{packageId}' already exists on nuget.org");
            }
            else if (response.StatusCode is not HttpStatusCode.NotFound)
            {
                context.ReportError(ErrorCodes.CannotCheckPackageIdExistsOnNuGetOrg, $"Cannot check if the package '{packageId}' exists on nuget.org (HTTP status code = {(int)response.StatusCode})");
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // HttpClient reports its own timeout with an OperationCanceledException
            context.ReportError(ErrorCodes.CannotCheckPackageIdExistsOnNuGetOrg, $"Cannot check if the package '{packageId}' exists on nuget.org: {ex.Message}");
        }
    }
}
