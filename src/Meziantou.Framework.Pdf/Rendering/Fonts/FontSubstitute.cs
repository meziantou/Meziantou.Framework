using Meziantou.Framework.Fonts;

namespace Meziantou.Framework.Pdf.Rendering.Fonts;

/// <summary>A font that replaces a font the document does not embed, and where it comes from.</summary>
internal readonly record struct FontSubstitute(FontFace Face, FontSubstituteSource Source);
