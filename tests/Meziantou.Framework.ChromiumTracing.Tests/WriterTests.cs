using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.ChromiumTracing.Tests;

public sealed partial class WriterTests
{
    [Fact]
    public async Task WriteEvents()
    {
        await using var writer = ChromiumTracingWriter.Create(Stream.Null);

        var eventTypes = typeof(ChromiumTracingWriter).Assembly.GetTypes().Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(ChromiumTracingEvent)));
        foreach (var eventType in eventTypes)
        {
            var instance = Activator.CreateInstance(eventType) as ChromiumTracingEvent;
            Assert.NotNull(instance);
            await writer.WriteEventAsync(instance);
        }

        await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadName(1, 2, "name"));
        await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadSortIndex(1, 2, 3));

        // Custom writes
        await writer.WriteEventAsync(new ChromiumTracingInstantEvent
        {
            Name = "Sample",
            Category = "category",
            Timestamp = DateTimeOffset.UtcNow,
            Scope = ChromiumTracingInstantEventScope.Thread,
            ProcessId = 1,
            ThreadId = 2,
            ColorName = "yellow",
            Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["step"] = "sample" },
        });

        // Custom writes
        await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
        {
            Name = "sample",
            Category = "category",
            Timestamp = DateTimeOffset.UtcNow,
            Duration = TimeSpan.FromSeconds(1),
            ProcessId = 1,
            ThreadId = 2,
        });
    }

    // The examples write to the same file, so they run one after the other, and not beside ReadmeExample_BasicExample,
    // which writes trace.json too
    [Fact(DisableParallelization = true)]
    public async Task DocumentationExamples()
    {
        {
            #region ChromiumTracingWriter_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
            {
                Name = "My Operation",
                Category = "category1",
                Timestamp = DateTimeOffset.UtcNow,
                Duration = TimeSpan.FromMilliseconds(150),
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        }

        Assert.Equal(["X"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingAsyncBeginEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingAsyncBeginEvent
            {
                Name = "Async Task",
                Category = "async",
                Timestamp = DateTimeOffset.UtcNow,
                Id = 123,
                ProcessId = Environment.ProcessId,
            });

            // The end event has the same Id as the begin event
            await writer.WriteEventAsync(new ChromiumTracingAsyncEndEvent
            {
                Name = "Async Task",
                Category = "async",
                Timestamp = DateTimeOffset.UtcNow,
                Id = 123,
                ProcessId = Environment.ProcessId,
            });
            #endregion
        }

        Assert.Equal(["b", "e"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingCompleteEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            var startTime = DateTimeOffset.UtcNow;
            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
            {
                Name = "Processing",
                Category = "work",
                Timestamp = startTime,
                Duration = TimeSpan.FromMilliseconds(200),
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        }

        Assert.Equal(["X"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingCounterEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingCounterEvent
            {
                Name = "Memory Usage",
                Category = "system",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["bytes"] = 1024 * 1024 * 500,
                },
            });
            #endregion
        }

        Assert.Equal(["C"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingDurationBeginEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingDurationBeginEvent
            {
                Name = "Processing",
                Category = "compute",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });

            // The end event closes the last duration event that began on the same thread
            await writer.WriteEventAsync(new ChromiumTracingDurationEndEvent
            {
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        }

        Assert.Equal(["B", "E"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingFlowBeginEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingFlowBeginEvent
            {
                Id = 1, // The step and end events of the flow have the same Id, name and category
                Name = "Request Flow",
                Category = "network",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        }

        Assert.Equal(["s"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingInstantEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "Checkpoint",
                Category = "milestone",
                Timestamp = DateTimeOffset.UtcNow,
                Scope = ChromiumTracingInstantEventScope.Thread,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        }

        Assert.Equal(["i"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingMetadataEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessName(
                Environment.ProcessId,
                "My Application"));

            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadName(
                Environment.ProcessId,
                Environment.CurrentManagedThreadId,
                "Main Thread"));
            #endregion
        }

        Assert.Equal(["M", "M"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingObjectCreatedEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingObjectCreatedEvent
            {
                Name = "MyObject",
                Category = "objects",
                Timestamp = DateTimeOffset.UtcNow,
                Id = "obj-1",
                ProcessId = Environment.ProcessId,
            });
            #endregion
        }

        Assert.Equal(["N"], await ReadDocumentationTraceEventTypesAsync());

        {
            #region ChromiumTracingObjectSnapshotEvent_Example
            await using var writer = ChromiumTracingWriter.Create("trace.json");
            await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent
            {
                Name = "MyObject",
                Category = "objects",
                Timestamp = DateTimeOffset.UtcNow,
                Id = "obj-1",
                ProcessId = Environment.ProcessId,
                Snapshot = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["state"] = "active",
                },
            });
            #endregion
        }

        Assert.Equal(["O"], await ReadDocumentationTraceEventTypesAsync());
    }

    private static async Task<string?[]> ReadDocumentationTraceEventTypesAsync()
    {
        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllBytesAsync("trace.json", XunitCancellationToken));
            return document.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray();
        }
        finally
        {
            File.Delete("trace.json");
        }
    }

    [Fact]
    public async Task WriteEventsWithInt64Arguments()
    {
        await using var writer = ChromiumTracingWriter.Create(Stream.Null);

        await writer.WriteEventAsync(new ChromiumTracingInstantEvent
        {
            Name = "Sample",
            Timestamp = DateTimeOffset.UtcNow,
            Arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = 123L,
            },
        });
    }

    [Fact]
    public async Task WriteEventsWithCustomSerializerContext()
    {
        await using var writer = ChromiumTracingWriter.Create(Stream.Null, CustomJsonContext.Default);

        await writer.WriteEventAsync(new ChromiumTracingInstantEvent
        {
            Name = "Sample",
            Timestamp = DateTimeOffset.UtcNow,
            Arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["payload"] = new CustomPayload(42),
            },
        });
    }

    [Fact]
    public async Task WriteEventAsyncThrowsWhenTheEventIsNull()
    {
        await using var writer = ChromiumTracingWriter.Create(Stream.Null);

        await Assert.ThrowsAsync<ArgumentNullException>(() => writer.WriteEventAsync(tracingEvent: null!));
    }

    [Fact]
    public async Task AFailedWriteKeepsTheDocumentValid()
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "before" });

            await Assert.ThrowsAsync<NotSupportedException>(() => writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "unserializable",
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = new UnserializableArgument() },
            }));

            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "after" });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(2, document.RootElement.GetArrayLength());
        Assert.Equal("before", document.RootElement[0].GetProperty("name").GetString());
        Assert.Equal("after", document.RootElement[1].GetProperty("name").GetString());
    }

    [Fact]
    public async Task AFailedFirstWriteKeepsTheDocumentValid()
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "unserializable",
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = new UnserializableArgument() },
            }));
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(0, document.RootElement.GetArrayLength());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACancellationDuringTheWriteOfAnEventKeepsTheDocumentValid(bool firstEvent)
    {
        using var stream = new HookedStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            if (!firstEvent)
            {
                await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "a" });
            }

            // The token is canceled by the first write of the event: the event is already being written, so it is written whole
            using var cts = new CancellationTokenSource();
            stream.OnWrite = cts.Cancel;
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "b" }, cts.Token);
            stream.OnWrite = null;

            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "c" });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        string[] expected = firstEvent ? ["b", "c"] : ["a", "b", "c"];
        Assert.Equal(expected, document.RootElement.EnumerateArray().Select(element => element.GetProperty("name").GetString()).ToArray());
    }

    [Fact]
    public async Task ACanceledWriteThatWaitsForAnotherOneIsNotWritten()
    {
        using var stream = new HookedStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            stream.PendingWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "a" }, XunitCancellationToken);

            using var cts = new CancellationTokenSource();
            var canceled = writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "b" }, cts.Token);
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);

            stream.PendingWrite.SetResult();
            stream.PendingWrite = null;
            await pending;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "c" }, cts.Token));
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "d" }, XunitCancellationToken);
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["a", "d"], document.RootElement.EnumerateArray().Select(element => element.GetProperty("name").GetString()).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task AWriteThatTheStreamRejectsKeepsTheDocumentValid(int failingEvent)
    {
        using var stream = new HookedStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            for (var i = 0; i < 3; i++)
            {
                var tracingEvent = new ChromiumTracingInstantEvent { Name = "event", ThreadId = i };
                if (i == failingEvent)
                {
                    stream.OnWrite = () => throw new IOException("The stream cannot be written to");
                    await Assert.ThrowsAsync<IOException>(() => writer.WriteEventAsync(tracingEvent));
                    stream.OnWrite = null;
                }
                else
                {
                    await writer.WriteEventAsync(tracingEvent);
                }
            }
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(Enumerable.Range(0, 3).Where(i => i != failingEvent), document.RootElement.EnumerateArray().Select(element => element.GetProperty("tid").GetInt32()));
    }

    [Fact]
    public async Task AnEventIsWrittenWithASingleCallToTheStream()
    {
        using var stream = new HookedStream();
        await using var writer = ChromiumTracingWriter.Create(stream, streamOwned: false);

        var writes = new List<string>();
        stream.OnBuffer = buffer => writes.Add(Encoding.UTF8.GetString(buffer.Span));
        await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "a" });
        await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "b" });

        Assert.Equal(["[\n{\"ph\":\"i\",\"name\":\"a\",\"ts\":0}", ",\n{\"ph\":\"i\",\"name\":\"b\",\"ts\":0}"], writes);
    }

    [Theory]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    [InlineData(double.NegativeInfinity, "-Infinity")]
    public async Task NonFiniteNumbersAreWrittenAsStrings(double value, string expected)
    {
        foreach (var context in new JsonSerializerContext?[] { null, CustomJsonContext.Default })
        {
            using var stream = new MemoryStream();
            await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false, context))
            {
                await writer.WriteEventAsync(new ChromiumTracingCounterEvent
                {
                    Name = "c",
                    Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["double"] = value, ["float"] = (float)value, ["finite"] = 1.5 },
                });
            }

            using var document = JsonDocument.Parse(stream.ToArray());
            var arguments = document.RootElement[0].GetProperty("args");
            Assert.Equal(expected, arguments.GetProperty("double").GetString());
            Assert.Equal(expected, arguments.GetProperty("float").GetString());
            Assert.Equal(1.5, arguments.GetProperty("finite").GetDouble());
        }
    }

    [Fact]
    public async Task NonFiniteNumbersOfACustomTypeAreWrittenAsStrings()
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false, CustomJsonContext.Default))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "c",
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["payload"] = new CustomRatio(double.NaN) },
            });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal("NaN", document.RootElement[0].GetProperty("args").GetProperty("payload").GetProperty("Value").GetString());
    }

    public static TheoryData<object> SupportedArgumentValues() => new()
    {
        "text",
        (bool)true,
        (byte)1,
        (sbyte)1,
        (char)'c',
        (short)1,
        (ushort)1,
        (int)1,
        (uint)1,
        (long)1,
        (ulong)1,
        (float)1.5f,
        (double)1.5,
        (decimal)1.5m,
        Guid.Empty,
        new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc),
        new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero),
        TimeSpan.FromSeconds(1),
        new Uri("https://example.com"),
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["nested"] = 1 },
    };

    [Theory]
    [MemberData(nameof(SupportedArgumentValues))]
    public async Task ArgumentValuesOfCommonTypesCanBeSerialized(object value)
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "Sample",
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value },
            });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(1, document.RootElement.GetArrayLength());
        Assert.True(document.RootElement[0].GetProperty("args").TryGetProperty("value", out _));
    }

    [Fact]
    public async Task ConcurrentWritesProduceAValidDocument()
    {
        const int EventCount = 500;

        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, EventCount), async (index, cancellationToken) =>
            {
                await writer.WriteEventAsync(new ChromiumTracingInstantEvent
                {
                    Name = "event",
                    Category = "category",
                    ProcessId = 1,
                    ThreadId = index,
                }, cancellationToken);
            });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(EventCount, document.RootElement.GetArrayLength());

        var threadIds = document.RootElement.EnumerateArray().Select(element => element.GetProperty("tid").GetInt32()).ToList();
        Assert.Equal(Enumerable.Range(0, EventCount), threadIds.Order());
    }

    [Fact]
    public async Task ConcurrentWritesToAnAsynchronousStreamProduceCompleteEvents()
    {
        const int EventCount = 300;

        // Some events are large enough not to fit in the reused serialization buffer
        static string GetPayload(int index) => new('x', index % 10 == 0 ? 70_000 + index : index * 7);

        using var stream = new YieldingStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, EventCount), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (index, cancellationToken) =>
            {
                await writer.WriteEventAsync(new ChromiumTracingInstantEvent
                {
                    Name = "event" + index.ToString(CultureInfo.InvariantCulture),
                    ProcessId = 1,
                    ThreadId = index,
                    Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["payload"] = GetPayload(index) },
                }, cancellationToken);
            });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(EventCount, document.RootElement.GetArrayLength());

        var seen = new HashSet<int>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var index = element.GetProperty("tid").GetInt32();
            Assert.True(seen.Add(index));
            Assert.Equal("event" + index.ToString(CultureInfo.InvariantCulture), element.GetProperty("name").GetString());
            Assert.Equal(GetPayload(index), element.GetProperty("args").GetProperty("payload").GetString());
        }

        Assert.HasCount(EventCount, seen);
    }

    [Fact]
    public async Task DisposingTwiceDoesNotWriteTheClosingBracketTwice()
    {
        using var stream = new MemoryStream();
        var writer = ChromiumTracingWriter.Create(stream, streamOwned: false);
        await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "sample" });

        await writer.DisposeAsync();
        await writer.DisposeAsync();

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(1, document.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task WritingAfterDisposeThrows()
    {
        using var stream = new MemoryStream();
        var writer = ChromiumTracingWriter.Create(stream, streamOwned: false);
        await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "sample" });
        await writer.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "after" }));

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(1, document.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task TheOwnedStreamIsDisposedWhenTheClosingBracketCannotBeWritten()
    {
        using var stream = new FailingStream();

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await using var writer = ChromiumTracingWriter.Create(stream, streamOwned: true);
        });

        Assert.True(stream.Disposed);
    }

    // Completes every write asynchronously and only reads the buffer after yielding, so a buffer
    // reused while the write is still pending would be caught.
    private sealed class YieldingStream : Stream
    {
        private readonly MemoryStream _inner = new();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public byte[] ToArray() => _inner.ToArray();

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            _inner.Write(buffer.Span);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    // Runs a callback before each write, which can throw or cancel a token. As a file or a network stream does, it observes
    // the token it is given both before and after it writes the buffer.
    private sealed class HookedStream : Stream
    {
        private readonly MemoryStream _inner = new();

        public Action? OnWrite { get; set; }

        public Action<ReadOnlyMemory<byte>>? OnBuffer { get; set; }

        public TaskCompletionSource? PendingWrite { get; set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public byte[] ToArray() => _inner.ToArray();

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OnWrite?.Invoke();
            OnBuffer?.Invoke(buffer);
            if (PendingWrite is not null)
            {
                await PendingWrite.Task;
            }

            _inner.Write(buffer.Span);
            cancellationToken.ThrowIfCancellationRequested();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class FailingStream : Stream
    {
        public bool Disposed { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("The stream cannot be written to");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("The stream cannot be written to");

        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return base.DisposeAsync();
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task CreateFromAStreamTakesOwnershipOfIt()
    {
        var stream = new MemoryStream();

        await using (var writer = ChromiumTracingWriter.Create(stream))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "sample" });
        }

        Assert.False(stream.CanWrite);
    }

    [Fact]
    public async Task TheConstructorDoesNotTakeOwnershipOfTheStream()
    {
        using var stream = new MemoryStream();

        await using (var writer = new ChromiumTracingWriter(stream))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "sample" });
        }

        Assert.True(stream.CanWrite);
    }

    [Fact]
    public async Task CreateGzipFromAStreamDoesNotTakeOwnershipOfIt()
    {
        using var stream = new MemoryStream();

        await using (var writer = ChromiumTracingWriter.CreateGzip(stream))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "sample" });
        }

        Assert.True(stream.CanWrite);
    }

    [Fact]
    public async Task TheTimestampDoesNotDependOnTheOffset()
    {
        var utc = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "utc", Timestamp = utc, ThreadTimestamp = utc });
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "positive", Timestamp = utc.ToOffset(TimeSpan.FromHours(2)), ThreadTimestamp = utc.ToOffset(TimeSpan.FromHours(2)) });
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "negative", Timestamp = utc.ToOffset(TimeSpan.FromHours(-5)), ThreadTimestamp = utc.ToOffset(TimeSpan.FromHours(-5)) });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        var timestamps = document.RootElement.EnumerateArray().Select(element => element.GetProperty("ts").GetInt64()).ToList();
        var threadTimestamps = document.RootElement.EnumerateArray().Select(element => element.GetProperty("tts").GetInt64()).ToList();

        Assert.Equal(utc.ToUnixTimeMilliseconds() * 1000, timestamps[0]);
        Assert.Equal(new[] { timestamps[0], timestamps[0], timestamps[0] }, timestamps);
        Assert.Equal(new[] { timestamps[0], timestamps[0], timestamps[0] }, threadTimestamps);
    }

    [Fact]
    public async Task TheViewersCanReadTheTimestampsExactly()
    {
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            for (var i = 0; i < 10; i++)
            {
                await writer.WriteEventAsync(new ChromiumTracingCompleteEvent { Name = "e", Timestamp = start.AddMicroseconds(i), ThreadTimestamp = start.AddMicroseconds(i), Duration = TimeSpan.FromMicroseconds(1) });
            }
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        foreach (var propertyName in new[] { "ts", "tts" })
        {
            // Chromium reads the numbers as doubles, Perfetto converts them to nanoseconds in a 64-bit integer
            var values = document.RootElement.EnumerateArray().Select(element => element.GetProperty(propertyName)).ToList();
            Assert.Equal(1796083200000000L, values[0].GetInt64());
            Assert.Equal(Enumerable.Range(0, 10).Select(i => (double)i), values.Select(value => value.GetDouble() - values[0].GetDouble()));
            Assert.All(values, value => Assert.True(value.GetInt64() <= long.MaxValue / 1000));
        }
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00+00:00", 0L)] // The default value: an event without a timestamp
    [InlineData("0001-01-01T00:00:00.0000019+00:00", 1L)] // An elapsed time
    [InlineData("0001-01-02T00:00:00+00:00", 86_400_000_000L)]
    [InlineData("0286-06-05T23:47:34.7409929+00:00", 9_007_199_254_740_992L)] // The last elapsed time, 2^53 microseconds
    [InlineData("0286-06-05T23:47:34.7409930+00:00", -53_128_397_545_259_007L)] // The first date
    [InlineData("1970-01-01T00:00:00+00:00", 0L)]
    [InlineData("1970-01-01T00:00:00.0000019+00:00", 1L)]
    [InlineData("1969-12-31T23:59:59.9999989+00:00", -2L)]
    public async Task TheTimestampsAreTheMicrosecondsSinceTheUnixEpochOrTheDefaultValue(string timestamp, long expected)
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Timestamp = DateTimeOffset.Parse(timestamp, CultureInfo.InvariantCulture), ThreadTimestamp = DateTimeOffset.Parse(timestamp, CultureInfo.InvariantCulture) });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(expected, document.RootElement[0].GetProperty("ts").GetInt64());
        Assert.Equal(expected, document.RootElement[0].GetProperty("tts").GetInt64());
    }

    [Fact]
    public void TheTimestampsRoundTrip()
    {
        var timestamp = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero).AddMicroseconds(1);
        var tracingEvent = new ChromiumTracingInstantEvent { Timestamp = timestamp, ThreadTimestamp = timestamp };

        var result = JsonSerializer.Deserialize<ChromiumTracingInstantEvent>(JsonSerializer.Serialize(tracingEvent));

        Assert.NotNull(result);
        Assert.Equal(timestamp, result.Timestamp);
        Assert.Equal(timestamp, result.ThreadTimestamp);
    }

    [Fact]
    public async Task TheIdOfTheEventsIsWritten()
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await writer.WriteEventAsync(new ChromiumTracingFlowBeginEvent { Id = 1 });
            await writer.WriteEventAsync(new ChromiumTracingFlowStepEvent { Id = 2 });
            await writer.WriteEventAsync(new ChromiumTracingFlowEndEvent { Id = 0 });
            await writer.WriteEventAsync(new ChromiumTracingContextBeginEvent { Id = "a" });
            await writer.WriteEventAsync(new ChromiumTracingContextEndEvent { Id = "b" });
            await writer.WriteEventAsync(new ChromiumTracingMemoryDumpProcessEvent { Id = "c" });
            await writer.WriteEventAsync(new ChromiumTracingMemoryDumpGlobalEvent { Id = "d" });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["1", "2", "0", "\"a\"", "\"b\"", "\"c\"", "\"d\""], document.RootElement.EnumerateArray().Select(element => element.GetProperty("id").GetRawText()).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSnapshotOfAnObjectIsWrittenInTheArguments(bool snapshotFirst)
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["other"] = 1 };
        var snapshot = new Dictionary<string, object?>(StringComparer.Ordinal) { ["state"] = "open" };
        var tracingEvent = snapshotFirst
            ? new ChromiumTracingObjectSnapshotEvent { Id = "a", Snapshot = snapshot, Arguments = arguments }
            : new ChromiumTracingObjectSnapshotEvent { Id = "a", Arguments = arguments, Snapshot = snapshot };

        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await writer.WriteEventAsync(tracingEvent);
            await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent { Id = "a", Snapshot = snapshot });
            await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent { Id = "a", Arguments = arguments });
            await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent { Id = "a" });
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal("""{"other":1,"snapshot":{"state":"open"}}""", document.RootElement[0].GetProperty("args").GetRawText());
        Assert.Equal("""{"snapshot":{"state":"open"}}""", document.RootElement[1].GetProperty("args").GetRawText());
        Assert.Equal("""{"other":1}""", document.RootElement[2].GetProperty("args").GetRawText());
        Assert.False(document.RootElement[3].TryGetProperty("args", out _));
        Assert.All(document.RootElement.EnumerateArray(), element => Assert.False(element.TryGetProperty("Snapshot", out _)));
        Assert.HasCount(1, arguments);
    }

    [Fact]
    public void SettingTheClockSyncNameToNullIsANoOp()
    {
        var tracingEvent = new ChromiumTracingClockSyncEvent { Name = null };

        Assert.Equal("clock_sync", tracingEvent.Name);
    }

    [Fact]
    public void SettingTheClockSyncNameToItsOwnValueIsANoOp()
    {
        var tracingEvent = new ChromiumTracingClockSyncEvent { Name = "clock_sync" };

        Assert.Equal("clock_sync", tracingEvent.Name);
    }

    [Fact]
    public void SettingTheClockSyncNameToAnotherValueThrows()
    {
        Assert.Throws<ArgumentException>(() => new ChromiumTracingClockSyncEvent { Name = "other" });
    }

    [Fact]
    public void CopyingTheNameBetweenEventsWorksForEveryEventType()
    {
        // Name is virtual on the base type, so anything that copies it across events must not break on a single type
        foreach (var eventType in typeof(ChromiumTracingWriter).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(ChromiumTracingEvent))))
        {
            var source = (ChromiumTracingEvent)Activator.CreateInstance(eventType)!;
            var destination = (ChromiumTracingEvent)Activator.CreateInstance(eventType)!;

            destination.Name = source.Name;

            Assert.Equal(source.Name, destination.Name);
        }
    }

    [Fact]
    public async Task EveryEventTypeIsWrittenWithItsDocumentedPhase()
    {
        // The phase codes and property names are the wire format: they must not change silently.
        var timestamp = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            foreach (var eventType in GetConcreteEventTypes())
            {
                var instance = (ChromiumTracingEvent)Activator.CreateInstance(eventType)!;
                instance.Category = "category";
                instance.Timestamp = timestamp;
                instance.ProcessId = 1;
                instance.ThreadId = 2;
                if (instance is not ChromiumTracingClockSyncEvent)
                {
                    instance.Name = eventType.Name;
                }

                await writer.WriteEventAsync(instance);
            }
        }

        var expectedTimestamp = timestamp.ToUnixTimeMilliseconds() * 1000;
        var expectedPhases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [nameof(ChromiumTracingAsyncBeginEvent)] = "b",
            [nameof(ChromiumTracingAsyncEndEvent)] = "e",
            [nameof(ChromiumTracingAsyncInstantEvent)] = "n",
            [nameof(ChromiumTracingClockSyncEvent)] = "c",
            [nameof(ChromiumTracingCompleteEvent)] = "X",
            [nameof(ChromiumTracingContextBeginEvent)] = "(",
            [nameof(ChromiumTracingContextEndEvent)] = ")",
            [nameof(ChromiumTracingCounterEvent)] = "C",
            [nameof(ChromiumTracingDurationBeginEvent)] = "B",
            [nameof(ChromiumTracingDurationEndEvent)] = "E",
            [nameof(ChromiumTracingFlowBeginEvent)] = "s",
            [nameof(ChromiumTracingFlowEndEvent)] = "f",
            [nameof(ChromiumTracingFlowStepEvent)] = "t",
            [nameof(ChromiumTracingInstantEvent)] = "i",
            [nameof(ChromiumTracingLinkIdEvent)] = "=",
            [nameof(ChromiumTracingMarkEvent)] = "R",
            [nameof(ChromiumTracingMemoryDumpGlobalEvent)] = "V",
            [nameof(ChromiumTracingMemoryDumpProcessEvent)] = "v",
            [nameof(ChromiumTracingMetadataEvent)] = "M",
            [nameof(ChromiumTracingObjectCreatedEvent)] = "N",
            [nameof(ChromiumTracingObjectDestroyedEvent)] = "D",
            [nameof(ChromiumTracingObjectSnapshotEvent)] = "O",
        };

        using var document = JsonDocument.Parse(stream.ToArray());
        var elements = document.RootElement.EnumerateArray().ToList();
        Assert.HasCount(expectedPhases.Count, elements);

        // A new event type must be added to the expected map above rather than silently skipped
        Assert.HasCount(expectedPhases.Count, GetConcreteEventTypes());

        foreach (var element in elements)
        {
            var name = element.TryGetProperty("name", out var nameProperty) ? nameProperty.GetString() : null;
            var typeName = name == "clock_sync" ? nameof(ChromiumTracingClockSyncEvent) : name;

            Assert.NotNull(typeName);
            Assert.Equal(expectedPhases[typeName], element.GetProperty("ph").GetString());
            Assert.Equal("category", element.GetProperty("cat").GetString());
            Assert.Equal(expectedTimestamp, element.GetProperty("ts").GetInt64());
            Assert.Equal(1, element.GetProperty("pid").GetInt32());
            Assert.Equal(2, element.GetProperty("tid").GetInt32());
        }
    }

    [Fact]
    public async Task AnEmptyTraceIsAnEmptyJsonArray()
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        Assert.Equal(0, document.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task AGzipTraceRoundTrips()
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.CreateGzip(stream))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "compressed", ProcessId = 1 });
        }

        stream.Position = 0;
        using var decompressed = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
        {
            await gzip.CopyToAsync(decompressed);
        }

        using var document = JsonDocument.Parse(decompressed.ToArray());
        Assert.Equal(1, document.RootElement.GetArrayLength());
        Assert.Equal("compressed", document.RootElement[0].GetProperty("name").GetString());
    }

    // Writes trace.json in the current directory, like DocumentationExamples
    [Fact(DisableParallelization = true)]
    public async Task ReadmeExample_BasicExample()
    {
        try
        {
            await WriteTraceAsync();

            using var document = JsonDocument.Parse(await File.ReadAllBytesAsync("trace.json"));
            var tracingEvent = Assert.Single(document.RootElement.EnumerateArray());
            Assert.Equal("My Operation", tracingEvent.GetProperty("name").GetString());
            Assert.Equal("X", tracingEvent.GetProperty("ph").GetString());
            Assert.Equal(42, tracingEvent.GetProperty("args").GetProperty("count").GetInt32());
        }
        finally
        {
            File.Delete("trace.json");
        }

        static async Task WriteTraceAsync()
        {
            #region ChromiumTracing_BasicExample
            // Create a writer
            await using var writer = ChromiumTracingWriter.Create("trace.json");

            // Write a complete event (shows as a box in the timeline)
            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
            {
                Name = "My Operation",
                Category = "category1",
                Timestamp = DateTimeOffset.UtcNow,
                Duration = TimeSpan.FromMilliseconds(150),
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
                Arguments = new Dictionary<string, object?>
                {
                    ["result"] = "success",
                    ["count"] = 42,
                },
            });
            #endregion
        }
    }

    [Fact]
    public async Task ReadmeExample_DurationEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_DurationEvents
            // Begin event
            await writer.WriteEventAsync(new ChromiumTracingDurationBeginEvent
            {
                Name = "Processing",
                Category = "compute",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });

            // ... do work ...

            // End event
            await writer.WriteEventAsync(new ChromiumTracingDurationEndEvent
            {
                Name = "Processing",
                Category = "compute",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        });

        Assert.Equal(["B", "E"], phases);
    }

    [Fact]
    public async Task ReadmeExample_CompleteEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_CompleteEvents
            var startTime = DateTimeOffset.UtcNow;

            // ... do work ...

            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
            {
                Name = "Complete Operation",
                Category = "work",
                Timestamp = startTime,
                Duration = TimeSpan.FromMilliseconds(200),
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        });

        Assert.Equal(["X"], phases);
    }

    [Fact]
    public async Task ReadmeExample_InstantEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_InstantEvents
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "Checkpoint",
                Category = "milestone",
                Timestamp = DateTimeOffset.UtcNow,
                Scope = ChromiumTracingInstantEventScope.Thread, // Global, Process, or Thread
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        });

        Assert.Equal(["i"], phases);
    }

    [Fact]
    public async Task ReadmeExample_CounterEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_CounterEvents
            await writer.WriteEventAsync(new ChromiumTracingCounterEvent
            {
                Name = "Memory Usage",
                Category = "system",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                Arguments = new Dictionary<string, object?>
                {
                    ["bytes"] = 1024 * 1024 * 500, // 500 MB
                },
            });
            #endregion
        });

        Assert.Equal(["C"], phases);
    }

    [Fact]
    public async Task ReadmeExample_AsyncEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_AsyncEvents
            // Start async operation
            await writer.WriteEventAsync(new ChromiumTracingAsyncBeginEvent
            {
                Name = "Async Task",
                Category = "async",
                Timestamp = DateTimeOffset.UtcNow,
                Id = 123, // Unique ID for this async operation
                ProcessId = Environment.ProcessId,
            });

            // End async operation
            await writer.WriteEventAsync(new ChromiumTracingAsyncEndEvent
            {
                Name = "Async Task",
                Category = "async",
                Timestamp = DateTimeOffset.UtcNow,
                Id = 123, // Same ID as begin event
                ProcessId = Environment.ProcessId,
            });

            // Instant async event
            await writer.WriteEventAsync(new ChromiumTracingAsyncInstantEvent
            {
                Name = "Async Milestone",
                Category = "async",
                Timestamp = DateTimeOffset.UtcNow,
                Id = 123,
                ProcessId = Environment.ProcessId,
            });
            #endregion
        });

        Assert.Equal(["b", "e", "n"], phases);
    }

    [Fact]
    public async Task ReadmeExample_FlowEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_FlowEvents
            // Start flow
            await writer.WriteEventAsync(new ChromiumTracingFlowBeginEvent
            {
                Id = 1, // Unique ID for this flow
                Name = "Request Flow",
                Category = "network",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });

            // Flow step
            await writer.WriteEventAsync(new ChromiumTracingFlowStepEvent
            {
                Id = 1, // Same ID as begin event
                Name = "Request Flow",
                Category = "network",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });

            // End flow
            await writer.WriteEventAsync(new ChromiumTracingFlowEndEvent
            {
                Id = 1,
                Name = "Request Flow",
                Category = "network",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
            #endregion
        });

        Assert.Equal(["s", "t", "f"], phases);
    }

    [Fact]
    public async Task ReadmeExample_ObjectEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_ObjectEvents
            // Object created
            await writer.WriteEventAsync(new ChromiumTracingObjectCreatedEvent
            {
                Name = "MyObject",
                Category = "objects",
                Timestamp = DateTimeOffset.UtcNow,
                Id = "obj-1",
                ProcessId = Environment.ProcessId,
            });

            // Object snapshot
            await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent
            {
                Name = "MyObject",
                Category = "objects",
                Timestamp = DateTimeOffset.UtcNow,
                Id = "obj-1",
                ProcessId = Environment.ProcessId,
                Snapshot = new Dictionary<string, object?>
                {
                    ["state"] = "active",
                },
            });

            // Object destroyed
            await writer.WriteEventAsync(new ChromiumTracingObjectDestroyedEvent
            {
                Name = "MyObject",
                Category = "objects",
                Timestamp = DateTimeOffset.UtcNow,
                Id = "obj-1",
                ProcessId = Environment.ProcessId,
            });
            #endregion
        });

        Assert.Equal(["N", "O", "D"], phases);
    }

    [Fact]
    public async Task ReadmeExample_MetadataEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_MetadataEvents
            // Set process name
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessName(
                Environment.ProcessId,
                "My Application"));

            // Set process labels
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessLabels(
                Environment.ProcessId,
                "label1", "label2"));

            // Set process sort index
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessSortIndex(
                Environment.ProcessId,
                1));

            // Set thread name
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadName(
                Environment.ProcessId,
                Environment.CurrentManagedThreadId,
                "Main Thread"));

            // Set thread sort index
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadSortIndex(
                Environment.ProcessId,
                Environment.CurrentManagedThreadId,
                0));
            #endregion
        });

        Assert.Equal(["M", "M", "M", "M", "M"], phases);
    }

    [Fact]
    public async Task ReadmeExample_MemoryDumpEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_MemoryDumpEvents
            // Process memory dump
            await writer.WriteEventAsync(new ChromiumTracingMemoryDumpProcessEvent
            {
                Id = "dump-1", // Unique ID for this memory dump
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
            });

            // Global memory dump
            await writer.WriteEventAsync(new ChromiumTracingMemoryDumpGlobalEvent
            {
                Id = "dump-1",
                Timestamp = DateTimeOffset.UtcNow,
            });
            #endregion
        });

        Assert.Equal(["v", "V"], phases);
    }

    [Fact]
    public async Task ReadmeExample_OtherEvents()
    {
        var phases = await GetReadmeExamplePhasesAsync(async writer =>
        {
            #region ChromiumTracing_OtherEvents
            // Mark event
            await writer.WriteEventAsync(new ChromiumTracingMarkEvent
            {
                Name = "Mark Point",
                Category = "marks",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
            });

            // Clock sync event
            await writer.WriteEventAsync(new ChromiumTracingClockSyncEvent
            {
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
            });

            // Context events (for tracking nested scopes)
            await writer.WriteEventAsync(new ChromiumTracingContextBeginEvent
            {
                Id = "context-1",
                Name = "Context",
                Category = "context",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
            });

            await writer.WriteEventAsync(new ChromiumTracingContextEndEvent
            {
                Id = "context-1", // Same ID as begin event
                Name = "Context",
                Category = "context",
                Timestamp = DateTimeOffset.UtcNow,
                ProcessId = Environment.ProcessId,
            });
            #endregion
        });

        Assert.Equal(["R", "c", "(", ")"], phases);
    }

    [Fact]
    public async Task ReadmeExample_Compression()
    {
        try
        {
            await WriteTraceAsync();

            using var decompressed = new MemoryStream();
            await using (var gzip = new GZipStream(File.OpenRead("trace.json.gz"), CompressionMode.Decompress))
            {
                await gzip.CopyToAsync(decompressed);
            }

            using var document = JsonDocument.Parse(decompressed.ToArray());
            var tracingEvent = Assert.Single(document.RootElement.EnumerateArray());
            Assert.Equal("Operation", tracingEvent.GetProperty("name").GetString());
        }
        finally
        {
            File.Delete("trace.json.gz");
        }

        static async Task WriteTraceAsync()
        {
            #region ChromiumTracing_Compression
            // Create compressed file
            await using var writer = ChromiumTracingWriter.CreateGzip(
                "trace.json.gz",
                CompressionLevel.Fastest);

            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
            {
                Name = "Operation",
                Timestamp = DateTimeOffset.UtcNow,
                Duration = TimeSpan.FromMilliseconds(100),
            });
            #endregion
        }
    }

    [Fact]
    public async Task Documentation_WriteToStream()
    {
        #region ChromiumTracing_WriteToStream
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream)) // the constructor does not dispose the stream
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "Started",
                Timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                Scope = ChromiumTracingInstantEventScope.Process,
                ProcessId = 1,
                ThreadId = 1,
            });
        }

        // Disposing the writer closes the JSON array. Timestamps are in microseconds since the Unix epoch.
        Assert.Equal("""
            [
            {"ph":"i","s":"p","name":"Started","ts":1767225600000000,"pid":1,"tid":1}
            ]
            """, Encoding.UTF8.GetString(stream.ToArray()));
        #endregion
    }

    [Fact]
    public async Task Documentation_MeasureOperation()
    {
        #region ChromiumTracing_MeasureOperation
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            var start = DateTimeOffset.UtcNow;
            var stopwatch = Stopwatch.StartNew();

            // ... the operation to measure ...

            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
            {
                Name = "Compile",
                Category = "build",
                Timestamp = start,
                Duration = stopwatch.Elapsed,
                ProcessId = Environment.ProcessId,
                ThreadId = Environment.CurrentManagedThreadId,
            });
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["X"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_NestedDurationEvents()
    {
        #region ChromiumTracing_NestedDurationEvents
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            var start = DateTimeOffset.UtcNow;

            // The events of a thread must be ordered: an End event closes the last Begin event of the thread
            await writer.WriteEventAsync(new ChromiumTracingDurationBeginEvent { Name = "Build", Timestamp = start, ProcessId = 1, ThreadId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingDurationBeginEvent { Name = "Restore", Timestamp = start.AddMilliseconds(10), ProcessId = 1, ThreadId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingDurationEndEvent { Timestamp = start.AddMilliseconds(40), ProcessId = 1, ThreadId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingDurationEndEvent { Timestamp = start.AddMilliseconds(100), ProcessId = 1, ThreadId = 1 });
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["B", "B", "E", "E"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_InstantAndCounterEvents()
    {
        #region ChromiumTracing_InstantAndCounterEvents
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            var start = DateTimeOffset.UtcNow;

            await writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "Cache cleared",
                Timestamp = start,
                Scope = ChromiumTracingInstantEventScope.Global, // a line across the whole timeline
                ProcessId = 1,
                ThreadId = 1,
            });

            // Each argument of a counter event is a series of the same chart
            await writer.WriteEventAsync(new ChromiumTracingCounterEvent
            {
                Name = "Cache",
                Timestamp = start,
                ProcessId = 1,
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["hits"] = 0, ["misses"] = 0 },
            });
            await writer.WriteEventAsync(new ChromiumTracingCounterEvent
            {
                Name = "Cache",
                Timestamp = start.AddSeconds(1),
                ProcessId = 1,
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) { ["hits"] = 120, ["misses"] = 8 },
            });
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["i", "C", "C"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_OverlappingAsyncEvents()
    {
        #region ChromiumTracing_OverlappingAsyncEvents
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            var start = DateTimeOffset.UtcNow;

            // Two downloads run at the same time: the Id tells them apart
            await writer.WriteEventAsync(new ChromiumTracingAsyncBeginEvent { Name = "Download", Category = "http", Id = 1, Timestamp = start, ProcessId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingAsyncBeginEvent { Name = "Download", Category = "http", Id = 2, Timestamp = start.AddMilliseconds(5), ProcessId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingAsyncInstantEvent { Name = "Headers received", Category = "http", Id = 1, Timestamp = start.AddMilliseconds(20), ProcessId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingAsyncEndEvent { Name = "Download", Category = "http", Id = 2, Timestamp = start.AddMilliseconds(50), ProcessId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingAsyncEndEvent { Name = "Download", Category = "http", Id = 1, Timestamp = start.AddMilliseconds(80), ProcessId = 1 });
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["b", "b", "n", "e", "e"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_FlowBetweenThreads()
    {
        #region ChromiumTracing_FlowBetweenThreads
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            var start = DateTimeOffset.UtcNow;

            // Thread 1 queues a work item that thread 2 runs
            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent { Name = "Queue", Timestamp = start, Duration = TimeSpan.FromMilliseconds(10), ProcessId = 1, ThreadId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent { Name = "Run", Timestamp = start.AddMilliseconds(20), Duration = TimeSpan.FromMilliseconds(30), ProcessId = 1, ThreadId = 2 });

            // An arrow from "Queue" to "Run": both events are within the duration they are attached to
            await writer.WriteEventAsync(new ChromiumTracingFlowBeginEvent { Id = 1, Name = "Work item", Category = "queue", Timestamp = start.AddMilliseconds(5), ProcessId = 1, ThreadId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingFlowEndEvent { Id = 1, Name = "Work item", Category = "queue", Timestamp = start.AddMilliseconds(20), BindingPoint = BindingPoint.EnclosingSlice, ProcessId = 1, ThreadId = 2 });
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["X", "X", "s", "f"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_ObjectLifecycle()
    {
        #region ChromiumTracing_ObjectLifecycle
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            var start = DateTimeOffset.UtcNow;

            await writer.WriteEventAsync(new ChromiumTracingObjectCreatedEvent { Name = "Connection", Id = "connection-1", Timestamp = start, ProcessId = 1 });
            await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent
            {
                Name = "Connection",
                Id = "connection-1",
                Timestamp = start.AddMilliseconds(10),
                ProcessId = 1,
                Snapshot = new Dictionary<string, object?>(StringComparer.Ordinal) { ["state"] = "open" },
            });
            await writer.WriteEventAsync(new ChromiumTracingObjectDestroyedEvent { Name = "Connection", Id = "connection-1", Timestamp = start.AddMilliseconds(30), ProcessId = 1 });
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(["N", "O", "D"], trace.RootElement.EnumerateArray().Select(item => item.GetProperty("ph").GetString()).ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_NameProcessesAndThreads()
    {
        #region ChromiumTracing_NameProcessesAndThreads
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessName(pid: 1, "Build server"));
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ProcessSortIndex(pid: 1, index: 0));
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadName(pid: 1, tid: 1, "Main thread"));
            await writer.WriteEventAsync(ChromiumTracingMetadataEvent.ThreadName(pid: 1, tid: 2, "Worker"));
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(
            ["process_name", "process_sort_index", "thread_name", "thread_name"],
            trace.RootElement.EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToArray());
        #endregion
    }

    [Fact]
    public async Task Documentation_CommonProperties()
    {
        #region ChromiumTracing_CommonProperties
        using var stream = new MemoryStream();
        await using (var writer = new ChromiumTracingWriter(stream))
        {
            await writer.WriteEventAsync(new ChromiumTracingCompleteEvent
            {
                Name = "Parse",
                Category = "compiler,frontend",                    // several categories, separated by commas
                Timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                Duration = TimeSpan.FromMilliseconds(1.5),
                ProcessId = 1,
                ThreadId = 2,
                ColorName = "good",                                // a color name of the trace viewer
                StackTrace = ["Program.Main", "Compiler.Parse"],
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["file"] = "Program.cs",
                    ["lines"] = 120,
                },
            });
        }

        Assert.Equal("""
            [
            {"ph":"X","dur":1500,"name":"Parse","cat":"compiler,frontend","ts":1767225600000000,"pid":1,"tid":2,"cname":"good","stack":["Program.Main","Compiler.Parse"],"args":{"file":"Program.cs","lines":120}}
            ]
            """, Encoding.UTF8.GetString(stream.ToArray()));
        #endregion
    }

    [Fact]
    public async Task Documentation_CustomArgumentTypes()
    {
        #region ChromiumTracing_CustomArgumentTypes
        using var stream = new MemoryStream();

        // Combine a JsonSerializerContext that knows the type with the built-in one
        await using (var writer = new ChromiumTracingWriter(stream, DocumentationJsonContext.Default))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent
            {
                Name = "Request",
                Arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["request"] = new RequestInfo { Method = "GET", Path = "/orders" },
                },
            });
        }

        using var trace = JsonDocument.Parse(stream.ToArray());
        Assert.Equal("/orders", trace.RootElement[0].GetProperty("args").GetProperty("request").GetProperty("Path").GetString());
        #endregion
    }

    #region ChromiumTracing_CustomArgumentTypesContext
    public sealed class RequestInfo
    {
        public string? Method { get; set; }
        public string? Path { get; set; }
    }

    [JsonSerializable(typeof(RequestInfo))]
    [JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    public sealed partial class DocumentationJsonContext : JsonSerializerContext
    {
    }
    #endregion

    [Fact]
    public async Task Documentation_GzipStream()
    {
        #region ChromiumTracing_GzipStream
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.CreateGzip(stream, CompressionLevel.Optimal))
        {
            await writer.WriteEventAsync(new ChromiumTracingInstantEvent { Name = "Compressed" });
        }

        // The writer disposes the GZipStream it created, but not the stream it wraps
        stream.Position = 0;
        await using var decompressed = new GZipStream(stream, CompressionMode.Decompress);
        using var trace = await JsonDocument.ParseAsync(decompressed);
        Assert.Equal("Compressed", trace.RootElement[0].GetProperty("name").GetString());
        #endregion
    }

    // Runs a readme example that writes events to the writer it is given, and returns the phases of the written events
    private static async Task<List<string?>> GetReadmeExamplePhasesAsync(Func<ChromiumTracingWriter, Task> writeEvents)
    {
        using var stream = new MemoryStream();
        await using (var writer = ChromiumTracingWriter.Create(stream, streamOwned: false))
        {
            await writeEvents(writer);
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.EnumerateArray().Select(element => element.GetProperty("ph").GetString()).ToList();
    }

    private static List<Type> GetConcreteEventTypes()
    {
        return typeof(ChromiumTracingWriter).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(ChromiumTracingEvent)))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();
    }

    private sealed record CustomPayload(int Value);

    private sealed record CustomRatio(double Value);

    private sealed class UnserializableArgument;

    [JsonSerializable(typeof(CustomPayload))]
    [JsonSerializable(typeof(CustomRatio))]
    [JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    private sealed partial class CustomJsonContext : JsonSerializerContext
    {
    }
}
