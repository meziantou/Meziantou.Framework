using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Selects the codec of an encoder: <see cref="ImageEncoder.Codec"/>, unless a test replaced the codec of the format for the
/// current asynchronous flow with <see cref="Override"/> to plug test-only encoders behind the real writer and save entry
/// points.
/// </summary>
/// <remarks>
/// There is no table of the built-in codecs on purpose: it would keep all of them in the trimmed applications that use a
/// single encoder.
/// </remarks>
internal static class ImageEncoderOverrides
{
    private static readonly AsyncLocal<IReadOnlyList<ImageEncoderCodec>?> Current = new();

    /// <summary>Gets the codec that writes the output of an encoder.</summary>
    /// <param name="encoder">The encoder.</param>
    /// <param name="format">The format of the output.</param>
    /// <returns>The codec.</returns>
    public static ImageEncoderCodec GetCodec(ImageEncoder encoder, ImageFormat format)
    {
        if (Current.Value is { } codecs)
        {
            foreach (var codec in codecs)
            {
                if (codec.Format == format)
                    return codec;
            }
        }

        return encoder.Codec;
    }

    /// <summary>Replaces the codecs of some formats for the current asynchronous flow until the returned scope is disposed (tests only).</summary>
    /// <param name="codecs">The codecs; the formats without any keep their built-in codec.</param>
    /// <returns>A scope restoring the previous codecs.</returns>
    public static IDisposable Override(IReadOnlyList<ImageEncoderCodec> codecs)
    {
        ArgumentNullException.ThrowIfNull(codecs);
        var previous = Current.Value;
        Current.Value = codecs;
        return new OverrideScope(previous);
    }

    private sealed class OverrideScope(IReadOnlyList<ImageEncoderCodec>? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            Current.Value = previous;
        }
    }
}
