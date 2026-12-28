namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>The modes of the data of QR codes, with the value of their mode indicator in standard QR codes.</summary>
internal enum EncodingMode
{
    Numeric = 1,
    Alphanumeric = 2,
    StructuredAppend = 3,
    Byte = 4,

    /// <summary>FNC1 in first position: the data is GS1 element strings.</summary>
    Fnc1First = 5,
    Eci = 7,
    Kanji = 8,

    /// <summary>FNC1 in second position: the data follows an industry standard, which an application indicator identifies.</summary>
    Fnc1Second = 9,

    /// <summary>The Chinese characters of the GB 2312 character set (GB/T 18284), in standard QR codes only.</summary>
    Hanzi = 13,
}
