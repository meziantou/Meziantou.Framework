namespace Meziantou.Framework.MediaTags.Formats.Flac;

/// <summary>The properties of an image a FLAC picture block stores. They describe <paramref name="Image"/>, so they are not written with another image.</summary>
internal sealed record FlacPictureProperties(byte[] Image, uint Width, uint Height, uint ColorDepth, uint ColorCount);
