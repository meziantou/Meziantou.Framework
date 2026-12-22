namespace Meziantou.Framework.Compression.Internals.Zstandard;

/// <summary>
/// Creates the decoder of Zstandard data: the frames are decoded by the decoder of the runtime from .NET 11, and before it or on
/// the browser (WebAssembly) by the managed decoder of Meziantou.Framework.Imaging.
/// </summary>
internal static class ZstandardDecoderFactory
{
    /// <param name="input">The compressed data.</param>
    /// <param name="maxMemoryUsage">The maximum size of the window of a frame.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="input"/> open when the stream is disposed.</param>
    public static Stream Create(Stream input, long maxMemoryUsage, bool leaveOpen)
    {
#if NET11_0_OR_GREATER
        if (!OperatingSystem.IsBrowser())
            return new ZstandardDecoderStream(input, new RuntimeZstandardFrameDecoder(), maxMemoryUsage, leaveOpen);
#endif

        return CreateManaged(input, maxMemoryUsage, leaveOpen);
    }

    /// <summary>Creates a stream that uses the managed decoder on every runtime.</summary>
    public static Stream CreateManaged(Stream input, long maxMemoryUsage, bool leaveOpen)
    {
        return new ZstandardDecoderStream(input, new ManagedZstandardFrameDecoder(maxMemoryUsage), maxMemoryUsage, leaveOpen);
    }
}
