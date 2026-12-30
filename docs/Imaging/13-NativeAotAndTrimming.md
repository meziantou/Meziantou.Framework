---
title: NativeAOT and trimming
description: Keep only the codecs your application uses in a NativeAOT or trimmed application.
---

The package is trimmable and compatible with NativeAOT. The trimmer removes the processing, drawing and text code that an application does not call. This page explains how to also leave out the codecs of the formats you do not need.

## Encoders

An encoder is only in the output when the application refers to it. Create the encoder types that you need, such as [AvifEncoder](cref:Meziantou.Framework.Imaging.Formats.AvifEncoder) or [JpegXlEncoder](cref:Meziantou.Framework.Imaging.Formats.JpegXlEncoder), and give them to [Save](cref:Meziantou.Framework.Imaging.Image.Save).

These calls choose the format when the application runs, so they keep every encoder:

- [Save](cref:Meziantou.Framework.Imaging.Image.Save) with a path and no encoder
- [ImageEncoder.Create](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.Create) and [ImageEncoder.FromFileExtension](cref:Meziantou.Framework.Imaging.Formats.ImageEncoder.FromFileExtension)

## Decoders

[Image.Load](cref:Meziantou.Framework.Imaging.Image.Load) detects the format from the content of the file, so it keeps every decoder by default. List the formats that the application reads in the `MeziantouFrameworkImagingDecoders` MSBuild property to remove the other ones:

```xml
<PropertyGroup>
  <MeziantouFrameworkImagingDecoders>Png;Jpeg;OpenExr</MeziantouFrameworkImagingDecoders>
</PropertyGroup>
```

- The values are the names of the [ImageFormat](cref:Meziantou.Framework.Imaging.ImageFormat) members, separated by semicolons. `None` disables every decoder. The build fails when a name is unknown.
- Set the property in the project of the application, not in a library.
- The property also applies when the application is not trimmed, so you see the same behavior while you develop.
- The encoders do not depend on it: an application can write a format that it does not read.

A file in a format whose decoder is disabled is still recognized: [DetectFormat](cref:Meziantou.Framework.Imaging.Image.DetectFormat) returns its format, and loading or identifying it throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException) whose message names the property.

The property controls the APIs that detect the format of their input. The ones that are made for a single format, such as [JpegXlTranscoder](cref:Meziantou.Framework.Imaging.JpegXlTranscoder), [JpegXlLayeredImage](cref:Meziantou.Framework.Imaging.JpegXlLayeredImage) and [DngRawImage](cref:Meziantou.Framework.Imaging.DngRawImage), always work, and are removed when the application does not use them.

Some formats contain data of another one, and keep its code. For example, a TIFF file can hold JPEG data, and an ICO file PNG data. You do not have to list the inner format.

## XML networking

Loading, processing and saving images does not use the XML reader of .NET. Only these features do:

- Drawing text: the glyphs of a font can be SVG documents.
- [AuxiliaryImageCollection](cref:Meziantou.Framework.Imaging.AuxiliaryImageCollection), when the JPEG decoder is enabled: the gain map of an Ultra HDR photo is described in XMP metadata.
- [JpegEncoder.GainMap](cref:Meziantou.Framework.Imaging.Formats.JpegEncoder.GainMap), which writes this metadata.

The XML reader refers to the HTTP client. The library never downloads anything, but the trimmer cannot know it, and keeps the HTTP, TLS and socket code. If the application uses one of these features and does not need the HTTP client, turn off this feature of .NET:

```xml
<PropertyGroup>
  <XmlResolverIsNetworkingEnabledByDefault>false</XmlResolverIsNetworkingEnabledByDefault>
</PropertyGroup>
```

This setting is for the whole application: its other XML code no longer downloads external resources, such as schemas and entities, unless it uses its own resolver.
