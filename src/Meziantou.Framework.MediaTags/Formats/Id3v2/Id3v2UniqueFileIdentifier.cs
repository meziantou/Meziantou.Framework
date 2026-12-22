namespace Meziantou.Framework.MediaTags.Formats.Id3v2;

/// <summary>
/// The UFID frame MusicBrainz taggers store the recording ID in: the owner, a null character, and the identifier.
/// </summary>
internal static class Id3v2UniqueFileIdentifier
{
    /// <summary>The largest identifier the specification allows, in bytes.</summary>
    private const int MaxIdentifierLength = 64;

    private static ReadOnlySpan<byte> MusicBrainzOwner => "http://musicbrainz.org\0"u8;

    /// <summary>Gets whether the owner of the frame is MusicBrainz. The identifier may not be readable.</summary>
    public static bool IsMusicBrainzFrame(ReadOnlySpan<byte> payload) => payload.StartsWith(MusicBrainzOwner);

    /// <summary>Gets the recording ID of a frame whose owner is MusicBrainz.</summary>
    /// <returns><see langword="false"/> when the frame has another owner, or when its identifier is not text.</returns>
    public static bool TryReadMusicBrainzId(ReadOnlySpan<byte> payload, [NotNullWhen(true)] out string? id)
    {
        id = null;
        if (!IsMusicBrainzFrame(payload))
            return false;

        // The identifier has no terminator, but some applications write one.
        var identifier = payload[MusicBrainzOwner.Length..].TrimEnd((byte)0);
        if (identifier.IsEmpty || identifier.ContainsAnyExceptInRange((byte)' ', (byte)'~'))
            return false;

        id = Encoding.ASCII.GetString(identifier);
        return true;
    }

    /// <summary>Builds the content of the frame.</summary>
    /// <returns><see langword="false"/> when the frame cannot store the value: it is empty, too long, or not ASCII text.</returns>
    public static bool TryBuildMusicBrainzFrame(string id, [NotNullWhen(true)] out byte[]? payload)
    {
        payload = null;
        if (id.Length is 0 or > MaxIdentifierLength || id.AsSpan().ContainsAnyExceptInRange(' ', '~'))
            return false;

        payload = [.. MusicBrainzOwner, .. Encoding.ASCII.GetBytes(id)];
        return true;
    }
}
