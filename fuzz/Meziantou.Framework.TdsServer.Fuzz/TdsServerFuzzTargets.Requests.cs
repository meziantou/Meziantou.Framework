using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Tds;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.TdsServer.Fuzz;

/// <summary>The requests of a connection: their packets, their transaction, and the loop that runs them.</summary>
public static partial class TdsServerFuzzTargets
{
    private const byte BeginTransaction = 5;
    private const byte CommitTransaction = 7;
    private const byte RollbackTransaction = 8;
    private const byte SaveTransaction = 9;

    // A packet of 9 bytes that ends its message, one that does not, one that ends an ignored message, and an empty one
    private static readonly string[] PacketTokens = ["\u0001\u0001\u0000\u0009\u0000\u0000\u0001\u0000", "\u0001\u0000\u0000\u0009\u0000\u0000\u0001\u0000", "\u0001\u0003\u0000\u0009\u0000\u0000\u0001\u0000", "\u0001\u0001\u0000\u0008\u0000\u0000\u0001\u0000", "\u0010"];

    /// <summary>
    /// The input is what a client sends. When only the login is encrypted, the server reads the first packet of a message from
    /// a stream, and the next ones from another: the messages must be the same as from a single stream.
    /// </summary>
    [FuzzTarget("tds-packet-reader")]
    [FuzzSeedSource(nameof(GetPacketReaderSeeds))]
    [FuzzDictionary(nameof(PacketTokens))]
    internal static void PacketReader(ReadOnlySpan<byte> data)
    {
        const int MaxMessageSize = 1000;
        var input = data.ToArray();
        var firstPacketLength = input.Length >= 8 ? BinaryPrimitives.ReadUInt16BigEndian(input.AsSpan(2)) : 0;
        if (firstPacketLength < 8 || firstPacketLength > input.Length)
        {
            firstPacketLength = input.Length;
        }

        using var stream = new MemoryStream(input);
        using var firstPacketStream = new MemoryStream(input, 0, firstPacketLength);
        using var nextPacketsStream = new MemoryStream(input, firstPacketLength, input.Length - firstPacketLength);
        var progress = new TdsPacketReader.ReadProgress();
        var (packet, error) = Read(stream, nextPacketsStream: null, progress);
        var (otherPacket, otherError) = Read(firstPacketStream, nextPacketsStream, progress: null);
        FuzzAssert.Equal(error?.GetType(), otherError?.GetType(), "Both ways to read a message must fail, or none");
        FuzzAssert.Equal(packet?.Type, otherPacket?.Type, "Both ways to read a message must give the same type");
        FuzzAssert.True(packet is null == otherPacket is null && packet.AsPayloadSpan().SequenceEqual(otherPacket.AsPayloadSpan()), "Both ways to read a message must give the same payload");
        FuzzAssert.True(packet is null || packet.Payload.Length <= MaxMessageSize, "A message must not exceed the maximum size");
        FuzzAssert.True(packet is null || progress.HasStarted, "A message that was read must have started");
        FuzzAssert.True(input.Length > 0 || !progress.HasStarted, "A message must not start without data");
        if (packet is not null)
        {
            FuzzAssert.Equal(stream.Position, firstPacketStream.Position + nextPacketsStream.Position, "Both ways to read a message must read the same packets");
        }

        static (TdsPacket? Packet, Exception? Error) Read(Stream stream, Stream? nextPacketsStream, TdsPacketReader.ReadProgress? progress)
        {
            try
            {
                return (TdsPacketReader.ReadAsync(stream, MaxMessageSize, CancellationToken.None, nextPacketsStream, progress).AsTask().GetAwaiter().GetResult(), null);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                return (null, ex);
            }
        }
    }

    private static ReadOnlySpan<byte> AsPayloadSpan(this TdsPacket? packet) => packet is null ? [] : packet.Payload;

    /// <summary>
    /// The input is a sequence of requests of a connection: each one starts with a byte that selects its type, its name, and
    /// whether the client cancels it before it starts. The next byte is the behavior of the handler, which accepts or rejects
    /// the request, or throws, and may do so after the client cancels the request. The transaction manager, the handler and
    /// the client must always agree on the active transaction. Everything is synchronous.
    /// </summary>
    [FuzzTarget("tds-transactions", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetTransactionsSeeds))]
    internal static void Transactions(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray().AsMemory();
        long? handlerTransactionId = null;
        long? clientTransactionId = null;
        var lastTransactionId = 0L;
        var isConnectionClosing = false;
        CancellationTokenSource? requestCancellation = null;

        var logger = new RecordingLogger();
        using var manager = new TdsTransactionManager(HandleAsync, ConnectionId, RemoteEndPoint, userContext: null, TdsClientProtocol.Latest, logger, (_, _) => Task.CompletedTask);
        while (!input.IsEmpty)
        {
            var step = ReadByte();
            using var cancellationTokenSource = new CancellationTokenSource();
            requestCancellation = cancellationTokenSource;
            var request = new TransactionRequest { IsDiscarded = step >= 0xF0 };
            var previousTransactionId = handlerTransactionId;
            if (step % 6 == 5)
            {
                try
                {
                    Complete(manager.EnlistAsync(request, cancellationTokenSource.Token));
                    FuzzAssert.False(request.IsDiscarded, "A request canceled before it starts must not run");
                    FuzzAssert.Equal(handlerTransactionId, request.TransactionId, "A request must run in the active transaction");
                }
                catch (OperationCanceledException) when (request.IsDiscarded)
                {
                }

                continue;
            }

            byte[] name = ((step >> 3) % 3) switch
            {
                0 => [0],
                1 => [2, (byte)'a', 0],
                _ => [2, (byte)'b', 0],
            };
            byte[] payload = (step % 6) switch
            {
                0 => [BeginTransaction, 0, 2, .. name],
                1 => [CommitTransaction, 0, .. name, 0],
                2 => [RollbackTransaction, 0, .. name, 0],
                3 => [SaveTransaction, 0, .. name],
                _ => [CommitTransaction, 0, 0, 1, 2, .. name], // then begins another transaction
            };

            byte[]? response = null;
            var isAnswered = false;
            var isInterrupted = false;
            try
            {
                Complete(manager.ProcessAsync(request, [.. TdsWire.AllHeaders(), .. payload], AppendResponseAsync, cancellationTokenSource.Token));
            }
            catch (Exception ex) when (ex is OperationCanceledException or NotSupportedException)
            {
                isInterrupted = true;
            }

            FuzzAssert.Equal(handlerTransactionId, manager.TransactionId, "The transaction manager and the handler must have the same transaction");
            if (request.IsDiscarded)
            {
                FuzzAssert.True(isInterrupted && !isAnswered && handlerTransactionId == previousTransactionId, "A request canceled before it starts must not run");
            }

            if (response is not null)
            {
                clientTransactionId = ReadTransactionId(response, clientTransactionId);
            }

            if (!isInterrupted)
            {
                FuzzAssert.Equal(handlerTransactionId, clientTransactionId, "The client must know the transaction");
            }
            else if (clientTransactionId != handlerTransactionId)
            {
                // The response of a request that ends a transaction is given even when the request is canceled. The connection
                // sends it before it acknowledges the cancellation, unless it is closing.
                FuzzAssert.True(isAnswered, "The end of a transaction must be reported");
                FuzzAssert.True(handlerTransactionId is null, "A transaction the client does not know must be rolled back");
                clientTransactionId = null;
            }

            ValueTask AppendResponseAsync(byte[] bytes)
            {
                isAnswered = true;
                if (cancellationTokenSource.IsCancellationRequested && (step & 0x40) != 0)
                    throw new OperationCanceledException(cancellationTokenSource.Token);

                response = bytes;
                return ValueTask.CompletedTask;
            }
        }

        isConnectionClosing = true;
        manager.OnConnectionClosing();
        try
        {
            Complete(manager.AbortAsync());
        }
        catch (NotSupportedException)
        {
        }

        FuzzAssert.True(handlerTransactionId is null && manager.TransactionId is null, "The transaction of a closed connection must be rolled back");

        byte ReadByte()
        {
            ReadOnlySpan<byte> span = input.Span;
            var value = FuzzReader.ReadByte(ref span);
            input = input[^span.Length..];
            return value;
        }

        ValueTask<TdsQueryError?> HandleAsync(TdsTransactionContext context, CancellationToken cancellationToken)
        {
            var behavior = ReadByte() % 6;
            if (behavior >= 3 && cancellationToken.CanBeCanceled)
            {
                requestCancellation!.Cancel();
            }

            var isAccepted = behavior % 3 == 0;
            FuzzAssert.Equal(isConnectionClosing, context.IsConnectionClosing, "The handler must know whether the connection is closing");
            if (context.RequestType is TdsTransactionRequestType.Begin)
            {
                FuzzAssert.True(handlerTransactionId is null, "A transaction must not begin while another one is active");
                FuzzAssert.True(context.TransactionId > lastTransactionId, "The transaction identifiers must increase");
                lastTransactionId = context.TransactionId;
                if (isAccepted)
                {
                    handlerTransactionId = context.TransactionId;
                }
            }
            else
            {
                FuzzAssert.Equal(handlerTransactionId, context.TransactionId, "A request must be about the active transaction");
                var isEnd = context.RequestType is TdsTransactionRequestType.Commit or TdsTransactionRequestType.Rollback && context.SavepointName is null;
                if (!cancellationToken.CanBeCanceled)
                {
                    // The handler cannot refuse a rollback the client did not request
                    FuzzAssert.True(isEnd && context.RequestType is TdsTransactionRequestType.Rollback, "Only a rollback must not be cancelable");
                    handlerTransactionId = null;
                }
                else if (isEnd && isAccepted)
                {
                    handlerTransactionId = null;
                }
            }

            return (behavior % 3) switch
            {
                0 => ValueTask.FromResult<TdsQueryError?>(null),
                1 => ValueTask.FromResult<TdsQueryError?>(new TdsQueryError { Number = 50123, Message = "rejected" }),
                _ => throw (cancellationToken.IsCancellationRequested ? new OperationCanceledException(cancellationToken) : new NotSupportedException("handler")),
            };
        }

        static void Complete(ValueTask task)
        {
            FuzzAssert.True(task.IsCompleted, "The target must be synchronous");
            task.AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Each byte of the input is a request of a logged-in client: bits 0-1 select a SQL batch, or the begin, the commit or the
    /// rollback of a transaction, bits 2-3 the number of requests the client sends while it runs, bits 4-5 what follows them
    /// (nothing, an ATTENTION, or the end of the input), and bit 6 whether the handler completes once it is canceled. The
    /// running handler must see the ATTENTION or the end of the input behind the requests, and the client must always know the
    /// active transaction.
    /// </summary>
    [FuzzTarget("tds-request-loop", MaxLength = 16)]
    [FuzzSeedSource(nameof(GetRequestLoopSeeds))]
    internal static void RequestLoop(ReadOnlySpan<byte> data)
    {
        RequestLoopAsync(data.ToArray()).GetAwaiter().GetResult();
    }

    private static async Task RequestLoopAsync(byte[] script)
    {
        await using var stream = new ScriptedStream();
        long? handlerTransactionId = null;
        Exception? failure = null;
        var isFirstRequest = false;
        byte currentStep = 0;
        var currentResponseIndex = 0;
        var commands = new ConcurrentQueue<string?>();
        var closedCount = 0;
        var options = new TdsServerOptions
        {
            ConnectionClosedHandler = (_, _) =>
            {
                closedCount++;
                return ValueTask.CompletedTask;
            },
            TransactionHandler = async (context, cancellationToken) =>
            {
                var isBegin = context.RequestType is TdsTransactionRequestType.Begin;
                Check(isBegin ? handlerTransactionId is null : handlerTransactionId == context.TransactionId, "A transaction request must be about the active transaction");
                if (cancellationToken.CanBeCanceled)
                {
                    // The server acknowledges the cancellation of a commit or of a rollback after its outcome
                    await RunAsync(waitForAcknowledgment: isBegin, cancellationToken).ConfigureAwait(false);
                }

                handlerTransactionId = isBegin ? context.TransactionId : null;
                return null;
            },
        };

        var logger = new RecordingLogger();
        var processor = new TdsConnectionProcessor(options, (_, _) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")), QueryAsync, logger, ConnectionId);
        try
        {
            var server = processor.ProcessAsync(stream, stream, RemoteEndPoint, CancellationToken.None);
            stream.Send(TdsWire.PreLogin, TdsWire.PreLoginPayload(TdsWire.EncryptionNotSupported));
            stream.Send(TdsWire.Login7, TdsWire.Login7Payload("sa", "password", "fuzz", "master"));
            var messageIndex = 2;
            _ = await stream.ReadMessageAsync(messageIndex - 1).ConfigureAwait(false);
            long? clientTransactionId = null;
            foreach (var step in script)
            {
                commands.Clear();
                currentStep = step;
                currentResponseIndex = messageIndex;
                isFirstRequest = true;
                var kind = step & 3;
                stream.Send(kind is 0 ? TdsWire.SqlBatch : TdsWire.TransactionManager, kind switch
                {
                    0 => TdsWire.SqlBatchPayload("running"),
                    1 => [.. TdsWire.AllHeaders(), BeginTransaction, 0, 2, 0],
                    2 => [.. TdsWire.AllHeaders(), CommitTransaction, 0, 0, 0],
                    _ => [.. TdsWire.AllHeaders(), RollbackTransaction, 0, 0, 0],
                });

                // The transaction handler is not called to begin a transaction when there is one, nor to end one when there is none
                var isHandlerCalled = kind is 0 || kind is 1 == clientTransactionId is null;
                var end = isHandlerCalled ? GetEnd(step) : RequestEnd.None;
                if (end is RequestEnd.EndOfInput)
                {
                    break; // the handler ends the input
                }

                // The transaction may end before the acknowledgment of the ATTENTION, and nothing else may be sent
                var response = await stream.ReadMessageAsync(messageIndex++).ConfigureAwait(false);
                clientTransactionId = ReadTransactionId(response, clientTransactionId);
                if (end is RequestEnd.Attention)
                {
                    if (!EndsWithAttentionAcknowledgment(response))
                    {
                        FuzzAssert.True(response is [0xE3, ..], "Only the end of a transaction may come before the acknowledgment of the ATTENTION");
                        response = await stream.ReadMessageAsync(messageIndex++).ConfigureAwait(false);
                        FuzzAssert.True(EndsWithAttentionAcknowledgment(response), "The ATTENTION must be acknowledged");
                    }
                }
                else
                {
                    FuzzAssert.False(EndsWithAttentionAcknowledgment(response), "Only an ATTENTION must be acknowledged");
                    for (var i = 0; isHandlerCalled && i < GetQueuedCount(step); i++)
                    {
                        FuzzAssert.True(Contains(await stream.ReadMessageAsync(messageIndex++).ConfigureAwait(false), $"queued{i}"), "The requests must be answered in order");
                    }
                }

                ThrowOnFailure();

                // The next request runs once the canceled one has completed, in the transaction the client knows
                commands.Clear();
                isFirstRequest = false;
                stream.Send(TdsWire.SqlBatch, TdsWire.SqlBatchPayload("next"));
                FuzzAssert.True(Contains(await stream.ReadMessageAsync(messageIndex++).ConfigureAwait(false), "next"), "The connection must stay usable");
                FuzzAssert.True(commands is { Count: 1 }, "An ATTENTION must cancel the requests sent before it");
                FuzzAssert.Equal(handlerTransactionId, clientTransactionId, "The client must know the transaction");
                ThrowOnFailure();
            }

            stream.Complete();
            await server.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        finally
        {
            stream.Complete();
            await processor.DisposeAsync().ConfigureAwait(false);
        }

        ThrowOnFailure();
        FuzzAssert.True(handlerTransactionId is null, "The transaction of a closed connection must be rolled back");
        FuzzAssert.Equal(1, closedCount, "The connection closed handler must be called once");
        CheckLogs(logger);

        async ValueTask<TdsQueryResult> QueryAsync(TdsQueryContext context, CancellationToken cancellationToken)
        {
            commands.Enqueue(context.CommandText);
            Check(context.TransactionId == handlerTransactionId, "A request must run in the active transaction");
            await RunAsync(waitForAcknowledgment: true, cancellationToken).ConfigureAwait(false);
            var result = new TdsQueryResult();
            result.InfoMessages.Add(context.CommandText!);
            return result;
        }

        async Task RunAsync(bool waitForAcknowledgment, CancellationToken cancellationToken)
        {
            // The requests that the first one sends complete at once
            if (!isFirstRequest)
                return;

            isFirstRequest = false;

            // The script may continue before the canceled handler sees its token
            var (step, responseIndex) = (currentStep, currentResponseIndex);
            for (var i = 0; i < GetQueuedCount(step); i++)
            {
                stream.Send(TdsWire.SqlBatch, TdsWire.SqlBatchPayload($"queued{i}"));
            }

            switch (GetEnd(step))
            {
                case RequestEnd.None:
                    return;

                case RequestEnd.Attention:
                    stream.Send(TdsWire.Attention, []);
                    break;

                case RequestEnd.EndOfInput:
                    stream.Complete();
                    break;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                Check(condition: false, "The running request must see the ATTENTION, or the end of the input");
            }
            catch (OperationCanceledException)
            {
            }

            if (waitForAcknowledgment && GetEnd(step) is RequestEnd.Attention)
            {
                try
                {
                    _ = await stream.ReadMessageAsync(responseIndex).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    Check(condition: false, "The acknowledgment must not wait for the handler");
                }
            }

            if ((step & 0x40) == 0)
                throw new OperationCanceledException(cancellationToken);
        }

        // The server turns an exception of a handler into an error response, so the target throws it later
        void Check(bool condition, string message)
        {
            if (!condition)
            {
                Interlocked.CompareExchange(ref failure, new FuzzAssertionException(message), null);
            }
        }

        void ThrowOnFailure()
        {
            if (Volatile.Read(ref failure) is { } exception)
                throw exception;
        }

        static int GetQueuedCount(byte step) => (step >> 2) & 3;

        static RequestEnd GetEnd(byte step) => (RequestEnd)(((step >> 4) & 3) % 3);

        static bool Contains(byte[] response, string text) => response.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;

        static bool EndsWithAttentionAcknowledgment(byte[] response) => response.AsSpan().EndsWith(TdsResponseSerializer.CreateAttentionResponse(TdsClientProtocol.Latest));
    }

    /// <summary>Applies the ENVCHANGE tokens of a response to the transaction of the client: 8 begins one, 9 and 10 end it.</summary>
    private static long? ReadTransactionId(ReadOnlySpan<byte> response, long? transactionId)
    {
        while (response is [0xE3, ..])
        {
            var length = BinaryPrimitives.ReadUInt16LittleEndian(response[1..]);
            var value = response.Slice(3, length);
            transactionId = value[0] is 8 ? BinaryPrimitives.ReadInt64LittleEndian(value[2..]) : null;
            response = response[(3 + length)..];
        }

        return transactionId;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPacketReaderSeeds()
    {
        byte[] payload = [.. Enumerable.Range(0, 100).Select(value => (byte)value)];
        yield return Seed("empty", []);
        yield return Seed("one-packet", TdsWire.Message(TdsWire.Login7, payload));
        yield return Seed("several-packets", TdsWire.Message(TdsWire.Login7, payload, chunkSize: 30));
        yield return Seed("two-messages", [.. TdsWire.Message(TdsWire.Login7, payload, chunkSize: 30), .. TdsWire.Message(TdsWire.SqlBatch, payload)]);
        yield return Seed("ignored-message", [.. TdsWire.Message(TdsWire.SqlBatch, payload, chunkSize: 30, ignore: true), .. TdsWire.Message(TdsWire.Attention, [])]);
        yield return Seed("other-type", [.. TdsWire.Message(TdsWire.Login7, payload, chunkSize: 60).AsSpan(0, 68), .. TdsWire.Message(TdsWire.SqlBatch, payload)]);
        yield return Seed("too-long", TdsWire.Message(TdsWire.Login7, new byte[1001], chunkSize: 500));
        yield return Seed("truncated-header", TdsWire.Message(TdsWire.Login7, payload, chunkSize: 60)[..70]);
        yield return Seed("truncated-payload", TdsWire.Message(TdsWire.Login7, payload, chunkSize: 60)[..80]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTransactionsSeeds()
    {
        // The type of a request is its byte modulo 6, with its name in bits 3 and 4. The behavior of the handler follows.
        yield return Seed("commit", [0, 0, 5, 1, 0, 5]);
        yield return Seed("rollback", [0, 0, 2, 0]);
        yield return Seed("savepoint", [0, 0, 9, 0, 8, 0, 1, 0]);
        yield return Seed("savepoint-of-another-name", [0, 0, 9, 0, 20, 0, 1, 0]);
        yield return Seed("commit-and-begin", [0, 0, 4, 0, 0, 1, 0]);
        yield return Seed("commit-and-begin-rejected", [0, 0, 4, 0, 1, 0, 0]);
        yield return Seed("commit-and-begin-throws", [0, 0, 4, 0, 2, 0, 0]);
        yield return Seed("commit-and-begin-canceled", [0, 0, 4, 0, 5, 0, 0]);
        yield return Seed("commit-and-begin-canceled-without-response", [0, 0, 76, 0, 3, 0, 0, 0]);
        yield return Seed("rejected", [0, 1, 0, 0, 1, 1, 2, 1]);
        yield return Seed("throws", [0, 2, 0, 0, 1, 2, 2, 2]);
        yield return Seed("canceled-begin", [66, 3, 0, 0, 0]);
        yield return Seed("canceled-commit", [0, 0, 1, 3, 67, 3]);
        yield return Seed("discarded", [0, 0, 241, 244, 245, 1, 0]);
        yield return Seed("without-transaction", [1, 2, 3, 4]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRequestLoopSeeds()
    {
        for (var kind = 0; kind < 4; kind++)
        {
            for (var queued = 0; queued < 4; queued++)
            {
                foreach (var end in Enum.GetValues<RequestEnd>())
                {
                    // Bit 6: the handler completes once it is canceled. A commit and a rollback need a transaction.
                    var step = (byte)(kind | (queued << 2) | ((int)end << 4));
                    byte[] begin = kind >= 2 ? [1] : [];
                    yield return Seed($"request{kind}-queued{queued}-{end}", [.. begin, step, 0]);
                    yield return Seed($"request{kind}-queued{queued}-{end}-completes", [.. begin, (byte)(step | 0x40), 0]);
                }
            }
        }
    }

    private enum RequestEnd
    {
        None,
        Attention,
        EndOfInput,
    }

    private sealed class TransactionRequest : ITdsTransactionRequest
    {
        public long? TransactionId { get; set; }

        public bool IsDiscarded { get; init; }
    }
}
