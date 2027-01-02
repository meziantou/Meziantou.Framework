namespace Meziantou.Framework.Imaging.TestHarness.JpegXr;

/// <summary>The header of an image plane (IMAGE_PLANE_HEADER, ITU-T T.832 clause 8.4) whose only band is the DC one.</summary>
public sealed class JpegXrPlane
{
    /// <summary>Gets or sets INTERNAL_CLR_FMT: 0 for one component, 1 for 4:2:0, 2 for 4:2:2, 3 for 4:4:4, 4 for YUVK, 6 for independent components.</summary>
    public int ColorFormat { get; set; }

    /// <summary>Gets or sets NUM_COMPONENTS, for the color format 6.</summary>
    public int Components { get; set; } = 1;

    public bool Scaled { get; set; }

    /// <summary>Gets or sets BANDS_PRESENT: 3 for the DC band only.</summary>
    public int Bands { get; set; } = 3;

    /// <summary>Gets or sets SHIFT_BITS, or LEN_MANTISSA for floating-point samples.</summary>
    public int ShiftOrMantissa { get; set; }

    public int ExponentBias { get; set; }

    /// <summary>Gets or sets the quantization parameter of the DC band: 48 is the factor 16, which makes a coefficient the value of its samples.</summary>
    public int DcQuantizer { get; set; } = 48;

    internal int ComponentCount => ColorFormat switch { 0 => 1, 4 => 4, 6 => Components, _ => 3 };

    internal bool HasPresenceCode => ColorFormat is 1 or 2 or 3;

    internal void WriteHeader(JpegXrBitWriter writer, int bitDepth)
    {
        writer.Write((uint)ColorFormat, 3);
        writer.Write(Scaled);
        writer.Write((uint)Bands, 4);
        if (HasPresenceCode)
        {
            writer.Write(0, 8);
        }
        else if (ColorFormat == 6)
        {
            writer.Write((uint)(Components - 1), 4);
            writer.Write(0, 4);
        }

        if (bitDepth is 2 or 3 or 6)
        {
            writer.Write((uint)ShiftOrMantissa, 8);
        }
        else if (bitDepth == 7)
        {
            writer.Write((uint)ShiftOrMantissa, 8);
            writer.Write((uint)ExponentBias & 0xFF, 8);
        }

        // DC_IMAGE_PLANE_UNIFORM_FLAG, then the same parameter for all the components (COMPONENT_MODE 0)
        writer.Write(true);
        if (ComponentCount > 1)
        {
            writer.Write(0, 2);
        }

        writer.Write((uint)DcQuantizer, 8);

        // The low-pass band, then the high-pass one, have a quantization parameter of 1, the factor 1
        for (var band = 0; band < Math.Min(3 - Bands, 2); band++)
        {
            writer.Write(false);
            writer.Write(true);
            if (ComponentCount > 1)
            {
                writer.Write(0, 2);
            }

            writer.Write(1, 8);
        }

        writer.Align();
    }
}
