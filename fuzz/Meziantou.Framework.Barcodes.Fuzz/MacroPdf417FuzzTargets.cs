using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Barcodes.Fuzz;

/// <summary>
/// The symbols of a Macro PDF417 sequence follow the options, each one has its place in the sequence, and the decoder puts the
/// data back together.
/// </summary>
public static class MacroPdf417FuzzTargets
{
    private static readonly string[] SeedTexts =
    [
        "HELLO", "Hello, Macro PDF417! 0123456789012345678901234567890123456789", "漢字のテスト 😀 Café", "0123456789012", "ABC;;;;ab1b2\t\r\n",
        string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet 12345678901234567890 é ", 12)),
    ];

    private static readonly string[] Tokens = ["01234567890123", "HELLO", "hello", "漢字", "é", "😀", ";<>", "\uFEFF", " "];

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var index = 0; index < SeedTexts.Length; index++)
        {
            foreach (var (columns, maximumRows, flags) in new (byte, byte, byte)[] { (3, 17, 0), (1, 40, 0x01), (0, 9, 0x12), (12, 0, 0x26), (4, 25, 0x3D), (0, 0, 0x40) })
            {
                yield return FuzzSeed.FromText($"macro-pdf417-{index}-{columns}-{maximumRows}-{flags}", [columns, maximumRows, flags], SeedTexts[index]);
            }
        }
    }

    // The columns and the largest number of rows (0 for none). Bit 0 of the flags: binary data; bits 1 to 3: the description of
    // the file; bits 4 to 7: the error correction level, and the default one from 9.
    [FuzzTarget("barcodes-macro-pdf417")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void MacroPdf417Target(byte columnsByte, byte maximumRowsByte, byte flags, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var columns = columnsByte % 31;
        var maximumRows = maximumRowsByte % 91;
        var level = flags >> 4;
        var options = new Pdf417Options
        {
            Columns = columns is 0 ? null : columns,
            MaximumRows = maximumRows < 3 ? null : maximumRows,
            SecurityLevel = level > 8 ? null : level,
            RowHeight = 1,
        };

        var bytes = data.ToArray();
        var macroOptions = new MacroPdf417Options
        {
            FileId = (flags & 0x02) != 0 ? $"{bytes[0] * 3:D3}{bytes[^1]:D3}" : null,
            FileName = (flags & 0x04) != 0 ? string.Concat(bytes.Take(12).Select(value => (char)(' ' + (value % 95)))) : null,
            Timestamp = (flags & 0x08) != 0 ? DateTimeOffset.FromUnixTimeSeconds(bytes[0] * 390_000_000L) : null,
        };

        var binary = (flags & 0x01) != 0;
        var text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(FuzzText.Decode(data)));
        if (text.Length is 0)
            return;

        IReadOnlyList<Barcode2D> symbols;
        try
        {
            symbols = binary ? Barcode2D.CreateMacroPdf417(bytes, options, macroOptions) : Barcode2D.CreateMacroPdf417(text, options, macroOptions);
        }
        catch (InvalidOperationException)
        {
            // The symbols are too small for the control block and a character
            var rows = options.MaximumRows ?? 90;
            FuzzAssert.True(options.Columns is not null || rows < 30 || level is >= 7 and <= 8, "A character does not fit in the largest symbols");
            return;
        }

        var results = new List<Barcode2DDecodeResult>();
        for (var index = 0; index < symbols.Count; index++)
        {
            var symbol = symbols[index];
            FuzzAssert.Equal((symbols[0].Width, symbols[0].Height), (symbol.Width, symbol.Height), "The size of the symbols");
            BarcodesFuzzTargets.CheckPdf417(symbol, options);

            var result = Barcode2DDecoder.Decode(symbol);
            var info = result.MacroPdf417;
            FuzzAssert.True(info is not null, "The symbol has no control block");
            FuzzAssert.Equal((index, symbols.Count, index == symbols.Count - 1), (info!.SegmentIndex, info.SegmentCount, info.IsLastSegment), "The place of the symbol");
            FuzzAssert.Equal(macroOptions.FileId ?? results.FirstOrDefault()?.MacroPdf417!.FileId ?? info.FileId, info.FileId, "The file identifier");
            FuzzAssert.Equal(index is 0 ? macroOptions.FileName : null, info.FileName, "The file name");
            FuzzAssert.Equal(index is 0 ? macroOptions.Timestamp : null, info.Timestamp, "The time stamp");
            FuzzAssert.True(result.Bytes.Length > 0, "The symbol has no data");
            results.Add(result);
        }

        // The symbols can be read in any order
        var merged = Barcode2DDecoder.MergeMacroPdf417(results.AsEnumerable().Reverse());
        FuzzAssert.True(merged.Bytes.Span.SequenceEqual(binary ? bytes : Encoding.UTF8.GetBytes(text)), "The bytes of the sequence");
        if (!binary)
        {
            FuzzAssert.Equal(text, merged.Text, "The text of the sequence");
            FuzzAssert.Equal(text, string.Concat(results.Select(result => result.Text)), "The texts of the symbols");
        }

        if (results.Count > 1)
        {
            var isMerged = true;
            try
            {
                Barcode2DDecoder.MergeMacroPdf417(results.Where((_, index) => index != bytes[0] % results.Count));
            }
            catch (ArgumentException)
            {
                isMerged = false;
            }

            FuzzAssert.False(isMerged, "A sequence without one of its symbols is put back together");
        }
    }
}
