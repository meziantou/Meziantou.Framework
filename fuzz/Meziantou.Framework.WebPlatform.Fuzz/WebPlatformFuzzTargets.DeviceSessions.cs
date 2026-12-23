using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The sessions that the devices of the application give to the pages: sequences of operations on a HID device
// (https://hid.spec.whatwg.org/), a serial port (https://serial.spec.whatwg.org/) and a GATT server
// (https://bluetooth.spec.whatwg.org/), whose device answers at once, later, or never
public static partial class WebPlatformFuzzTargets
{
    private const string DeviceOrigin = "https://example.com";

    // The operations of the three APIs
    private const byte DeviceOpen = 0;
    private const byte DeviceClose = 1;
    private const byte DeviceForget = 2;
    private const byte DeviceRevoke = 3;
    private const byte DeviceGrant = 4;
    private const byte DeviceConnect = 5;
    private const byte DeviceDisconnect = 6;
    private const byte DeviceRunTasks = 7;
    private const byte DeviceCompleteLate = 8;
    private const byte DeviceRemoveFrame = 9;
    private const byte DeviceWrite = 10;
    private const byte DeviceRead = 11;
    private const byte DeviceOther = 12;
    private const byte DeviceOperationCount = 13;

    // The answers of the device to the operations; the other values are successes
    private const byte AnswerLate = 12;
    private const byte AnswerStalled = 13;
    private const byte AnswerError = 14;

    private static readonly HashSet<string> DeviceErrorNames = new(StringComparer.Ordinal)
    {
        "NotFoundError", "InvalidStateError", "NetworkError", "SecurityError", "AbortError", "NotAllowedError", "NotSupportedError", "UnknownError",
    };

    /// <summary>
    /// Runs a sequence of operations on a <c>HIDDevice</c> of a frame, and checks the properties of the sessions: each session
    /// that the device gives is closed once, the operations of the page end once the device answered, a device that is
    /// allowed again can be opened, the end of the frame closes the device, and the host is not called afterwards.
    /// </summary>
    [FuzzTarget("webplatform-hid-device", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetDeviceSeeds))]
    public static void HidDeviceTarget(ReadOnlySpan<byte> data)
    {
        var sessions = new FuzzHostSessions();
        var host = new FuzzHidSessionDevice(sessions);
        var provider = new HidProvider();
        provider.Connect(host);
        provider.Allow(host, DeviceOrigin);
        using var page = new FuzzDevicePage(sessions, new BrowsingContextOptions { Hid = new HidOptions { Provider = provider } });
        var hid = page.Frame.DefaultView!.Navigator.Hid;
        var device = GetDevice();
        while (page.ReadOperation(ref data, out var operation, out var argument))
        {
            switch (operation)
            {
                case DeviceOpen:
                    page.Add(device.Open());
                    break;

                case DeviceClose:
                    page.Add(device.Close());
                    break;

                case DeviceForget:
                    page.Add(device.Forget());
                    break;

                case DeviceRevoke:
                    provider.Revoke(host, DeviceOrigin);
                    break;

                case DeviceGrant when !page.IsFrameRemoved:
                    if (!provider.Devices.Contains(host))
                    {
                        provider.Connect(host);
                    }

                    provider.Allow(host, DeviceOrigin);
                    var previousDevice = device;
                    device = GetDevice();
                    if (!ReferenceEquals(previousDevice, device))
                    {
                        // The page can also open the object that it got before a disconnection: only one of them is used
                        page.Add(previousDevice.Close());
                        page.Settle();
                    }

                    if (!device.Opened)
                    {
                        page.CheckCanOpen(device.Open);
                    }

                    break;

                case DeviceConnect:
                    if (!provider.Devices.Contains(host))
                    {
                        provider.Connect(host);
                    }

                    break;

                case DeviceDisconnect:
                    provider.Disconnect(host);
                    break;

                case DeviceWrite:
                    page.Add((argument & 1) == 0 ? device.SendReport((byte)(argument % 4), new byte[argument % 9]) : device.SendFeatureReport((byte)(argument % 4), new byte[argument % 9]));
                    break;

                case DeviceRead:
                    page.Add(device.ReceiveFeatureReport((byte)(argument % 4)));
                    break;

                case DeviceOther:
                    host.LastSession?.ReceiveInputReport(argument);
                    break;
            }

            page.CheckState(device.Opened);
        }

        page.End();

        HidDevice GetDevice()
        {
            page.Settle();
            var devices = hid.GetDevices();
            page.Settle();
            return devices.Result.Single();
        }
    }

    /// <summary>
    /// Runs a sequence of operations on a <c>SerialPort</c> of a frame, and checks the properties of <see cref="HidDeviceTarget"/>,
    /// and the ones of the readable stream: its chunks are the bytes of the reads of the device, in order, and they do not
    /// change when the device writes in the buffer of a read that was canceled.
    /// </summary>
    [FuzzTarget("webplatform-serial-port", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetDeviceSeeds))]
    public static void SerialPortTarget(ReadOnlySpan<byte> data)
    {
        var sessions = new FuzzHostSessions();
        var host = new FuzzSerialPort(sessions);
        var provider = new SerialProvider();
        provider.Connect(host);
        provider.Allow(host, DeviceOrigin);
        using var page = new FuzzDevicePage(sessions, new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = provider } });
        var serial = page.Frame.DefaultView!.Navigator.Serial;
        var port = GetPort();
        var write = Task.CompletedTask;
        var readers = new Dictionary<PlatformReadableStream, FuzzStreamController>();
        while (page.ReadOperation(ref data, out var operation, out var argument))
        {
            switch (operation)
            {
                case DeviceOpen:
                    page.Add(port.Open(new SerialOptions { BaudRate = argument, BufferSize = (uint)(argument % 32), DataBits = (byte)(6 + (argument % 3)) }));
                    break;

                case DeviceClose:
                    page.Add(port.Close());
                    break;

                case DeviceForget:
                    page.Add(port.Forget());
                    break;

                case DeviceRevoke:
                    provider.Revoke(host, DeviceOrigin);
                    break;

                case DeviceGrant when !page.IsFrameRemoved:
                    if (!provider.Ports.Contains(host))
                    {
                        provider.Connect(host);
                    }

                    provider.Allow(host, DeviceOrigin);
                    port = GetPort();
                    if (!port.IsOpen)
                    {
                        page.CheckCanOpen(() => port.Open(new SerialOptions { BaudRate = 9600 }));
                    }

                    break;

                case DeviceConnect:
                    if (!provider.Ports.Contains(host))
                    {
                        provider.Connect(host);
                    }

                    break;

                case DeviceDisconnect:
                    provider.Disconnect(host);
                    break;

                // The stream of the scripts writes one chunk at a time
                case DeviceWrite when write.IsCompleted && port.Writable is PlatformWritableStream writable:
                    write = writable.Write(new byte[argument % 9]);
                    page.Add(write);
                    break;

                case DeviceRead when port.Readable is PlatformReadableStream readable:
                    if (!readers.TryGetValue(readable, out var reader))
                    {
                        reader = new FuzzStreamController(readable, host, isLocked: (argument & 1) != 0);
                        readers.Add(readable, reader);
                        readable.Attach(reader);
                    }

                    reader.Read();
                    break;

                case DeviceOther:
                    page.Add((argument % 3) switch
                    {
                        0 => port.GetSignals(),
                        1 => port.SetSignals(new SerialOutputSignals { Break = true }),
                        _ => port.Readable is PlatformReadableStream stream && readers.TryGetValue(stream, out var streamReader) ? streamReader.Cancel() : Task.CompletedTask,
                    });
                    break;
            }

            page.CheckState(port.IsOpen);
        }

        page.End();
        foreach (var reader in readers.Values)
        {
            reader.CheckChunks();
        }

        SerialPort GetPort()
        {
            page.Settle();
            var ports = serial.GetPorts();
            page.Settle();
            return ports.Result.Single();
        }
    }

    /// <summary>
    /// Runs a sequence of operations on the <c>BluetoothRemoteGATTServer</c> of a device, in a page and in its frame, and checks
    /// the properties of the connection, which the windows share: the device is connected while a window is connected to it,
    /// each connection that the device gives ends, and the operations of the page end once the device answered.
    /// </summary>
    [FuzzTarget("webplatform-gatt-server", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetDeviceSeeds))]
    public static void GattServerTarget(ReadOnlySpan<byte> data)
    {
        var sessions = new FuzzHostSessions();
        var host = new FuzzBluetoothDevice(sessions);
        var characteristic = new FuzzBluetoothCharacteristic(sessions);
        host.AddService(new BluetoothHostService(BluetoothUuid.GetService("heart_rate"))).AddCharacteristic(characteristic);
        var provider = new BluetoothProvider();
        provider.AddDevice(host);
        provider.Allow(host, DeviceOrigin, services: null);
        using var page = new FuzzDevicePage(sessions, new BrowsingContextOptions { Bluetooth = new BluetoothOptions { Provider = provider } });
        BluetoothDevice[] devices = [GetDevice(page.Frame), GetDevice(page.Document)];
        var services = new Task<BluetoothRemoteGattService>?[2];
        var characteristics = new Task<BluetoothRemoteGattCharacteristic>?[2];
        while (page.ReadOperation(ref data, out var operation, out var argument))
        {
            // The frame goes away: its operations never end, unlike the ones of the page
            var index = page.IsFrameRemoved ? 1 : argument & 1;
            var gatt = devices[index].Gatt!;
            switch (operation)
            {
                case DeviceOpen:
                    page.Add(gatt.Connect());
                    break;

                case DeviceClose:
                    gatt.Disconnect();
                    break;

                case DeviceForget:
                    page.Add(devices[index].Forget());
                    break;

                case DeviceRevoke:
                    provider.Revoke(host, DeviceOrigin);
                    break;

                case DeviceGrant:
                    if (!provider.Devices.Contains(host))
                    {
                        provider.AddDevice(host);
                    }

                    provider.Allow(host, DeviceOrigin, services: null);
                    page.Settle();
                    devices[index] = GetDevice(index == 0 ? page.Frame : page.Document);
                    break;

                case DeviceConnect:
                    if (!provider.Devices.Contains(host))
                    {
                        provider.AddDevice(host);
                    }

                    break;

                case DeviceDisconnect:
                    if ((argument & 2) != 0)
                    {
                        provider.RemoveDevice(host);
                    }

                    host.LoseConnection();

                    break;

                case DeviceWrite:
                    if (characteristics[index] is { IsCompletedSuccessfully: true } writable)
                    {
                        page.Add((argument & 4) != 0 ? writable.Result.StartNotifications() : writable.Result.WriteValueWithResponse(new byte[argument % 9]));
                    }
                    else if (services[index] is { IsCompletedSuccessfully: true } service)
                    {
                        page.Add(characteristics[index] = service.Result.GetCharacteristic("heart_rate_measurement"));
                    }
                    else
                    {
                        page.Add(services[index] = gatt.GetPrimaryService("heart_rate"));
                    }

                    break;

                case DeviceRead:
                    if (characteristics[index] is { IsCompletedSuccessfully: true } readable)
                    {
                        page.Add(readable.Result.ReadValue());
                    }

                    break;

                case DeviceOther:
                    // The attributes of a previous connection are not used anymore
                    characteristic.NotifyValueChanged(new byte[argument % 9]);
                    services[index] = null;
                    characteristics[index] = null;
                    break;
            }

            if (operation is DeviceRunTasks)
            {
                FuzzAssert.True(host.IsConnected || !devices.Any(device => device.Gatt!.Connected), "A window is connected to a device that is not connected");
            }

            if (page.IsFrameRemoved)
            {
                FuzzAssert.False(devices[0].Gatt!.Connected, "The window of a removed frame is connected to the device");
            }
        }

        page.End();
        FuzzAssert.False(host.IsConnected, "The device is connected, but the pages are destroyed");

        BluetoothDevice GetDevice(Document document)
        {
            var result = document.DefaultView!.Navigator.Bluetooth.GetDevices();
            page.Settle();
            return result.Result.Single();
        }
    }

    // The same operations for the three APIs: [operation, argument, answer of the device]
    private static IEnumerable<(string Name, byte[] Data)> GetDeviceSeeds()
    {
        (string Name, byte[] Data)[] seeds =
        [
            ("open-write-read-close", [DeviceOpen, 8, 0, DeviceRunTasks, 0, 0, DeviceWrite, 8, 0, DeviceRunTasks, 0, 0, DeviceWrite, 8, 0, DeviceRunTasks, 0, 0, DeviceRead, 8, 0, DeviceRunTasks, 0, 0, DeviceRead, 8, 1, DeviceOther, 0, 0, DeviceRunTasks, 0, 0, DeviceClose, 0, 0, DeviceRunTasks, 0, 0]),
            ("frame-removed-during-the-opening", [DeviceOpen, 8, AnswerLate, DeviceRunTasks, 0, 0, DeviceRemoveFrame, 0, 0, DeviceCompleteLate, 0, 0, DeviceRunTasks, 0, 0]),
            ("frame-removed-before-the-task", [DeviceOpen, 8, 0, DeviceRemoveFrame, 0, 0, DeviceRunTasks, 0, 0]),
            ("open-in-a-removed-frame", [DeviceRemoveFrame, 0, 0, DeviceOpen, 8, 0, DeviceRunTasks, 0, 0]),
            ("page-destroyed-during-the-opening", [DeviceOpen, 8, AnswerLate]),
            ("allowed-again-after-forget", [DeviceOpen, 8, 0, DeviceRunTasks, 0, 0, DeviceForget, 0, 0, DeviceRunTasks, 0, 0, DeviceGrant, 0, 0, DeviceRunTasks, 0, 0]),
            ("allowed-again-during-forget", [DeviceOpen, 8, 0, DeviceRunTasks, 0, 0, DeviceForget, 0, AnswerLate, DeviceGrant, 0, 0]),
            ("forget-during-the-opening", [DeviceOpen, 8, AnswerLate, DeviceForget, 0, 0, DeviceRunTasks, 0, 0, DeviceCompleteLate, 0, 0]),
            ("revoke-and-disconnect", [DeviceOpen, 8, 0, DeviceRunTasks, 0, 0, DeviceWrite, 8, AnswerStalled, DeviceRevoke, 0, 0, DeviceRunTasks, 0, 0, DeviceGrant, 0, 0, DeviceDisconnect, 0, 0, DeviceRunTasks, 0, 0, DeviceConnect, 0, 0, DeviceOpen, 8, AnswerError]),
            ("read-canceled", [DeviceOpen, 8, 0, DeviceRunTasks, 0, 0, DeviceRead, 8, AnswerLate, DeviceOther, 2, 0, DeviceRunTasks, 0, 0, DeviceRead, 8, 3, DeviceCompleteLate, 0, 0, DeviceRunTasks, 0, 0]),
            ("two-windows", [DeviceOpen, 0, AnswerLate, DeviceOpen, 1, 0, DeviceClose, 0, 0, DeviceCompleteLate, 0, 0, DeviceRunTasks, 0, 0, DeviceDisconnect, 0, 0, DeviceOpen, 1, 0, DeviceRunTasks, 0, 0]),
        ];
        foreach (var seed in seeds)
        {
            yield return seed;
        }
    }

    /// <summary>The answers of a device to the operations of the pages, and the sessions that it gives to them.</summary>
    private sealed class FuzzHostSessions
    {
        private readonly List<Action> _late = [];
        private readonly HashSet<object> _openSessions = [];

        /// <summary>Gets or sets the answer to the next operations of the host.</summary>
        public byte NextAnswer { get; set; }

        /// <summary>Gets the number of calls of the methods of the host that open a session.</summary>
        public int OpenCalls { get; private set; }

        /// <summary>Gets the number of operations that have no answer until they are canceled.</summary>
        public int StalledOperations { get; private set; }

        public bool HasPendingOperations => StalledOperations > 0 || _late.Count > 0;

        public int OpenSessions => _openSessions.Count;

        public Task<T> Open<T>(Func<T> createSession, CancellationToken cancellationToken)
            where T : class
        {
            OpenCalls++;
            return Answer(
                NextAnswer,
                () =>
                {
                    var session = createSession();
                    _openSessions.Add(session);
                    return session;
                },
                () => new InvalidOperationException("The device failed"),
                cancellationToken);
        }

        public Task<bool> Close(object session)
        {
            FuzzAssert.True(_openSessions.Remove(session), "A session is closed twice");
            return Answer(() => true, CancellationToken.None);
        }

        /// <summary>The device ends a session.</summary>
        public void Lose(object session) => _openSessions.Remove(session);

        public Task<T> Answer<T>(Func<T> result, CancellationToken cancellationToken) => Answer(NextAnswer, result, static () => new InvalidOperationException("The device failed"), cancellationToken);

        public Task<T> Answer<T>(byte answer, Func<T> result, Func<Exception> error, CancellationToken cancellationToken)
        {
            var pending = new TaskCompletionSource<T>();
            switch (answer % 16)
            {
                // The device completes the operation later, also when it was canceled
                case AnswerLate:
                case AnswerStalled when !cancellationToken.CanBeCanceled:
                    _late.Add(() => pending.TrySetResult(result()));
                    return pending.Task;

                case AnswerStalled:
                    StalledOperations++;
                    cancellationToken.Register(() =>
                    {
                        StalledOperations--;
                        pending.TrySetCanceled(cancellationToken);
                    });
                    return pending.Task;

                case >= AnswerError:
                    return Task.FromException<T>(error());

                default:
                    return Task.FromResult(result());
            }
        }

        public void CompleteLate()
        {
            var late = _late.ToArray();
            _late.Clear();
            foreach (var complete in late)
            {
                complete();
            }
        }
    }

    /// <summary>A page with a frame that uses a device.</summary>
    private sealed class FuzzDevicePage : IDisposable
    {
        private readonly FuzzHostSessions _sessions;
        private readonly BrowsingContext _context;
        private readonly List<Task> _tasks = [];
        private int _openCallsOfTheFrame;
        private bool _tasksRan;

        public FuzzDevicePage(FuzzHostSessions sessions, BrowsingContextOptions options)
        {
            _sessions = sessions;
            _context = new BrowsingContext(options);
            Document = _context.Navigate(DeviceOrigin + "/", _ => "<!DOCTYPE html><iframe srcdoc='frame'></iframe>");
            _context.EventLoop.RunUntilIdle();
            Frame = ((HtmlIFrameElement)Document.QuerySelector("iframe")!).ContentDocument!;
        }

        public Document Document { get; }

        public Document Frame { get; }

        public bool IsFrameRemoved { get; private set; }

        public void Dispose() => _context.Dispose();

        /// <summary>Reads an operation, and runs it when it is one of the operations of the page.</summary>
        public bool ReadOperation(ref ReadOnlySpan<byte> data, out byte operation, out byte argument)
        {
            operation = 0;
            argument = 0;
            if (data.IsEmpty)
                return false;

            operation = (byte)(FuzzReader.ReadByte(ref data) % DeviceOperationCount);
            argument = data.IsEmpty ? (byte)0 : FuzzReader.ReadByte(ref data);
            _sessions.NextAnswer = data.IsEmpty ? (byte)0 : FuzzReader.ReadByte(ref data);
            _tasksRan = false;
            switch (operation)
            {
                case DeviceRunTasks:
                    _context.EventLoop.RunUntilIdle();
                    _tasksRan = true;
                    break;

                case DeviceCompleteLate:
                    _sessions.CompleteLate();
                    break;

                case DeviceRemoveFrame when !IsFrameRemoved:
                    CheckTasks(areCompleted: false);
                    _tasks.Clear();
                    Document.QuerySelector("iframe")!.Remove();
                    IsFrameRemoved = true;
                    _openCallsOfTheFrame = _sessions.OpenCalls;
                    break;
            }

            return true;
        }

        public void Add(Task task) => _tasks.Add(task);

        /// <summary>The device answers the operations that it did not complete, and the tasks of the page run.</summary>
        public void Settle()
        {
            _context.EventLoop.RunUntilIdle();
            _sessions.CompleteLate();
            _context.EventLoop.RunUntilIdle();
        }

        /// <summary>A device that the page is allowed to use, and that is not used, can be opened.</summary>
        public void CheckCanOpen(Func<Task> open)
        {
            // An operation without answer keeps the previous session
            if (_sessions.HasPendingOperations)
                return;

            var calls = _sessions.OpenCalls;
            var task = open();
            FuzzAssert.Equal(calls + 1, _sessions.OpenCalls, "A device that is allowed again cannot be opened");
            Add(task);
            Settle();
        }

        /// <summary>Checks the state of the device of the frame.</summary>
        public void CheckState(bool isOpened)
        {
            if (IsFrameRemoved)
            {
                FuzzAssert.False(isOpened, "The device of a removed frame is open");
                FuzzAssert.Equal(0, _sessions.OpenSessions, "A session of a removed frame is not closed");
                FuzzAssert.Equal(_openCallsOfTheFrame, _sessions.OpenCalls, "A removed frame opened a device");
            }
            else if (_tasksRan)
            {
                // A device that is closing keeps its session until the device answers
                FuzzAssert.True(_sessions.OpenSessions == (isOpened ? 1 : 0) || (!isOpened && _sessions.HasPendingOperations), "The sessions are not the one of the open device");
            }
        }

        /// <summary>Destroys the page, then the device answers the operations that it did not complete.</summary>
        public void End()
        {
            _context.EventLoop.RunUntilIdle();
            CheckTasks(areCompleted: !IsFrameRemoved && !_sessions.HasPendingOperations);
            _context.Dispose();
            _sessions.CompleteLate();
            FuzzAssert.Equal(0, _sessions.OpenSessions, "A session is not closed at the end of the page");
        }

        private void CheckTasks(bool areCompleted)
        {
            foreach (var task in _tasks)
            {
                FuzzAssert.True(task.IsCompleted || !areCompleted, "An operation did not end although the device answered");
                if (task.IsFaulted)
                {
                    var exception = task.Exception.InnerException;
                    FuzzAssert.True(exception is TypeErrorException || (exception is DomException domException && DeviceErrorNames.Contains(domException.Name)), $"An operation failed with an unexpected error: {exception}");
                }
            }
        }
    }

    private sealed class FuzzHidSessionDevice(FuzzHostSessions sessions) : HidHostDevice(0x1234, 0x5678, "Fuzz", ReportDescriptorBytes)
    {
        // The input and output report 1 (8 bytes), and the feature report 2 (4 bytes)
        private static readonly byte[] ReportDescriptorBytes =
        [
            0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x01, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x08,
            0x09, 0x02, 0x81, 0x02, 0x09, 0x03, 0x91, 0x02, 0x85, 0x02, 0x95, 0x04, 0x09, 0x04, 0xB1, 0x02, 0xC0,
        ];

        public FuzzHidSession? LastSession { get; private set; }

        public override Task<HidDeviceSession> OpenAsync(CancellationToken cancellationToken) => sessions.Open<HidDeviceSession>(() => LastSession = new FuzzHidSession(sessions), cancellationToken);
    }

    private sealed class FuzzHidSession(FuzzHostSessions sessions) : HidDeviceSession
    {
        public void ReceiveInputReport(byte argument) => OnInputReport((byte)(argument % 3), new byte[argument % 9]);

        public override Task SendReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => sessions.Answer(() => true, cancellationToken);

        public override Task SendFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => sessions.Answer(() => true, cancellationToken);

        public override Task<ReadOnlyMemory<byte>> ReceiveFeatureReportAsync(byte reportId, CancellationToken cancellationToken) => sessions.Answer<ReadOnlyMemory<byte>>(() => new byte[] { reportId, 1, 2 }, cancellationToken);

        public override Task CloseAsync() => sessions.Close(this);
    }

    private sealed class FuzzSerialPort(FuzzHostSessions sessions) : SerialHostPort
    {
        private byte _nextByte;

        /// <summary>Gets the bytes of the reads that were not canceled, in order.</summary>
        public List<byte[]> Reads { get; } = [];

        public override Task<SerialConnection> OpenAsync(SerialConnectionOptions options, CancellationToken cancellationToken) => sessions.Open<SerialConnection>(() => new Connection(this, sessions), cancellationToken);

        private sealed class Connection(FuzzSerialPort port, FuzzHostSessions sessions) : SerialConnection
        {
            public override Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
            {
                var count = Math.Min(1 + (sessions.NextAnswer / 16), buffer.Length);
                return sessions.Answer(
                    () =>
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            // The device writes in the buffer of a canceled read
                            buffer.Span.Fill(0xEE);
                            return count;
                        }

                        for (var i = 0; i < count; i++)
                        {
                            buffer.Span[i] = port._nextByte;
                            port._nextByte = (byte)((port._nextByte + 1) % 0xEE);
                        }

                        port.Reads.Add(buffer.Span[..count].ToArray());
                        return count;
                    },
                    cancellationToken);
            }

            public override Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => sessions.Answer(() => true, cancellationToken);

            public override Task DiscardReceiveBuffersAsync() => sessions.Answer(() => true, CancellationToken.None);

            public override Task SetSignalsAsync(SerialOutputSignals signals, CancellationToken cancellationToken) => sessions.Answer(() => true, cancellationToken);

            public override Task CloseAsync() => sessions.Close(this);
        }
    }

    // The stream of the scripts: one read at a time, and the chunks that it gets
    private sealed class FuzzStreamController(PlatformReadableStream stream, FuzzSerialPort port, bool isLocked) : IPlatformStreamController
    {
        private readonly List<(ReadOnlyMemory<byte> Chunk, byte[] Copy)> _chunks = [];
        private Task _pull = Task.CompletedTask;
        private int _nextRead;
        private bool _isClosed;

        public void Read()
        {
            if (!_isClosed && _pull.IsCompleted)
            {
                _pull = stream.Pull();
            }
        }

        /// <summary>The page cancels the stream with its reader.</summary>
        public Task Cancel()
        {
            if (_isClosed)
                return Task.CompletedTask;

            _isClosed = true;
            return stream.Cancel(null);
        }

        public void Enqueue(object chunk)
        {
            FuzzAssert.False(_isClosed, "A chunk is enqueued in a closed stream");
            var bytes = ((JsBufferSource)chunk).Bytes.ToArray();
            while (_nextRead < port.Reads.Count && !port.Reads[_nextRead].AsSpan().SequenceEqual(bytes))
            {
                _nextRead++;
            }

            FuzzAssert.True(_nextRead < port.Reads.Count, "A chunk is not a read of the device");
            _nextRead++;
            _chunks.Add((((JsBufferSource)chunk).Bytes, bytes));
        }

        public void Close() => _isClosed = true;

        public void Error(Exception error) => _isClosed = true;

        public Task CancelOrAbort(object? reason) => isLocked ? Task.FromException(new TypeErrorException("The stream is locked")) : Cancel();

        public void CheckChunks()
        {
            foreach (var (chunk, copy) in _chunks)
            {
                FuzzAssert.True(chunk.Span.SequenceEqual(copy), "The device changed the bytes of a chunk");
            }
        }
    }

    private sealed class FuzzBluetoothDevice(FuzzHostSessions sessions) : BluetoothHostDevice("00:00:00:00:00:01", "Fuzz")
    {
        private object? _connection;

        protected override Task ConnectAsync(CancellationToken cancellationToken) => sessions.Open(() => _connection = new object(), cancellationToken);

        protected override void OnLastClientDisconnected()
        {
            var connection = _connection;
            FuzzAssert.True(connection is not null, "The connection ends twice");
            _connection = null;
            base.OnLastClientDisconnected();
            _ = sessions.Close(connection!);
        }

        public void LoseConnection()
        {
            if (_connection is { } connection)
            {
                _connection = null;
                sessions.Lose(connection);
            }

            Disconnect();
        }
    }

    private sealed class FuzzBluetoothCharacteristic(FuzzHostSessions sessions)
        : BluetoothHostCharacteristic(BluetoothUuid.GetCharacteristic("heart_rate_measurement"), BluetoothCharacteristicPropertyFlags.Read | BluetoothCharacteristicPropertyFlags.Write | BluetoothCharacteristicPropertyFlags.Notify)
    {
        protected internal override Task<ReadOnlyMemory<byte>> ReadValueAsync(CancellationToken cancellationToken) => sessions.Answer<ReadOnlyMemory<byte>>(() => new byte[] { 1, 2 }, cancellationToken);

        protected internal override Task WriteValueAsync(ReadOnlyMemory<byte> value, BluetoothWriteType writeType, CancellationToken cancellationToken) => sessions.Answer(() => true, cancellationToken);
    }
}
