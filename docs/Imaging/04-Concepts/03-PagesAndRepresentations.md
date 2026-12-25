---
title: Pages and representations
description: Read and write multi-page TIFF documents, the sizes of an icon or a cursor and the surfaces of a DDS or KTX 2.0 texture, and read the images of a Netpbm file, with ImageCollection.
---

Some files hold several images that are not an animation: the pages of a TIFF document, in order, the sizes and color depths of the same drawing in an icon or a cursor file, the images that a Netpbm file concatenates, and the mipmaps, cube map faces, array elements and depth slices of a DDS texture (see [DDS](../10-Formats/21-Dds.md)) or a KTX 2.0 texture (see [KTX 2.0](../10-Formats/24-Ktx2.md)). The library keeps them apart from frames, in an [ImageCollection](cref:Meziantou.Framework.Imaging.ImageCollection). Its entries can each have their own size, pixel format and metadata, and never have a duration or a play count, so code that plays the frames of an animation never receives pages or icon sizes by accident.

## Write and read a TIFF document

Create a collection of pages, add the images, and save it. Loading it back gives access to each page:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_TiffPages;format=md-fenced-code-block;dedent=true -->
```csharp
public static Size WriteAndReadTiffDocument(string inputPath, string documentPath)
{
    using (var pages = ImageCollection.Create(ImageCollectionKind.Pages))
    {
        using var source = Image.Load(inputPath);
        using var first = source.CloneFrame(0); // a page is a still image, never an animation frame
        using var second = first.Clone();
        second.Resize(new ResizeOptions(first.Width / 2, first.Height / 2));

        // Add copies the image: the caller keeps and disposes its own
        pages.Add(first);
        pages.Add(second);
        pages.Save(documentPath, new TiffEncoder { Compression = TiffCompression.Deflate });
    }

    // Loading reads the directory structure only: the pixels of a page are read when that page is decoded
    using var document = ImageCollection.Load(documentPath);
    using var page = document[1].Decode();
    return page.Size; // the second page keeps its own size, never the first one's
}
```
<!-- endref -->

- `ImageCollection.Create(ImageCollectionKind.Pages)` creates a document; [ImageCollectionKind.Representations](cref:Meziantou.Framework.Imaging.ImageCollectionKind.Representations) creates the sizes of an icon, and [ImageCollectionKind.TextureSurfaces](cref:Meziantou.Framework.Imaging.ImageCollectionKind.TextureSurfaces) the surfaces of a texture, added with a [TextureSurface](cref:Meziantou.Framework.Imaging.TextureSurface) that says where each one goes (see [DDS](../10-Formats/21-Dds.md)).
- [Add](cref:Meziantou.Framework.Imaging.ImageCollection.Add) and [Insert](cref:Meziantou.Framework.Imaging.ImageCollection.Insert) copy the image: you keep and dispose your own. [RemoveAt](cref:Meziantou.Framework.Imaging.ImageCollection.RemoveAt) and [Move](cref:Meziantou.Framework.Imaging.ImageCollection.Move) edit the order.
- [ImageCollection.Load](cref:Meziantou.Framework.Imaging.ImageCollection.Load) reads only the structure of the file. Each entry describes its page without decoding it: [Size](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.Size), [PixelFormat](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.PixelFormat), [ColorModel](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.ColorModel), [BitsPerComponent](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.BitsPerComponent), [MayHaveTransparency](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.MayHaveTransparency), [PayloadFormat](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.PayloadFormat), [Hotspot](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.Hotspot) and [Metadata](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.Metadata).
- A TIFF page that uses an unsupported feature is an entry too, so the other pages keep their index and can be decoded. Its [UnsupportedFeature](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.UnsupportedFeature) names the feature (`null` for a supported entry), and decoding it throws an [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException). A collection that holds such an entry cannot be saved: remove it first. A document without any supported page is rejected when you load it.
- `entry.Decode()` (or [Decode\<TPixel\>()](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.Decode)) decodes that entry only, and returns a still image that you own and dispose. Nothing is resized or converted to match the other entries.
- [Save](cref:Meziantou.Framework.Imaging.ImageCollection.Save) writes pages with the TIFF encoder, representations with the ICO encoder, and texture surfaces with the DDS or KTX 2.0 encoder, one entry at a time. A file is published only once it is complete, like [`Image.Save`](../05-LoadingAndSaving/04-SavingImages.md). [SaveAsync](cref:Meziantou.Framework.Imaging.ImageCollection.SaveAsync) does the same with asynchronous I/O and a `CancellationToken`; a failed or canceled save leaves no partial file.
- `Decode` also accepts a `CancellationToken`, checked between the strips, tiles or rows of the entry. The entries of a loaded collection can be decoded from several threads at once; editing the collection and saving it must not overlap any other call.

## Write and read an icon

An icon holds the same drawing at several sizes, and a program picks the one it needs:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_IcoRepresentations;format=md-fenced-code-block;dedent=true -->
```csharp
public static Point WriteAndReadIcon(string inputPath, string iconPath, string cursorPath)
{
    using var loaded = Image.Load(inputPath);
    using var source = loaded.CloneFrame(0); // a representation is a still image, never an animation frame
    using var representations = ImageCollection.Create(ImageCollectionKind.Representations);
    foreach (var side in (int[])[16, 32, 256])
    {
        using var sized = source.Clone();
        sized.Resize(new ResizeOptions(side, side) { Mode = ResizeMode.Stretch, AllowUpscaling = true });
        representations.Add(sized, hotspot: new Point(side / 2, side / 2));
    }

    // An icon cannot store a hotspot, so the entry hotspots are unsupported metadata there
    representations.Save(iconPath, new IcoEncoder { MetadataHandling = MetadataHandling.DiscardUnsupported });
    representations.Save(cursorPath, new IcoEncoder { Kind = IconKind.Cursor });

    using var icon = ImageCollection.Load(iconPath);
    using var best = icon.SelectBySize(new Size(24, 24)).Decode(); // the 32x32 representation: nothing is resized
    using var cursor = ImageCollection.Load(cursorPath);
    return cursor.SelectBySize(new Size(16, 16)).Hotspot!.Value;
}
```
<!-- endref -->

- [SelectBySize](cref:Meziantou.Framework.Imaging.ImageCollection.SelectBySize) returns the smallest representation at least as large as the requested size, or else the largest one. Ties are broken by bit depth, then by the order in the file. Nothing is resized: decode the entry and resize it if you need an exact size.
- A representation stores at most 256 pixels per side.
- A cursor representation has a hotspot (`entry.Hotspot`), which [Add](cref:Meziantou.Framework.Imaging.ImageCollection.Add) takes as an argument or, without one, from the frame of the image. An icon cannot store a hotspot, which is why the example discards it with [MetadataHandling.DiscardUnsupported](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.DiscardUnsupported) when it saves the icon.

## Collections and `Image.Load`

[Image.Load](cref:Meziantou.Framework.Imaging.Image.Load) and [Image.Identify](cref:Meziantou.Framework.Imaging.Image.Identify) work on these files too, and give one image:

| File | [Image.Load](cref:Meziantou.Framework.Imaging.Image.Load) gives |
| --- | --- |
| TIFF document | The first page |
| ICO or CUR file | The largest representation (then the deepest), with its hotspot on `Frames[0].Metadata.Hotspot` for a cursor |
| Netpbm file | The first image; the identification does not count the images, and the streaming readers read the first one |

[ImageInfo.CollectionEntryCount](cref:Meziantou.Framework.Imaging.ImageInfo.CollectionEntryCount) tells how many entries the file has. Use [ImageCollection](cref:Meziantou.Framework.Imaging.ImageCollection) to reach the other ones. The [streaming readers](../05-LoadingAndSaving/05-StreamingReadersAndWriters.md) reject TIFF, ICO and CUR files, because their entries are not a sequence of frames.

## Lifetime of a collection

- A collection is disposable: dispose it. Its entries are borrowed and stay valid until the collection is disposed or the entry is removed. The images that [Decode](cref:Meziantou.Framework.Imaging.ImageCollectionEntry.Decode) returns are yours, and stay valid after the collection is disposed.
- A loaded collection keeps its input open until it is disposed, because entries are decoded on demand. A file stays open; a stream must be seekable, is seeked freely, and its position afterward is unspecified; a span is copied once.
- [ImageCollection.Load](cref:Meziantou.Framework.Imaging.ImageCollection.Load) is synchronous only: the decoder issues many small dependent reads. [Image.LoadAsync](cref:Meziantou.Framework.Imaging.Image.LoadAsync) and [Image.IdentifyAsync](cref:Meziantou.Framework.Imaging.Image.IdentifyAsync) accept these files by buffering the whole input, up to the [MaxEncodedBytes](cref:Meziantou.Framework.Imaging.ImageResourceLimits.MaxEncodedBytes) [limit](../05-LoadingAndSaving/07-ResourceLimits.md).

## See also

- [TIFF](../10-Formats/10-Tiff.md) and [ICO and CUR](../10-Formats/11-IcoAndCur.md): the options of the formats.
- [Images, frames and animations](02-ImagesFramesAndAnimations.md): animated cursors (ANI) are animations, not collections.
