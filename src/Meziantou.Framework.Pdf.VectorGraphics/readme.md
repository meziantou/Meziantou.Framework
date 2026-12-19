# Meziantou.Framework.Pdf.VectorGraphics

Draws the scenes of [Meziantou.Framework.VectorGraphics](https://www.nuget.org/packages/Meziantou.Framework.VectorGraphics)
(charts, diagrams, your own drawings) as PDF with [Meziantou.Framework.Pdf](https://www.nuget.org/packages/Meziantou.Framework.Pdf):
vector shapes, images, gradients, clipping, masks, blend modes, transparency and links. The drawing is tagged for the assistive
technologies, described by the title and the description of the scene. PDF has no filters: a scene with a blur, a drop
shadow or a color matrix throws `NotSupportedException`. Each text is drawn with the face of its family of the fonts
of the scene, and the PDF embeds the subsets of the faces it uses. Without fonts, the texts are drawn with Helvetica,
whose widths the default text measurer uses.

## Usage

<!-- ref:../../tests/Meziantou.Framework.Pdf.VectorGraphics.Tests/ScenePdfRendererTests.cs;region=PdfVectorGraphics_ToPdf;format=md-fenced-code-block;dedent=true -->
```csharp
var testData = Path.Combine(AppContext.BaseDirectory, "TestData");

// The fonts of the texts: the layout measures the texts with them, and the PDF embeds the subsets it uses
var fonts = SceneFontCollection.Load(Path.Combine(testData, "LiberationSans-Regular.woff2"), Path.Combine(testData, "LiberationSans-Bold.woff2"));

var plot = new Plot { Title = "Sales by region", Width = 400, Height = 300 };
plot.Add(new BarMark<(string Region, double Amount)>([("North", 12), ("South", 7)], x: sale => sale.Region, y: sale => sale.Amount));

var document = plot.ToPdf(new ScenePdfOptions { Fonts = fonts });
var pdf = document.ToByteArray();
```
<!-- endref -->

## Flow documents

The `Scene` extension method adds a scene, a chart or a diagram to a `PdfFlowDocument` (or a cell of its tables): a
figure laid out between the paragraphs, scaled down to the width of the column.

<!-- ref:../../tests/Meziantou.Framework.Pdf.VectorGraphics.Tests/ScenePdfRendererTests.cs;region=PdfFlowDocument_Chart;format=md-fenced-code-block;dedent=true -->
```csharp
var plot = new Plot { Title = "Sales by region", Description = "North sold 12 units, South 7.", Width = 400, Height = 300 };
plot.Add(new BarMark<(string Region, double Amount)>([("North", 12), ("South", 7)], x: sale => sale.Region, y: sale => sale.Amount));

var flow = new PdfFlowDocument(new PdfFlowOptions { Title = "Report", Language = "en-US" });
flow.Heading(1, "Sales")
    .Paragraph("The sales of the quarter, by region:")
    .Scene(plot) // a figure of the flow, scaled down to the width of the page
    .Paragraph("North sold more than South.");

var document = flow.Build();
```
<!-- endref -->
