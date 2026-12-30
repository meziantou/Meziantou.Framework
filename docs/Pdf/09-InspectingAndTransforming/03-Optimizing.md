---
title: Optimizing documents
description: Plan the changes that make a document smaller or remove what it does not need, inspect the plan, apply it, and repair harmless issues of a file.
---

[PdfOptimizer](cref:Meziantou.Framework.Pdf.PdfOptimizer) works in two steps: [CreatePlan](cref:Meziantou.Framework.Pdf.PdfOptimizer.CreatePlan) lists the changes the options ask for without making them, and [Apply](cref:Meziantou.Framework.Pdf.PdfOptimizer.Apply) makes those that are enabled:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_OptimizeDocument;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(file);
var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions
{
    RemoveMetadata = true,
    RemoveJavaScript = true,
    RemoveAttachments = true,
    RemovePageThumbnails = true,
    RemoveComments = true,
    RemoveBookmarks = true,
    PruneUnusedResources = true,
    PruneUnreachableObjects = true,
});

// Inspect the plan, and leave out what must be kept
var json = plan.ToJson(indented: true);
foreach (var action in plan.Actions.Where(action => action.Kind == PdfOptimizationActionKind.RemoveBookmarks))
{
    action.IsEnabled = false;
}

var applied = PdfOptimizer.Apply(plan);
var optimized = document.ToByteArray();
```
<!-- endref -->

The plan is a list of [PdfOptimizationAction](cref:Meziantou.Framework.Pdf.PdfOptimizationAction): the [kind](cref:Meziantou.Framework.Pdf.PdfOptimizationAction.Kind) of change, a description, and the page, object or resource it concerns. Show it to a user, log it, or keep it with [ToJson](cref:Meziantou.Framework.Pdf.PdfOptimizationPlan.ToJson); set [IsEnabled](cref:Meziantou.Framework.Pdf.PdfOptimizationAction.IsEnabled) to `false` to leave an action out. [Apply](cref:Meziantou.Framework.Pdf.PdfOptimizer.Apply) returns the actions that changed the document. The changes are made to the document: save it to write them.

## What can be planned

Every option of [PdfOptimizationOptions](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions) is off by default:

| Option | Changes |
| --- | --- |
| [RemoveMetadata](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveMetadata) | The document information dictionary and the XMP metadata |
| [RemoveJavaScript](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveJavaScript) | The scripts of the document, and the actions that run scripts: of the document, its pages and their presentation steps, template pages, annotations, fields and bookmarks. Also the actions whose address is a `javascript:` URI, and the scripts of the 3D artworks, of the rich media annotations and of the XFA form |
| [RemoveAttachments](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveAttachments) | The embedded files, the files associated with any object (pages, structure elements, images...), the embedded data of the other file specifications, and the file attachment annotations |
| [RemovePageThumbnails](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemovePageThumbnails) | The thumbnail images of the pages |
| [RemoveComments](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveComments) | The markup annotations (notes, highlights, stamps, drawings...) and their pop-ups; links and widgets are kept |
| [RemoveOpenAction](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveOpenAction) | The action run when the document is opened |
| [RemoveXfa](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveXfa) | The XFA form; the AcroForm fields are kept |
| [RemoveFormFields](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveFormFields) | The interactive form and the widgets of its fields. To keep the values on the pages, [flatten the form](../05-ReadingAndModifying/09-Forms.md#flatten-a-form) instead |
| [RemoveBookmarks](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveBookmarks) | The outline |
| [FlattenOptionalContent](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.FlattenOptionalContent) | The layers: the content hidden in the default configuration is removed, the visible content is kept as ordinary content |
| [PruneUnusedResources](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.PruneUnusedResources) | The fonts, images, graphics states... of the pages that their content does not use |
| [PruneUnreachableObjects](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.PruneUnreachableObjects) | The objects that nothing refers to |
| [CompressStreams](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.CompressStreams) | The streams without filter, compressed with `FlateDecode` when it makes them smaller |
| [MaxImageResolution](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.MaxImageResolution) | The images shown at a higher resolution than this one, resampled to it |
| [MaxMaskResolution](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.MaxMaskResolution) | The soft masks (the transparency) of the images shown at a higher resolution than this one, resampled to it. The default is the value of `MaxImageResolution` |

- An action can be followed by others. When one of them runs a script, `RemoveJavaScript` removes the whole chain, however long it is; a bookmark keeps its own action when only those that follow it run a script. A link whose address is a `javascript:` URI stays on the page, without its action.
- In a file that is not valid, a stream can take the place of a dictionary: an action, additional actions, a name dictionary, a file specification... Some viewers read the dictionary of this stream, so `RemoveJavaScript` and `RemoveAttachments` read it too, as well as the additional actions of an array.
- `RemoveJavaScript` removes the `script` elements of the template of an XFA form, in any language: the form does not validate or calculate its values anymore. When the packets of the form cannot be read, or cannot be changed one by one, it removes the XFA form as a whole and the AcroForm fields are kept: the description of the action tells it. [RemoveXfa](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveXfa) always removes the form.
- `RemoveJavaScript` does not remove the Flash files, nor the content of the embedded files, even when they are scripts or PDF files with scripts: they are the data of the document, which a viewer opens in another application. Use [RemoveAttachments](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveAttachments) to remove the embedded files.
- A full save writes only the objects that can be reached and compresses the streams ([CompressStreams](cref:Meziantou.Framework.Pdf.PdfSaveOptions.CompressStreams)): pruning the unreachable objects and compressing the streams matter for an [incremental save](../05-ReadingAndModifying/04-ModifyingDocuments.md), which writes the objects removed as free entries and the streams as they are.
- The unused resources are removed from the resource dictionaries that only pages use, by the names of their content. A dictionary that a form, a pattern or an annotation shares with the pages is kept as it is, and so are the resources of a page whose content cannot be read.
- An image painted several times is resampled for its largest placement, horizontally and vertically, so that no placement goes below the resolution. An image that an annotation, a pattern, a soft mask or a Type 3 font also uses is kept, and so are the images of a page whose images cannot all be listed. The images of 8 bits per component in gray or RGB (device or ICC-based color spaces) are resampled; the others (CMYK, indexed, masks, decode arrays) are kept. A JPEG image is compressed as JPEG again, the others without loss. A resampled image is stored in sRGB. The pages scanned as one image are much smaller as mixed raster content: [Compress scanned pages](../05-ReadingAndModifying/11-EditingContent.md#compress-scanned-pages).
- A soft mask has its own resolution, and an action of its own in the plan: a sharp mask over an image with less detail, such as the shape of a text over its color, is not reduced to the size of the image. Set `MaxMaskResolution` above `MaxImageResolution` to keep more detail in the masks than in the images. A mask with a matte color is resampled with its image.
- The optional content is evaluated as the renderer does with its default options: see [Layers and annotations](../06-Rendering/04-LayersAndAnnotations.md). The hidden content still changes the graphics state (a transformation, a clipping, a color): only its painting is removed. The layers of the document are removed only when all the optional content was flattened: not when a page action is disabled, when visible text continues hidden text on the same line, whose position would change, or when a content that has layers cannot be read.
- The default color spaces (`DefaultGray`, `DefaultRGB`, `DefaultCMYK`) are always kept: the content uses them without naming them.

## Signed documents

Any change to a signed document invalidates its signatures. [HasSignatures](cref:Meziantou.Framework.Pdf.PdfOptimizationPlan.HasSignatures) tells whether the document has signed fields, and [InvalidatesSignatures](cref:Meziantou.Framework.Pdf.PdfOptimizationPlan.InvalidatesSignatures) whether the plan changes it: [Apply](cref:Meziantou.Framework.Pdf.PdfOptimizer.Apply) then throws `InvalidOperationException`, unless the plan was created with [AllowSignatureInvalidation](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.AllowSignatureInvalidation).

## Repair harmless issues

[PdfSaveSanitizer](cref:Meziantou.Framework.Pdf.PdfSaveSanitizer) repairs issues that are harmless but that some readers handle badly, with one incremental update that keeps the bytes of the file:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs;region=Pdf_SanitizeFile;format=md-fenced-code-block;dedent=true -->
```csharp
var result = PdfSaveSanitizer.Sanitize(data);
var repaired = result.Output;
```
<!-- endref -->

| [PdfSanitizerRepairKind](cref:Meziantou.Framework.Pdf.PdfSanitizerRepairKind) | Repair |
| --- | --- |
| [DanglingOutlineRoot](cref:Meziantou.Framework.Pdf.PdfSanitizerRepairKind.DanglingOutlineRoot) | The outline entry of the catalog refers to something that is not an outline: it is removed |
| [EmptyOutlineRoot](cref:Meziantou.Framework.Pdf.PdfSanitizerRepairKind.EmptyOutlineRoot) | The outline has no item: it is removed |
| [DegenerateCropBox](cref:Meziantou.Framework.Pdf.PdfSanitizerRepairKind.DegenerateCropBox) | The crop box of a page has no area inside the media box: it is removed, so the page shows its media box |
| [CropBoxOutsideMediaBox](cref:Meziantou.Framework.Pdf.PdfSanitizerRepairKind.CropBoxOutsideMediaBox) | The crop box extends outside the media box: it becomes its intersection with the media box, which is what readers show |

A file without these issues is returned as it is, byte for byte ([HasChanges](cref:Meziantou.Framework.Pdf.PdfSanitizationResult.HasChanges) is `false`). A damaged file, whose cross-reference information the reader rebuilt, whose objects it found by scanning the file, or whose objects the bytes of an update would change (a stream whose data runs to the end of the file), cannot be updated incrementally: [Sanitize](cref:Meziantou.Framework.Pdf.PdfSaveSanitizer.Sanitize) throws `InvalidOperationException` when it needs repairs.
