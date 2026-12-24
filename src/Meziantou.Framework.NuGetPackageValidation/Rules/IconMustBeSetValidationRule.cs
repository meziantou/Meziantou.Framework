namespace Meziantou.Framework.NuGetPackageValidation.Rules;

internal sealed class IconMustBeSetValidationRule : NuGetPackageValidationRule
{
    // The limit of NuGet when it creates a package (PackageBuilder.MaxIconFileSize)
    // https://learn.microsoft.com/en-us/nuget/reference/nuspec?WT.mc_id=DT-MVP-5003978#icon
    private const int MaxAllowedSize = 1024 * 1024;

    public override async Task ExecuteAsync(NuGetPackageValidationContext context)
    {
        // https://learn.microsoft.com/en-us/nuget/reference/nuspec?WT.mc_id=DT-MVP-5003978#icon
        // You can specify both icon and iconUrl to maintain backward compatibility with sources that do not support icon.
        var icon = context.Package.NuspecReader.GetIcon();
        if (string.IsNullOrEmpty(icon))
        {
            if (string.IsNullOrWhiteSpace(context.Package.NuspecReader.GetIconUrl()))
            {
                context.ReportError(ErrorCodes.IconNotSet, "The package does not have an icon");
            }
            else
            {
                context.ReportError(ErrorCodes.UseDeprecatedIconUrl, "The nuspec file use the deprecated iconUrl metadata");
            }
        }
        else if (!PackageFileExists(context.Package, icon, out var realPath))
        {
            context.ReportError(ErrorCodes.IconNotFound, "Icon file not found", fileName: icon);
        }
        else
        {
            // A small package can contain a huge icon, so do not read more than what the checks need
            using var stream = await ReadPackageFileAsync(context.Package, realPath, context.CancellationToken, maxLength: MaxAllowedSize + 1).ConfigureAwait(false);
            var content = stream.GetBuffer().AsMemory(0, (int)stream.Length);
            var extension = Path.GetExtension(icon);
            if (string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
            {
                ValidateMagicNumber(context, realPath, content.Span, [0x89, 0x50, 0x4E, 0x47], extension, "PNG");
            }
            else if (string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                // Start of Image marker followed by any marker. JFIF (FF E0) and Exif (FF E1) are both valid,
                // and other application markers are in use, so only the first 3 bytes are common to every JPEG file.
                ValidateMagicNumber(context, realPath, content.Span, [0xFF, 0xD8, 0xFF], extension, "JPEG");
            }
            else
            {
                context.ReportError(ErrorCodes.IconFileFormatNotSupported, "Icon file must be PNG or JPG", fileName: icon);
            }

            if (content.Length > MaxAllowedSize)
            {
                context.ReportError(ErrorCodes.IconFileTooLarge, "Icon file is too large, image file size is limited to 1 MB", fileName: realPath);
            }
        }
    }

    private static void ValidateMagicNumber(NuGetPackageValidationContext context, string icon, ReadOnlySpan<byte> content, ReadOnlySpan<byte> expectedMagicNumber, string extension, string formatName)
    {
        if (!content.StartsWith(expectedMagicNumber))
        {
            context.ReportError(ErrorCodes.IconFileInvalidExtension, $"Icon file has extension '{extension}' but the file is not a {formatName}", fileName: icon);
        }
    }
}
