using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Meziantou.Framework.Win32.Natives;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Ioctl;

namespace Meziantou.Framework.Win32;

/// <summary>
/// Provides access to the NTFS change journal (Update Sequence Number journal) for a volume.
/// The change journal records information about file and directory changes on an NTFS volume.
/// </summary>
[SupportedOSPlatform("windows5.1.2600")]
public sealed class ChangeJournal : IDisposable
{
    /// <summary>
    ///     The number of UTF-16 code units to reserve for the file name of a single record, which is what
    ///     <see cref="USN_RECORD_V3.SizeOf(int)"/> counts. A USN record stores the name component only, not a path, so this is
    ///     the volume's maximum component length rather than a path limit: enabling long paths raises the total path length,
    ///     it does not change the component length. <c>GetVolumeInformation</c> reports the real value for a volume and it is
    ///     255 on both file systems that support a change journal, NTFS and ReFS. It is only a starting size, so a volume that
    ///     allows longer names just grows the buffer below.
    /// </summary>
    private const int MaximumFileNameLength = 255;

    /// <summary>
    ///     Upper bound on the buffer used to read a single USN record, so a driver that keeps reporting ERROR_MORE_DATA cannot
    ///     grow it without limit. A record can never reach this size: <c>FileNameLength</c> is a <see cref="ushort"/>, which caps
    ///     the name at 65535 bytes.
    /// </summary>
    private const int MaximumEntryBufferLength = 128 * 1024;

    private readonly bool _unprivileged;

    internal SafeFileHandle ChangeJournalHandle { get; }

    /// <summary>Gets the current metadata about the change journal.</summary>
    public JournalData Data { get; private set; }

    /// <summary>Gets a collection of all change journal entries.</summary>
    public IEnumerable<ChangeJournalEntry> Entries { get; }

    private ChangeJournal(SafeFileHandle handle, bool unprivileged)
    {
        ChangeJournalHandle = handle;
        _unprivileged = unprivileged;
        Data = ReadJournalDataImpl();
        Entries = new ChangeJournalEntries(this, new ReadChangeJournalOptions(initialUSN: null, ChangeReason.All, returnOnlyOnClose: false, TimeSpan.Zero, unprivileged));
    }

    /// <summary>Opens the change journal for the specified drive.</summary>
    /// <param name="driveInfo">The drive to open the change journal for.</param>
    /// <returns>A <see cref="ChangeJournal"/> instance for accessing the change journal.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="driveInfo"/> is <see langword="null"/>.</exception>
    /// <exception cref="Win32Exception">Thrown when the operation fails.</exception>
    public static ChangeJournal Open(DriveInfo driveInfo)
    {
        return Open(driveInfo, unprivileged: false);
    }

    /// <summary>Opens the change journal for the specified drive.</summary>
    /// <param name="driveInfo">The drive to open the change journal for.</param>
    /// <param name="unprivileged">If <see langword="true"/>, uses unprivileged access mode; otherwise, uses standard access mode.</param>
    /// <returns>A <see cref="ChangeJournal"/> instance for accessing the change journal.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="driveInfo"/> is <see langword="null"/>.</exception>
    /// <exception cref="Win32Exception">Thrown when the operation fails.</exception>
    public static ChangeJournal Open(DriveInfo driveInfo, bool unprivileged)
    {
        ArgumentNullException.ThrowIfNull(driveInfo);

        var volume = VolumeHelper.GetValidVolumePath(driveInfo);
        var fileAccessRights = FILE_ACCESS_RIGHTS.FILE_TRAVERSE;
        var handle = PInvoke.CreateFile(
            volume,
            (uint)fileAccessRights,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            lpSecurityAttributes: null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL,
            hTemplateFile: null);

        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            return new ChangeJournal(handle, unprivileged);
        }
        catch
        {
            // The constructor queries the journal, which fails on a volume that has no change journal support and while a
            // deletion started by Delete(waitForCompletion: false) is still running. Ownership of the handle only passes to
            // the caller once there is an instance to dispose, so it has to be closed here instead of waiting for the
            // finalizer to reclaim an open volume handle.
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Gets change journal entries with the specified filter criteria.</summary>
    /// <param name="reasonFilter">A filter that specifies which types of changes to include.</param>
    /// <param name="returnOnlyOnClose">If <see langword="true"/>, returns only entries with the Close reason flag set.</param>
    /// <param name="timeout">The time to wait for new entries once the end of the journal is reached. Use <see cref="TimeSpan.Zero"/> to stop there instead of waiting.</param>
    /// <returns>A collection of change journal entries matching the filter criteria.</returns>
    /// <remarks>
    /// A non-zero <paramref name="timeout"/> makes the enumeration wait for a matching entry rather than end, so it never completes on
    /// its own. The wait happens inside a synchronous call to the driver and cannot be cancelled, which means a thread enumerating with
    /// a non-zero timeout stays blocked until an entry matches the filter.
    /// </remarks>
    public IEnumerable<ChangeJournalEntry> GetEntries(ChangeReason reasonFilter, bool returnOnlyOnClose, TimeSpan timeout)
    {
        return new ChangeJournalEntries(this, new ReadChangeJournalOptions(initialUSN: null, reasonFilter, returnOnlyOnClose, timeout, _unprivileged));
    }

    /// <summary>Gets change journal entries starting from a specific USN with the specified filter criteria.</summary>
    /// <param name="currentUSN">The USN to start reading from.</param>
    /// <param name="reasonFilter">A filter that specifies which types of changes to include.</param>
    /// <param name="returnOnlyOnClose">If <see langword="true"/>, returns only entries with the Close reason flag set.</param>
    /// <param name="timeout">The time to wait for new entries once the end of the journal is reached. Use <see cref="TimeSpan.Zero"/> to stop there instead of waiting.</param>
    /// <returns>A collection of change journal entries matching the filter criteria.</returns>
    /// <remarks>
    /// A non-zero <paramref name="timeout"/> makes the enumeration wait for a matching entry rather than end, so it never completes on
    /// its own. The wait happens inside a synchronous call to the driver and cannot be cancelled, which means a thread enumerating with
    /// a non-zero timeout stays blocked until an entry matches the filter.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="currentUSN"/> is outside the valid range.</exception>
    public IEnumerable<ChangeJournalEntry> GetEntries(Usn currentUSN, ChangeReason reasonFilter, bool returnOnlyOnClose, TimeSpan timeout)
    {
        if (currentUSN < Data.FirstUSN || currentUSN > Data.MaximumUSN)
            throw new ArgumentOutOfRangeException(nameof(currentUSN));

        return new ChangeJournalEntries(this, new ReadChangeJournalOptions(currentUSN, reasonFilter, returnOnlyOnClose, timeout, _unprivileged));
    }

    /// <summary>Gets the change journal entry for a specific file or directory by path.</summary>
    /// <param name="path">The path to the file or directory.</param>
    /// <returns>The change journal entry for the specified file or directory.</returns>
    /// <remarks>
    /// Windows does not set the reason, the date and the source of the change for a single file: <see cref="ChangeJournalEntryVersion2or3.Reason"/>,
    /// <see cref="ChangeJournalEntryVersion2or3.TimeStamp"/> and <see cref="ChangeJournalEntryVersion2or3.Source"/> have no meaning in the returned entry.
    /// To get them, read the journal from the <see cref="ChangeJournalEntryVersion2or3.UniqueSequenceNumber"/> of the entry with
    /// <see cref="GetEntries(Usn, ChangeReason, bool, TimeSpan)"/>: the first record is the last one written for the file. Windows deletes the
    /// oldest records of the journal, so this record only exists when the sequence number is not 0 and is not lower than <see cref="JournalData.FirstUSN"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="Win32Exception">Thrown when the operation fails.</exception>
    public static ChangeJournalEntryVersion2or3 GetEntry(string path)
    {
        using var handle = FileHandleHelper.OpenFileOrDirectory(path);
        return GetEntry(handle);
    }

    /// <summary>Gets the change journal entry for a specific file or directory by handle.</summary>
    /// <param name="handle">A handle to the file or directory.</param>
    /// <returns>The change journal entry for the specified file or directory.</returns>
    /// <remarks>
    /// Windows does not set the reason, the date and the source of the change for a single file: <see cref="ChangeJournalEntryVersion2or3.Reason"/>,
    /// <see cref="ChangeJournalEntryVersion2or3.TimeStamp"/> and <see cref="ChangeJournalEntryVersion2or3.Source"/> have no meaning in the returned entry.
    /// To get them, read the journal from the <see cref="ChangeJournalEntryVersion2or3.UniqueSequenceNumber"/> of the entry with
    /// <see cref="GetEntries(Usn, ChangeReason, bool, TimeSpan)"/>: the first record is the last one written for the file. Windows deletes the
    /// oldest records of the journal, so this record only exists when the sequence number is not 0 and is not lower than <see cref="JournalData.FirstUSN"/>.
    /// </remarks>
    /// <exception cref="Win32Exception">Thrown when the operation fails.</exception>
    public static ChangeJournalEntryVersion2or3 GetEntry(SafeFileHandle handle)
    {
        unsafe
        {
            using var handleScope = new SafeHandleValue(handle);

            // Without this input, Windows returns a version 2 record. Its identifiers have 64 bits, so they are not the ones of
            // the file and its directory on ReFS, where they have 128 bits.
            var acceptedVersions = new READ_FILE_USN_DATA { MinMajorVersion = 2, MaxMajorVersion = 3 };

            var buffer = new byte[USN_RECORD_V3.SizeOf(MaximumFileNameLength)];
            while (true)
            {
                uint returnedSize;
                fixed (void* bufferPointer = buffer)
                {
                    if (PInvoke.DeviceIoControl((HANDLE)handleScope.Value, PInvoke.FSCTL_READ_FILE_USN_DATA, &acceptedVersions, (uint)sizeof(READ_FILE_USN_DATA), bufferPointer, (uint)buffer.Length, &returnedSize, lpOverlapped: null))
                    {
                        return (ChangeJournalEntryVersion2or3)ChangeJournalRecordParser.ReadEntry(buffer.AsSpan(0, (int)returnedSize), out _);
                    }
                }

                var errorCode = Marshal.GetLastWin32Error();
                if (errorCode is not (int)WIN32_ERROR.ERROR_MORE_DATA || buffer.Length >= MaximumEntryBufferLength)
                    throw new Win32Exception(errorCode);

                // ERROR_MORE_DATA reports the number of bytes written, not the number required, so grow geometrically
                // instead of trusting returnedSize to be large enough.
                var length = Math.Max(buffer.Length * 2, (int)Math.Min(returnedSize, MaximumEntryBufferLength));
                buffer = new byte[Math.Min(length, MaximumEntryBufferLength)];
            }
        }
    }

    /// <summary>Refreshes the journal metadata by reading the current state from the change journal.</summary>
    public void RefreshJournalData()
    {
        Data = ReadJournalDataImpl();
    }

    private JournalData ReadJournalDataImpl()
    {
        try
        {
            var journalData = new USN_JOURNAL_DATA_V2();
            var length = Win32DeviceControl.ControlWithOutput(ChangeJournalHandle, Win32ControlCode.QueryUsnJournal, ref journalData);

            return JournalData.Create(journalData, length);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == (int)WIN32_ERROR.ERROR_JOURNAL_NOT_ACTIVE)
        {
            return new JournalData();
        }
    }

    /// <summary>
    /// Releases all resources used by the current instance of the <see cref="ChangeJournal"/> class.
    /// </summary>
    public void Dispose() => ChangeJournalHandle.Dispose();

    /// <summary>Deletes the change journal and waits for the deletion to complete.</summary>
    /// <remarks>Deleting a change journal requires a scan of every file on the volume, so it can take a long time and continues across system restarts.</remarks>
    /// <exception cref="Win32Exception">Thrown when the operation fails.</exception>
    public void Delete() => Delete(waitForCompletion: true);

    /// <summary>Deletes the change journal.</summary>
    /// <param name="waitForCompletion">If <see langword="true"/>, waits for the deletion to complete; otherwise, starts the deletion and returns immediately.</param>
    /// <remarks>
    /// Deleting a change journal requires a scan of every file on the volume, so it can take a long time and continues across system restarts.
    /// While the deletion is in progress, any attempt to create, modify, delete, or query the change journal fails with <c>ERROR_JOURNAL_DELETE_IN_PROGRESS</c>.
    /// </remarks>
    /// <exception cref="Win32Exception">Thrown when the operation fails.</exception>
    public void Delete(bool waitForCompletion)
    {
        // USN_DELETE_FLAG_DELETE requests the deletion. USN_DELETE_FLAG_NOTIFY on its own does not delete anything:
        // it only waits for a deletion that may already be in progress, so both flags are needed to delete and wait.
        var deletionData = new DELETE_USN_JOURNAL_DATA
        {
            UsnJournalID = Data.ID,
            DeleteFlags = waitForCompletion
                ? USN_DELETE_FLAGS.USN_DELETE_FLAG_DELETE | USN_DELETE_FLAGS.USN_DELETE_FLAG_NOTIFY
                : USN_DELETE_FLAGS.USN_DELETE_FLAG_DELETE,
        };

        Win32DeviceControl.ControlWithInput(ChangeJournalHandle, Win32ControlCode.DeleteUsnJournal, ref deletionData);
        RefreshJournalData();
    }

    /// <summary>Creates a new change journal or modifies an existing one.</summary>
    /// <param name="maximumSize">The maximum size, in bytes, that the journal can use on the volume.</param>
    /// <param name="allocationDelta">The size, in bytes, by which the journal grows when needed.</param>
    public void Create(ulong maximumSize, ulong allocationDelta)
    {
        var creationData = new CREATE_USN_JOURNAL_DATA
        {
            AllocationDelta = allocationDelta,
            MaximumSize = maximumSize,
        };

        Win32DeviceControl.ControlWithInput(ChangeJournalHandle, Win32ControlCode.CreateUsnJournal, ref creationData);
        RefreshJournalData();
    }

    /// <summary>Creates a new change journal or modifies an existing one.</summary>
    /// <param name="maximumSize">The maximum size, in bytes, that the journal can use on the volume.</param>
    /// <param name="allocationDelta">The size, in bytes, by which the journal grows when needed.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maximumSize"/> or <paramref name="allocationDelta"/> is negative.</exception>
    public void Create(long maximumSize, long allocationDelta)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumSize);
        ArgumentOutOfRangeException.ThrowIfNegative(allocationDelta);

        var creationData = new CREATE_USN_JOURNAL_DATA
        {
            AllocationDelta = (ulong)allocationDelta,
            MaximumSize = (ulong)maximumSize,
        };

        Win32DeviceControl.ControlWithInput(ChangeJournalHandle, Win32ControlCode.CreateUsnJournal, ref creationData);
        RefreshJournalData();
    }

    /// <summary>Enables range tracking for the change journal.</summary>
    /// <param name="chunkSize">The granularity of tracked ranges.</param>
    /// <param name="fileSizeThreshold">The file size threshold to start tracking ranges for files with equal or larger size.</param>
    /// <remarks>Range tracking is reflected by <see cref="JournalData.Flags"/>, <see cref="JournalData.RangeTrackChunkSize"/> and <see cref="JournalData.RangeTrackFileSizeThreshold"/> on <see cref="Data"/>.</remarks>
    public void EnableTrackModifiedRanges(ulong chunkSize, long fileSizeThreshold)
    {
        var trackData = new USN_TRACK_MODIFIED_RANGES
        {
            Flags = PInvoke.FLAG_USN_TRACK_MODIFIED_RANGES_ENABLE,
            ChunkSize = chunkSize,
            FileSizeThreshold = fileSizeThreshold,
        };
        Win32DeviceControl.ControlWithInput(ChangeJournalHandle, Win32ControlCode.TrackModifiedRanges, ref trackData);
        RefreshJournalData();
    }
}
