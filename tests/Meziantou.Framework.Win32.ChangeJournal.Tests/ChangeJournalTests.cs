using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Xunit;

namespace Meziantou.Framework.Win32.Tests;

// The tests are flaky on GitHub Actions, use a retry mechanism
public class ChangeJournalTests
{
    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ReadmeExample_GetEntry()
    {
        #region ChangeJournal_GetEntry
        var path = Path.GetTempFileName();
        var entry = ChangeJournal.GetEntry(path);
        Assert.Equal(Path.GetFileName(path), entry.Name);
        #endregion

        File.Delete(path);
    }

    [Fact, RunIf(WindowsGroups.Administrator)]
    public void ReadmeExample_GetEntries()
    {
        Retry(() =>
        {
            #region ChangeJournal_GetEntries
            using var changeJournal = ChangeJournal.Open(new DriveInfo("C:"), unprivileged: false);

            var names = new List<string>();
            var modifiedRanges = new List<ChangeJournalEntryExtent>();
            foreach (var change in changeJournal.GetEntries(ChangeReason.All, returnOnlyOnClose: false, TimeSpan.Zero))
            {
                if (change is ChangeJournalEntryVersion2or3 changev2)
                {
                    names.Add(changev2.Name);
                }
                else if (change is ChangeJournalEntryVersion4 changev4)
                {
                    // Version 4 records are written when the tracking of the modified ranges is enabled
                    modifiedRanges.AddRange(changev4.Extents);
                }
            }

            Assert.NotEmpty(names);
            #endregion
        });
    }

    [Fact, RunIf(WindowsGroups.Administrator)]
    public void ReadmeExample_GetEntriesFromUsn()
    {
        Retry(() =>
        {
            var path = Path.GetTempFileName();
            var entry = ChangeJournal.GetEntry(path);
            using var changeJournal = ChangeJournal.Open(new DriveInfo(Path.GetPathRoot(path) ?? throw new InvalidOperationException("Cannot determine drive root")), unprivileged: false);
            File.AppendAllText(path, "new content");

            #region ChangeJournal_GetEntriesFromUsn
            var changes = new List<ChangeJournalEntryVersion2or3>();
            foreach (var change in changeJournal.GetEntries(entry.UniqueSequenceNumber, ChangeReason.All, returnOnlyOnClose: false, TimeSpan.Zero))
            {
                if (change is ChangeJournalEntryVersion2or3 changev2)
                {
                    changes.Add(changev2);
                }
            }
            #endregion

            Assert.Contains(changes, change => string.Equals(change.Name, Path.GetFileName(path), StringComparison.Ordinal) && change.Reason.HasFlag(ChangeReason.DataExtend));
            File.Delete(path);
        });
    }

    [Fact, RunIf(WindowsGroups.Administrator)]
    public void EnumerateEntries_ShouldFindNewFile()
    {
        Retry(() =>
        {
            var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".tmp");
            var fileName = Path.GetFileName(file);
            var drive = Path.GetPathRoot(file) ?? throw new InvalidOperationException("Cannot determine drive root");
            using var changeJournal = ChangeJournal.Open(new DriveInfo(drive));
            var item = changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal));
            Assert.Null(item);

            File.WriteAllText(file, "test");
            Assert.NotNull(changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal) && entry.Reason.HasFlag(ChangeReason.FileCreate)));
            Assert.NotNull(changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal) && entry.Reason.HasFlag(ChangeReason.DataExtend)));
            Assert.NotNull(changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal) && entry.Reason.HasFlag(ChangeReason.Close)));

            var lastUsn = changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().Last(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal));
            Assert.Equal(lastUsn.UniqueSequenceNumber, ChangeJournal.GetEntry(file).UniqueSequenceNumber);

            File.Delete(file);
            Assert.NotNull(changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal) && entry.Reason.HasFlag(ChangeReason.FileDelete)));
        });
    }

    [Fact, RunIf(WindowsGroups.Administrator)]
    public void GetEntries_ShouldFilterEntries()
    {
        Retry(() =>
        {
            var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".tmp");
            var fileName = Path.GetFileName(file);
            var drive = Path.GetPathRoot(file) ?? throw new InvalidOperationException("Cannot determine drive root");
            using var changeJournal = ChangeJournal.Open(new DriveInfo(drive));
            var item = changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal));
            Assert.Null(item);

            File.WriteAllText(file, "test");
            Assert.Null(changeJournal.GetEntries(ChangeReason.Close, returnOnlyOnClose: false, TimeSpan.Zero).OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal) && !entry.Reason.HasFlag(ChangeReason.Close)));
            Assert.NotNull(changeJournal.GetEntries(ChangeReason.Close, returnOnlyOnClose: false, TimeSpan.Zero).OfType<ChangeJournalEntryVersion2or3>().FirstOrDefault(entry => string.Equals(entry.Name, fileName, StringComparison.Ordinal) && entry.Reason.HasFlag(ChangeReason.Close)));

            File.Delete(file);
        });
    }

    [Fact, RunIf(WindowsGroups.Administrator)]
    public void EnumerateEntries_ShouldNotBeEmpty()
    {
        Retry(() =>
        {
            var file = Path.GetTempFileName();
            var drive = Path.GetPathRoot(file) ?? throw new InvalidOperationException("Cannot determine drive root");
            using var changeJournal = ChangeJournal.Open(new DriveInfo(drive));
            var entries = changeJournal.Entries.ToList();
            Assert.NotEmpty(entries);
        });
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void NonAdministrator()
    {
        Retry(() =>
        {
            var file = Path.GetTempFileName();
            var drive = Path.GetPathRoot(file) ?? throw new InvalidOperationException("Cannot determine drive root");
            using var changeJournal = ChangeJournal.Open(new DriveInfo(drive), unprivileged: true);

            // TimeSpan.Zero stops at the end of the journal. Any other value keeps the read waiting for a new record,
            // so enumerating to the end would never return.
            var entries = changeJournal.GetEntries(ChangeReason.FileCreate, returnOnlyOnClose: false, TimeSpan.Zero).ToList();
            Assert.NotEmpty(entries);
        });
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileIdentifier()
    {
        var file = Path.GetTempFileName();
        var identifier = FileIdentifier.FromFile(file);
        Assert.NotEqual(default, identifier);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileIdentifierOfADirectory()
    {
        var directory = CreateTemporaryDirectory();
        Assert.NotEqual(default, FileIdentifier.FromFile(directory));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetEntryOfADirectory()
    {
        var directory = CreateTemporaryDirectory();

        var entry = ChangeJournal.GetEntry(directory);

        Assert.Equal(Path.GetFileName(directory), entry.Name);
        Assert.True(entry.Attributes.HasFlag(FileAttributes.Directory));
    }

    // The output folder can be on another file system than the temporary folder, such as the ReFS of a Dev Drive
    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public void GetEntry_ReturnsTheIdentifiersOfTheFileAndItsDirectory(bool useOutputFolder)
    {
        var root = useOutputFolder ? AppContext.BaseDirectory : Path.GetTempPath();
        var directory = Directory.CreateDirectory(Path.Combine(root, "ChangeJournalTests-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var path = Path.Combine(directory, "file.txt");
            File.WriteAllText(path, "content");

            var entry = ChangeJournal.GetEntry(path);
            Assert.Equal("file.txt", entry.Name);
            Assert.Equal(FileIdentifier.FromFile(path), entry.ReferenceNumber);
            Assert.Equal(FileIdentifier.FromFile(directory), entry.ParentReferenceNumber);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public void TheJournalGivesTheReasonAndTheDateThatGetEntryDoesNot(bool useOutputFolder)
    {
        var folder = GetFolderWithAJournal(useOutputFolder);
        Retry(() =>
        {
            var path = Path.Combine(folder, "ChangeJournalTests-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(path, "");
            File.AppendAllText(path, "content");
            var entry = ChangeJournal.GetEntry(path);

            using var changeJournal = ChangeJournal.Open(new DriveInfo(Path.GetPathRoot(path)!), unprivileged: true);
            var record = Assert.IsType<ChangeJournalEntryVersion2or3>(changeJournal.GetEntries(entry.UniqueSequenceNumber, ChangeReason.All, returnOnlyOnClose: false, TimeSpan.Zero).First());

            Assert.Equal(entry.UniqueSequenceNumber, record.UniqueSequenceNumber);
            Assert.Equal(entry.ReferenceNumber, record.ReferenceNumber);
            Assert.True(record.Reason.HasFlag(ChangeReason.DataExtend));
            Assert.True((DateTime.UtcNow - record.TimeStamp).Duration() < TimeSpan.FromHours(1));

            File.Delete(path);
        });
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public void GetEntries_ReturnsANewRecordAsSoonAsItIsWritten(bool useOutputFolder)
    {
        var folder = GetFolderWithAJournal(useOutputFolder);
        Retry(() =>
        {
            var path = Path.Combine(folder, "ChangeJournalTests-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(path, "");
            var identifier = FileIdentifier.FromFile(path);
            using var changeJournal = ChangeJournal.Open(new DriveInfo(Path.GetPathRoot(path)!), unprivileged: true);
            var startUsn = changeJournal.Data.NextUSN;

            // The wait cannot be cancelled, so it runs on a thread that does not prevent the process from exiting
            using var found = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                try
                {
                    foreach (var change in changeJournal.GetEntries(startUsn, ChangeReason.All, returnOnlyOnClose: false, Timeout.InfiniteTimeSpan))
                    {
                        if (change is ChangeJournalEntryVersion2or3 entry && entry.ReferenceNumber == identifier)
                        {
                            found.Set();
                            return;
                        }
                    }
                }
                catch (Exception exception) when (exception is ObjectDisposedException or System.ComponentModel.Win32Exception)
                {
                    // The test ended before the thread
                }
            })
            {
                IsBackground = true,
            };
            thread.Start();

            // The buffer of the read is much larger than the record, but the read does not wait until it is full
            Assert.False(found.Wait(TimeSpan.FromMilliseconds(500)));
            var stopwatch = Stopwatch.StartNew();
            File.AppendAllText(path, "new content");
            Assert.True(found.Wait(TimeSpan.FromSeconds(20)), "The record was not returned after " + stopwatch.Elapsed);

            thread.Join();
            File.Delete(path);
        });
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public void GetEntries_ReadsTheWholeJournal(bool useOutputFolder)
    {
        var folder = GetFolderWithAJournal(useOutputFolder);
        Retry(() =>
        {
            var path = Path.Combine(folder, "ChangeJournalTests-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(path, "content");
            var identifier = FileIdentifier.FromFile(path);
            File.Delete(path);

            using var changeJournal = ChangeJournal.Open(new DriveInfo(Path.GetPathRoot(path)!), unprivileged: true);
            Assert.True(changeJournal.Data.NextUSN > changeJournal.Data.FirstUSN);

            var records = changeJournal.Entries.OfType<ChangeJournalEntryVersion2or3>().Where(entry => entry.ReferenceNumber == identifier).ToList();
            Assert.Contains(records, entry => entry.Reason.HasFlag(ChangeReason.FileCreate));
            Assert.True(records[^1].Reason.HasFlag(ChangeReason.FileDelete));
            Assert.All(records.Zip(records.Skip(1)), pair => pair.First.UniqueSequenceNumber < pair.Second.UniqueSequenceNumber);

            var deletions = changeJournal.GetEntries(records[0].UniqueSequenceNumber, ChangeReason.FileDelete, returnOnlyOnClose: false, TimeSpan.Zero).OfType<ChangeJournalEntryVersion2or3>().ToList();
            Assert.All(deletions, entry => entry.Reason.HasFlag(ChangeReason.FileDelete));
            Assert.Contains(deletions, entry => entry.ReferenceNumber == identifier);
        });
    }

    // The output folder can be on another file system than the temporary folder, such as the ReFS of a Dev Drive, whose
    // journal is not active by default
    private static string GetFolderWithAJournal(bool useOutputFolder)
    {
        if (!useOutputFolder)
            return Path.GetTempPath();

        using var changeJournal = ChangeJournal.Open(new DriveInfo(Path.GetPathRoot(AppContext.BaseDirectory)!), unprivileged: true);
        global::Xunit.Assert.SkipUnless(changeJournal.Data.IsActive, "The volume of the output folder has no active change journal");
        return AppContext.BaseDirectory;
    }

    [Fact]
    public void JournalData_ReadsTheVersion1OfTheStructure()
    {
        // The version 1 ends with padding where the version 2 has its flags
        var data = JournalData.Create(CreateNativeJournalData(), length: 64);

        Assert.True(data.IsActive);
        Assert.Equal(1ul, data.ID);
        Assert.Equal(new Usn(2), data.FirstUSN);
        Assert.Equal(new Usn(3), data.NextUSN);
        Assert.Equal(new Usn(4), data.LowestValidUSN);
        Assert.Equal(new Usn(5), data.MaximumUSN);
        Assert.Equal(6ul, data.MaximumSize);
        Assert.Equal(7ul, data.AllocationDelta);
        Assert.Equal(2, data.MinSupportedMajorVersion);
        Assert.Equal(3, data.MaxSupportedMajorVersion);
        Assert.Equal(default, data.Flags);
        Assert.Equal(0ul, data.RangeTrackChunkSize);
        Assert.Equal(0, data.RangeTrackFileSizeThreshold);
    }

    [Fact]
    public void JournalData_ReadsTheVersion2OfTheStructure()
    {
        var data = JournalData.Create(CreateNativeJournalData(), length: 80);

        Assert.Equal(1ul, data.ID);
        Assert.Equal(ChangeJournalFlags.TrackModifiedRangesEnable, data.Flags);
        Assert.Equal(8ul, data.RangeTrackChunkSize);
        Assert.Equal(9, data.RangeTrackFileSizeThreshold);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(56)] // USN_JOURNAL_DATA_V0
    [InlineData(63)]
    public void JournalData_RejectsAStructureSmallerThanTheVersion1(int length)
    {
        Assert.Throws<InvalidDataException>(() => JournalData.Create(CreateNativeJournalData(), length));
    }

    private static Windows.Win32.System.Ioctl.USN_JOURNAL_DATA_V2 CreateNativeJournalData()
    {
        return new()
        {
            UsnJournalID = 1,
            FirstUsn = 2,
            NextUsn = 3,
            LowestValidUsn = 4,
            MaxUsn = 5,
            MaximumSize = 6,
            AllocationDelta = 7,
            MinSupportedMajorVersion = 2,
            MaxSupportedMajorVersion = 3,
            Flags = (uint)ChangeJournalFlags.TrackModifiedRangesEnable,
            RangeTrackChunkSize = 8,
            RangeTrackFileSizeThreshold = 9,
        };
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ReadChangesSinceLastRunDocumentationExample()
    {
        Retry(() =>
        {
            var path = Path.GetTempFileName();
            var drive = new DriveInfo(Path.GetPathRoot(path) ?? throw new InvalidOperationException("Cannot determine drive root"));

            #region ChangeJournal_ReadChangesSinceLastRun
            using var changeJournal = ChangeJournal.Open(drive, unprivileged: true);

            // Save these values when the application stops, for instance in a file
            var savedJournalId = changeJournal.Data.ID;
            var savedUsn = changeJournal.Data.NextUSN;

            // A change made while the application is not running
            File.AppendAllText(path, "new content");

            // When the application starts again, read the records written since the saved position
            changeJournal.RefreshJournalData();
            var changedFiles = new HashSet<FileIdentifier>();
            if (changeJournal.Data.ID != savedJournalId || savedUsn < changeJournal.Data.FirstUSN)
            {
                // The journal was recreated, or the records were purged: scan the files instead
            }
            else
            {
                foreach (var change in changeJournal.GetEntries(savedUsn, ChangeReason.All, returnOnlyOnClose: false, TimeSpan.Zero))
                {
                    // In unprivileged mode, the records have no name: identify the files by their reference number
                    if (change is ChangeJournalEntryVersion2or3 entry)
                    {
                        changedFiles.Add(entry.ReferenceNumber);
                    }
                }
            }

            Assert.Contains(FileIdentifier.FromFile(path), changedFiles);
            #endregion

            File.Delete(path);
        });
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(directory);
        return directory;
    }

    [Theory]
    [InlineData(0, 0ul)]                    // do not wait, return at the end of the journal
    [InlineData(-1, uint.MaxValue)]         // Timeout.InfiniteTimeSpan
    [InlineData(-5000, uint.MaxValue)]      // any negative value waits indefinitely
    [InlineData(1, 1ul)]                    // sub-second values round up instead of becoming "do not wait"
    [InlineData(500, 1ul)]
    [InlineData(1000, 1ul)]
    [InlineData(1500, 2ul)]
    [InlineData(30_000, 30ul)]
    public void ReadOptions_ConvertsTimeoutToWholeSeconds(int milliseconds, ulong expected)
    {
        var options = new ReadChangeJournalOptions(initialUSN: null, ChangeReason.All, returnOnlyOnClose: false, TimeSpan.FromMilliseconds(milliseconds), unprivileged: false);
        Assert.Equal(expected, options.TimeoutInSeconds);
    }

    [Theory]
    [InlineData(0, 0ul)]                    // do not wait, so the control code must not be asked for new data
    [InlineData(-1, 1ul)]                   // Timeout.InfiniteTimeSpan
    [InlineData(500, 1ul)]
    [InlineData(30_000, 1ul)]
    public void ReadOptions_AsksForNewDataOnlyWhenTheReadIsMeantToWait(int milliseconds, ulong expected)
    {
        // FSCTL_READ_USN_JOURNAL ignores its timeout while BytesToWaitFor is 0, so a read that is meant to wait has to
        // ask for at least one byte of new data.
        var options = new ReadChangeJournalOptions(initialUSN: null, ChangeReason.All, returnOnlyOnClose: false, TimeSpan.FromMilliseconds(milliseconds), unprivileged: false);
        Assert.Equal(expected, options.BytesToWaitFor);
    }

    [Theory]
    [InlineData(1L, 2L, -1)]
    [InlineData(2L, 1L, 1)]
    [InlineData(2L, 2L, 0)]
    [InlineData(-1L, 1L, -1)]
    public void UsnCompareTo(long left, long right, int expected)
    {
        Assert.Equal(expected, Math.Sign(new Usn(left).CompareTo(new Usn(right))));
        Assert.Equal(expected, Math.Sign(new Usn(left).CompareTo((object)new Usn(right))));
    }

    [Fact]
    public void UsnCompareToNullIsGreater()
    {
        Assert.Equal(1, new Usn(0).CompareTo(obj: null));
    }

    [Fact]
    public void UsnCanBeSorted()
    {
        var usns = new List<Usn> { new(30), new(10), new(20) };
        usns.Sort();
        Assert.Equal([new Usn(10), new Usn(20), new Usn(30)], usns);
    }

    [Fact]
    public void ChangeReasonAllIsTheUnionOfEveryOtherReason()
    {
        var union = default(ChangeReason);
        foreach (var reason in Enum.GetValues<ChangeReason>())
        {
            if (reason is not ChangeReason.All)
            {
                union |= reason;
            }
        }

        Assert.Equal(ChangeReason.All, union);
    }

    [Fact]
    public void ChangeReasonAllMatchesTheNativeReasonMask()
    {
        Assert.Equal(0x80FFFF77u, (uint)ChangeReason.All);
    }

    [Fact]
    public void FileIdentifier128ToString()
    {
        FileIdentifier fileIdentifier = new FileIdentifier(new UInt128(0, 10));
        Assert.Equal("0000000000000000000000000000000a", fileIdentifier.ToString());
    }

    [Fact]
    public void FileIdentifier64ToString()
    {
        FileIdentifier fileIdentifier = new FileIdentifier(10);
        Assert.Equal("000000000000000a", fileIdentifier.ToString());
    }

    [Fact]
    public void ReadEntry_ParsesAVersion2Record()
    {
        var buffer = CreateVersion2Record("test.txt");

        var entry = Assert.IsType<ChangeJournalEntryVersion2or3>(ParseRecord(buffer));

        Assert.Equal(new Version(2, 0), entry.Version);
        Assert.Equal("test.txt", entry.Name);
        Assert.Equal(new Usn(4096), entry.UniqueSequenceNumber);
        Assert.Equal(ChangeReason.FileCreate, entry.Reason);
        Assert.Equal(SourceInformation.AuxiliaryData, entry.Source);
        Assert.Equal(7u, entry.SecurityId);
        Assert.Equal(FileAttributes.Archive, entry.Attributes);
        Assert.Equal(RecordTimeStamp, entry.TimeStamp);
        Assert.Equal(new FileIdentifier(0x1122334455667788), entry.ReferenceNumber);
    }

    [Fact]
    public void ReadEntry_ParsesAVersion3Record()
    {
        var buffer = CreateVersion3Record("example.log");

        var entry = Assert.IsType<ChangeJournalEntryVersion2or3>(ParseRecord(buffer));

        Assert.Equal(new Version(3, 0), entry.Version);
        Assert.Equal("example.log", entry.Name);
        Assert.Equal(new Usn(8192), entry.UniqueSequenceNumber);
        Assert.Equal(ChangeReason.RenameNewName, entry.Reason);
        Assert.Equal(RecordTimeStamp, entry.TimeStamp);
    }

    [Fact]
    public void ReadEntry_ParsesAVersion4Record()
    {
        var buffer = CreateVersion4Record(extentCount: 2);

        var entry = Assert.IsType<ChangeJournalEntryVersion4>(ParseRecord(buffer));

        Assert.Equal(new Version(4, 0), entry.Version);
        Assert.Equal(new Usn(16384), entry.UniqueSequenceNumber);
        Assert.Equal(ChangeReason.DataOverwrite, entry.Reason);
        Assert.Equal(3u, entry.RemainingExtents);
        Assert.Equal(2, entry.Extents.Count);
        Assert.Equal(1000, entry.Extents[0].Offset);
        Assert.Equal(2000, entry.Extents[0].Length);
        Assert.Equal(1001, entry.Extents[1].Offset);
        Assert.Equal(2001, entry.Extents[1].Length);
    }

    [Fact]
    public void ReadEntry_Keeps128BitIdentifiers()
    {
        var file = new UInt128(upper: 0x0102030405060708, lower: 0x1122334455667788);
        var directory = new UInt128(upper: 0x1112131415161718, lower: 0x8877665544332211);

        var version3 = CreateVersion3Record("example.log");
        BinaryPrimitives.WriteUInt128LittleEndian(version3.AsSpan(8), file);
        BinaryPrimitives.WriteUInt128LittleEndian(version3.AsSpan(24), directory);
        var entry3 = Assert.IsType<ChangeJournalEntryVersion2or3>(ParseRecord(version3));
        Assert.Equal(new FileIdentifier(file), entry3.ReferenceNumber);
        Assert.Equal(new FileIdentifier(directory), entry3.ParentReferenceNumber);
        Assert.Equal("01020304050607081122334455667788", entry3.ReferenceNumber.ToString());

        var version4 = CreateVersion4Record(extentCount: 1);
        BinaryPrimitives.WriteUInt128LittleEndian(version4.AsSpan(8), file);
        BinaryPrimitives.WriteUInt128LittleEndian(version4.AsSpan(24), directory);
        var entry4 = Assert.IsType<ChangeJournalEntryVersion4>(ParseRecord(version4));
        Assert.Equal(new FileIdentifier(file), entry4.ReferenceNumber);
        Assert.Equal(new FileIdentifier(directory), entry4.ParentReferenceNumber);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(0)]
    public void ReadEntry_ParsesAVersion4RecordWithoutExtents(int extentSize)
    {
        // The native structure declares one extent, so this record is smaller than it
        var record = TrimRecord(CreateVersion4Record(extentCount: 0, extentSize));
        Assert.HasCount(Version4ExtentsOffset, record);

        var entry = Assert.IsType<ChangeJournalEntryVersion4>(ParseRecord(record));

        Assert.Empty(entry.Extents);
        Assert.Equal(new Usn(16384), entry.UniqueSequenceNumber);
        Assert.Equal(3u, entry.RemainingExtents);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    [InlineData(2650467744000000000L)] // One tick after DateTime.MaxValue
    public void ReadEntry_RejectsAnInvalidTimeStamp(long timeStamp)
    {
        var version2 = CreateVersion2Record("test.txt");
        BinaryPrimitives.WriteInt64LittleEndian(version2.AsSpan(32), timeStamp);
        Assert.Throws<InvalidDataException>(() => ParseRecord(version2));

        var version3 = CreateVersion3Record("test.txt");
        BinaryPrimitives.WriteInt64LittleEndian(version3.AsSpan(48), timeStamp);
        Assert.Throws<InvalidDataException>(() => ParseRecord(version3));
    }

    [Fact]
    public void ReadEntry_KeepsUnpairedSurrogatesInTheName()
    {
        var entry = Assert.IsType<ChangeJournalEntryVersion2or3>(ParseRecord(CreateVersion3Record("a\uD800b")));

        Assert.Equal("a\uD800b", entry.Name);
    }

    [Fact]
    public void ReadEntries_ReadsTheRecordsOfABuffer()
    {
        byte[] buffer = [.. TrimRecord(CreateVersion2Record("a.txt")), .. TrimRecord(CreateVersion4Record(extentCount: 2)), .. TrimRecord(CreateVersion3Record("b.txt"))];

        var entries = new List<ChangeJournalEntry>();
        ChangeJournalRecordParser.ReadEntries(buffer, entries);

        Assert.HasCount(3, entries);
        Assert.Equal("a.txt", Assert.IsType<ChangeJournalEntryVersion2or3>(entries[0]).Name);
        Assert.HasCount(2, Assert.IsType<ChangeJournalEntryVersion4>(entries[1]).Extents);
        Assert.Equal("b.txt", Assert.IsType<ChangeJournalEntryVersion2or3>(entries[2]).Name);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(7u)]
    [InlineData(513u)]
    [InlineData(uint.MaxValue)]
    public void ReadEntries_RejectsARecordThatDoesNotFitInTheBuffer(uint recordLength)
    {
        var buffer = CreateVersion2Record("test.txt");
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, recordLength);

        Assert.Throws<InvalidDataException>(() => ChangeJournalRecordParser.ReadEntries(buffer, []));
    }

    [Fact]
    public void ReadEntries_RejectsTrailingBytes()
    {
        byte[] buffer = [.. TrimRecord(CreateVersion2Record("test.txt")), 1, 2, 3];

        Assert.Throws<InvalidDataException>(() => ChangeJournalRecordParser.ReadEntries(buffer, []));
    }

    [Fact]
    public void ReadEntry_RejectsAFileNamePastTheEndOfTheRecord()
    {
        var buffer = CreateVersion2Record("test.txt");

        // The name is stored inside the record, so a length that runs past the record cannot be trusted.
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(56), 4096);

        Assert.Throws<InvalidDataException>(() => ParseRecord(buffer));
    }

    [Fact]
    public void ReadEntry_RejectsExtentsPastTheEndOfTheRecord()
    {
        var buffer = CreateVersion4Record(extentCount: 2);

        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(60), 512);

        Assert.Throws<InvalidDataException>(() => ParseRecord(buffer));
    }

    [Fact]
    public void ReadEntry_RejectsAnExtentSmallerThanTheNativeStructure()
    {
        var buffer = CreateVersion4Record(extentCount: 2);

        // An extent smaller than USN_RECORD_EXTENT would make the stride walk into the middle of the extents.
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(62), 8);

        Assert.Throws<InvalidDataException>(() => ParseRecord(buffer));
    }

    [Theory]
    [InlineData(2, 40)]     // USN_RECORD_V2 is 64 bytes
    [InlineData(3, 70)]     // USN_RECORD_V3 is 80 bytes
    [InlineData(4, 40)]     // USN_RECORD_V4 is 64 bytes without its extents
    public void ReadEntry_RejectsARecordSmallerThanTheStructureItDeclares(int majorVersion, int recordLength)
    {
        var buffer = majorVersion switch
        {
            2 => CreateVersion2Record("test.txt"),
            3 => CreateVersion3Record("example.log"),
            _ => CreateVersion4Record(extentCount: 0),
        };

        // A record only long enough for the common header still gets marshalled as its full versioned structure, which reads
        // past the record unless the length is checked against that structure.
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), (uint)recordLength);

        // The name and extent guards would reject these records too, but only after the structure has been read out of them.
        // Matching the message is what proves the length was rejected first.
        var exception = Assert.Throws<InvalidDataException>(() => ParseRecord(buffer));
        Assert.Contains("smaller than the", exception.Message);
    }

    [Fact]
    public void ReadEntry_RejectsAnUnsupportedRecordVersion()
    {
        var buffer = CreateVersion2Record("test.txt");

        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), 5);

        Assert.Throws<NotSupportedException>(() => ParseRecord(buffer));
    }

    private static readonly DateTime RecordTimeStamp = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    /// <summary>
    ///     Records are laid out inside a larger buffer, so the synthetic ones are too. Writing them into a buffer that is bigger
    ///     than the record keeps a test that deliberately declares a bad length from reading past the array.
    /// </summary>
    private const int RecordBufferLength = 512;

    private const int Version2FileNameOffset = 60;
    private const int Version3FileNameOffset = 76;
    private const int Version4ExtentsOffset = 64;

    private static byte[] CreateVersion2Record(string name)
    {
        var buffer = new byte[RecordBufferLength];
        var nameLength = name.Length * sizeof(char);

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), (uint)AlignRecordLength(Version2FileNameOffset + nameLength));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(8), 0x1122334455667788);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(16), 0x8877665544332211);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(24), 4096);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(32), RecordTimeStamp.ToFileTimeUtc());
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(40), (uint)ChangeReason.FileCreate);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(44), (uint)SourceInformation.AuxiliaryData);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(48), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(52), (uint)FileAttributes.Archive);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(56), (ushort)nameLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(58), Version2FileNameOffset);
        WriteName(buffer, Version2FileNameOffset, name);
        return buffer;
    }

    private static byte[] CreateVersion3Record(string name)
    {
        var buffer = new byte[RecordBufferLength];
        var nameLength = name.Length * sizeof(char);

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), (uint)AlignRecordLength(Version3FileNameOffset + nameLength));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(8), 0x1122334455667788);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(24), 0x8877665544332211);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(40), 8192);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(48), RecordTimeStamp.ToFileTimeUtc());
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(56), (uint)ChangeReason.RenameNewName);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(60), (uint)SourceInformation.SourceInfoNotSpecified);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(64), 11);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(68), (uint)FileAttributes.Normal);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(72), (ushort)nameLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(74), Version3FileNameOffset);
        WriteName(buffer, Version3FileNameOffset, name);
        return buffer;
    }

    private static byte[] CreateVersion4Record(int extentCount, int extentSize = 16)
    {
        var buffer = new byte[RecordBufferLength];

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), (uint)(Version4ExtentsOffset + (extentCount * extentSize)));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(8), 0x1122334455667788);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(24), 0x8877665544332211);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(40), 16384);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(48), (uint)ChangeReason.DataOverwrite);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(52), (uint)SourceInformation.SourceInfoNotSpecified);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(56), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(60), (ushort)extentCount);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(62), (ushort)extentSize);

        for (var i = 0; i < extentCount; i++)
        {
            var offset = Version4ExtentsOffset + (i * extentSize);
            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(offset), 1000 + i);
            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(offset + 8), 2000 + i);
        }

        return buffer;
    }

    private static void WriteName(byte[] buffer, int offset, string name)
    {
        var bytes = unsafe(MemoryMarshal.AsBytes(name.AsSpan()));
        bytes.CopyTo(buffer.AsSpan(offset));
    }

    // The change journal aligns records on 8 byte boundaries.
    private static int AlignRecordLength(int length) => (length + 7) & ~7;

    private static ChangeJournalEntry ParseRecord(byte[] buffer) => ChangeJournalRecordParser.ReadEntry(buffer, out _);

    private static byte[] TrimRecord(byte[] buffer) => buffer[..(int)BinaryPrimitives.ReadUInt32LittleEndian(buffer)];
}
