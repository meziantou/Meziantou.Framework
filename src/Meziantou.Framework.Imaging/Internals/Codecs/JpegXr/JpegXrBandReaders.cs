namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The reader of each band of a tile: the same one in spatial order.</summary>
internal readonly record struct JpegXrBandReaders(JpegXrBitReader Dc, JpegXrBitReader LowPass, JpegXrBitReader HighPass, JpegXrBitReader Flexbits);
