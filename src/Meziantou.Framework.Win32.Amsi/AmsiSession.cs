using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Meziantou.Framework.Win32;

/// <summary>Represents an AMSI session that correlates multiple scan requests within the same context.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Win32.AmsiTests/AmsiContextTests.cs" ref:region="AmsiSession_IsMalware" ref:dedent="true">
/// using var context = AmsiContext.Create("MyApplication");
///
/// // The scans of a session are correlated, e.g. the fragments of a script
/// using var session = context.CreateSession();
/// Assert.False(session.IsMalware("Hello world", "file1.txt"));
/// Assert.True(session.IsMalware(@"X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*", "file2.txt"));
/// </code>
/// </example>
[SupportedOSPlatform("windows10.0.10240")]
public sealed class AmsiSession : IDisposable
{
    private readonly AmsiContext _context;
    private readonly AmsiSessionSafeHandle _sessionHandle;
    private bool _disposed;

    internal AmsiSession(AmsiContext context, AmsiSessionSafeHandle session)
    {
        _context = context;
        _sessionHandle = session;
    }

    /// <summary>Scans a string for malware within this session.</summary>
    /// <param name="payload">The string content to scan. The whole string is scanned, including what follows a null character.</param>
    /// <param name="contentName">The name or identifier of the content being scanned.</param>
    /// <returns><see langword="true"/> if the content is detected as malware; otherwise, <see langword="false"/>. An empty content is not malware.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="COMException">Thrown when the scan operation fails.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the session or its context has been disposed.</exception>
    /// <remarks>Content blocked by administrator policy is not reported as malware. Use <see cref="Scan(string, string)"/> and <see cref="AmsiResultExtensions.ShouldBlock"/> to cover that case.</remarks>
    public bool IsMalware(string payload, string contentName)
    {
        return Scan(payload, contentName).IsMalware();
    }

    /// <summary>Scans a byte buffer for malware within this session.</summary>
    /// <param name="payload">The byte buffer to scan.</param>
    /// <param name="contentName">The name or identifier of the content being scanned.</param>
    /// <returns><see langword="true"/> if the content is detected as malware; otherwise, <see langword="false"/>. An empty content is not malware.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="COMException">Thrown when the scan operation fails.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the session or its context has been disposed.</exception>
    /// <remarks>Content blocked by administrator policy is not reported as malware. Use <see cref="Scan(string, string)"/> and <see cref="AmsiResultExtensions.ShouldBlock"/> to cover that case.</remarks>
    public bool IsMalware(byte[] payload, string contentName)
    {
        return Scan(payload, contentName).IsMalware();
    }

    /// <summary>Scans a string for malware within this session.</summary>
    /// <param name="payload">The string content to scan. The whole string is scanned, including what follows a null character.</param>
    /// <param name="contentName">The name or identifier of the content being scanned.</param>
    /// <returns>The result reported by the antimalware provider, or <see cref="AmsiResult.NotDetected"/> when <paramref name="payload"/> is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="COMException">Thrown when the scan operation fails.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the session or its context has been disposed.</exception>
    public AmsiResult Scan(string payload, string contentName)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ThrowIfDisposed();

        return Amsi.Scan(_context._handle, payload, contentName, _sessionHandle);
    }

    /// <summary>Scans a byte buffer for malware within this session.</summary>
    /// <param name="payload">The byte buffer to scan.</param>
    /// <param name="contentName">The name or identifier of the content being scanned.</param>
    /// <returns>The result reported by the antimalware provider, or <see cref="AmsiResult.NotDetected"/> when <paramref name="payload"/> is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="COMException">Thrown when the scan operation fails.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the session or its context has been disposed.</exception>
    public AmsiResult Scan(byte[] payload, string contentName)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ThrowIfDisposed();

        return Amsi.Scan(_context._handle, payload, contentName, _sessionHandle);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // The session cannot outlive the context it correlates scans for, even though the underlying
        // context handle is kept alive until this session is closed.
        ObjectDisposedException.ThrowIf(_context.IsDisposed, _context);
    }

    public void Dispose()
    {
        _disposed = true;
        _sessionHandle.Dispose();
    }
}
