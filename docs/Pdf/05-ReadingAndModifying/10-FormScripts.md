---
title: Form scripts
description: Read the scripts of a form, and run its keystroke, validation, calculation and format scripts in a sandbox when values are set.
---

Many forms calculate fields from others (a total from quantities and prices) and format values (currencies, dates) with JavaScript. `Meziantou.Framework.Pdf` reads these scripts; `Meziantou.Framework.Pdf.JavaScript` runs them.

```bash
dotnet add package Meziantou.Framework.Pdf.JavaScript
```

## Read the scripts

<!-- ref:../../../tests/Meziantou.Framework.Pdf.Tests/PdfInteractiveFormTests.cs;region=Pdf_ReadFormScripts;format=md-fenced-code-block;dedent=true -->
```csharp
var total = form.FindField("Total")!;
var calculate = total.Actions.Calculate?.Script;
var order = form.CalculationOrder;
var documentScripts = document.JavaScripts;
```
<!-- endref -->

- [Actions](cref:Meziantou.Framework.Pdf.PdfFormField.Actions) gives the [keystroke](cref:Meziantou.Framework.Pdf.PdfFieldActions.Keystroke), [format](cref:Meziantou.Framework.Pdf.PdfFieldActions.Format), [validation](cref:Meziantou.Framework.Pdf.PdfFieldActions.Validate) and [calculation](cref:Meziantou.Framework.Pdf.PdfFieldActions.Calculate) scripts of a field.
- [CalculationOrder](cref:Meziantou.Framework.Pdf.PdfInteractiveForm.CalculationOrder) lists the calculated fields in the order a viewer calculates them.
- [JavaScripts](cref:Meziantou.Framework.Pdf.PdfDocument.JavaScripts) gives the document-level scripts, which usually declare the functions the fields call.
- [PdfTextField.SetValue](cref:Meziantou.Framework.Pdf.PdfTextField.SetValue) sets a value and the text its appearance shows, as a format script does: the value keeps `1234.5` while the field shows `$1,234.50`.

## Run the scripts

[CreateScriptSession](cref:Meziantou.Framework.Pdf.JavaScript.PdfInteractiveFormScriptExtensions.CreateScriptSession) creates a sandbox that runs the scripts when values are set through it:

<!-- ref:../../../tests/Meziantou.Framework.Pdf.JavaScript.Tests/PdfFormScriptSessionTests.cs;region=PdfJavaScript_SetValue;format=md-fenced-code-block;dedent=true -->
```csharp
using var scripts = document.Form.CreateScriptSession(new PdfFormScriptOptions
{
    Timeout = TimeSpan.FromSeconds(1),
    MaxStatements = 1_000_000,
    MemoryLimit = 64 * 1024 * 1024,
});

scripts.SetValue("Price", "12.5");
var result = scripts.SetValue("Quantity", "3");
```
<!-- endref -->

[SetValue](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptSession.SetValue) runs the scripts as a viewer does when a user commits a value:

1. The keystroke script of the field, then its validation script: when one sets `event.rc = false`, the value is rejected ([IsAccepted](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptResult.IsAccepted) is `false`) and nothing changes.
2. The calculation scripts of the form, in the calculation order.
3. The format scripts of the fields that changed: their appearances show the text the script gives.

[Changes](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptResult.Changes) lists each field that changed, with its old value, new value and displayed text. [SetValues](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptSession.SetValues) sets several values and calculates once at the end; [Recalculate](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptSession.Recalculate) runs the calculations alone. Save the document to keep the values.

## What the scripts can do

- The scripts never run by themselves: opening a document or setting [Value](cref:Meziantou.Framework.Pdf.PdfFormField.Value) runs none. The document-level scripts run once, when the session is created: a script that has several names runs under the first one only. The open action never runs. The document-level scripts and the field scripts share the document object (`this`): what a document-level script declares or sets on `this` is seen by the field scripts.
- Setting a field to the value it already has changes nothing: its appearance, written by its format script, is kept.
- They see the `event` object, the fields (`this.getField`, with `value`, `valueAsString`, `type`, `readonly`, `getArray`, `isBoxChecked`, `checkThisBox`...), the AF functions of the viewers (`AFSimple_Calculate`, `AFNumber_Format`, `AFNumber_Keystroke`, `AFPercent_*`, `AFDate_*`, `AFTime_*`, `AFSpecial_*`, `AFRange_Validate`, `AFMergeChange`), `util.printf`, `util.printd`, `util.scand` and `app.alert`, which calls [Alert](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.Alert). The callback cannot use the session, which throws `InvalidOperationException`: set the other values when the call that ran the script returns.
- `AFNumber_Keystroke` reads the separators of the style of the field: with a decimal period, `1,234` is 1234; with a decimal comma, `1.234,5` is 1234.5. A separator that cannot separate thousands is a decimal separator (`1,5` is 1.5 in every style). The value of the field is always written with a decimal period.
- `AFSimple_Calculate` uses all the fields under a parent field when it is given the name of the parent, and rounds the total to 6 decimals.
- `AFDate_KeystrokeEx` and `util.scand` read a year of one or two digits as a year between 1950 and 2049, accept the name of the day when the format has one, and reject a time that does not exist (`10:75`).
- `AFSpecial_KeystrokeEx` checks each character of the mask: `9` is a digit, `A` a letter, `O` a letter or a digit and `X` any character. The other characters are themselves.
- The calls that reach outside of the form (submitting, mailing, printing, opening a URL or a document, menu items) do nothing, and are reported in the [diagnostics](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptResult.Diagnostics).
- Each script, and all the scripts of an operation together, are limited in time, statements and memory (see [Limits](#limits)). An error or a limit exceeded is a diagnostic, and the other scripts run, as in the viewers; set [ThrowOnScriptError](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.ThrowOnScriptError) to throw instead.
- The numbers and the dates are formatted with fixed rules, not with the culture of the machine: the results are the same everywhere. A script may set a read-only field, as calculations do; [SetValue](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptSession.SetValue) refuses it.
- Only the commit of a value runs the keystroke script (`event.willCommit` is `true`): there is no typing.
- The appearance properties a script sets on a field (`textColor`, `display`...) are ignored.

## Limits

[PdfFormScriptOptions](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions) limits each script, and the scripts of an operation together. An operation is the creation of the session, which runs the document-level scripts, or a call to [SetValue](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptSession.SetValue), [SetValues](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptSession.SetValues) or [Recalculate](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptSession.Recalculate).

| Limit | Each script | Default | All the scripts of an operation | Default |
| --- | --- | --- | --- | --- |
| Time | [Timeout](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.Timeout) | 1 second | [OperationTimeout](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.OperationTimeout) | 10 times the limit of a script |
| Statements | [MaxStatements](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.MaxStatements) | 1,000,000 | [MaxOperationStatements](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.MaxOperationStatements) | 10 times the limit of a script |
| Memory allocated | [MemoryLimit](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.MemoryLimit) | 64 MB | [OperationMemoryLimit](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.OperationMemoryLimit) | 4 times the limit of a script |
| Depth of the calls | [RecursionLimit](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.RecursionLimit) | 1,000 | | |

- A script that exceeds its limits is stopped and reported, and the next scripts run. When the scripts of an operation exceed theirs, the next scripts of the operation do not run: one diagnostic reports it. The values are kept as after an error: a value whose keystroke or validation script does not run is accepted. The next operation starts with a new budget.
- The time and the memory of an operation are those of its scripts. The time that the library takes to write the values and the appearances is not counted.
- What the scripts keep in the variables of the document stays in memory until the session is disposed. Dispose the session when you no longer need it, rather than keeping it for many operations on a document you do not trust.
- The [diagnostics](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptResult.Diagnostics) of an operation are at most 1,000, then a last one that tells that the next ones are not listed. A message longer than 4,096 characters is cut; the [Alert](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.Alert) callback receives the whole text.
- [CancellationToken](cref:Meziantou.Framework.Pdf.JavaScript.PdfFormScriptOptions.CancellationToken) stops the scripts of the session.
