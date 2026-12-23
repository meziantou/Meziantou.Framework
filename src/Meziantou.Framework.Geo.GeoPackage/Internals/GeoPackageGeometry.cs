using System.Buffers.Binary;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// The geometries of GeoPackage (standard GeoPackageBinary): <c>GP</c>, a version, flags, the SRS id, an optional
/// envelope, then the WKB of the geometry.
/// </summary>
internal static class GeoPackageGeometry
{
    private const byte EmptyFlag = 0b0001_0000;
    private const byte ExtendedFlag = 0b0010_0000;

    /// <summary>The end of the bounds in the envelope: the header, then minx, maxx, miny and maxy.</summary>
    public const int EnvelopeEnd = 8 + (4 * sizeof(double));

    /// <summary>Reads the bounds that the envelope of a geometry gives, from the first <see cref="EnvelopeEnd"/> bytes of the geometry.</summary>
    /// <returns><see langword="false"/> when the geometry has no envelope, or one that cannot be its bounds: the geometry must then be read.</returns>
    public static bool TryReadEnvelope(ReadOnlySpan<byte> data, out GeoBounds envelope)
    {
        envelope = default;
        if (data.Length < EnvelopeEnd || data[0] != 'G' || data[1] != 'P' || data[2] != 0)
            return false;

        var flags = data[3];
        if ((flags & (EmptyFlag | ExtendedFlag)) != 0 || ((flags >> 1) & 0b111) is 0 or > 4)
            return false;

        var isLittleEndian = (flags & 1) != 0;
        var (minX, maxX, minY, maxY) = (ReadDouble(data, 0), ReadDouble(data, 1), ReadDouble(data, 2), ReadDouble(data, 3));
        if (!(double.IsFinite(minX) && double.IsFinite(maxX) && double.IsFinite(minY) && double.IsFinite(maxY) && minX <= maxX && minY <= maxY))
            return false;

        envelope = new GeoBounds(minX, minY, maxX, maxY);
        return true;

        double ReadDouble(ReadOnlySpan<byte> data, int index)
        {
            var value = data.Slice(8 + (index * sizeof(double)), sizeof(double));
            return isLittleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(value) : BinaryPrimitives.ReadDoubleBigEndian(value);
        }
    }

    /// <summary>Reads a geometry; an empty geometry is <see langword="null"/>.</summary>
    public static GeoGeometry? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || data[0] != 'G' || data[1] != 'P')
            throw new FormatException("The geometry is not a GeoPackage geometry: it does not start with 'GP'.");

        if (data[2] != 0)
            throw new FormatException($"The version {data[2]} of the GeoPackage geometry is not supported.");

        var flags = data[3];
        if ((flags & ExtendedFlag) != 0)
            throw new FormatException("The extended GeoPackage geometries are not supported.");

        if ((flags & EmptyFlag) != 0)
            return null;

        var envelopeSize = ((flags >> 1) & 0b111) switch
        {
            0 => 0,
            1 => 32,
            2 or 3 => 48,
            4 => 64,
            var indicator => throw new FormatException($"The envelope contents indicator {indicator} of the GeoPackage geometry is not valid."),
        };

        if (data.Length < 8 + envelopeSize)
            throw new FormatException("The GeoPackage geometry is truncated.");

        return WellKnownBinary.Read(data[(8 + envelopeSize)..]);
    }
}
