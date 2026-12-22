using System.Buffers;

namespace Meziantou.Framework.Toml.Helpers;

// The documents are often configuration files with secrets: their text is not left in the arrays that any code of the process
// can rent
internal static class TomlBufferPool
{
    // usedLength is the length of the part of the buffer that can contain text
    public static void Return(byte[] buffer, int usedLength)
    {
        buffer.AsSpan(0, usedLength).Clear();
        ArrayPool<byte>.Shared.Return(buffer);
    }
}
