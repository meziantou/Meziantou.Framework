using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.SingleInstanceFuzz;

/// <summary>
/// The first instance ignores a notification that is truncated or malformed, without an exception. The process id and the
/// arguments of a notification that it accepts are the ones another instance would send to give the same notification. The
/// arguments that an instance sends are received unchanged, and are ignored when the end of the message is missing.
/// </summary>
public static class NotificationMessageFuzzTargets
{
    private const int HeaderSize = 9;

    private static readonly byte[][] Tokens =
    [
        [1],
        [1, 42, 0, 0, 0, 1, 0, 0, 0],
        [0, 0, 1, 0],
        [1, 0, 1, 0],
        [0xFF, 0xFF, 0xFF, 0xFF],
        [0xFF, 0xFF, 0xFF, 0x7F],
        [0xFF, 0xFF, 0xFF, 0xFF, 0x07],
        [0xFF, 0xFF, 0xFF, 0xFF, 0x0F],
        [0x80, 0x01],
    ];

    /// <summary>The bytes of a message, as a client that is not the library can send them.</summary>
    [FuzzTarget("single-instance-read")]
    [FuzzSeedSource(nameof(GetReadSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Read(ReadOnlySpan<byte> data)
    {
        var message = ReadMessage(data);
        if (message is null)
            return;

        FuzzAssert.True(data.Length >= HeaderSize, "A message shorter than its header was accepted");
        FuzzAssert.Equal(1, data[0], "A message of another type was accepted");
        FuzzAssert.Equal(BinaryPrimitives.ReadInt32LittleEndian(data[1..]), message.ProcessId, "The process id is not the one of the message");
        FuzzAssert.Equal(BinaryPrimitives.ReadInt32LittleEndian(data[5..]), message.Arguments.Length, "The number of arguments is not the one of the message");

        var copy = ReadMessage(NotificationMessage.Create(message.ProcessId, message.Arguments));
        FuzzAssert.True(copy is not null, "The message cannot be read once it is written again");
        FuzzAssert.Equal(message.ProcessId, copy.ProcessId, "The process id changed");
        FuzzAssert.True(message.Arguments.AsSpan().SequenceEqual(copy.Arguments), "The arguments changed");
    }

    /// <summary><c>truncatedLength, arguments</c>: the arguments are separated by a line feed.</summary>
    [FuzzTarget("single-instance-round-trip")]
    [FuzzSeedSource(nameof(GetRoundTripSeeds))]
    internal static void RoundTrip(ushort truncatedLength, string text)
    {
        var args = text.Length is 0 ? [] : text.Split('\n');
        var data = NotificationMessage.Create(truncatedLength, args);

        var message = ReadMessage(data);
        FuzzAssert.True(message is not null, "A valid message was ignored");
        FuzzAssert.Equal(truncatedLength, message.ProcessId, "The process id changed");

        // The message is in UTF-8, which cannot represent the unpaired surrogates
        var expected = Array.ConvertAll(args, arg => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(arg)));
        FuzzAssert.True(expected.AsSpan().SequenceEqual(message.Arguments), "The arguments changed");

        FuzzAssert.True(ReadMessage(data.AsSpan(0, truncatedLength % data.Length)) is null, "A truncated message was accepted");
    }

    private static SingleInstanceEventArgs? ReadMessage(ReadOnlySpan<byte> data)
    {
        using var stream = new MemoryStream(data.ToArray());
        return NotificationMessage.Read(stream);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetReadSeeds()
    {
        yield return ("no-argument", NotificationMessage.Create(42, []));
        yield return ("arguments", NotificationMessage.Create(42, ["open", "", "report é.txt"]));
        yield return ("long-argument", NotificationMessage.Create(-1, [new string('a', 300)]));

        // The messages of TestSingleInstance_MalformedMessagesDoNotStopTheServer
        yield return ("empty", []);
        yield return ("too-many-arguments", [1, 42, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0x7F]);
        yield return ("negative-argument-count", [1, 42, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF]);
        yield return ("truncated", [1, 42, 0, 0, 0, 2, 0, 0, 0]);
        yield return ("unknown-type", [0xFF]);

        yield return ("negative-argument-length", [1, 42, 0, 0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F]);
        yield return ("invalid-argument-length", [1, 42, 0, 0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        yield return ("invalid-utf8", [1, 42, 0, 0, 0, 1, 0, 0, 0, 2, 0xC3, 0x28]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRoundTripSeeds()
    {
        yield return FuzzSeed.FromText("no-argument", [0, 0], "");
        yield return FuzzSeed.FromText("arguments", [12, 0], "open\n\nreport é.txt");
        yield return FuzzSeed.FromText("unpaired-surrogate", [9, 0], "a\uD800b");
        yield return FuzzSeed.FromText("long-argument", [200, 0], new string('a', 300));
    }
}
