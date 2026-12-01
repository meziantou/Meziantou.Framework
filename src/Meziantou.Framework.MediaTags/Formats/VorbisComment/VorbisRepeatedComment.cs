namespace Meziantou.Framework.MediaTags.Formats.VorbisComment;

/// <summary>A comment whose value <see cref="MediaTagInfo"/> cannot hold, as an earlier comment already set its property or custom field.</summary>
/// <param name="Name">The name of the comment, as stored.</param>
/// <param name="Value">The value of the comment.</param>
/// <param name="Field">The field the comment repeats.</param>
/// <param name="FieldValue">The value of the field that was read, from <see cref="VorbisCommentFields.GetValue"/>. The comment is written back while the field has this value.</param>
internal sealed record VorbisRepeatedComment(string Name, string Value, VorbisField Field, string? FieldValue);
