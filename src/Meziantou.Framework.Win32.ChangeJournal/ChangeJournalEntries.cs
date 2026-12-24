using System.Buffers.Binary;
using System.Collections;
using System.Runtime.Versioning;
using Meziantou.Framework.Win32.Natives;
using Windows.Win32.System.Ioctl;

namespace Meziantou.Framework.Win32;

[SupportedOSPlatform("windows5.1.2600")]
internal sealed class ChangeJournalEntries : IEnumerable<ChangeJournalEntry>
{
    private readonly ChangeJournal _changeJournal;
    private readonly ReadChangeJournalOptions _options;

    public ChangeJournalEntries(ChangeJournal changeJournal, ReadChangeJournalOptions options)
    {
        _changeJournal = changeJournal;
        _options = options;
    }

    public IEnumerator<ChangeJournalEntry> GetEnumerator()
    {
        return new ChangeJournalEntriesEnumerator(_changeJournal, _options);
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    private sealed class ChangeJournalEntriesEnumerator : IEnumerator<ChangeJournalEntry>
    {
        // Large enough to read a journal of tens of megabytes in a few hundred calls, and too small for the large object heap
        private const int BufferSize = 64 * 1024;

        // The entries are copied out of the buffer, so all the reads use the same one
        private byte[]? _buffer;

        private Usn _currentUSN;
        private bool _eof;

        private readonly List<ChangeJournalEntry> _entries = [];
        private int _currentIndex;

        public ChangeJournal ChangeJournal { get; }
        public ReadChangeJournalOptions Options { get; }

        public ChangeJournalEntriesEnumerator(ChangeJournal changeJournal, ReadChangeJournalOptions options)
        {
            ChangeJournal = changeJournal;
            Options = options;
            Reset();
        }

        public ChangeJournalEntry Current
        {
            get
            {
                if (_currentIndex >= 0 && _currentIndex < _entries.Count)
                    return _entries[_currentIndex];

                throw new InvalidOperationException("You must call MoveNext before");
            }
        }

        object IEnumerator.Current => Current;

        public void Dispose()
        {
        }

        public bool MoveNext()
        {
            if (_eof)
                return false;

            _currentIndex++;
            if (_currentIndex >= _entries.Count)
            {
                return Read();
            }

            return true;
        }

        public void Reset()
        {
            _currentUSN = Options.InitialUSN ?? Usn.Zero;
            _currentIndex = -1;

            // Both must be cleared, otherwise MoveNext either stops immediately because the previous
            // enumeration reached the end of the journal, or replays the last batch that was read.
            _eof = false;
            _entries.Clear();
        }

        private bool Read()
        {
            unsafe
            {
                var readData = new READ_USN_JOURNAL_DATA_V1
                {
                    StartUsn = _currentUSN.Value,
                    ReasonMask = (uint)Options.ReasonFilter,
                    ReturnOnlyOnClose = Options.ReturnOnlyOnClose ? 1u : 0u,
                    Timeout = Options.TimeoutInSeconds,
                    BytesToWaitFor = Options.BytesToWaitFor,
                    UsnJournalID = ChangeJournal.Data.ID,
                    MinMajorVersion = Options.MinimumMajorVersion,
                    MaxMajorVersion = Options.MaximumMajorVersion,
                };

                var handle = ChangeJournal.ChangeJournalHandle;

                var controlCode = Options.Unprivileged ? Win32ControlCode.ReadUnprivilegedUsnJournal : Win32ControlCode.ReadUsnJournal;
                _buffer ??= new byte[BufferSize];
                ReadOnlySpan<byte> data = Win32DeviceControl.ControlWithInput(handle, controlCode, ref readData, ref _buffer);
                _entries.Clear();

                // The data starts with the USN of the next read, followed by the records
                if (data.Length > sizeof(long))
                {
                    _currentUSN = BinaryPrimitives.ReadInt64LittleEndian(data);
                    ChangeJournalRecordParser.ReadEntries(data[sizeof(long)..], _entries);
                }

                // The buffer can hold the current USN without holding any record, in which case there is nothing to enumerate.
                if (_entries.Count is 0)
                {
                    _eof = true;
                    return false;
                }

                _currentIndex = 0;
                return true;
            }
        }
    }
}
