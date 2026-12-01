namespace Meziantou.Framework.MediaTags.Internals;

/// <summary>The kind of tag a <see cref="RecordingDate"/> is read from or written to.</summary>
internal enum RecordingDateSource
{
    Id3v2,
    VorbisComment,
    Mp4,
    Ape,
    Asf,

    /// <summary>A tag that is read but never written.</summary>
    Other,
}
