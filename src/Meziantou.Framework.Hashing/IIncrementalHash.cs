namespace Meziantou.Framework.Hashing;

/// <summary>A hash function that receives its input in several parts.</summary>
internal interface IIncrementalHash
{
    void AppendData(ReadOnlySpan<byte> data);
}
