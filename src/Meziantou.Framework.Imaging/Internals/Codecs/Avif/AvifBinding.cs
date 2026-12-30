namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The AVIF format in the HEIF container layer: images coded with AV1 (AV1 Image File Format, and AV1 Codec ISO Media File
/// Format Binding for the configuration record).
/// </summary>
internal sealed class AvifBinding : HeifCodecBinding
{
    private AvifBinding()
    {
    }

    public static AvifBinding Instance { get; } = new();

    public override ImageFormat Format => ImageFormat.Avif;

    public override string Name => "AVIF";

    public override string CodecName => "AV1";

    public override uint ConfigurationBoxType => HeifFormat.Av1C;

    public override HeifContainerFeatures ContainerFeatures => HeifContainerFeatures.PremultipliedAlpha | HeifContainerFeatures.DerivedImages | HeifContainerFeatures.EditLists | HeifContainerFeatures.Fragments | HeifContainerFeatures.ExtendedMatrices | HeifContainerFeatures.SequenceOrientation | HeifContainerFeatures.DisplayMetadata;

    public override bool IsImageBrand(uint brand) => brand is HeifFormat.Avif;

    public override bool IsSequenceBrand(uint brand) => brand is HeifFormat.Avis;

    public override bool IsCodedItemType(uint type) => type is HeifFormat.Av01;

    public override bool IsSampleEntryType(uint type) => type is HeifFormat.Av01;

    public override bool IsAlphaAuxiliaryType(ReadOnlySpan<byte> auxiliaryType) => auxiliaryType.SequenceEqual(HeifFormat.AlphaAuxiliaryType);

    public override PixelFormat GetDefaultPixelFormat(bool isMonochrome, bool hasAlpha, int bitDepth) => DefaultPixelFormats.ForAvif(isMonochrome, hasAlpha, bitDepth);

    // AV1 Codec ISO Media File Format Binding, section 2.3 "AV1 Codec Configuration Box"
    public override HeifSampleFormat ReadConfigurationRecord(ref HeifBoxReader reader)
    {
        if (reader.ReadByte() is not 0x81)
            throw Invalid("the AV1 configuration record is not valid.");

        var profile = reader.ReadByte() >> 5;
        var flags = reader.ReadByte();
        var presentation = reader.ReadByte();
        var highBitDepth = (flags & 0x40) is not 0;
        var twelveBit = (flags & 0x20) is not 0;
        var isMonochrome = (flags & 0x10) is not 0;
        var subsamplingX = (flags >> 3) & 1;
        var subsamplingY = (flags >> 2) & 1;

        // AV1 specification, section 5.5.2 "Color config syntax": the depths and the subsamplings of each profile
        if (profile > 2 || (twelveBit && (profile is not 2 || !highBitDepth)))
            throw Invalid("the AV1 configuration record has a reserved profile or a bit depth that its profile does not have.");

        var isValidSampling = (profile, isMonochrome) switch
        {
            (1, true) => false,
            (_, true) => (subsamplingX, subsamplingY) is (1, 1),
            (0, _) => (subsamplingX, subsamplingY) is (1, 1),
            (1, _) => (subsamplingX, subsamplingY) is (0, 0),
            _ => twelveBit ? (subsamplingX, subsamplingY) is not (0, 1) : (subsamplingX, subsamplingY) is (1, 0),
        };
        if (!isValidSampling)
            throw Invalid("the AV1 configuration record has a chroma subsampling that its profile does not have.");

        // The delay is four bits, which are reserved without it
        if ((presentation & 0xE0) is not 0 || ((presentation & 0x10) is 0 && (presentation & 0x0F) is not 0))
            throw Invalid("the AV1 configuration record has reserved bits that are not zero.");

        return new HeifSampleFormat(highBitDepth ? (twelveBit ? 12 : 10) : 8, isMonochrome, subsamplingX, subsamplingY);
    }

    public override bool TryReadItemProperty(uint type, ref HeifBoxReader reader, bool isCodedItem, HeifCodedImage image)
    {
        switch (type)
        {
            case HeifFormat.A1op:
            {
                // The index is verified against the operating points of the sequence header when it is read
                var operatingPoint = reader.ReadByte();
                if (isCodedItem)
                    image.OperatingPoints[0] = operatingPoint;
                else if (operatingPoint is not 0)
                    throw Invalid("a derived image selects an operating point.");

                return true;
            }

            case HeifFormat.Lsel:
            {
                // 0xFFFF: every layer may be rendered while the data arrive, and the last one is the image
                var layer = reader.ReadUInt16();
                if (layer is 0xFFFF)
                    return true;

                if (layer > Av1ObuHeader.MaxSpatialId)
                    throw Invalid("an image selects a layer that AV1 does not have.");

                if (!isCodedItem)
                    throw Invalid("a derived image selects a layer.");

                image.Layers[0] = layer;
                return true;
            }

            case HeifFormat.A1lx:
                return true;
            default:
                return false;
        }
    }

    // Looks for the sequence header that ReadSequenceHeader reads in the first bytes of a bitstream: the last one before the
    // first frame header, which the first frame is decoded with. The configuration record of AV1 may repeat it, but the
    // bitstream always has it. The header is whole when the first frame header that follows a sequence header starts: a
    // sequence header that a later one replaces does not describe the image (fuzz regression)
    public override bool? TryLocateBitstreamHeader(ReadOnlySpan<byte> configuration, ReadOnlySpan<byte> data, out int end)
    {
        end = 0;
        var offset = 0;
        var hasSequenceHeader = false;
        while (offset < data.Length)
        {
            // AV1 specification, section 5.3.2 "OBU header syntax": only the last unit of the data may have no size field
            var header = data[offset];
            if ((header & 0x80) is not 0)
                return false;

            var type = (header >> 3) & 15;
            if (hasSequenceHeader && type is Av1Constants.ObuFrameHeader or Av1Constants.ObuFrame)
            {
                end = offset;
                return true;
            }

            if ((header & 0x02) is 0)
                return false;

            var position = offset + 1 + ((header >> 2) & 1);
            long size = 0;
            var shift = 0;
            while (true)
            {
                if (position >= data.Length)
                    return null;

                var value = data[position++];
                size |= (long)(value & 0x7F) << shift;
                if ((value & 0x80) is 0)
                    break;

                shift += 7;
                if (shift > 28)
                    return false;
            }

            var next = position + size;
            if (next > int.MaxValue)
                return false;

            hasSequenceHeader |= type is Av1Constants.ObuSequenceHeader;
            offset = (int)next;
        }

        return null;
    }

    public override HeifBitstreamFormat ReadBitstreamFormatOfData(AllocationScope scope, ReadOnlySpan<byte> configuration, ReadOnlySpan<byte> data, int operatingPoint)
        => ToBitstreamFormat(ReadSequenceHeader(data, operatingPoint));

    public override HeifDecodeObserver CreateDecodeObserver(ImageDecodeRequest request, ImageCodecContext context)
        => ImageDecoderSwitches.Avif ? new AvifDecoder(request, context) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Avif);

    public override uint CodedItemType => HeifFormat.Av01;

    public override uint SampleEntryType => HeifFormat.Av01;

    public override ReadOnlySpan<byte> AlphaAuxiliaryTypeToWrite => HeifFormat.AlphaAuxiliaryType;

    public override void WriteFileTypeBrands(HeifBoxWriter writer, bool isSequence, HeifStreamDescription color, HeifStreamDescription? alpha)
    {
        writer.WriteUInt32(isSequence ? HeifFormat.Avis : HeifFormat.Avif);
        writer.WriteUInt32(0);
        writer.WriteUInt32(HeifFormat.Avif);
        if (isSequence)
        {
            writer.WriteUInt32(HeifFormat.Avis);
            writer.WriteUInt32(HeifFormat.Msf1);
            writer.WriteUInt32(HeifFormat.Iso8);
        }

        writer.WriteUInt32(HeifFormat.Mif1);
        writer.WriteUInt32(HeifFormat.Miaf);
        if (GetProfileBrand(((AvifStreamDescription)color).Sequence, ((AvifStreamDescription?)alpha)?.Sequence) is { } brand)
            writer.WriteUInt32(brand);
    }

    public override HeifPictureEncoder CreatePictureEncoder(AllocationScope scope, in HeifPictureSettings settings) => new AvifPictureEncoder(scope, settings);

    // AV1 Image File Format specification, section 8 "Profiles": the Baseline profile holds AV1 Main profile images up to
    // level 5.1, the Advanced profile AV1 High profile images up to level 6.0
    private static uint? GetProfileBrand(Av1SequenceHeader color, Av1SequenceHeader? alpha)
    {
        var profile = Math.Max(color.Profile, alpha?.Profile ?? 0);
        var level = Math.Max(color.GetOperatingPoint(0).LevelIndex, alpha?.GetOperatingPoint(0).LevelIndex ?? 0);
        return profile switch
        {
            0 when level <= Av1Levels.Level51 => HeifFormat.MA1B,
            1 when level <= Av1Levels.Level60 => HeifFormat.MA1A,
            _ => null,
        };
    }

    /// <summary>
    /// Reads the sequence header of the data of a coded item or of a sample, for an operating point: the one the first frame
    /// is decoded with, which is the last of the sequence headers before the first frame header, as for the decoder.
    /// </summary>
    /// <exception cref="InvalidImageContentException">The data have no sequence header, or it does not have the operating point.</exception>
    public static Av1SequenceHeader ReadSequenceHeader(ReadOnlySpan<byte> data, int operatingPoint = 0)
    {
        Av1SequenceHeader? sequence = null;
        while (!data.IsEmpty)
        {
            var obu = Av1ObuHeader.Read(data);
            if (obu.Type is Av1Constants.ObuSequenceHeader)
            {
                sequence = Av1SequenceHeader.Parse(data.Slice(obu.HeaderLength, obu.PayloadLength), operatingPoint);
            }
            else if (sequence is not null && obu.Type is Av1Constants.ObuFrameHeader or Av1Constants.ObuFrame)
            {
                break;
            }

            data = data[obu.TotalLength..];
        }

        return sequence ?? throw Instance.Invalid("an AV1 image has no sequence header.");
    }

    /// <summary>Gets the sample format and the color description of a sequence header.</summary>
    public static HeifBitstreamFormat ToBitstreamFormat(Av1SequenceHeader sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        return new HeifBitstreamFormat(
            sequence.BitDepth,
            sequence.Monochrome,
            sequence.SubsamplingX,
            sequence.SubsamplingY,
            sequence.ChromaSamplePosition,
            sequence.MatrixCoefficients,
            sequence.FullRange,
            sequence.ColorDescriptionPresent,
            sequence.ColorPrimaries,
            sequence.TransferCharacteristics);
    }
}
