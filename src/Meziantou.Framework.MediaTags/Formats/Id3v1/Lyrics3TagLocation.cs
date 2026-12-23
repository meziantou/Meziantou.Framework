using System.Runtime.InteropServices;

namespace Meziantou.Framework.MediaTags.Formats.Id3v1;

/// <summary>The position of a Lyrics3 tag in a file.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct Lyrics3TagLocation(long Start, long ContentStart, long ContentLength, bool IsVersion1);
