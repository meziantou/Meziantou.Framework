---
title: Brushes and pens
description: Paint shapes with colors, gradients, images and patterns, and draw outlines with widths, joins, caps, dashes and arrow heads.
---

A brush says how the inside of a shape is painted; a pen says how its outline is drawn. Both are immutable: create
them once and reuse them.

## Paint with a color

An [Rgba32](cref:Meziantou.Framework.Imaging.Rgba32) or an [Rgba64](cref:Meziantou.Framework.Imaging.Rgba64) converts to a [SolidBrush](cref:Meziantou.Framework.Imaging.Drawing.SolidBrush), so a color can be passed wherever a brush is expected. Colors
come from the [Colors](cref:Meziantou.Framework.Imaging.Colors) class (the named colors of CSS), from a constructor (`new Rgba32(255, 200, 0, 128)`, the last
value being the alpha), or from `Rgba32.ParseHex("#E63946")`.

Every brush has an [Opacity](cref:Meziantou.Framework.Imaging.Drawing.Brush.Opacity), as `globalAlpha` of the HTML canvas: it multiplies the alpha of the paint at each pixel.
A brush also has a [BlendMode](cref:Meziantou.Framework.Imaging.Drawing.BlendMode) and a [CompositeMode](cref:Meziantou.Framework.Imaging.Drawing.CompositeMode), which say how its paint is mixed with the pixels under it: see
[Layers, masks and filters](05-LayersMasksAndFilters.md).

The color of a brush is a set of sample values of the image: no color profile is applied, unless the drawing says what
its colors are (see [Rendering quality](06-RenderingQuality.md)).

## Paint with a gradient

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/DrawingExamples.cs;region=Imaging_DrawGradients;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawGradients(string outputPath)
{
    // Gradients are positioned in the coordinates of the canvas, not of the shape they fill
    var linear = new LinearGradientBrush(new PointD(6, 0), new PointD(70, 0), [new GradientStop(0, Colors.Crimson), new GradientStop(1, Colors.Gold)]);

    // A light on a sphere: the gradient spreads from a focal point above and left of the center
    var radial = new RadialGradientBrush(new PointD(112, 40), 32, [new GradientStop(0, Colors.White), new GradientStop(1, Colors.MidnightBlue)])
    {
        FocalPoint = new PointD(102, 30),
    };

    // A color wheel: the colors go around the center, clockwise from its right
    var sweep = new SweepGradientBrush(new PointD(188, 40), [
        new GradientStop(0, Colors.Red),
        new GradientStop(1 / 3.0, Colors.Lime),
        new GradientStop(2 / 3.0, Colors.Blue),
        new GradientStop(1, Colors.Red)]);

    // A color for each corner of a triangle, mixed across it
    PointD[] triangle = [new(262, 8), new(294, 72), new(230, 72)];
    var mesh = new PathGradientBrush(triangle, [Colors.Red, Colors.Lime, Colors.Blue], Colors.White);

    using var image = new Image<Rgba32>(300, 80, Colors.White);
    image.Draw(canvas =>
    {
        canvas.FillRectangle(linear, new RectangleD(6, 8, 64, 64));
        canvas.FillCircle(radial, new PointD(112, 40), 32);
        canvas.FillCircle(sweep, new PointD(188, 40), 32);
        canvas.FillPolygon(mesh, triangle);
    });

    image.Save(outputPath);
}
```
<!-- endref -->

![Four gradients: a square from red on the left to yellow on the right, a dark blue sphere with a white highlight at its top left, a color wheel going from red on the right to green and blue clockwise, and a triangle with a red, a green and a blue corner fading to white in its middle](images/DrawGradients.png)

| Brush | Colors change |
| --- | --- |
| [LinearGradientBrush](cref:Meziantou.Framework.Imaging.Drawing.LinearGradientBrush) | Along the line between two points |
| [RadialGradientBrush](cref:Meziantou.Framework.Imaging.Drawing.RadialGradientBrush) | From a center up to a radius (a circle, or an ellipse with two radii) |
| [SweepGradientBrush](cref:Meziantou.Framework.Imaging.Drawing.SweepGradientBrush) | Around a center, with the angle, clockwise from [StartAngle](cref:Meziantou.Framework.Imaging.Drawing.SweepGradientBrush.StartAngle) to [EndAngle](cref:Meziantou.Framework.Imaging.Drawing.SweepGradientBrush.EndAngle) (a full turn from the right of the center by default) |
| [PathGradientBrush](cref:Meziantou.Framework.Imaging.Drawing.PathGradientBrush) | Across a polygon, from the color of each corner to the color of a center |
| [MeshGradientBrush](cref:Meziantou.Framework.Imaging.Drawing.MeshGradientBrush) | Across patches with curved sides, from the color of each of their corners (see [below](#paint-with-a-mesh-gradient)) |

- A [GradientStop](cref:Meziantou.Framework.Imaging.Drawing.GradientStop) is an offset from 0 to 1 and a color. Two stops with the same offset make a hard edge. Stops are
  mixed on alpha-premultiplied values, so a transparent stop does not tint its neighbors.
- Gradients are placed in the coordinates of the canvas, whatever the shape they fill. Their [Transform](cref:Meziantou.Framework.Imaging.Drawing.GradientBrush.Transform) places them
  differently: a rotation turns a gradient, and a scaling that differs on both axes makes a radial gradient
  elliptical.
- [SpreadMode](cref:Meziantou.Framework.Imaging.Drawing.GradientBrush.SpreadMode) gives the colors beyond the first and the last stops: `Pad` (the default) extends them, `Repeat` and
  `Reflect` repeat the gradient, and `Transparent` paints nothing there.
- A radial gradient can spread from a [FocalPoint](cref:Meziantou.Framework.Imaging.Drawing.RadialGradientBrush.FocalPoint) that is not its center, a highlight on a sphere. With a
  [FocalRadius](cref:Meziantou.Framework.Imaging.Drawing.RadialGradientBrush.FocalRadius), it starts on a circle around that point instead, as the radial gradients of SVG 2 and of the HTML
  canvas do.
- The colors of a sweep gradient change abruptly at its start angle, unless it ends on the color it starts with.
- A [PathGradientBrush](cref:Meziantou.Framework.Imaging.Drawing.PathGradientBrush) mixes its colors across the triangles from the center to each side, and paints nothing outside
  them. The center is the mean of the points unless one is given. Its cost grows with the number of points.

## Paint with a mesh gradient

A [MeshGradientBrush](cref:Meziantou.Framework.Imaging.Drawing.MeshGradientBrush) paints free-form gradients: a mesh of patches, each bounded by four cubic Bézier curves
with a color at each corner, mixed smoothly across its surface. These are the mesh gradients of SVG 2 and the shadings
of types 6 and 7 of PDF:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/DrawingExamples.cs;region=Imaging_DrawMeshGradient;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawMeshGradient(string outputPath)
{
    // Each patch is bounded by four cubic Bézier curves, given as 12 points from its top-left corner: the top side
    // from left to right, then the right side, the bottom side from right to left, and the left side
    var left = MeshGradientPatch.CreateCoons(
        [new(10, 10), new(50, -5), new(90, 25), new(130, 10),
         new(120, 40), new(140, 70), new(130, 100),
         new(90, 115), new(50, 85), new(10, 100),
         new(25, 70), new(-5, 40)],
        [Colors.Crimson, Colors.Gold, Colors.SeaGreen, Colors.RoyalBlue]);

    // The second patch starts where the first one ends: its left side is the right side of the first one, reversed
    var right = MeshGradientPatch.CreateCoons(
        [new(130, 10), new(170, 30), new(210, -5), new(250, 15),
         new(235, 45), new(260, 75), new(250, 100),
         new(210, 120), new(170, 90), new(130, 100),
         new(140, 70), new(120, 40)],
        [Colors.Gold, Colors.White, Colors.DarkViolet, Colors.SeaGreen]);

    var mesh = new MeshGradientBrush([left, right]);

    // The brush paints only inside its patches: fill the whole canvas with it
    using var image = new Image<Rgba32>(260, 120, Colors.White);
    image.Draw(canvas => canvas.Fill(mesh));
    image.Save(outputPath);
}
```
<!-- endref -->

![Two patches side by side with wavy sides: the left one goes from crimson at its top left to gold, sea green and royal blue at its other corners, the right one from gold to white, dark violet and sea green](images/DrawMeshGradient.png)

- [MeshGradientPatch.CreateCoons](cref:Meziantou.Framework.Imaging.Drawing.MeshGradientPatch.CreateCoons) makes a patch from the 12 points of its boundary, from its top-left corner: the top
  side from left to right, then the right, bottom and left sides, each a Bézier curve of 4 points that shares its ends
  with its neighbors. A straight side has its control points at a third and two thirds of it. It is the order of a
  patch of a PDF type 6 shading and of an SVG `meshpatch`.
- [MeshGradientPatch.CreateTensorProduct](cref:Meziantou.Framework.Imaging.Drawing.MeshGradientPatch.CreateTensorProduct) takes the 16 control points of the surface, row by row, whose four inner
  points shape the inside of the patch (PDF type 7).
- The corner colors go around the patch from its top-left corner: top-left, top-right, bottom-right, bottom-left. The
  color of a point is the bilinear mix of the corners in the parameters of the surface, on alpha-premultiplied values.
- The patches are painted in order, so a later patch covers an earlier one. Where a patch folds over itself, the part
  with the largest parameters is shown, as PDF specifies.
- Nothing is painted outside the patches, whatever the shape that is filled: fill the canvas or the outline of the
  mesh. A pixel takes the color of its center, so the outline of the mesh is not antialiased; fill a path that follows
  it, or a shape inside it, for smooth edges. [Transform](cref:Meziantou.Framework.Imaging.Drawing.MeshGradientBrush.Transform) places the mesh on the canvas.
- Each patch is cut into small triangles, less than a tenth of a pixel away from its surface, before the shape is
  painted; their memory is charged to the allocation limit of the image. A mesh of many patches stacked on each other,
  where each pixel would test too many of them, is not painted: the draw call throws an
  [UnsupportedImageFeatureException](cref:Meziantou.Framework.Imaging.UnsupportedImageFeatureException).

## Choose how the colors of a gradient mix

[ColorSpace](cref:Meziantou.Framework.Imaging.Drawing.GradientBrush.ColorSpace) says in which space the colors of two stops are mixed. Each row is the same gradient from blue to yellow:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/DrawingExamples.cs;region=Imaging_GradientColorSpaces;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawGradientColorSpaces(string outputPath)
{
    GradientColorSpace[] spaces = [GradientColorSpace.Encoded, GradientColorSpace.LinearSrgb, GradientColorSpace.Oklab, GradientColorSpace.Oklch];

    using var image = new Image<Rgba32>(256, 100, Colors.White);
    image.Draw(canvas =>
    {
        for (var i = 0; i < spaces.Length; i++)
        {
            // From blue to yellow, one row per color space, from top to bottom
            var brush = new LinearGradientBrush(new PointD(8, 0), new PointD(248, 0), [new GradientStop(0, Colors.Blue), new GradientStop(1, Colors.Yellow)])
            {
                ColorSpace = spaces[i],
            };
            canvas.FillRectangle(brush, new RectangleD(8, 4 + (i * 24), 240, 20));
        }
    });

    image.Save(outputPath);
}
```
<!-- endref -->

![Four bars from blue to yellow: the first one goes through a dull gray, the second one through a light gray, the third one through a light blue-gray, and the fourth one through bright cyan and green](images/DrawGradientColorSpaces.png)

| [GradientColorSpace](cref:Meziantou.Framework.Imaging.Drawing.GradientColorSpace) | Mixes | Half way from red to green |
| --- | --- | --- |
| [Encoded](cref:Meziantou.Framework.Imaging.Drawing.GradientColorSpace.Encoded) (the default, as CSS and SVG) | The stored sample values | A dark olive, (128, 128, 0) |
| [LinearSrgb](cref:Meziantou.Framework.Imaging.Drawing.GradientColorSpace.LinearSrgb) | Light, as light does | A yellow, (188, 188, 0) |
| [Oklab](cref:Meziantou.Framework.Imaging.Oklab) | A space where lightness and hue change evenly: no dull band between two saturated colors | (208, 168, 0) |
| [Oklch](cref:Meziantou.Framework.Imaging.Oklch) | The lightness, the chroma and the hue of Oklab, the hue along the shorter arc as CSS does | An orange |

The stops are taken as sRGB colors. From blue to yellow, [Oklab](cref:Meziantou.Framework.Imaging.Oklab) goes through a gray where [Oklch](cref:Meziantou.Framework.Imaging.Oklch) goes through a teal.

## Draw an image

[DrawImage](cref:Meziantou.Framework.Imaging.Drawing.DrawingCanvas.DrawImage) draws a frame of another image: at a position (its pixels as they are), stretched to a rectangle, a region
of it stretched to a rectangle (a sprite of a sheet), or placed by an [AffineTransform](cref:Meziantou.Framework.Imaging.AffineTransform) (turned, skewed, mirrored), with
an optional opacity:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawCard;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ComposeCard(string photoPath, string outputPath)
{
    using var photo = Image.Load(photoPath);
    using var card = new Image<Rgba32>(320, 120);

    var shade = new LinearGradientBrush(new PointD(0, 0), new PointD(0, 120), [new GradientStop(0, Rgba32.ParseHex("#2B5876")), new GradientStop(1, Rgba32.ParseHex("#4E4376"))]);
    var portrait = new VectorPathBuilder().AddCircle(new PointD(60, 60), 40).Build();
    var ring = new Pen(Colors.White, 3);
    var rule = new Pen(new Rgba32(255, 255, 255, 160), 2) { DashPattern = [6, 4] };
    var gauge = new Pen(Colors.Gold, 6) { LineCap = LineCap.Round };

    card.Frames[0].Draw(canvas =>
    {
        // The pixels outside the rounded corners stay transparent
        canvas.FillRoundedRectangle(shade, new Rectangle(0, 0, 320, 120), 16);

        // The photo is stretched to the square around the circle, and only changes the inside of the circle
        canvas.Clip(portrait, clipped => clipped.DrawImage(photo.Frames[0], new Rectangle(20, 20, 80, 80)));
        canvas.Stroke(ring, portrait);

        // Dashes of 6 pixels and gaps of 4, then three quarters of a circle from its top, clockwise
        canvas.StrokeLine(rule, new PointD(120, 60), new PointD(300, 60));
        canvas.StrokeArc(gauge, new PointD(270, 30), 14, -90, 270);
    });

    card.Save(outputPath);
}
```
<!-- endref -->

![A card with rounded corners and a blue to purple gradient: a round photo of a landscape in a white ring on the left, a dashed white line in the middle, and three quarters of a yellow ring on the right](images/ComposeCard.png)

- An image drawn on whole pixels without scaling keeps its pixels exactly. A quarter turn or a mirror keeps them too.
- Its pixels are converted to the pixel format of the canvas, and no color profile is applied.
- The frame cannot be one of the frames the canvas draws on. It can be another frame of the same image when the drawing
  is on one frame ([ImageFrame.Draw](cref:Meziantou.Framework.Imaging.ImageFrame.Draw)).

The [ImageSampling](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling) says how the image is read when it is not drawn on whole pixels:

| [ImageSampling](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling) | Reads |
| --- | --- |
| [Bilinear](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling.Bilinear) (the default) | The four pixels around a position, interpolated |
| [Nearest](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling.Nearest) | The pixel that contains the position: an enlarged image keeps square pixels (pixel art) |
| [Bicubic](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling.Bicubic) | The sixteen pixels around a position, as browsers draw a scaled image with high quality |
| [Smooth](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling.Smooth) | Every pixel of the image a pixel of the canvas covers: a photo drawn as a thumbnail has no aliasing |
| [Box](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling.Box) | The average of what a pixel of the canvas covers: sharper on stripes reduced by a whole factor |

With the first three, an image drawn much smaller than it is skips pixels. Each pixel of the canvas reads as many pixels
of the image as it covers: [Resize](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Resize) an image that is drawn many times (see
[Resizing](../06-Processing/03-Resizing.md)).

An [ImageBrush](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush) paints any shape, or a text, with an image. Its [Transform](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush.Transform) places the image on the canvas, and
[WrapMode](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush.WrapMode) gives the colors around it: `Transparent` (the default), `Pad`, `Repeat` (tiles) or `Reflect`. [WrapModeX](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush.WrapModeX)
and [WrapModeY](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush.WrapModeY) set each direction (a row of tiles), [SourceRegion](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush.SourceRegion) uses a part of the image, and [Sampling](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush.Sampling) and
[Opacity](cref:Meziantou.Framework.Imaging.Drawing.ImageBrush.Opacity) work as above.

## Draw an image in perspective

[DrawImage](cref:Meziantou.Framework.Imaging.Drawing.DrawingCanvas.DrawImage) with four points draws an image on a quadrilateral, as a plane seen in perspective: a screenshot on the
screen of a photo, a label on a wall.

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DrawPerspective;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawOnScreen(string photoPath, string screenshotPath, string outputPath)
{
    using var photo = Image.Load(photoPath);
    using var screenshot = Image.Load(screenshotPath);

    // Where the four corners of the screenshot go on the photo, from its top-left corner, clockwise. The
    // screenshot is larger than the screen: smooth sampling reads every pixel of it that a pixel of the photo covers.
    photo.Draw(canvas => canvas.DrawImage(
        screenshot.Frames[0],
        new PointD(40, 30),
        new PointD(180, 44),
        new PointD(176, 132),
        new PointD(36, 150),
        ImageSampling.Smooth));

    photo.Save(outputPath);
}
```
<!-- endref -->

![A landscape picture drawn in perspective on a brown background: its right side is shorter than its left side, as a screen turned away](images/DrawOnScreen.png)

The four corners of the image go to the four points, in the order top-left, top-right, bottom-right, bottom-left.
The points must be the corners of a convex quadrilateral, in order around it (the other way around mirrors the image).
Straight lines stay straight, and what is further away is smaller. With [ImageSampling.Smooth](cref:Meziantou.Framework.Imaging.Drawing.ImageSampling.Smooth), each pixel reads what it
covers of the image, which changes from the near side to the far side. A [ProjectiveTransform](cref:Meziantou.Framework.Imaging.ProjectiveTransform) can place an image the
same way: see [Transformations](04-Transformations.md).

## Paint with a pattern

A [PatternBrush](cref:Meziantou.Framework.Imaging.Drawing.PatternBrush) repeats a tile: a ready-made hatch, or a drawing made by a callback.

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/DrawingExamples.cs;region=Imaging_DrawPatterns;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawPatterns(string outputPath)
{
    // Ready-made tiles of 8 by 8 pixels: lines, or a fraction of the pixels
    var crossHatch = new PatternBrush(HatchStyle.DiagonalCross, Colors.SteelBlue, Colors.White);
    var halftone = new PatternBrush(HatchStyle.Percent50, Colors.DarkSlateGray, Colors.LightGray);

    // A tile of 16 by 16 drawn once by a callback, then repeated: a dot, the tiles turned by 45 degrees
    var dots = new PatternBrush(new RectangleD(0, 0, 16, 16), tile =>
    {
        tile.Fill(Colors.MistyRose);
        tile.FillCircle(Colors.Crimson, new PointD(8, 8), 4);
    })
    {
        Transform = AffineTransform.CreateRotation(45),
    };

    using var image = new Image<Rgba32>(300, 100, Colors.White);
    image.Draw(canvas =>
    {
        canvas.FillRoundedRectangle(crossHatch, new RectangleD(10, 10, 80, 80), 12);
        canvas.FillRoundedRectangle(halftone, new RectangleD(110, 10, 80, 80), 12);
        canvas.FillRoundedRectangle(dots, new RectangleD(210, 10, 80, 80), 12);
    });

    image.Save(outputPath);
}
```
<!-- endref -->

![Three rounded squares: a blue diagonal cross-hatch on white, a fine dark gray and light gray checkerboard, and red dots in diagonal rows on pale pink](images/DrawPatterns.png)

- A [HatchStyle](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle) and two colors make a tile of 8 by 8 pixels: lines ([Horizontal](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.Horizontal), [Vertical](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.Vertical), [Cross](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.Cross),
  [ForwardDiagonal](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.ForwardDiagonal), [BackwardDiagonal](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.BackwardDiagonal), [DiagonalCross](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.DiagonalCross)) or a fraction of the pixels ([Percent10](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.Percent10) to [Percent90](cref:Meziantou.Framework.Imaging.Drawing.HatchStyle.Percent90)). The
  tile starts at the origin of the canvas, so shapes painted with the same hatch line up, and on whole pixels each pixel
  has exactly the color of the tile.
- A tile drawn by a callback is a rectangle of the coordinates of the pattern. It is drawn once at the size it has on
  the canvas, then repeated: an enlarged pattern stays sharp. What the callback draws outside the tile is not painted.
- The callback must draw the same thing every time: it runs again when the size of the tile changes. It can use any
  brush but its own pattern. The pixels of every tile a drawing draws, at least 1,024 for each tile, those of the
  patterns inside the tiles included, count toward [MaxTotalPixels](cref:Meziantou.Framework.Imaging.ImageResourceLimits.MaxTotalPixels): patterns that paint other patterns can draw a
  number of tiles that grows exponentially with their depth.
- [Transform](cref:Meziantou.Framework.Imaging.Drawing.PatternBrush.Transform) places and turns the tiles, [SpacingX](cref:Meziantou.Framework.Imaging.Drawing.PatternBrush.SpacingX) and [SpacingY](cref:Meziantou.Framework.Imaging.Drawing.PatternBrush.SpacingY) leave a gap after each tile, and [WrapModeX](cref:Meziantou.Framework.Imaging.Drawing.PatternBrush.WrapModeX) and
  [WrapModeY](cref:Meziantou.Framework.Imaging.Drawing.PatternBrush.WrapModeY) say how tiles are laid in each direction (`Repeat` by default; `Transparent` paints one tile in that
  direction).

## Choose the width, the joins and the caps of a pen

A [Pen](cref:Meziantou.Framework.Imaging.Drawing.Pen) is a brush and a width, centered on the outline it draws:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/DrawingExamples.cs;region=Imaging_DrawJoinsAndCaps;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawJoinsAndCaps(string outputPath)
{
    LineJoin[] joins = [LineJoin.Miter, LineJoin.Round, LineJoin.Bevel];
    LineCap[] caps = [LineCap.Butt, LineCap.Round, LineCap.Square];

    // A thin line on the path shows where the wide stroke is centered
    var path = new Pen(Colors.White, 1);

    using var image = new Image<Rgba32>(300, 120, Colors.White);
    image.Draw(canvas =>
    {
        for (var i = 0; i < 3; i++)
        {
            var x = 30 + (i * 95);

            // The corner of the path is a join
            PointD[] corner = [new(x, 55), new(x + 30, 15), new(x + 60, 55)];
            canvas.StrokePolyline(new Pen(Colors.SteelBlue, 12) { LineJoin = joins[i] }, corner);
            canvas.StrokePolyline(path, corner);

            // The ends of an open path are caps
            var start = new PointD(x + 5, 95);
            var end = new PointD(x + 55, 95);
            canvas.StrokeLine(new Pen(Colors.Coral, 12) { LineCap = caps[i] }, start, end);
            canvas.StrokeLine(path, start, end);
        }
    });

    image.Save(outputPath);
}
```
<!-- endref -->

![Three thick blue corners with a pointed, a round and a cut-off tip, above three thick orange lines whose ends are flat at the end of the path, rounded, and squared beyond it; a thin white line shows the path in each](images/DrawJoinsAndCaps.png)

| Property | Values |
| --- | --- |
| [LineJoin](cref:Meziantou.Framework.Imaging.Drawing.LineJoin) (the corners) | [Miter](cref:Meziantou.Framework.Imaging.Drawing.LineJoin.Miter) (the default; beveled beyond [MiterLimit](cref:Meziantou.Framework.Imaging.Drawing.Pen.MiterLimit)), [Round](cref:Meziantou.Framework.Imaging.Drawing.LineJoin.Round), [Bevel](cref:Meziantou.Framework.Imaging.Drawing.LineJoin.Bevel) |
| [LineCap](cref:Meziantou.Framework.Imaging.Drawing.LineCap) (the ends of open contours) | [Butt](cref:Meziantou.Framework.Imaging.Drawing.LineCap.Butt) (the default: the stroke ends at the end of the path), [Round](cref:Meziantou.Framework.Imaging.Drawing.LineCap.Round), [Square](cref:Meziantou.Framework.Imaging.Drawing.LineCap.Square) (it goes beyond by half the width) |
| [Alignment](cref:Meziantou.Framework.Imaging.Drawing.Pen.Alignment) | [Center](cref:Meziantou.Framework.Imaging.Drawing.PenAlignment.Center) (the default), [Inside](cref:Meziantou.Framework.Imaging.Drawing.PenAlignment.Inside) or [Outside](cref:Meziantou.Framework.Imaging.Drawing.PenAlignment.Outside) what the path fills |
| [ScalesWithTransform](cref:Meziantou.Framework.Imaging.Drawing.Pen.ScalesWithTransform) | `true` by default: see [Transformations](04-Transformations.md) |

- The parts of a stroke that overlap are painted once, also with a translucent paint.
- [PenAlignment.Inside](cref:Meziantou.Framework.Imaging.Drawing.PenAlignment.Inside) keeps an outline inside its shape, so that it does not make the shape larger or go over what is
  next to it, as the border of the chart in [Shapes and paths](02-ShapesAndPaths.md) does. [Outside](cref:Meziantou.Framework.Imaging.Drawing.PenAlignment.Outside) keeps it outside,
  so that it does not cover the shape: the outline of a text.
- A pen of width 0 is a hairline: one pixel of the canvas wide, whatever the transformation.

## Draw dashes, dots and arrow heads

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/DrawingExamples.cs;region=Imaging_DrawDashes;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DrawDashes(string outputPath)
{
    // Dashes of 10 pixels and gaps of 5
    var dashed = new Pen(Colors.SteelBlue, 3) { DashPattern = [10, 5] };

    // Dashes of length 0 are drawn by their caps alone: round caps make dots
    var dotted = new Pen(Colors.SteelBlue, 5) { DashPattern = [0, 10], LineCap = LineCap.Round };

    // A long dash, a gap, a short dash, a gap, repeated
    var dashDot = new Pen(Colors.SteelBlue, 3) { DashPattern = [14, 4, 3, 4] };

    // A disk at the start and an arrow head at the end, scaled by the width of the pen
    var arrow = new Pen(Colors.Crimson, 3) { StartMarker = LineMarker.Circle, EndMarker = LineMarker.Arrow };

    using var image = new Image<Rgba32>(260, 130, Colors.White);
    image.Draw(canvas =>
    {
        canvas.StrokeLine(dashed, new PointD(20, 20), new PointD(240, 20));
        canvas.StrokeLine(dotted, new PointD(20, 45), new PointD(240, 45));
        canvas.StrokeLine(dashDot, new PointD(20, 70), new PointD(240, 70));
        canvas.StrokeBezier(arrow, new PointD(20, 110), new PointD(100, 80), new PointD(160, 125), new PointD(235, 95));
    });

    image.Save(outputPath);
}
```
<!-- endref -->

![Three blue lines: dashed, dotted, and alternating long and short dashes; below, a red curve with a dot at its start and an arrow head at its end](images/DrawDashes.png)

- [DashPattern](cref:Meziantou.Framework.Imaging.Drawing.Pen.DashPattern) is a list of lengths in pixels, alternately of a dash and of a gap, repeated along each contour. A
  pattern of an odd number of lengths is used twice: `[4]` is dashes of 4 and gaps of 4. [DashOffset](cref:Meziantou.Framework.Imaging.Drawing.Pen.DashOffset) is where a
  contour starts in the pattern.
- Each dash gets the caps of the pen at both ends. A dash of length 0 is drawn by its caps alone: `[0, 5]` with round
  caps is a dotted line, and nothing with butt caps.
- On a closed contour, the last dash continues with the first one when the contour ends in the middle of a dash.
- [StartMarker](cref:Meziantou.Framework.Imaging.Drawing.Pen.StartMarker) and [EndMarker](cref:Meziantou.Framework.Imaging.Drawing.Pen.EndMarker) draw a shape at the ends of open contours: [LineMarker.Arrow](cref:Meziantou.Framework.Imaging.Drawing.LineMarker.Arrow) (whose tip is exactly the
  end of the path), [Circle](cref:Meziantou.Framework.Imaging.Drawing.LineMarker.Circle), [Square](cref:Meziantou.Framework.Imaging.Drawing.LineMarker.Square) and [Diamond](cref:Meziantou.Framework.Imaging.Drawing.LineMarker.Diamond). A marker is scaled by the width of the pen and turned to the
  direction of the path. Closed contours have no marker; a dashed contour has them at its ends.
- `new LineMarker(shape, inset)` makes a marker of any [VectorPath](cref:Meziantou.Framework.Imaging.Drawing.VectorPath), in units of the width of the pen, with the end of
  the contour at its origin and the direction of the contour along its x axis. The inset shortens the stroke so that it
  does not show beyond a marker that narrows to a point.
