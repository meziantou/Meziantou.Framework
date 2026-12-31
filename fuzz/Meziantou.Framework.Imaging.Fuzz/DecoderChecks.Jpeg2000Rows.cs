using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

internal static partial class DecoderChecks
{
    /// <summary>
    /// Checks that the tiles of a JPEG 2000 file rebuilt row by row (<see cref="Jpeg2000TileRows"/>) give the pixels, or the
    /// error, of whole planes, which is how several workers rebuild them, and that neither keeps a buffer.
    /// </summary>
    public static void CheckJpeg2000Rows(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        if (Image.DetectFormat(input) != ImageFormat.Jpeg2000)
            return;

        using var audit = new PoolAudit();
        Outcome<DecodedSummary> planes;
        Outcome<DecodedSummary> rows;
        Jpeg2000Workers.TestIgnoreMinimumSize = true;
        try
        {
            planes = Decode(workers: 2);
        }
        finally
        {
            Jpeg2000Workers.TestIgnoreMinimumSize = false;
        }

        audit.AssertClean("the decoding by planes");
        Jpeg2000TileRows.TestIgnoreMemory = true;
        try
        {
            rows = Decode(workers: 1);
        }
        finally
        {
            Jpeg2000TileRows.TestIgnoreMemory = false;
        }

        audit.AssertClean("the decoding by rows");

        // The rows and the planes do not need the same memory
        if (planes.Exception is ImageResourceLimitException || rows.Exception is ImageResourceLimitException)
            return;

        FuzzAssert.True(planes.Succeeded == rows.Succeeded && planes.Exception?.GetType() == rows.Exception?.GetType() && planes.Exception?.Message == rows.Exception?.Message, $"The planes: {Describe(planes.Exception)}, the rows: {Describe(rows.Exception)}");
        FuzzAssert.True(!planes.Succeeded || planes.Value!.Matches(rows.Value!), $"The pixels of the rows ({rows.Value}) are not those of the planes ({planes.Value})");

        Outcome<DecodedSummary> Decode(int workers) => Run(() =>
        {
            var configuration = new ImageConfiguration { Limits = Configuration.Limits, MaxDegreeOfParallelism = workers };
            using var image = Image.Load(input, new ImageDecodeOptions { Configuration = configuration, Conversion = DecodeOptions.Conversion });
            return DecodedSummary.Capture(image);
        });
    }
}
