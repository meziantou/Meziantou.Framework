using System.Runtime.InteropServices;

namespace Meziantou.Framework.MediaTags.Formats.VorbisComment;

/// <summary>The property or the custom field a comment is read into.</summary>
/// <param name="Name">The canonical name of the comment for a property, or the key of the custom field.</param>
/// <param name="IsCustom">Whether it is a custom field.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct VorbisField(string Name, bool IsCustom);
