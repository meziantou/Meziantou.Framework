namespace Meziantou.Framework;

/// <summary>The message that an instance sends to the first one: type, process id, argument count, arguments.</summary>
internal static class NotificationMessage
{
    private const byte NotifyInstanceMessageType = 1;

    // Upper bound on the number of arguments accepted from the pipe. The message is
    // sender-controlled, so the count is validated before allocating from it.
    private const int MaxArgumentCount = 64 * 1024;

    public static byte[] Create(int processId, string[] args)
    {
        using var stream = new MemoryStream();
        using (var binaryWriter = new BinaryWriter(stream))
        {
            binaryWriter.Write(NotifyInstanceMessageType);
            binaryWriter.Write(processId);
            binaryWriter.Write(args.Length);
            foreach (var arg in args)
            {
                binaryWriter.Write(arg);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Reads a message.</summary>
    /// <returns>The content of the message, or <see langword="null"/> when it is truncated or malformed.</returns>
    public static SingleInstanceEventArgs? Read(Stream stream)
    {
        try
        {
            using var binaryReader = new BinaryReader(stream);
            if (binaryReader.ReadByte() != NotifyInstanceMessageType)
                return null;

            var processId = binaryReader.ReadInt32();
            var argCount = binaryReader.ReadInt32();
            if (argCount is < 0 or > MaxArgumentCount)
                return null;

            var args = new string[argCount];
            for (var i = 0; i < argCount; i++)
            {
                args[i] = binaryReader.ReadString();
            }

            return new SingleInstanceEventArgs(processId, args);
        }
        catch (Exception ex) when (ex is IOException or FormatException)
        {
            // The message ends too early, or the length of an argument is invalid
            return null;
        }
    }
}
