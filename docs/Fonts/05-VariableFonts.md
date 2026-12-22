---
title: Variable fonts
description: Read the axes and named instances of a variable font, and get the face of an instance.
---

A variable font is one file for a whole family: its axes, such as the weight or the width, vary its outlines, its metrics and the positions of its layout tables continuously.

## Get an instance

[FontFace.Axes](cref:Meziantou.Framework.Fonts.FontFace.Axes) describes the axes, and [WithCoordinates](cref:Meziantou.Framework.Fonts.FontFace.WithCoordinates) gives the face of an instance from the value of each axis:

<!-- ref:../../tests/Meziantou.Framework.Imaging.Tests/FontTests.cs;region=Fonts_VariableFont;format=md-fenced-code-block;dedent=true -->
```csharp
static FontFace WithWeight(FontFace face, int weight)
{
    // One value per axis, in the order of the axes, as 16.16 fixed-point numbers
    var coordinates = new int[face.Axes.Length];
    for (var i = 0; i < face.Axes.Length; i++)
    {
        coordinates[i] = face.Axes[i].Tag == ShapingFeature.ToTag("wght") ? weight << 16 : face.Axes[i].Default;
    }

    // The face of the instance shares the data of the font
    return face.WithCoordinates(coordinates);
}
```
<!-- endref -->

With the variable Noto Sans, the letter `o` is 605 units wide in the default instance (weight 400) and 637 units wide at weight 900.

- The values are 16.16 fixed-point numbers in the units of the axis: shift a weight of 700 by 16 bits (`700 << 16`).
- [WithCoordinates](cref:Meziantou.Framework.Fonts.FontFace.WithCoordinates) takes one value per axis, in the order of [Axes](cref:Meziantou.Framework.Fonts.FontFace.Axes); an axis without a value stays at its default, and a value out of range is brought to the nearest end.
- The face of an instance shares the bytes of the font and is cheap to create. It is a [FontFace](cref:Meziantou.Framework.Fonts.FontFace) like any other: decode its outlines, read its metrics and shape text with it. [Instance](cref:Meziantou.Framework.Fonts.FontFace.Instance) gives its coordinates; it is `null` for the default instance.
- Creating an instance other than the default one throws an [InvalidFontException](cref:Meziantou.Framework.Fonts.InvalidFontException) when a table that varies the font is malformed: loading the font only reads the headers of those tables, and the regions of their variation data are read when such an instance is created. When every axis is at its default, [WithCoordinates](cref:Meziantou.Framework.Fonts.FontFace.WithCoordinates) returns the default face without reading them.
- A font that does not vary has no axis. Neither does a font whose `fvar` table is malformed, or whose `gvar` table, which varies the TrueType outlines, cannot be read: it is used as a static font.
- The advances of the glyphs vary with the `HVAR` and `VVAR` tables. When the font does not have them, or when they are malformed, the advances of TrueType glyphs vary with their outlines (`gvar`).
- The face of an instance keeps the advances it computes: reuse it rather than creating it again for each text.
- [GlyphHinter](cref:Meziantou.Framework.Fonts.GlyphHinter) hints an instance with its own outlines: the TrueType instructions run with the control values the `cvar` table varies, and the hints of CFF2 outlines and the alignment zones of their private DICT are blended for the instance.

- [FontSubsetter](08-Subsetting.md#subset-an-instance-of-a-variable-font) turns an instance into a static font.

## Axes and named instances

| [FontAxisRecord](cref:Meziantou.Framework.Fonts.FontAxisRecord) | Description |
| --- | --- |
| [Tag](cref:Meziantou.Framework.Fonts.FontAxisRecord.Tag) | The tag of the axis, such as `wght`, `wdth`, `slnt`, `ital` or `opsz`, as a big-endian integer: compare it with `ShapingFeature.ToTag("wght")` |
| [Minimum](cref:Meziantou.Framework.Fonts.FontAxisRecord.Minimum), [Default](cref:Meziantou.Framework.Fonts.FontAxisRecord.Default), [Maximum](cref:Meziantou.Framework.Fonts.FontAxisRecord.Maximum) | The range of the axis and its default value |
| [IsHidden](cref:Meziantou.Framework.Fonts.FontAxisRecord.IsHidden) | The font asks that the axis is not shown to users |
| [NameId](cref:Meziantou.Framework.Fonts.FontAxisRecord.NameId) | The name of the axis: `FontFace.GetName(NameId)` |

[NamedInstances](cref:Meziantou.Framework.Fonts.FontFace.NamedInstances) lists the instances the font names, such as "Light" or "Bold Condensed": [Coordinates](cref:Meziantou.Framework.Fonts.FontInstanceRecord.Coordinates) are the values to pass to [WithCoordinates](cref:Meziantou.Framework.Fonts.FontFace.WithCoordinates), and [NameId](cref:Meziantou.Framework.Fonts.FontAxisRecord.NameId) their name.

To choose instances by their axis tags without handling coordinates, use [the variable fonts of Meziantou.Framework.Imaging](../Imaging/08-Text/02-Fonts.md#variable-fonts) ([Font.WithVariations](cref:Meziantou.Framework.Imaging.Typography.Font.WithVariations)).
