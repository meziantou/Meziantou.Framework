---
title: Forms
description: Create the fields of an interactive form, read and fill them, exchange their values as FDF and XFDF, read and write the data of XFA forms, and flatten the form into the content of its pages.
---

[PdfDocument.Form](cref:Meziantou.Framework.Pdf.PdfDocument.Form) is the interactive form of a document (AcroForm): its fields, the values of the fields and the widgets that show them on the pages.

## Create a form

The `Add` methods of [PdfInteractiveForm](cref:Meziantou.Framework.Pdf.PdfInteractiveForm) create a field, its widget on a page, and its appearance:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_CreateForm;format=md-fenced-code-block;dedent=true -->
```csharp
var document = new PdfDocument();
var page = document.Pages.Add(PdfSize.A4);
var form = document.Form;
form.AddTextField(page, "name", new PdfRectangle(50, 780, 300, 800), new PdfTextFieldOptions { Value = "Jane Doe", IsRequired = true });
form.AddTextField(page, "address.city", new PdfRectangle(50, 750, 300, 770));
form.AddCheckBox(page, "agree", new PdfRectangle(50, 720, 65, 735), new PdfCheckBoxOptions { IsChecked = true });
form.AddRadioButtons("size",
[
    new PdfRadioButton(page, new PdfRectangle(50, 690, 65, 705), "S"),
    new PdfRadioButton(page, new PdfRectangle(80, 690, 95, 705), "L"),
], new PdfRadioButtonOptions { Value = "S" });
form.AddComboBox(page, "country", new PdfRectangle(50, 650, 200, 670), [new PdfChoiceOption("fr", "France"), new PdfChoiceOption("de", "Germany")], new PdfChoiceFieldOptions { SelectedValues = ["fr"] });
form.AddSignatureField(page, "signature", new PdfRectangle(50, 550, 250, 620));

var data = document.ToByteArray();
```
<!-- endref -->

| Method | Field | Options |
| --- | --- | --- |
| [AddTextField](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddTextField) | Text field | [PdfTextFieldOptions](cref:Meziantou.Framework.Pdf.PdfTextFieldOptions): value, multiline, password, maximum length, comb, alignment |
| [AddCheckBox](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddCheckBox) | Check box | [PdfCheckBoxOptions](cref:Meziantou.Framework.Pdf.PdfCheckBoxOptions): checked, on state, symbol |
| [AddRadioButtons](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddRadioButtons) | Radio buttons, one widget per [PdfRadioButton](cref:Meziantou.Framework.Pdf.PdfRadioButton) | [PdfRadioButtonOptions](cref:Meziantou.Framework.Pdf.PdfRadioButtonOptions): chosen option, toggle off, symbol |
| [AddComboBox](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddComboBox), [AddListBox](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddListBox) | Choice field | [PdfChoiceFieldOptions](cref:Meziantou.Framework.Pdf.PdfChoiceFieldOptions): chosen values, editable, multi-select, alignment |
| [AddSignatureField](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddSignatureField) | Signature field, not signed | [PdfFormFieldOptions](cref:Meziantou.Framework.Pdf.PdfFormFieldOptions) |

- A name with periods (`address.city`) creates the field in a hierarchy: the parent fields are created when the form has none, 32 levels deep at most. A name that the form already has throws `ArgumentException`.
- Every options class derives from [PdfFormFieldOptions](cref:Meziantou.Framework.Pdf.PdfFormFieldOptions): the alternate name shown as a tooltip, read-only, required, the font, its size and the color of the text, the border and the background. The text is in Helvetica 12 by default; a font size of 0 fits the text in the widget (from 4 to 12 points for a multiline field, whose lines are wrapped at the size chosen).
- Check boxes and radio buttons show a check mark, a circle, a cross, a diamond, a square or a star ([PdfCheckBoxStyle](cref:Meziantou.Framework.Pdf.PdfCheckBoxStyle)). Their appearances draw the symbol as a path, so no font is needed to show it.
- [PdfSigner](cref:Meziantou.Framework.Pdf.Signing.PdfSigner) signs a signature field created this way when [FieldName](cref:Meziantou.Framework.Pdf.Signing.PdfSignatureOptions.FieldName) is its name: see [Digital signatures](../07-Security/04-DigitalSignatures.md).
- The fields can be added to a document that has a form, and the created fields are read, filled and flattened like the others.

### Use an embedded font

The [Font](cref:Meziantou.Framework.Pdf.PdfFormFieldOptions.Font) of the options can be any font, such as a font loaded with [PdfFont.Load](cref:Meziantou.Framework.Pdf.PdfFont.Load), for the characters the standard 14 fonts cannot show:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_CreateFieldWithEmbeddedFont;format=md-fenced-code-block;dedent=true -->
```csharp
var font = PdfFont.Load(fontPath);
var document = new PdfDocument();
var page = document.Pages.Add(PdfSize.A4);

// The font is added to the default resources of the form, embedded whole so that viewers can show what users type
document.Form.AddTextField(page, "comment", new PdfRectangle(50, 780, 300, 800), new PdfTextFieldOptions { Font = font, Value = "Été “fine” — 1€" });
var data = document.ToByteArray();

// The fonts of a saved document cannot show new text: give the font again to fill the fields that use it
var filled = PdfDocument.Open(data);
filled.Form.AddFont(font);
filled.Form.FindField("comment")!.Value = "AVATAR Office";
```
<!-- endref -->

- The font is added to the default resources of the form ([AddFont](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddFont)), and the default appearance of the field names it, so that viewers draw the text typed in the field with it.
- The font of a field that can be edited is embedded whole, so that viewers can show any character of the font. The font of a read-only field keeps the glyphs of the value only; set [SubsetFont](cref:Meziantou.Framework.Pdf.PdfFormFieldOptions.SubsetFont) to keep a subset for an editable field too, when its file size matters more than the characters users can type.
- A saved document cannot draw new text with the fonts of its file. Before filling the fields of a document you open again, call [AddFont](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.AddFont) with the same font: the font of the file is found by its name, and the new values are drawn with the font you give. Without it, they are drawn with Helvetica.
- With an embedded font, a multiline field only lays out the lines its box shows: an error of the font in the text after them is not reported.

## Fill a form

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_FillForm;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(data);
var form = document.Form;
form.FindField("name")!.Value = "Jane Doe";
((PdfCheckBoxField)form.FindField("agree")!).IsChecked = true;
form.FindField("size")!.Value = "L";
form.FindField("country")!.Value = "de";
((PdfChoiceField)form.FindField("colors")!).SetSelectedValues(["red", "blue"]);

// The values and the appearances of the fields are appended: the signatures stay valid
using var output = new MemoryStream();
document.SaveIncremental(output);
```
<!-- endref -->

- [FindField](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.FindField) finds a field by its fully qualified name, the names of the field and its parents separated by periods (`address.city`). [GetFields](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.GetFields) returns the fields that have a value, [Fields](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.Fields) the fields at the top of the hierarchy.
- Setting a value writes the value and the appearance of the widgets of the field: the text of a text field in the font, size and color of its default appearance, the state of a check box or of radio buttons, the chosen options of a choice field. The other fields do not change. The text is drawn with the embedded font of the default appearance when the form knows it (see [Use an embedded font](#use-an-embedded-font)), otherwise with the standard 14 font that matches it.
- The line breaks of the value of a multiline field start new lines; the other text fields show them as spaces. A text longer than the maximum length of its field is cut.
- Setting a value removes the rich text of the field (`/RV`), which viewers would show instead of the new value. The border of the widget is drawn in its style: solid, dashed, beveled, inset or underlined.
- A read-only field throws `InvalidOperationException`; a value that is not an option of a choice field or of radio buttons throws `ArgumentException`.
- An incremental save appends the changes: the signatures of the document stay valid. It writes the last value of each field only: the values set before it, since the document was opened, are not in the file. The values of the original file stay in it.

| Field | Class | Value |
| --- | --- | --- |
| Text field | [PdfTextField](cref:Meziantou.Framework.Pdf.PdfTextField) | The text; multiline, password and comb fields are drawn as such |
| Check box | [PdfCheckBoxField](cref:Meziantou.Framework.Pdf.PdfCheckBoxField) | [IsChecked](cref:Meziantou.Framework.Pdf.PdfCheckBoxField.IsChecked), or the on state and `Off` |
| Radio buttons | [PdfRadioButtonField](cref:Meziantou.Framework.Pdf.PdfRadioButtonField) | One of the [Options](cref:Meziantou.Framework.Pdf.PdfRadioButtonField.Options), or `null` |
| List box, combo box | [PdfChoiceField](cref:Meziantou.Framework.Pdf.PdfChoiceField) | The export value of an option; [SetSelectedValues](cref:Meziantou.Framework.Pdf.PdfChoiceField.SetSelectedValues) for several |
| Push button | [PdfPushButtonField](cref:Meziantou.Framework.Pdf.PdfPushButtonField) | None |
| Signature | [PdfSignatureField](cref:Meziantou.Framework.Pdf.PdfSignatureField) | [IsSigned](cref:Meziantou.Framework.Pdf.PdfSignatureField.IsSigned); sign with [PdfSigner](cref:Meziantou.Framework.Pdf.Signing.PdfSigner) |

## Import and export form data

[PdfFormData](cref:Meziantou.Framework.Pdf.PdfFormData) holds the values of the fields apart from the document, to exchange them with other applications as FDF (Forms Data Format, the format of PDF for form data) or XFDF (its XML version). [ExportData](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.ExportData) reads the values of a form:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_ExportFormData;format=md-fenced-code-block;dedent=true -->
```csharp
var data = form.ExportData();
var fdf = data.ToFdf();
var xfdf = data.ToXfdf();
```
<!-- endref -->

[ParseFdf](cref:Meziantou.Framework.Pdf.PdfFormData.ParseFdf) and [ParseXfdf](cref:Meziantou.Framework.Pdf.PdfFormData.ParseXfdf) read the files, and [ImportData](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.ImportData) fills a form with them:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_ImportFormData;format=md-fenced-code-block;dedent=true -->
```csharp
var data = PdfFormData.ParseFdf(fdf);
var result = document.Form.ImportData(data);
```
<!-- endref -->

- Each value is set as [Value](cref:Meziantou.Framework.Pdf.PdfFormField.Value) sets it: the appearances of the widgets are written again, and an incremental save keeps the signatures valid.
- [PdfFormImportResult](cref:Meziantou.Framework.Pdf.PdfFormImportResult) lists the fields updated, the names the form has no field for, and the values rejected with the reason: a read-only field, a value that is not an option, a text longer than the maximum length of its field, a push button or a signature.
- Fields that have the same fully qualified name are one field: the export writes the name once, with the first value that is set, and the import sets the value of all of them. When the data gives a name several times, the last value is set.
- The files are read in the encoding they declare: the XML declaration or the byte order mark of an XFDF file read from a stream, and the `/Encoding` entry of an FDF file (`utf_8`, `utf_16`, `Shift-JIS`, `GBK`, `BigFive`, `UHC`).
- The names of [PdfFormDataField](cref:Meziantou.Framework.Pdf.PdfFormDataField) are fully qualified (`address.city`); the files store them as a hierarchy of partial names, 64 levels deep at most: the last partial name of a longer name keeps its dots. A list box with several choices has several [Values](cref:Meziantou.Framework.Pdf.PdfFormDataField.Values). FDF writes the states of check boxes and radio buttons as names ([IsName](cref:Meziantou.Framework.Pdf.PdfFormDataField.IsName)); XFDF does not make the distinction.
- Only the values are read and written: the annotations, rich text values and scripts that FDF and XFDF can carry are ignored. The XFDF reader does not process document type definitions. The characters XML cannot hold are written as U+FFFD in XFDF; PDF text strings cannot hold unpaired surrogates either.

## XFA forms

Some forms also carry an XFA form (XML Forms Architecture): an XML template of the form and its data, which the viewers that support XFA show instead of the fields. A hybrid form has both: the fields of the interactive form, generated from the template, and the XFA form. [Xfa](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.Xfa) returns it, or `null` when the form has none:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_ReadXfaData;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(data);
var xfa = document.Form.Xfa!;
var packets = xfa.Packets.Select(packet => packet.Name).ToList();
var name = xfa.GetValue("form1.Name");
var secondItem = xfa.GetValue("form1.Items.Item[1]");

// The whole data, as XML
var record = xfa.LoadData().Elements().First();
```
<!-- endref -->

- [Packets](cref:Meziantou.Framework.Pdf.PdfXfaForm.Packets) lists the packets of the XDP document (`template`, `datasets`, `config`, ...), whether `/XFA` is one stream ([IsSingleStream](cref:Meziantou.Framework.Pdf.PdfXfaForm.IsSingleStream)) or an array of packets. [Load](cref:Meziantou.Framework.Pdf.PdfXfaPacket.Load) reads a packet as an `XDocument`, and [Save](cref:Meziantou.Framework.Pdf.PdfXfaPacket.Save) writes it back in the same shape. The `preamble` and `postamble` packets of an array hold the start and end tags of the XDP document: they are not XML documents.
- [GetValue](cref:Meziantou.Framework.Pdf.PdfXfaForm.GetValue) reads a value of the `datasets` packet by a path of names separated by periods, each with an optional index among the nodes of the same name (`form1.Items.Item[1]`), from the `xfa:data` element. `$record.` starts the path at the record, the first element of the data, and `$data.` at the data element. It returns `null` when the data has no such node, when the node is a group of nodes (`xfa:dataNode="dataGroup"`, or a node with children that is not rich text), or when it is null (`xsi:nil="true"`).
- [LoadData](cref:Meziantou.Framework.Pdf.PdfXfaForm.LoadData) returns the whole `xfa:data` element, and [SaveData](cref:Meziantou.Framework.Pdf.PdfXfaForm.SaveData) writes the changes made to it.
- The packets are read without processing document type definitions: a packet that has one is rejected with `InvalidPdfContentException`.

[SetValue](cref:Meziantou.Framework.Pdf.PdfXfaForm.SetValue) sets a value, and creates the nodes of the path that the data does not have:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_SetXfaValue;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(data);
var xfa = document.Form.Xfa!;
xfa.SetValue("form1.Name", "Jane Doe");

// The nodes the data does not have are created
xfa.SetValue("form1.Items.Item[2]", "C");
var output = document.ToByteArray();
```
<!-- endref -->

- An index can be the next one of its name, but not further: the other indexes throw `ArgumentException`. Setting a node that holds other nodes throws `InvalidOperationException`.
- The characters XML cannot hold are written as U+FFFD. `null` makes the node empty. A value removes the `xsi:nil` marker of a null node.
- A form without `datasets` packet gets one: an element at the end of the XDP stream, or a packet before the `postamble` of the array.

### Synchronize the fields with the XFA data

A viewer that shows the XFA form of a hybrid form shows the values of its data, not those of the fields. After filling the fields, [SynchronizeXfaData](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.SynchronizeXfaData) writes their values to the data:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_SynchronizeXfaData;format=md-fenced-code-block;dedent=true -->
```csharp
var document = PdfDocument.Open(data);
var form = document.Form;
form.FindField("form1[0].Page1[0].Name[0]")!.Value = "Jane Doe";
form.FindField("form1[0].Page1[0].Email[0]")!.Value = "jane@example.com";
((PdfCheckBoxField)form.FindField("form1[0].Page1[0].Agree[0]")!).IsChecked = true;

// The values of the fields are written to the data of the XFA form
var result = form.SynchronizeXfaData();
```
<!-- endref -->

- Each field is matched with the field of the template that has its name, without the indexes of the names generated from a template: `form1[0].Page1[0].Name[0]` is the field `Name` of the subform `Page1` of `form1`. The indexes choose the data nodes of the repeated subforms.
- The value is written to the data node of the binding of the template field: the names of its subforms (a subform without a name or without data binding adds none), or the path of names of a `dataRef` binding (`$.Contact.Email`, `$record.Phone`). A check box writes the on or off value of its items.
- [PdfXfaSynchronizationResult](cref:Meziantou.Framework.Pdf.PdfXfaSynchronizationResult) lists the fields written and the fields skipped, with the reason: a field the template does not have, rich text, a list box with several choices, a field without data binding or with a global binding, a binding that is not a path of names or whose path has more than 256 parts, a name of the template that is not an XML name, a push button or a signature.
- Only the data changes: the template, the scripts and the layout of the form are not changed.

### Remove the XFA form

[RemoveFromDocument](cref:Meziantou.Framework.Pdf.PdfXfaForm.RemoveFromDocument) removes the XFA form and the `NeedsRendering` flag of the document, so that every viewer shows the fields of the interactive form. [PdfOptimizer](cref:Meziantou.Framework.Pdf.PdfOptimizer) does the same with [RemoveXfa](cref:Meziantou.Framework.Pdf.PdfOptimizationOptions.RemoveXfa):

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_RemoveXfa;format=md-fenced-code-block;dedent=true -->
```csharp
// The fields of the interactive form are kept
document.Form.Xfa?.RemoveFromDocument();
```
<!-- endref -->

## Flatten a form

[Flatten](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.Flatten) draws the appearance of each widget in the content of its page and removes the fields, so that the values become content that cannot be changed:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_FlattenForm;format=md-fenced-code-block;dedent=true -->
```csharp
// The fields are drawn on their pages and removed: the values cannot be changed anymore
document.Form.Flatten();
```
<!-- endref -->

- The text and choice fields without appearance, or all of them when [NeedAppearances](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.NeedAppearances) is set, get the appearance of their value first. The check boxes and radio buttons without appearance state show the state of their value when it is set. The hidden widgets are not drawn.
- The signed signature fields are kept, so that the signatures stay. Their ancestors are kept too, without the other fields these contain. The form is removed when no field is left. The XFA form is always removed.
- The fields removed leave the calculation order of the form and the structure tree.

## Remove a field

[RemoveField](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.RemoveField) removes a field, its descendants and their widgets from the form and from the pages:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_RemoveField;format=md-fenced-code-block;dedent=true -->
```csharp
// The field is removed from the form with its descendants, and their widgets from the pages
var field = document.Form.FindField("address")!;
document.Form.RemoveField(field);
```
<!-- endref -->

- The field leaves the fields of its parent, or of the form, and the calculation order. The signature flags of the form are computed again.
- Removing a signed signature field removes its signature, and the certification it gives: save the document in full, as an incremental save keeps the signed revision. To remove the signatures and keep the fields, see [Remove signatures](../07-Security/04-DigitalSignatures.md#remove-signatures).

To run the calculation and format scripts of a form, see [Form scripts](10-FormScripts.md).
