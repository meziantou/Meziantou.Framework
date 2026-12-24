namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>Converts the bytes of a value of a BYTE_ARRAY or FIXED_LEN_BYTE_ARRAY column. The bytes are only valid during the call.</summary>
internal delegate object ParquetBytesConverter(ReadOnlySpan<byte> value);
