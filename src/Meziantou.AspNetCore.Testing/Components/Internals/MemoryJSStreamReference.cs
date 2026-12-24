using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>A stream that the test host gives to a component, as a script gives the content of a <c>Blob</c>.</summary>
internal sealed class MemoryJSStreamReference(byte[] bytes) : IJSStreamReference
{
    public long Length => bytes.Length;

    public ValueTask<Stream> OpenReadStreamAsync(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Length, maxAllowedSize, nameof(maxAllowedSize));
        return ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
