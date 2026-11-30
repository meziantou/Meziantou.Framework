using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo;

/// <summary>Reads FIT, the binary format of the activities and courses of Garmin, Wahoo, Suunto, Coros and other sports devices.</summary>
/// <remarks>
/// <para>
/// The reader returns one feature per session of an activity, or a single one when the file has no session, such as a
/// course: a <see cref="GeoMultiLineString"/> with one line per segment. A pause of the timer ends a segment. A record
/// belongs to the last session that starts before it, or to the first session when none does. A course point is a
/// <see cref="GeoPoint"/>. The altitude and the time (UTC) of a record are the <see cref="GeoPosition.Altitude"/> and the
/// <see cref="GeoPosition.Time"/> of its position. The heart rate, the cadence, the power, the temperature, the speed and
/// the distance are the columns of <see cref="GeoFeature.PositionData"/>, named by the constants of
/// <see cref="GeoPositionData"/>.
/// </para>
/// <para>
/// The properties are the ones of <see cref="Gpx"/>, so <see cref="Gpx.Write"/> can write the features:
/// <see cref="Gpx.TypePropertyName"/> (<c>trk</c> or <c>wpt</c>), the <c>name</c> of a course or of a course point, the
/// <c>type</c> (the sport of the session or of the course, such as <c>running</c>, or its number when it is not a common
/// one), and the <c>time</c> of a course point as a <see cref="DateTimeOffset"/>. The name of the course is also the
/// <see cref="GeoFeatureCollection.Name"/>. The features have no <see cref="GeoFeature.Id"/>.
/// </para>
/// <para>
/// The records without a position are skipped, as are the sessions without any position, such as the activities of an
/// indoor trainer. The laps, the summaries, the developer fields and the other messages are ignored. Several files chained
/// in one are read one after the other.
/// </para>
/// </remarks>
public static class FitFile
{
    /// <summary>Reads the activities and the courses of a FIT file.</summary>
    /// <param name="stream">The FIT file. It is left open.</param>
    /// <returns>One feature per session and course point.</returns>
    /// <exception cref="FormatException">The data is not a valid FIT file.</exception>
    public static GeoFeatureCollection Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Read(memory.GetBuffer().AsSpan(0, (int)memory.Length));
    }

    /// <summary>Reads the activities and the courses of a FIT file.</summary>
    /// <param name="data">The content of the FIT file.</param>
    /// <returns>One feature per session and course point.</returns>
    /// <exception cref="FormatException">The data is not a valid FIT file.</exception>
    public static GeoFeatureCollection Read(ReadOnlySpan<byte> data) => FitReader.Read(data);
}
