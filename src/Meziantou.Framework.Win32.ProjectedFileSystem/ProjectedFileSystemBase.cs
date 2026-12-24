using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32.Foundation;
using ProjFs = Windows.Win32.Storage.ProjectedFileSystem;

namespace Meziantou.Framework.Win32.ProjectedFileSystem;

/// <summary>Base class for creating a virtual file system using Windows Projected File System (ProjFS).</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Framework.Win32.ProjectedFileSystem.Samples/Program.cs" ref:region="ProjectedFileSystemBase_Usage" ref:dedent="true">
/// var rootPath = @"C:\MyVirtualFS";
/// Directory.CreateDirectory(rootPath);
/// using var vfs = new MyVirtualFileSystem(rootPath);
/// vfs.Start(options: null);
///
/// public class MyVirtualFileSystem(string rootFolder) : ProjectedFileSystemBase(rootFolder)
/// {
///     protected override ValueTask&lt;IEnumerable&lt;ProjectedFileSystemEntry&gt;&gt; GetEntriesAsync(string path)
///     {
///         if (string.IsNullOrEmpty(path))
///         {
///             return ValueTask.FromResult&lt;IEnumerable&lt;ProjectedFileSystemEntry&gt;&gt;(
///             [
///                 ProjectedFileSystemEntry.File("file.txt", length: 13),
///                 ProjectedFileSystemEntry.Directory("folder"),
///             ]);
///         }
///
///         return ValueTask.FromResult(Enumerable.Empty&lt;ProjectedFileSystemEntry&gt;());
///     }
///
///     protected override ValueTask&lt;Stream?&gt; OpenReadAsync(string path)
///     {
///         if (AreFileNamesEqual(path, "file.txt"))
///             return ValueTask.FromResult&lt;Stream?&gt;(new MemoryStream(Encoding.UTF8.GetBytes("Hello, World!")));
///
///         return ValueTask.FromResult&lt;Stream?&gt;(null);
///     }
/// }
/// </code>
/// </example>
// https://github.com/Microsoft/Windows-classic-samples/blob/master/Samples/ProjectedFileSystem/regfsProvider.cpp
[SupportedOSPlatform("windows10.0.17763")]
public abstract class ProjectedFileSystemBase : IDisposable
{
    // Remaining work
    // * Use VersionInfo
    // * https://docs.microsoft.com/en-us/windows/desktop/api/projectedfslib/nf-projectedfslib-prjupdatefileifneeded

    private readonly Guid _virtualizationInstanceId;
    private ProjFSSafeHandle? _instanceHandle;
    private ProjFs.PRJ_CALLBACKS _callbacks;
    private GCHandle _instanceContextHandle;

    private readonly ConcurrentDictionary<Guid, DirectoryEnumerationSession> _activeEnumerations = new();

    // Counts commands that returned ERROR_IO_PENDING and have not called PrjCompleteCommand yet.
    // The initial count is the instance itself; Stop signals it and then drains the rest.
    private readonly CountdownEvent _pendingCommands = new(initialCount: 1);
    private int _drainStarted;

    /// <summary>Gets the root folder path where the virtual file system is mounted.</summary>
    public string RootFolder { get; }

    // Small enough to stay out of the large object heap
    private int _bufferSize = 64 * 1024;

    /// <summary>Gets or sets the size, in bytes, of the chunks used to read file data. The default is 65,536 bytes (64 KB).</summary>
    /// <remarks>
    /// The value is a minimum: it is rounded up to a multiple of the write alignment of the volume. A read that asks for less data than the
    /// buffer size uses a buffer of the size of the read.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is zero or negative.</exception>
    protected int BufferSize
    {
        get => _bufferSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _bufferSize = value;
        }
    }

    /// <summary>Initializes a new instance of the <see cref="ProjectedFileSystemBase"/> class.</summary>
    /// <param name="rootFolder">The root folder path where the virtual file system will be mounted.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="rootFolder"/> is null.</exception>
    /// <exception cref="NotSupportedException">Thrown when running in a 32-bit process.</exception>
    protected ProjectedFileSystemBase(string rootFolder)
    {
        ArgumentNullException.ThrowIfNull(rootFolder);

        if (!Environment.Is64BitProcess)
            throw new NotSupportedException("Projected File System is only supported on 64-bit process");

        RootFolder = Path.GetFullPath(rootFolder);
        _virtualizationInstanceId = Guid.NewGuid();
    }

    /// <summary>Starts the virtual file system with the specified options.</summary>
    /// <param name="options">Configuration options for the virtual file system. Can be null to use default settings.</param>
    /// <exception cref="NotSupportedException">Thrown when the Projected File System Windows feature is not installed.</exception>
    public void Start(ProjectedFileSystemStartOptions? options)
    {
        unsafe
        {
            if (_instanceHandle is not null)
                return;

            try
            {
                var hr = NativeMethods.PrjMarkDirectoryAsPlaceholder(RootFolder, targetPathName: null, IntPtr.Zero, in _virtualizationInstanceId);
                hr.EnsureSuccess();
            }
            catch (DllNotFoundException ex)
            {
                throw new NotSupportedException("ProjFS is not supported on this machine. Make sure the optional windows feature 'Projected File System' is installed.", ex);
            }

            // Set up the callback table for the projection provider.
            _callbacks = new ProjFs.PRJ_CALLBACKS
            {
                StartDirectoryEnumerationCallback = &StartDirectoryEnumerationCallbackNative,
                EndDirectoryEnumerationCallback = &EndDirectoryEnumerationCallbackNative,
                GetDirectoryEnumerationCallback = &GetDirectoryEnumerationCallbackNative,
                GetPlaceholderInfoCallback = &GetPlaceholderInfoCallbackNative,
                GetFileDataCallback = &GetFileDataCallbackNative,
                CancelCommandCallback = &CancelCommandCallbackNative,
                NotificationCallback = &NotificationCallbackNative,
                QueryFileNameCallback = &QueryFileNameCallbackNative,
            };

            var opt = new ProjFs.PRJ_STARTVIRTUALIZING_OPTIONS();
            ProjFs.PRJ_NOTIFICATION_MAPPING* notificationMappingsPointer = null;
            IntPtr[]? notificationRoots = null;
            var instanceContextHandle = GCHandle.Alloc(this);
            try
            {
                if (options is not null)
                {
                    opt.Flags = options.UseNegativePathCache ? ProjFs.PRJ_STARTVIRTUALIZING_FLAGS.PRJ_FLAG_USE_NEGATIVE_PATH_CACHE : ProjFs.PRJ_STARTVIRTUALIZING_FLAGS.PRJ_FLAG_NONE;

                    var structureSize = sizeof(ProjFs.PRJ_NOTIFICATION_MAPPING);
                    notificationRoots = new IntPtr[options.Notifications.Count];
                    notificationMappingsPointer = (ProjFs.PRJ_NOTIFICATION_MAPPING*)Marshal.AllocHGlobal(structureSize * options.Notifications.Count);

                    for (var i = 0; i < options.Notifications.Count; i++)
                    {
                        var notificationRoot = options.Notifications[i].Path ?? "";
                        notificationRoots[i] = Marshal.StringToHGlobalUni(notificationRoot);
                        notificationMappingsPointer[i] = new ProjFs.PRJ_NOTIFICATION_MAPPING
                        {
                            NotificationBitMask = (ProjFs.PRJ_NOTIFY_TYPES)options.Notifications[i].NotificationType,
                            NotificationRoot = (char*)notificationRoots[i],
                        };
                    }

                    opt.NotificationMappings = notificationMappingsPointer;
                    opt.NotificationMappingsCount = (uint)options.Notifications.Count;
                }

                var context = GCHandle.ToIntPtr(instanceContextHandle);
                var hr = NativeMethods.PrjStartVirtualizing(RootFolder, in _callbacks, context, in opt, out _instanceHandle);
                hr.EnsureSuccess();
                _instanceContextHandle = instanceContextHandle;
                instanceContextHandle = default;
            }
            finally
            {
                if (instanceContextHandle.IsAllocated)
                {
                    instanceContextHandle.Free();
                }

                if (notificationRoots is not null)
                {
                    foreach (var notificationRoot in notificationRoots)
                    {
                        if (notificationRoot != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(notificationRoot);
                        }
                    }
                }

                if (notificationMappingsPointer is not null)
                {
                    Marshal.FreeHGlobal((IntPtr)notificationMappingsPointer);
                }
            }
        }
    }

    /// <summary>Gets the on-disk state of a file or directory in a virtual file system.</summary>
    /// <param name="path">The full path to the file or directory.</param>
    /// <returns>The on-disk state of the specified file or directory.</returns>
    public static PRJ_FILE_STATE GetOnDiskFileState(string path)
    {
        var hr = NativeMethods.PrjGetOnDiskFileState(path, out var state);
        hr.EnsureSuccess();
        return state;
    }

    /// <summary>Clears the negative path cache, which stores queries for non-existent paths.</summary>
    /// <exception cref="InvalidOperationException">Thrown when the virtual file system is not started.</exception>
    protected void ClearNegativePathCache()
    {
        var instanceHandle = EnterInstanceCall();
        try
        {
            var result = NativeMethods.PrjClearNegativePathCache(instanceHandle, out _);
            result.EnsureSuccess();
        }
        finally
        {
            _pendingCommands.Signal();
        }
    }

    /// <summary>Deletes a file from the virtual file system projection.</summary>
    /// <param name="relativePath">The relative path of the file to delete.</param>
    /// <param name="updateFlags">Flags controlling which file states are allowed to be deleted.</param>
    /// <param name="failureReason">When the method returns false, contains the reason for the failure.</param>
    /// <returns><see langword="true"/> if the file was deleted; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the virtual file system is not started.</exception>
    protected bool DeleteFile(string relativePath, PRJ_UPDATE_TYPES updateFlags, out PRJ_UPDATE_FAILURE_CAUSES failureReason)
    {
        var instanceHandle = EnterInstanceCall();
        try
        {
            var hr = NativeMethods.PrjDeleteFile(instanceHandle, relativePath, updateFlags, out failureReason);
            if (hr == HResult.ERROR_FILE_SYSTEM_VIRTUALIZATION_INVALID_OPERATION)
                return false;

            hr.EnsureSuccess();
            return true;
        }
        finally
        {
            _pendingCommands.Signal();
        }
    }

    // Registers a call that uses the instance handle, as a pending command: Stop disposes the handle only once the
    // registered calls returned, so the driver never gets the context of a stopped instance, and the handle is always
    // released by Stop (releasing it from a callback would call PrjStopVirtualizing from that callback). The caller
    // must signal _pendingCommands when the call returns.
    private ProjFSSafeHandle EnterInstanceCall()
    {
        if (!_pendingCommands.TryAddCount())
            throw new InvalidOperationException("The service is not started");

        var instanceHandle = _instanceHandle;
        if (instanceHandle is null)
        {
            _pendingCommands.Signal();
            throw new InvalidOperationException("The service is not started");
        }

        return instanceHandle;
    }

    /// <summary>Stops the virtual file system.</summary>
    public void Stop()
    {
        unsafe
        {
            if (_instanceHandle is null)
                return;

            // Drain the commands that returned ERROR_IO_PENDING before tearing the context down.
            // PrjCompleteCommand against an instance that has already been stopped is undefined
            // behaviour in the driver, and PrjStopVirtualizing only waits for callbacks that
            // returned synchronously.
            if (Interlocked.Exchange(ref _drainStarted, 1) is 0)
            {
                _pendingCommands.Signal();
            }

            _pendingCommands.Wait();

            // Stop virtualizing before dropping the callback table: the driver can still be
            // invoking those delegates until PrjStopVirtualizing returns.
            _instanceHandle.Dispose();
            _instanceHandle = null;
            _callbacks = default;

            foreach (var enumeration in _activeEnumerations.Values)
            {
                enumeration.Dispose();
            }

            _activeEnumerations.Clear();

            if (_instanceContextHandle.IsAllocated)
            {
                _instanceContextHandle.Free();
                _instanceContextHandle = default;
            }
        }
    }

    /// <summary>Determines whether a file name matches a pattern using Windows file name matching rules.</summary>
    /// <param name="fileName">The file name to test.</param>
    /// <param name="pattern">The pattern to match against. Supports wildcards (* and ?).</param>
    /// <returns><see langword="true"/> if the file name matches the pattern; otherwise, <see langword="false"/>.</returns>
    protected static bool FileNameMatch(string fileName, string pattern)
    {
        return NativeMethods.PrjFileNameMatch(fileName, pattern);
    }

    /// <summary>Compares two file names for equality using case-insensitive Windows file name comparison rules.</summary>
    /// <param name="fileName1">The first file name to compare.</param>
    /// <param name="fileName2">The second file name to compare.</param>
    /// <returns><see langword="true"/> if the file names are equal; otherwise, <see langword="false"/>.</returns>
    protected static bool AreFileNamesEqual(string fileName1, string fileName2)
    {
        return CompareFileName(fileName1, fileName2) == 0;
    }

    /// <summary>Compares two file names using Windows file name comparison rules.</summary>
    /// <param name="fileName1">The first file name to compare.</param>
    /// <param name="fileName2">The second file name to compare.</param>
    /// <returns>A value less than zero if <paramref name="fileName1"/> is less than <paramref name="fileName2"/>, zero if they are equal, or a value greater than zero if <paramref name="fileName1"/> is greater than <paramref name="fileName2"/>.</returns>
    protected static int CompareFileName(string fileName1, string fileName2)
    {
        return FileNameComparer.Instance.Compare(fileName1, fileName2);
    }

    /// <summary>When overridden in a derived class, returns the list of files and directories for the specified path.</summary>
    /// <param name="path">The relative path of the directory to enumerate. Empty string represents the root directory.</param>
    /// <returns>A <see cref="ValueTask{TResult}"/> resolving to an enumerable collection of <see cref="ProjectedFileSystemEntry"/> objects representing the files and directories.</returns>
    protected abstract ValueTask<IEnumerable<ProjectedFileSystemEntry>> GetEntriesAsync(string path);

    /// <summary>Gets metadata for a specific file or directory at the specified path.</summary>
    /// <param name="path">The relative path of the file or directory.</param>
    /// <returns>A <see cref="ValueTask{TResult}"/> resolving to the <see cref="ProjectedFileSystemEntry"/> for the specified path, or <see langword="null"/> if not found.</returns>
    protected virtual async ValueTask<ProjectedFileSystemEntry?> GetEntryAsync(string path)
    {
        var directory = Path.GetDirectoryName(path);
        var fileName = Path.GetFileName(path);
        var entries = await GetEntriesAsync(directory ?? "").ConfigureAwait(false);
        return entries.FirstOrDefault(entry => CompareFileName(entry.Name, fileName) == 0);
    }

    /// <summary>When overridden in a derived class, opens a stream to read the content of a file at the specified path.</summary>
    /// <param name="path">The relative path of the file to read.</param>
    /// <returns>A <see cref="ValueTask{TResult}"/> resolving to a <see cref="Stream"/> to read the file content, or <see langword="null"/> if the file does not exist.</returns>
    protected abstract ValueTask<Stream?> OpenReadAsync(string path);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        Stop();

        if (disposing)
        {
            _pendingCommands.Dispose();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe HRESULT QueryFileNameCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData)
    {
        unsafe
        {
            if (callbackData is null)
                return ToHRESULT(HResult.E_INVALIDARG);

            try
            {
                var instance = GetInstance(callbackData);
                return ToHRESULT(instance.QueryFileNameCallback(in *callbackData));
            }
            catch (Exception ex)
            {
                return (HRESULT)Marshal.GetHRForException(ex);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe HRESULT StartDirectoryEnumerationCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData, Guid* enumerationId)
    {
        unsafe
        {
            if (callbackData is null || enumerationId is null)
                return ToHRESULT(HResult.E_INVALIDARG);

            try
            {
                var instance = GetInstance(callbackData);
                return ToHRESULT(instance.StartDirectoryEnumerationCallback(in *callbackData, in *enumerationId));
            }
            catch (Exception ex)
            {
                return (HRESULT)Marshal.GetHRForException(ex);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe HRESULT EndDirectoryEnumerationCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData, Guid* enumerationId)
    {
        unsafe
        {
            if (callbackData is null || enumerationId is null)
                return ToHRESULT(HResult.E_INVALIDARG);

            try
            {
                var instance = GetInstance(callbackData);
                return ToHRESULT(instance.EndDirectoryEnumerationCallback(in *callbackData, in *enumerationId));
            }
            catch (Exception ex)
            {
                return (HRESULT)Marshal.GetHRForException(ex);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe HRESULT GetDirectoryEnumerationCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData, Guid* enumerationId, PCWSTR searchExpression, ProjFs.PRJ_DIR_ENTRY_BUFFER_HANDLE dirEntryBufferHandle)
    {
        unsafe
        {
            if (callbackData is null || enumerationId is null)
                return ToHRESULT(HResult.E_INVALIDARG);

            try
            {
                var instance = GetInstance(callbackData);
                return ToHRESULT(instance.GetDirectoryEnumerationCallback(in *callbackData, in *enumerationId, searchExpression.ToString() ?? "", (IntPtr)dirEntryBufferHandle));
            }
            catch (Exception ex)
            {
                return (HRESULT)Marshal.GetHRForException(ex);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe HRESULT GetPlaceholderInfoCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData)
    {
        unsafe
        {
            if (callbackData is null)
                return ToHRESULT(HResult.E_INVALIDARG);

            try
            {
                var instance = GetInstance(callbackData);
                return ToHRESULT(instance.GetPlaceholderInfoCallback(in *callbackData));
            }
            catch (Exception ex)
            {
                return (HRESULT)Marshal.GetHRForException(ex);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe HRESULT GetFileDataCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData, ulong byteOffset, uint length)
    {
        unsafe
        {
            if (callbackData is null)
                return ToHRESULT(HResult.E_INVALIDARG);

            try
            {
                var instance = GetInstance(callbackData);
                return ToHRESULT(instance.GetFileDataCallback(in *callbackData, byteOffset, length));
            }
            catch (Exception ex)
            {
                return (HRESULT)Marshal.GetHRForException(ex);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe HRESULT NotificationCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData, BOOLEAN isDirectory, ProjFs.PRJ_NOTIFICATION notification, PCWSTR destinationFileName, ProjFs.PRJ_NOTIFICATION_PARAMETERS* operationParameters)
    {
        unsafe
        {
            if (callbackData is null)
                return ToHRESULT(HResult.E_INVALIDARG);

            try
            {
                return ToHRESULT(NotificationCallback(in *callbackData, isDirectory, notification, destinationFileName.ToString() ?? "", (IntPtr)operationParameters));
            }
            catch (Exception ex)
            {
                return (HRESULT)Marshal.GetHRForException(ex);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void CancelCommandCallbackNative(ProjFs.PRJ_CALLBACK_DATA* callbackData)
    {
        unsafe
        {
            if (callbackData is null)
                return;

            try
            {
                _ = CancelCommandCallback(in *callbackData);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }
    }

    private static unsafe ProjectedFileSystemBase GetInstance(ProjFs.PRJ_CALLBACK_DATA* callbackData)
    {
        unsafe
        {
            if (callbackData->InstanceContext is null)
                throw new InvalidOperationException("Cannot resolve callback instance context");

            var handle = GCHandle.FromIntPtr((IntPtr)callbackData->InstanceContext);
            return (ProjectedFileSystemBase)handle.Target!;
        }
    }

    private static HRESULT ToHRESULT(HResult value)
    {
        return (HRESULT)value.Value;
    }

    private HResult QueryFileNameCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData)
    {
        return ExecuteCallback(
            in callbackData,
            (Instance: this, FileName: callbackData.FilePathName.ToString() ?? ""),
            static state => state.Instance.QueryFileNameCallbackAsync(state.FileName),
            extendedParameters: null);
    }

    private async ValueTask<HResult> QueryFileNameCallbackAsync(string fileName)
    {
        var entry = await GetEntryAsync(fileName).ConfigureAwait(false);
        return entry is null ? HResult.E_FILENOTFOUND : HResult.S_OK;
    }

    private static HResult NotificationCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData, bool isDirectory, ProjFs.PRJ_NOTIFICATION notification, string destinationFileName, IntPtr operationParameters)
    {
        _ = isDirectory;
        _ = destinationFileName;
        _ = operationParameters;
        Debug.WriteLine($"{notification} {callbackData.FilePathName} {callbackData.Flags}");
        return HResult.S_OK;
    }

    private static HResult CancelCommandCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData)
    {
        Debug.WriteLine($"CancelCommandCallback {callbackData.FilePathName}");
        return HResult.S_OK;
    }

    private HResult StartDirectoryEnumerationCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData, in Guid enumerationId)
    {
        return ExecuteCallback(
            in callbackData,
            (Instance: this, FilePathName: callbackData.FilePathName.ToString() ?? "", EnumerationId: enumerationId),
            static state => state.Instance.StartDirectoryEnumerationCallbackAsync(state.FilePathName, state.EnumerationId),
            extendedParameters: null);
    }

    private async ValueTask<HResult> StartDirectoryEnumerationCallbackAsync(string filePathName, Guid enumerationId)
    {
        var entries = await GetEntriesAsync(filePathName).ConfigureAwait(false);
        _activeEnumerations[enumerationId] = new DirectoryEnumerationSession(entries);
        return HResult.S_OK;
    }

    private HResult EndDirectoryEnumerationCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData, in Guid enumerationId)
    {
        _ = callbackData;
        if (_activeEnumerations.TryRemove(enumerationId, out var session))
        {
            session.Dispose();
            return HResult.S_OK;
        }

        return HResult.E_INVALIDARG;
    }

    private HResult GetDirectoryEnumerationCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData, in Guid enumerationId, string searchExpression, IntPtr dirEntryBufferHandle)
    {
        if (!_activeEnumerations.TryGetValue(enumerationId, out var session))
        {
            return HResult.E_INVALIDARG;
        }

        if ((callbackData.Flags & ProjFs.PRJ_CALLBACK_DATA_FLAGS.PRJ_CB_DATA_FLAG_ENUM_RESTART_SCAN) == ProjFs.PRJ_CALLBACK_DATA_FLAGS.PRJ_CB_DATA_FLAG_ENUM_RESTART_SCAN)
        {
            session.Reset();
        }

        var hasEntry = false;
        ProjectedFileSystemEntry? entry;
        while ((entry = session.GetNextEntry()) is not null)
        {
            // ProjFS does not filter the entries the provider supplies, so an unfiltered
            // entry here would be returned to a caller that asked for a narrower pattern.
            // Skipped entries must not be re-enqueued: they were never offered to the buffer.
            if (!MatchesSearchExpression(entry.Name, searchExpression))
                continue;

            var info = new ProjFs.PRJ_FILE_BASIC_INFO
            {
                FileSize = entry.Length,
                IsDirectory = entry.IsDirectory,
            };

            var result = NativeMethods.PrjFillDirEntryBuffer(entry.Name, in info, dirEntryBufferHandle);
            if (!result.IsSuccess)
            {
                session.Reenqueue();
                return GetInterruptedEnumerationResult(result, hasEntry);
            }

            hasEntry = true;
        }

        return HResult.S_OK;
    }

    /// <summary>Gets the result of the enumeration callback when an entry could not be added to the buffer.</summary>
    /// <param name="fillResult">The error of <c>PrjFillDirEntryBuffer</c>.</param>
    /// <param name="hasEntry">Whether the callback already added an entry to the buffer.</param>
    internal static HResult GetInterruptedEnumerationResult(HResult fillResult, bool hasEntry)
    {
        // The buffer is full: Windows gives the entries it holds to the application, and calls again for the next ones. When it
        // cannot hold a single entry, Windows must know it, because an empty buffer means that there are no more entries.
        // Any other error comes from the entry itself, and would happen again: returning it makes the listing fail, instead of
        // silently ending before the remaining entries.
        return hasEntry && fillResult == HResult.ERROR_INSUFFICIENT_BUFFER ? HResult.S_OK : fillResult;
    }

    private static bool MatchesSearchExpression(string fileName, string searchExpression)
    {
        // ProjFS passes an empty expression when the caller did not ask for one
        if (string.IsNullOrEmpty(searchExpression))
            return true;

        return FileNameMatch(fileName, searchExpression);
    }

    private HResult GetPlaceholderInfoCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData)
    {
        unsafe
        {
            return ExecuteCallback(
                in callbackData,
                (FilePathName: callbackData.FilePathName.ToString() ?? "", Context: callbackData.NamespaceVirtualizationContext, Instance: this),
                static state => state.Instance.GetPlaceholderInfoCallbackAsync(state.FilePathName, state.Context),
                extendedParameters: null);
        }
    }

    private async ValueTask<HResult> GetPlaceholderInfoCallbackAsync(string filePathName, IntPtr namespaceVirtualizationContext)
    {
        var entry = await GetEntryAsync(filePathName).ConfigureAwait(false);
        if (entry is null)
            return HResult.E_FILENOTFOUND;

        var info = new ProjFs.PRJ_PLACEHOLDER_INFO();
        info.FileBasicInfo.IsDirectory = entry.IsDirectory;
        info.FileBasicInfo.FileSize = entry.Length;

#pragma warning disable CA2000 // Dispose objects before losing scope (ownHandle: false)
        var hr = NativeMethods.PrjWritePlaceholderInfo(
                    new ProjFSSafeHandle(namespaceVirtualizationContext, ownHandle: false),
                    GetPlaceholderPath(filePathName, entry.Name),
                    in info,
                    PlaceholderInfoSize);
#pragma warning restore CA2000
        return hr;
    }

    /// <summary>Gets the relative path of the placeholder of an entry, with the casing that the provider gives to its name.</summary>
    /// <remarks>
    /// The path of the callback has the casing the application typed. Windows writes the last segment to the disk, and then shows it
    /// instead of the name of the entry. The parent directories already have a placeholder, so their casing does not matter.
    /// </remarks>
    private static string GetPlaceholderPath(string filePathName, string entryName)
    {
        var nameIndex = filePathName.AsSpan().LastIndexOf('\\') + 1;

        // A derived class can return an entry with another name from GetEntryAsync
        if (!AreFileNamesEqual(filePathName[nameIndex..], entryName))
            return filePathName;

        return string.Concat(filePathName.AsSpan(0, nameIndex), entryName);
    }

    // The size the driver expects is the unmanaged size of the struct that gets pinned and
    // handed to PrjWritePlaceholderInfo, so take it with sizeof rather than Marshal.SizeOf:
    // that boxes on every call and reports the marshaled size, which is not guaranteed to
    // agree with the layout the span is built over.
    private static uint PlaceholderInfoSize => (uint)sizeof(ProjFs.PRJ_PLACEHOLDER_INFO);

    private HResult GetFileDataCallback(in ProjFs.PRJ_CALLBACK_DATA callbackData, ulong byteOffset, uint length)
    {
        unsafe
        {
            return ExecuteCallback(
                in callbackData,
                (Instance: this, FilePathName: callbackData.FilePathName.ToString() ?? "", Context: callbackData.NamespaceVirtualizationContext, callbackData.DataStreamId, ByteOffset: byteOffset, Length: length),
                static state => state.Instance.GetFileDataCallbackAsync(state.FilePathName, state.Context, state.DataStreamId, state.ByteOffset, state.Length),
                extendedParameters: null);
        }
    }

    private async ValueTask<HResult> GetFileDataCallbackAsync(string filePathName, IntPtr namespaceVirtualizationContext, Guid dataStreamId, ulong byteOffset, uint length)
    {
        using var stream = await OpenReadAsync(filePathName).ConfigureAwait(false);
        if (stream is null)
            return HResult.E_FILENOTFOUND;

        // Seek to the requested offset
        if (byteOffset > 0)
        {
            if (stream.CanSeek)
            {
                stream.Seek((long)byteOffset, SeekOrigin.Begin);
            }
            else
            {
                // For non-seekable streams, manually read and discard bytes to advance to the offset.
                // Note: this may be slow for large offsets since all preceding bytes must be read and discarded.
                var bytesToSkip = (long)byteOffset;
                var skipBuffer = new byte[Math.Min(bytesToSkip, 4096)];
                while (bytesToSkip > 0)
                {
                    var toRead = (int)Math.Min(bytesToSkip, skipBuffer.Length);
                    var skipped = await stream.ReadAsync(skipBuffer.AsMemory(0, toRead)).ConfigureAwait(false);
                    if (skipped == 0)
                        break;
                    bytesToSkip -= skipped;
                }
            }
        }

        using var safeHandle = new ProjFSSafeHandle(namespaceVirtualizationContext, ownHandle: false);

        var maxBufferSize = (uint)BufferSize;
        uint alignment = 1;

        // The data is written in several chunks when it does not fit in the buffer. The chunks must end at a multiple of the
        // alignment when the application reads the file without buffering, so the buffer must hold at least that much.
        if (length > maxBufferSize)
        {
            var hr = NativeMethods.PrjGetVirtualizationInstanceInfo(safeHandle, out var instanceInfo);
            if (!hr.IsSuccess)
                return hr;

            alignment = Math.Max(1, instanceInfo.WriteAlignment);
            maxBufferSize = checked((uint)BlockAlignTruncate((ulong)maxBufferSize + alignment - 1, alignment));
        }

        // Allocate a buffer that adheres to the needed memory alignment.
        var bufferSize = Math.Min(length, maxBufferSize);
        var writeBuffer = NativeMethods.PrjAllocateAlignedBuffer(safeHandle, bufferSize);
        if (writeBuffer == IntPtr.Zero)
            return HResult.E_OUTOFMEMORY;

        var data = new byte[bufferSize];
        var currentOffset = byteOffset;
        var remainingLength = length;

        try
        {
            while (remainingLength > 0)
            {
                // Calculate how much to write in this iteration
                var writeLength = Math.Min(remainingLength, bufferSize);

                // For alignment, truncate to alignment boundary (except for last chunk)
                if (remainingLength > writeLength)
                {
                    // The buffer holds at least one aligned block, so the aligned end is always after the current offset
                    writeLength = (uint)(BlockAlignTruncate(currentOffset + writeLength, alignment) - currentOffset);
                }

                // Stream.Read may return fewer bytes than requested, so fill the whole chunk before writing it
                var read = await stream.ReadAtLeastAsync(data.AsMemory(0, (int)writeLength), (int)writeLength, throwOnEndOfStream: false).ConfigureAwait(false);
                if (read < writeLength)
                {
                    // The stream ended before supplying the range ProjFS asked for. Returning success here
                    // would let ProjFS zero-fill the remainder and hand the caller silently corrupt content,
                    // so fail the read instead.
                    return HResult.ERROR_HANDLE_EOF;
                }

                unsafe
                {
                    Marshal.Copy(data, 0, writeBuffer, read);
                }

                // Write the data to the file in the local file system.
                var hr = NativeMethods.PrjWriteFileData(safeHandle,
                    dataStreamId,
                    writeBuffer,
                    currentOffset,
                    (uint)read);

                if (!hr.IsSuccess)
                    return hr;

                currentOffset += (uint)read;
                remainingLength -= (uint)read;
            }

            return HResult.S_OK;
        }
        finally
        {
            NativeMethods.PrjFreeAlignedBuffer(writeBuffer);
        }
    }

    // The state carries the arguments of the callback, so that starting it does not allocate a closure
    private HResult ExecuteCallback<TState>(in ProjFs.PRJ_CALLBACK_DATA callbackData, TState state, Func<TState, ValueTask<HResult>> callback, ProjFs.PRJ_COMPLETE_COMMAND_EXTENDED_PARAMETERS? extendedParameters)
    {
        unsafe
        {
            // Register before starting the work, not only before handing back ERROR_IO_PENDING: the work calls ProjFS with
            // the context of the instance (PrjWriteFileData, PrjWritePlaceholderInfo, then PrjCompleteCommand), so it must
            // be part of what Stop drains. Work started without a registration would keep running after Stop tore the
            // context down. TryAddCount fails once the drain has finished, which means the instance is going away.
            if (!_pendingCommands.TryAddCount())
                return HResult.ERROR_FILE_SYSTEM_VIRTUALIZATION_INVALID_OPERATION;

            ValueTask<HResult> callbackResult;
            try
            {
                callbackResult = callback(state);
            }
            catch
            {
                _pendingCommands.Signal();
                throw;
            }

            if (callbackResult.IsCompletedSuccessfully)
            {
                _pendingCommands.Signal();
                return callbackResult.Result;
            }

            // CompleteCommandAsync releases the registration once the command is completed
            _ = CompleteCommandAsync(callbackData.NamespaceVirtualizationContext, callbackData.CommandId, callbackResult.AsTask(), extendedParameters);
            return HResult.ERROR_IO_PENDING;
        }
    }

    private async Task CompleteCommandAsync(IntPtr namespaceVirtualizationContext, int commandId, Task<HResult> callbackTask, ProjFs.PRJ_COMPLETE_COMMAND_EXTENDED_PARAMETERS? extendedParameters)
    {
        try
        {
            await CompleteCommandCoreAsync(namespaceVirtualizationContext, commandId, callbackTask, extendedParameters).ConfigureAwait(false);
        }
        finally
        {
            _pendingCommands.Signal();
        }
    }

    private static async Task CompleteCommandCoreAsync(IntPtr namespaceVirtualizationContext, int commandId, Task<HResult> callbackTask, ProjFs.PRJ_COMPLETE_COMMAND_EXTENDED_PARAMETERS? extendedParameters)
    {
        HResult completionResult;
        try
        {
            completionResult = await callbackTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            completionResult = new HResult(Marshal.GetHRForException(ex));
        }

#pragma warning disable CA2000 // Dispose objects before losing scope (ownHandle: false)
        using var instanceHandle = new ProjFSSafeHandle(namespaceVirtualizationContext, ownHandle: false);
#pragma warning restore CA2000

        var completionHr = extendedParameters is { } value
            ? NativeMethods.PrjCompleteCommandWithExtendedParameters(instanceHandle, commandId, completionResult, in value)
            : NativeMethods.PrjCompleteCommand(instanceHandle, commandId, completionResult, IntPtr.Zero);

        if (!completionHr.IsSuccess)
        {
            Debug.WriteLine($"PrjCompleteCommand failed for command {commandId}: 0x{completionHr.Value:X8}");
        }
    }

    private static ulong BlockAlignTruncate(ulong p, uint v)
    {
        // BlockAlignTruncate(): Aligns P on the previous V boundary (V must be != 0).
        // #define BlockAlignTruncate(P,V) ((P) & (0-((UINT64)(V))))
        return p & (0 - ((ulong)v));
    }
}
