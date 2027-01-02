namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The header of an image plane of a JPEG XR codestream (IMAGE_PLANE_HEADER, ITU-T T.832 clause 8.4).</summary>
internal sealed class JpegXrPlaneHeader
{
    // The values that jxrlib chooses for single-precision samples
    private const int WrittenMantissaLength = 13;
    private const int WrittenExponentBias = 4;

    private byte[] _lowFrequencyIndexes = [];
    private byte[] _highPassIndexes = [];

    private JpegXrPlaneHeader(JpegXrInternalColorFormat colorFormat)
    {
        ColorFormat = colorFormat;
    }

    public JpegXrInternalColorFormat ColorFormat { get; }

    public int ComponentCount { get; private init; }

    /// <summary>Gets a value indicating whether the transform computes with 3 more bits than the samples.</summary>
    public bool IsScaled { get; private init; }

    /// <summary>Gets the number of coded bands: DC, low-pass, high-pass and flexbits.</summary>
    public int BandCount { get; private init; }

    public bool HasLowPass => BandCount >= 2;

    public bool HasHighPass => BandCount >= 3;

    public bool HasFlexbits => BandCount >= 4;

    /// <summary>Gets a value indicating whether the chroma components are halved horizontally.</summary>
    public bool IsSubsampled => ColorFormat is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422;

    /// <summary>Gets a value indicating whether the coefficients are all stored and none is quantized: the plane then decodes to the exact samples of its source.</summary>
    public bool IsLossless => !IsScaled && HasFlexbits && IsDcUniform && IsLowPassUniform && IsHighPassUniform && Quantizers.IsLossless;

    /// <summary>Gets the number of low-order bits that the samples do not store.</summary>
    public int ShiftBits { get; private set; }

    /// <summary>Gets the number of bits of the mantissa of the floating-point samples.</summary>
    public int MantissaLength { get; private set; }

    public int ExponentBias { get; private set; }

    /// <summary>Gets the quantizers of every tile; the bands whose quantizers are not uniform are read from each tile.</summary>
    public JpegXrQuantizers Quantizers { get; private set; } = null!;

    public bool IsDcUniform { get; private set; }

    public bool IsLowPassUniform { get; private set; } = true;

    public bool IsHighPassUniform { get; private set; } = true;

    /// <summary>Creates the header of a plane to write, with every band and uniform quantizers.</summary>
    /// <param name="colorFormat">The color format of the components.</param>
    /// <param name="isScaled">Whether the transform computes with 3 more bits than the samples.</param>
    /// <param name="lowFrequency">The quantization parameter of the DC and low-pass coefficients of each component.</param>
    /// <param name="highPass">The quantization parameter of the high-pass coefficients of each component.</param>
    public static JpegXrPlaneHeader Create(JpegXrInternalColorFormat colorFormat, bool isScaled, byte[] lowFrequency, byte[] highPass)
    {
        var header = new JpegXrPlaneHeader(colorFormat)
        {
            ComponentCount = lowFrequency.Length,
            IsScaled = isScaled,
            BandCount = 4,
            _lowFrequencyIndexes = lowFrequency,
            _highPassIndexes = highPass,
            MantissaLength = WrittenMantissaLength,
            ExponentBias = WrittenExponentBias,
            Quantizers = new JpegXrQuantizers(lowFrequency.Length, isScaled),
            IsDcUniform = true,
        };
        header.Quantizers.Set(lowFrequency, highPass);
        return header;
    }

    /// <summary>Writes a header made by <see cref="Create"/>.</summary>
    public void Write(JpegXrBitstreamWriter writer, JpegXrBitDepth bitDepth)
    {
        writer.Write((uint)ColorFormat, 3);
        writer.Write(IsScaled);
        writer.Write(0, 4);
        if (ColorFormat is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422 or JpegXrInternalColorFormat.Yuv444)
        {
            writer.Write(0, 8);
        }

        if (bitDepth == JpegXrBitDepth.UInt16)
        {
            writer.Write(0, 8);
        }
        else if (bitDepth == JpegXrBitDepth.Float)
        {
            writer.Write((uint)MantissaLength, 8);
            writer.Write((byte)(sbyte)ExponentBias, 8);
        }

        // DC_IMAGE_PLANE_UNIFORM_FLAG; then, for the other bands, whether they use the parameters of the previous one, and
        // whether their own are uniform
        writer.Write(true);
        JpegXrQuantizers.WriteIndexes(writer, _lowFrequencyIndexes);
        writer.Write(1, 2);
        JpegXrQuantizers.WriteIndexes(writer, _lowFrequencyIndexes);
        writer.Write(1, 2);
        JpegXrQuantizers.WriteIndexes(writer, _highPassIndexes);
        writer.Align();
    }

    public static JpegXrPlaneHeader Read(JpegXrBitReader reader, JpegXrBitDepth bitDepth, bool isAlpha)
    {
        var colorFormat = (JpegXrInternalColorFormat)reader.Read(3);
        if (colorFormat is not (<= JpegXrInternalColorFormat.Yuvk or JpegXrInternalColorFormat.Components))
            throw JpegXrFormat.Invalid("The internal color format of the JPEG XR image is reserved.");

        if (isAlpha && colorFormat != JpegXrInternalColorFormat.Gray)
            throw JpegXrFormat.Invalid("The alpha plane of the JPEG XR image has several components.");

        var isScaled = reader.ReadBoolean();
        var bands = (int)reader.Read(4);
        if (bands > 3)
            throw JpegXrFormat.Invalid("The bands of the JPEG XR image are reserved.");

        var componentCount = 1;
        switch (colorFormat)
        {
            case JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422 or JpegXrInternalColorFormat.Yuv444:
                // The position of the chroma samples, which only matters to an upsampling filter that the format does not specify
                reader.Skip(8);
                componentCount = 3;
                break;
            case JpegXrInternalColorFormat.Yuvk:
                componentCount = 4;
                break;
            case JpegXrInternalColorFormat.Components:
                componentCount = (int)reader.Read(4) + 1;
                if (componentCount == 16)
                {
                    componentCount = (int)reader.Read(12) + 16;
                }
                else
                {
                    reader.Skip(4);
                }

                if (componentCount > 16)
                    throw JpegXrFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The JPEG XR image has {componentCount} components, which are not supported."), string.Create(CultureInfo.InvariantCulture, $"JPEG XR components: {componentCount}"));

                break;
        }

        var header = new JpegXrPlaneHeader(colorFormat)
        {
            ComponentCount = componentCount,
            IsScaled = isScaled,
            BandCount = 4 - bands,
        };
        if (bitDepth is JpegXrBitDepth.UInt16 or JpegXrBitDepth.Fixed16 or JpegXrBitDepth.Fixed32)
        {
            header.ShiftBits = (int)reader.Read(8);
            if (header.ShiftBits >= (bitDepth == JpegXrBitDepth.Fixed32 ? 32 : 16))
                throw JpegXrFormat.Invalid("The JPEG XR image shifts its samples by more bits than they have.");
        }
        else if (bitDepth == JpegXrBitDepth.Float)
        {
            header.MantissaLength = (int)reader.Read(8);
            header.ExponentBias = (sbyte)reader.Read(8);
            if (header.MantissaLength > 23)
                throw JpegXrFormat.Invalid("The mantissa of the samples of the JPEG XR image has more than 23 bits.");
        }

        header.ReadQuantizers(reader);
        reader.AlignToByte();
        return header;
    }

    private void ReadQuantizers(JpegXrBitReader reader)
    {
        Quantizers = new JpegXrQuantizers(ComponentCount, IsScaled);
        IsDcUniform = reader.ReadBoolean();
        if (IsDcUniform)
        {
            Quantizers.ReadDc(reader);
        }

        if (!HasLowPass)
            return;

        // T.832 reserves the flags that reuse the quantizers of the previous band, which must be 0; jxrlib accepts one of them
        var usesDc = reader.ReadBoolean();
        if (usesDc)
        {
            IsLowPassUniform = IsDcUniform;
            Quantizers.UseDcForLowPass();
        }
        else
        {
            IsLowPassUniform = reader.ReadBoolean();
            if (IsLowPassUniform)
            {
                Quantizers.ReadLowPass(reader, 1);
            }
        }

        if (!HasHighPass)
            return;

        if (reader.ReadBoolean())
        {
            if (usesDc)
                throw JpegXrFormat.Invalid("The quantizers of the JPEG XR image are not valid.");

            IsHighPassUniform = IsLowPassUniform;
            Quantizers.UseLowPassForHighPass();
        }
        else
        {
            IsHighPassUniform = reader.ReadBoolean();
            if (IsHighPassUniform)
            {
                Quantizers.ReadHighPass(reader, 1);
            }
        }
    }
}
