namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// The features that do not work when the library runs in a browser (WebAssembly): the native cryptography, the threads, the
/// blocking waits and Brotli. The public members that reach them are marked with <c>[UnsupportedOSPlatform("browser")]</c>;
/// their internal call sites are guarded with <see cref="OperatingSystem.IsBrowser"/> and throw this exception.
/// </summary>
internal static class BrowserPlatform
{
    public static PlatformNotSupportedException NotSupported(string feature) => new($"{feature} is not supported in the browser.");
}
