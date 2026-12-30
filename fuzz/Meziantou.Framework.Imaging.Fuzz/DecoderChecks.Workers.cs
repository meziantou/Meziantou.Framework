using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

internal static partial class DecoderChecks
{
    /// <summary>
    /// Checks that several workers decode the pixels, or report the error, of one worker, in the default pixel format, in
    /// <see cref="Rgba64"/> or in <see cref="RgbaFloat"/>, and that no worker keeps a buffer.
    /// </summary>
    public static void CheckWorkers(ReadOnlySpan<byte> data, ImageFormat[] formats)
    {
        var input = data.ToArray();
        if (Array.IndexOf(formats, Image.DetectFormat(input)) < 0)
            return;

        using var audit = new PoolAudit();
        var variant = GetVariant(input);
        var expected = Decode(workers: 1);
        audit.AssertClean("the decoding by one worker");
        foreach (var workers in (ReadOnlySpan<int>)[2, 5])
        {
            var actual = Decode(workers);
            audit.AssertClean("the decoding by several workers");

            // The memory of the workers counts for the live-allocation limit, and the workers share the budget of repeated work
            if (expected.Exception is ImageResourceLimitException || actual.Exception is ImageResourceLimitException)
                continue;

            FuzzAssert.True(expected.Succeeded == actual.Succeeded && expected.Exception?.GetType() == actual.Exception?.GetType() && expected.Exception?.Message == actual.Exception?.Message, $"One worker {Describe(expected.Exception)}, {workers} workers: {Describe(actual.Exception)}");
            FuzzAssert.True(!expected.Succeeded || expected.Value!.Matches(actual.Value!), $"The pixels of {workers} workers ({actual.Value}) are not those of one ({expected.Value})");
        }

        Outcome<DecodedSummary> Decode(int workers) => Run(() =>
        {
            var options = new ImageDecodeOptions
            {
                Configuration = new ImageConfiguration { Limits = Configuration.Limits, MaxDegreeOfParallelism = workers },
                Conversion = DecodeOptions.Conversion,
            };
            using var image = (variant % 3) switch
            {
                0 => Image.Load(input, options),
                1 => Image.Load<Rgba64>(input, options),
                _ => Image.Load<RgbaFloat>(input, options),
            };
            return DecodedSummary.Capture(image);
        });
    }
}
