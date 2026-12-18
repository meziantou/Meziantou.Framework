using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.CorpusGenerator.Common;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    private static readonly IccRenderingIntent[] IccIntents = [IccRenderingIntent.Perceptual, IccRenderingIntent.RelativeColorimetric, IccRenderingIntent.Saturation, IccRenderingIntent.AbsoluteColorimetric];

    /// <summary>
    /// The transforms of a profile read from the input to sRGB (or sRGB gray), from it, and to itself, with any rendering
    /// intent and black point compensation: a transform is refused with <see cref="InvalidImageContentException"/> or
    /// <see cref="UnsupportedImageFeatureException"/>, or has 1, 3 or 4 channels on both sides and converts floating-point,
    /// 8-bit and 16-bit samples, the floating-point ones into [0, 1]. Colors converted in one call (in several batches, with
    /// the cache of the 8-bit colors and the decoded entries of the lookup tables charged to a scope) are the colors
    /// converted one at a time with another transform, and releasing the tables returns the scope to zero. The colors of a
    /// named color profile are found by their name and convert to sRGB in [0, 1]. The input is a byte of options (bits 0
    /// and 1: the intent, bit 2: black point compensation, bit 3: the size field of the header is kept as it is instead of
    /// being the length of the input, so that the changes of length reach the tags), then the profile.
    /// </summary>
    [FuzzTarget("imaging-icc-transform", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetIccTransformSeeds))]
    [FuzzDictionary(nameof(IccTokens))]
    internal static void IccTransformTarget(byte options, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        if ((options & 8) == 0 && bytes.Length >= 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length);
        }

        var profile = new IccProfile(new MetadataBlob(bytes));
        _ = (profile.ColorSpace, profile.ProfileClass, profile.Version, profile.RenderingIntent);
        var transformOptions = new IccColorTransformOptions { Intent = IccIntents[options & 3], BlackPointCompensation = (options & 4) != 0 };
        if (profile.ProfileClass == IccProfileClass.NamedColor)
        {
            CheckIccNamedColors(profile, transformOptions);
            return;
        }

        var other = profile.ColorSpace == IccProfileColorSpace.Gray ? IccProfile.SrgbGray : IccProfile.Srgb;
        foreach (var (source, destination) in (ReadOnlySpan<(IccProfile, IccProfile)>)[(profile, other), (other, profile), (profile, profile)])
        {
            IccColorTransform transform;
            try
            {
                transform = IccColorTransform.Create(source, destination, transformOptions);
            }
            catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException)
            {
                continue;
            }

            FuzzAssert.True(transform.SourceChannelCount is 1 or 3 or 4 && transform.DestinationChannelCount is 1 or 3 or 4, $"The transform has {transform.SourceChannelCount} source and {transform.DestinationChannelCount} destination channels");
            CheckIccSamples(transform);
            CheckIccBatches(source, destination, transformOptions);
        }
    }

    private static void CheckIccNamedColors(IccProfile profile, IccColorTransformOptions options)
    {
        IccNamedColorTransform transform;
        try
        {
            transform = IccNamedColorTransform.Create(profile, IccProfile.Srgb, options);
        }
        catch (Exception exception) when (exception is InvalidImageContentException or UnsupportedImageFeatureException)
        {
            return;
        }

        var colors = transform.Colors;
        Span<float> rgb = stackalloc float[3];
        for (var i = 0; i < Math.Min(colors.Count, 256); i++)
        {
            var color = colors[i];
            FuzzAssert.Equal(colors.DeviceChannelCount, color.DeviceValues.Count, "The device values of a named color");
            var index = colors.IndexOf(color.Name);
            FuzzAssert.True(index >= 0 && index <= i, $"The named color {i} is found at {index} by its name");
            transform.Convert(color, rgb);
            foreach (var value in rgb)
            {
                FuzzAssert.True(value is >= 0f and <= 1f, $"The named color {i} converts to {value}, outside [0, 1]");
            }
        }
    }

    /// <summary>Converts both ends, a mid value and a few other colors, as floating-point, 8-bit and 16-bit samples.</summary>
    private static void CheckIccSamples(IccColorTransform transform)
    {
        const int Colors = 24;
        var sourceChannels = transform.SourceChannelCount;
        var floats = new float[Colors * sourceChannels];
        var bytes = new byte[floats.Length];
        var words = new ushort[floats.Length];
        var state = 0x9E3779B9u;
        for (var i = 0; i < floats.Length; i++)
        {
            state = (state * 1664525) + 1013904223;
            var value = (i / sourceChannels) switch
            {
                0 => 0f,
                1 => 1f,
                2 => 0.5f,
                _ => (state >> 8) / (float)(1 << 24),
            };
            floats[i] = value;
            bytes[i] = (byte)(value * 255);
            words[i] = (ushort)(value * 65535);
        }

        var converted = new float[Colors * transform.DestinationChannelCount];
        transform.Convert(floats, converted);
        foreach (var value in converted)
        {
            FuzzAssert.True(value is >= 0f and <= 1f, $"A converted floating-point sample is {value}, outside [0, 1]");
        }

        transform.Convert(bytes, new byte[Colors * transform.DestinationChannelCount]);
        transform.Convert(words, new ushort[Colors * transform.DestinationChannelCount]);
    }

    /// <summary>
    /// Converts 8-bit and 16-bit colors in one call, through the pipeline bound to a scope, and one color at a time with
    /// another transform: the samples are the same, and releasing the tables returns the scope to zero.
    /// </summary>
    private static void CheckIccBatches(IccProfile source, IccProfile destination, IccColorTransformOptions options)
    {
        var all = IccColorTransform.Create(source, destination, options);
        var single = IccColorTransform.Create(source, destination, options);

        // Runs of one color and colors on the faces of the cells (0 and the maximum), then other colors
        const int Colors = 300;
        var sourceChannels = all.SourceChannelCount;
        var destinationChannels = all.DestinationChannelCount;
        var bytes = new byte[Colors * sourceChannels];
        var words = new ushort[bytes.Length];
        var state = 0x2545F491u;
        for (var i = 0; i < bytes.Length; i++)
        {
            state = (state * 1664525) + 1013904223;
            var color = i / sourceChannels;
            var value = color < 40 ? (color / 8 * 37) + (i % sourceChannels) : (state >> 29) switch { 0 => 0, 1 => 255, _ => (int)(state >> 24) };
            bytes[i] = (byte)value;
            words[i] = (ushort)((value * 257) ^ (state & 0x3F));
        }

        var expectedBytes = new byte[Colors * destinationChannels];
        var expectedWords = new ushort[expectedBytes.Length];
        for (var i = 0; i < Colors; i++)
        {
            single.Convert(bytes.AsSpan(i * sourceChannels, sourceChannels), expectedBytes.AsSpan(i * destinationChannels, destinationChannels));
            single.Convert(words.AsSpan(i * sourceChannels, sourceChannels), expectedWords.AsSpan(i * destinationChannels, destinationChannels));
        }

        var scope = new AllocationScope(new ImageResourceLimits());
        var pipeline = all.Pipeline.BindLookupTables(scope);
        try
        {
            var actualBytes = new byte[expectedBytes.Length];
            var actualWords = new ushort[expectedWords.Length];
            ColorConversionKernels.Convert<byte, IccByteSample>(pipeline, bytes, actualBytes, sourceChannels, destinationChannels);
            ColorConversionKernels.Convert<ushort, IccUInt16Sample>(pipeline, words, actualWords, sourceChannels, destinationChannels);
            FuzzAssert.True(actualBytes.AsSpan().SequenceEqual(expectedBytes), "8-bit colors converted in one call differ from the colors converted one at a time");
            FuzzAssert.True(actualWords.AsSpan().SequenceEqual(expectedWords), "16-bit colors converted in one call differ from the colors converted one at a time");
        }
        finally
        {
            pipeline.ReleaseLookupTables();
        }

        FuzzAssert.Equal(0L, scope.LiveBytes, "The bytes charged to the scope once the lookup tables are released");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIccTransformSeeds()
    {
        // Every profile with each intent, with and without black point compensation; the tag types of the synthetic profiles
        // of the unit tests that the corpus does not have: named colors in XYZ, a gray printer of lutAToB tags, device links,
        // abstract profiles, and a matrix profile with lookup tables
        IEnumerable<(string Name, byte[] Data)> profiles =
        [
            .. GetIccSeeds(),
            ("builtin-srgb", IccProfile.Srgb.Data.ToArray()),
            ("builtin-srgb-gray", IccProfile.SrgbGray.Data.ToArray()),
            ("synthetic-named-xyz-v4", IccProfileBuilder.NamedColorXyzV4()),
            ("synthetic-gray-printer-mab", IccProfileBuilder.GrayPrinterLutAToB()),
            ("synthetic-rgb-cmyk-link-lut16", IccProfileBuilder.RgbToCmykDeviceLinkLut16()),
            ("synthetic-cmyk-rgb-link-mab", IccProfileBuilder.CmykToRgbDeviceLinkLutAToB()),
            ("synthetic-lab-abstract-mab", IccProfileBuilder.LabAbstractLutAToB()),
            ("synthetic-xyz-abstract-lut16", IccProfileBuilder.XyzAbstractLut16()),
            ("synthetic-matrix-with-luts", IccProfileBuilder.MatrixWithLookupTables()),
        ];
        foreach (var (name, data) in profiles)
        {
            for (var variant = 0; variant < 8; variant++)
            {
                yield return ($"{name}-{variant}", [(byte)variant, .. data]);
            }
        }
    }
}
