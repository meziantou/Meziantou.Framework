using System.Runtime.InteropServices;
using Meziantou.Framework.MediaTags.Formats.Id3v1;

namespace Meziantou.Framework.MediaTags.Formats.Ape;

/// <summary>The tags at the end of a file.</summary>
/// <param name="AudioEnd">The end of the audio, where the first tag starts.</param>
/// <param name="ApeTag">The APE tag closest to the end of the file, the one readers use, or <see langword="null"/> when there is none.</param>
/// <param name="Lyrics3Tag">The Lyrics3 tag closest to the end of the file, or <see langword="null"/> when there is none.</param>
/// <param name="Id3v1TagOffset">The offset of the ID3v1 tag closest to the end of the file, or <see langword="null"/> when there is none.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct EndTags(long AudioEnd, ApeTagLocation? ApeTag, Lyrics3TagLocation? Lyrics3Tag, long? Id3v1TagOffset);
