using System.Net.Http.Headers;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <param name="PackageUri">The URL of the package on its registry.</param>
/// <param name="Authorization">The credentials that the <c>.npmrc</c> files declare for this URL.</param>
/// <param name="CredentialsError">Why the credentials that the <c>.npmrc</c> files declare for this URL are not sent.</param>
internal sealed record NpmPackageSource(Uri PackageUri, AuthenticationHeaderValue? Authorization, string? CredentialsError);
