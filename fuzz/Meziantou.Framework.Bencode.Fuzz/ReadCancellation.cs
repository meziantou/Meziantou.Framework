namespace Meziantou.Framework.Bencode.Fuzz;

/// <summary>How a read is canceled.</summary>
internal enum ReadCancellation
{
    None,
    Exception,
    Result,
}
