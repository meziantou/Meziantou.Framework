namespace Meziantou.Framework.MsQuic;

// The limit of the data that all the streams of a connection received and the application did not read yet. Each stream reserves
// the bytes that it copies, and releases them once they are read.
internal sealed class MsQuicReceiveBudget(long maxBytes)
{
    /// <summary>
    /// The number of bytes that a stream without data gets even when the limit is reached: a stream that the application reads
    /// never waits for the ones that it does not read.
    /// </summary>
    internal const int MinStreamBytes = 4 * 1024;

    private long _reservedBytes;

    /// <summary>Gets the number of bytes that the streams of the connection hold.</summary>
    public long ReservedBytes => Volatile.Read(ref _reservedBytes);

    /// <summary>Reserves bytes for a stream, and returns their number: less than <paramref name="count"/> when the limit is reached.</summary>
    public int Reserve(int count, int streamBytes)
    {
        var minimum = streamBytes == 0 ? Math.Min(count, MinStreamBytes) : 0;
        while (true)
        {
            var reserved = Volatile.Read(ref _reservedBytes);
            var granted = (int)Math.Clamp(maxBytes - reserved, minimum, count);
            if (Interlocked.CompareExchange(ref _reservedBytes, reserved + granted, reserved) == reserved)
                return granted;
        }
    }

    public void Release(int count) => Interlocked.Add(ref _reservedBytes, -count);
}
