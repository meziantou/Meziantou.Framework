namespace Meziantou.Framework.WasmEngine.Wasi;

/// <summary>Options of a <see cref="WasiContext"/>: what the module sees of its environment.</summary>
public sealed class WasiOptions
{
    /// <summary>
    /// Gets the command-line arguments of the module (<c>args_get</c>). By convention, the first argument is the name of
    /// the program. The default is no argument.
    /// </summary>
    public IList<string> Arguments { get; init; } = [];

    /// <summary>Gets the environment variables of the module (<c>environ_get</c>). The default is no variable.</summary>
    public IDictionary<string, string> EnvironmentVariables { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Gets the stream that the module reads as its standard input (file descriptor 0), or null for an empty input.</summary>
    public Stream? StandardInput { get; init; }

    /// <summary>Gets the stream where the module writes its standard output (file descriptor 1), or null to discard the output.</summary>
    public Stream? StandardOutput { get; init; }

    /// <summary>Gets the stream where the module writes its standard error (file descriptor 2), or null to discard the output.</summary>
    public Stream? StandardError { get; init; }

    /// <summary>
    /// Gets the directories that the module can access, as the file descriptors 3, 4, ... in this order. The module can
    /// access no file outside of these directories. The default is no directory.
    /// </summary>
    public IList<WasiPreopenedDirectory> PreopenedDirectories { get; init; } = [];

    /// <summary>
    /// Gets the clock of the module: the realtime clock is <see cref="TimeProvider.GetUtcNow"/>, the monotonic clock is
    /// <see cref="TimeProvider.GetTimestamp"/>, and <c>poll_oneoff</c> waits with <see cref="TimeProvider.CreateTimer"/>.
    /// The default is <see cref="TimeProvider.System"/>.
    /// </summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Gets the source of the random bytes of the module (<c>random_get</c>), or null to use
    /// <see cref="System.Security.Cryptography.RandomNumberGenerator.Fill"/>.
    /// </summary>
    public WasiRandomSource? RandomSource { get; init; }

    /// <summary>
    /// Gets the network of a component (<c>wasi:sockets</c> of WASI 0.3), or null for a component without network: its
    /// sockets fail with <c>access-denied</c>. Use <see cref="WasiHostNetwork"/> for the network of the machine (with the
    /// rules of what the component can access), or <see cref="WasiInMemoryNetwork"/> for a network inside the process.
    /// The modules of WASI Preview 1 have no sockets.
    /// </summary>
    public WasiNetwork? Network { get; init; }

    /// <summary>
    /// Gets the HTTP client of a component (<c>wasi:http/client</c> of WASI 0.3), or null for a component that cannot send
    /// requests: they fail with <c>HTTP-request-denied</c>. Use <see cref="WasiHostHttpClient"/> to send the requests over
    /// the network of the machine (with the rules of the requests the component can send), or
    /// <see cref="WasiInMemoryHttpClient"/> to give them to a handler of the process.
    /// </summary>
    public WasiHttpClient? HttpClient { get; init; }

    /// <summary>
    /// Gets the maximum size in bytes of the body of a response of <see cref="WasiComponentContext.HandleHttpRequest"/>,
    /// which reads the whole body in memory: a larger body ends the call with a response with the status 500, and the
    /// component sees the error <c>HTTP-response-body-size</c>. The default is 64 MiB, and the upper limit is the maximum
    /// length of a .NET array.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxHttpResponseBodySize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxHttpResponseBodySize;

    /// <summary>
    /// Gets the maximum number of files and directories that the module has open at the same time: opening another one fails
    /// with <see cref="WasiErrno.TooManyOpenFiles"/> (<c>insufficient-memory</c> for a component, whose errors have no such
    /// code). The preopened directories count, and so do the standard streams of a module of WASI Preview 1, as they are
    /// file descriptors. The default is 4,096.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxOpenFiles
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxOpenFiles;

    /// <summary>
    /// Gets the maximum number of bytes that one call of a function transfers to or from a file or a standard stream
    /// (<c>fd_read</c>, <c>fd_write</c>, <c>fd_pread</c>, <c>fd_pwrite</c>, and <c>read</c> and <c>write</c> of a
    /// descriptor of a component): a call with more bytes transfers this number and returns it, and the module calls the
    /// function again for the others. The buffers of a call can be the same bytes of the memory many times, so that the
    /// memory of the module does not limit it. The default is 256 MiB.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or zero.</exception>
    public int MaxTransferSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = DefaultMaxTransferSize;

    /// <summary>
    /// Gets the maximum number of bytes that the module writes to <see cref="StandardOutput"/> and
    /// <see cref="StandardError"/> together: the writes beyond fail with <see cref="WasiErrno.NoSpace"/>. The default is
    /// <see cref="long.MaxValue"/>: no limit. Set it when the streams keep the bytes, such as a <see cref="MemoryStream"/> or
    /// a file, and you do not trust the module.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxOutputSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = long.MaxValue;

    /// <summary>
    /// Gets the maximum number of sockets that a component has open at the same time: creating another one fails with
    /// <c>out-of-memory</c>. The connections that a listening socket accepts count too: the next ones stay in the queue of
    /// the system until the component closes a socket. The default is 1,024.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxOpenSockets
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxOpenSockets;

    /// <summary>
    /// Gets the maximum number of HTTP requests that a component has open at the same time, from the call until the body of
    /// the response is read or dropped: another one fails with <c>connection-limit-reached</c>. The default is 256.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxConcurrentHttpRequests
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxConcurrentHttpRequests;

    /// <summary>
    /// Gets the maximum number of host names that a component looks up at the same time: another lookup fails with
    /// <c>temporary-resolver-failure</c>. The default is 64.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxConcurrentNameLookups
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxConcurrentNameLookups;

    /// <summary>
    /// Gets the maximum size in bytes of all the HTTP fields (the headers and the trailers) that a component holds: the
    /// functions that add fields beyond it fail with <c>size-exceeded</c>, and those that cannot return an error trap. A
    /// field counts for the lengths of its name and of its value, plus 64 bytes. The fields of the messages that the
    /// component receives do not count, but their copies do. The default is 16 MiB.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxHttpFieldsSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxHttpFieldsSize;

    /// <summary>The default value of <see cref="MaxOpenSockets"/>.</summary>
    internal const int DefaultMaxOpenSockets = 1024;

    /// <summary>The default value of <see cref="MaxConcurrentHttpRequests"/>.</summary>
    internal const int DefaultMaxConcurrentHttpRequests = 256;

    /// <summary>The default value of <see cref="MaxConcurrentNameLookups"/>.</summary>
    internal const int DefaultMaxConcurrentNameLookups = 64;

    /// <summary>The default value of <see cref="MaxHttpFieldsSize"/>: 16 MiB.</summary>
    internal const int DefaultMaxHttpFieldsSize = 16 * 1024 * 1024;

    /// <summary>The default value of <see cref="MaxOpenFiles"/>.</summary>
    internal const int DefaultMaxOpenFiles = 4096;

    /// <summary>The default value of <see cref="MaxTransferSize"/>: 256 MiB.</summary>
    internal const int DefaultMaxTransferSize = 256 * 1024 * 1024;

    /// <summary>The default value of <see cref="MaxHttpResponseBodySize"/>: 64 MiB.</summary>
    internal const long DefaultMaxHttpResponseBodySize = 64L * 1024 * 1024;
}

/// <summary>Fills a buffer with random bytes (see <see cref="WasiOptions.RandomSource"/>).</summary>
/// <param name="buffer">The buffer to fill.</param>
public delegate void WasiRandomSource(Span<byte> buffer);

/// <summary>A directory that a WASI module can access (see <see cref="WasiOptions.PreopenedDirectories"/>).</summary>
public sealed class WasiPreopenedDirectory
{
    /// <summary>Initializes a new instance of the <see cref="WasiPreopenedDirectory"/> class.</summary>
    /// <param name="guestPath">
    /// The path of the directory for the module (<c>fd_prestat_dir_name</c>), such as <c>/</c>, <c>/data</c> or <c>.</c>:
    /// the C library of WASI (wasi-libc) opens the paths that start with it in this directory.
    /// </param>
    /// <param name="fileSystem">The files of the directory.</param>
    /// <exception cref="ArgumentException"><paramref name="guestPath"/> is empty or contains a null character.</exception>
    public WasiPreopenedDirectory(string guestPath, WasiFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrEmpty(guestPath);
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (guestPath.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The path contains a null character", nameof(guestPath));

        GuestPath = guestPath;
        FileSystem = fileSystem;
    }

    /// <summary>Gets the path of the directory for the module.</summary>
    public string GuestPath { get; }

    /// <summary>Gets the files of the directory.</summary>
    public WasiFileSystem FileSystem { get; }
}
