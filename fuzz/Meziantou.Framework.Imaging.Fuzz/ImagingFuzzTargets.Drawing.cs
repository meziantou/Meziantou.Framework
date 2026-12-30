using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The largest coordinate the drawing API accepts.</summary>
    private const double DrawingMaxCoordinate = 16777216;

    /// <summary>The formats drawn on: every format but CMYK, which a drawing session rejects.</summary>
    private static readonly PixelFormat[] DrawableFormats = [.. PixelFormats.All.Where(format => !PixelFormats.IsCmyk(format))];

    /// <summary>
    /// In perspective, coordinates and lengths of the size of the canvas: a shape of 2^24 pixels whose far end is drawn at
    /// the vanishing point of the canvas is millions of chords and dashes there, which the limits of the image refuse.
    /// </summary>
    [ThreadStatic]
    private static bool s_isDrawingInPerspective;

    /// <summary>
    /// A drawing read from the input: any valid sequence of shapes, pens, brushes, clips, filters, layers and perspectives,
    /// with coordinates from a fraction of a pixel to the largest ones the API accepts, on every pixel format but CMYK, must
    /// complete and keep the invariants of drawing. A drawing has no documented failure for valid arguments: the only
    /// exceptions are the arcs and transformed paths beyond the largest coordinate, rejected when they are built (caught
    /// there), and, on a floating-point canvas whose samples color matrices or additive composites put outside [0, 1], the
    /// <see cref="UnsupportedImageFeatureException"/> of what reads those pixels back as 16-bit colors (the pixels are then
    /// not compared). The working storage is released and no lease is left; a whole-image call paints every frame exactly
    /// like a call on that frame; the alpha of a pixel never decreases, unless the drawing uses the operators that erase. A
    /// path measures a finite length, gives a point at a distance with a unit tangent, and has tight bounds inside its
    /// bounds. The input is a byte of format, a byte of width and one of height (1 to 32), a byte of frame count (1 to 3), a
    /// byte of options (bit 0: the operators that erase), then the bytes the generator reads its choices from (0 when the
    /// input ends): the pixels of the frames and of the image some brushes paint with (a seed of the pixels for a frame of
    /// more than 64 pixels), then the commands.
    /// </summary>
    /// <remarks>
    /// The time to draw a shape follows the number of points where its edges cross each other. A pen far wider than the
    /// bends of a long curve makes millions of them: the widest pens follow lines and rectangles only. In perspective, a
    /// curve is cut finer wherever the outline of its stroke comes near the horizon of the plane: there, the dashed pens with
    /// round and square caps are at most about 20 pixels wide, and the lengths at most 60.
    /// </remarks>
    [FuzzTarget("imaging-drawing")]
    [FuzzSeedSource(nameof(GetDrawingSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DrawingTarget(byte formatByte, byte widthByte, byte heightByte, byte frameByte, byte options, ReadOnlySpan<byte> data)
    {
        var format = FuzzReader.Pick(DrawableFormats, formatByte);
        var width = 1 + (widthByte % 32);
        var height = 1 + (heightByte % 32);
        var frameCount = 1 + (frameByte % 3);
        var erases = (options & 1) != 0;
        var input = new DrawingInput(data.ToArray());

        using var whole = CreateDrawingImage(format, width, height, configuration: null, input);
        for (var i = 1; i < frameCount; i++)
        {
            using var other = CreateDrawingImage(format, width, height, configuration: null, input);
            whole.AppendFrame(other.Frames[0]);
        }

        using var sprite = CreateDrawingImage(DrawableFormats[input.Next(DrawableFormats.Length)], input.Next(1, 9), input.Next(1, 9), configuration: null, input);
        var context = new DrawingContext(sprite.Frames[0], erases);
        var commands = input.Remaining();

        using var separate = whole.Clone();
        var before = Enumerable.Range(0, frameCount).Select(i => GetDrawingAlphas(whole.Frames[i])).ToArray();
        var live = whole.Owner.Scope.LiveBytes;
        var rejectsOutOfRangeSamples = false;
        try
        {
            whole.Draw(canvas => PaintDrawing(canvas, new DrawingInput(commands), context, depth: 0));
            for (var i = 0; i < frameCount; i++)
            {
                separate.Frames[i].Draw(canvas => PaintDrawing(canvas, new DrawingInput(commands), context, depth: 0));
            }
        }
        catch (UnsupportedImageFeatureException exception) when (PixelFormats.IsFloatingPoint(format) && exception.Feature == DrawingKernels.OutOfRangeColorFeature)
        {
            rejectsOutOfRangeSamples = true;
        }

        FuzzAssert.Equal(live, whole.Owner.Scope.LiveBytes, "The bytes of the working storage after drawing");
        FuzzAssert.Equal(0, whole.Owner.ActiveLeaseCount, "The leases of the image drawn as a whole");
        FuzzAssert.Equal(0, separate.Owner.ActiveLeaseCount, "The leases of the image drawn frame by frame");
        if (rejectsOutOfRangeSamples)
            return;

        for (var i = 0; i < frameCount; i++)
        {
            FuzzAssert.True(GetPixelBytes(whole.Frames[i]).AsSpan().SequenceEqual(GetPixelBytes(separate.Frames[i])), $"The frame {i} differs between a whole-image call and a call on the frame ({format} {width}x{height})");
        }

        if (!PixelFormats.HasAlpha(format) || erases)
            return;

        for (var i = 0; i < frameCount; i++)
        {
            var after = GetDrawingAlphas(whole.Frames[i]);
            for (var pixel = 0; pixel < after.Length; pixel++)
            {
                FuzzAssert.False(after[pixel] < before[i][pixel], $"The alpha of the pixel ({pixel % width}, {pixel / width}) of the frame {i} went from {before[i][pixel]} to {after[pixel]} ({format})");
            }
        }
    }

    /// <summary>Gets the alpha of each pixel of a frame, as it is stored.</summary>
    private static double[] GetDrawingAlphas(ImageFrame frame)
    {
        var format = frame.PixelFormat;
        var bytes = GetPixelBytes(frame);
        var size = PixelFormats.GetBytesPerPixel(format);
        var alphas = new double[frame.Width * frame.Height];
        for (var pixel = 0; pixel < alphas.Length; pixel++)
        {
            var span = bytes.AsSpan(pixel * size, size);
            alphas[pixel] = format switch
            {
                PixelFormat.Rgba32 or PixelFormat.Bgra32 => span[3],
                PixelFormat.Argb32 or PixelFormat.Abgr32 or PixelFormat.A8 => span[0],
                PixelFormat.La16 => span[1],
                PixelFormat.Rgba64 => BitConverter.ToUInt16(span[6..]),
                PixelFormat.La32 => BitConverter.ToUInt16(span[2..]),
                PixelFormat.Rgba1010102 => BitConverter.ToUInt32(span) >> 30,
                PixelFormat.RgbaFloat => BitConverter.ToSingle(span[12..]),
                PixelFormat.LaFloat => BitConverter.ToSingle(span[4..]),
                PixelFormat.RgbaHalf => (double)BitConverter.ToHalf(span[6..]),
                PixelFormat.LaHalf => (double)BitConverter.ToHalf(span[2..]),
                _ => 1,
            };
        }

        return alphas;
    }

    /// <summary>
    /// A rectangle of whole pixels is not swept (<c>CoverageRasterizer.TryGetWholePixelRectangle</c>), and a uniform one is
    /// painted by copying its first row: the same rectangle as a polygon with one more corner halfway up its left side is
    /// swept, and must paint the same pixels, whatever the paint, the operator, the clip, the translation, the
    /// antialiasing, the number of workers and the number of frames. The input is a byte of format, a byte of options (bit
    /// 0: the operators that erase, bit 1: a large canvas, whose rows several workers composite, bit 2: two frames, bits 3
    /// and 4: the number of workers), then the bytes the generator reads its choices from: the size, the pixels, the image
    /// some brushes paint with (a seed of the pixels for a canvas of more than 64 pixels), then the rectangle and its paint.
    /// </summary>
    [FuzzTarget("imaging-whole-pixel-rectangle")]
    [FuzzSeedSource(nameof(GetWholePixelRectangleSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WholePixelRectangleTarget(byte formatByte, byte options, ReadOnlySpan<byte> data)
    {
        var format = FuzzReader.Pick(DrawableFormats, formatByte);
        var erases = (options & 1) != 0;
        var isLarge = (options & 2) != 0;
        var input = new DrawingInput(data.ToArray());
        var width = isLarge ? input.Next(380, 520) : input.Next(1, 40);
        var height = isLarge ? input.Next(300, 400) : input.Next(1, 40);
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = 1 + ((options >> 3) & 3) };
        using var rectangle = CreateDrawingImage(format, width, height, configuration, input);
        if ((options & 4) != 0)
        {
            rectangle.AppendFrame();
        }

        using var polygon = rectangle.Clone();
        using var sprite = CreateDrawingImage(DrawableFormats[input.Next(DrawableFormats.Length)], input.Next(1, 9), input.Next(1, 9), configuration: null, input);
        var context = new DrawingContext(sprite.Frames[0], erases);
        var commands = input.Remaining();
        try
        {
            rectangle.Draw(canvas => FillWholePixelRectangle(canvas, new DrawingInput(commands), context, asPolygon: false));
            polygon.Draw(canvas => FillWholePixelRectangle(canvas, new DrawingInput(commands), context, asPolygon: true));
        }
        catch (UnsupportedImageFeatureException exception) when (PixelFormats.IsFloatingPoint(format) && exception.Feature == DrawingKernels.OutOfRangeColorFeature)
        {
            return;
        }

        for (var i = 0; i < rectangle.Frames.Count; i++)
        {
            FuzzAssert.True(GetPixelBytes(rectangle.Frames[i]).AsSpan().SequenceEqual(GetPixelBytes(polygon.Frames[i])), $"The rectangle and the polygon differ on the frame {i} of {format} {width}x{height}");
        }
    }

    /// <summary>
    /// An effect (a filter, a mask, an inner shadow, a layer whose operator changes what it does not cover) is computed
    /// around what is drawn only: it must give the pixels it gives when the whole canvas of its layer is drawn on, which
    /// clearing that canvas first does without changing a pixel. The input is a byte of format, a byte of effect and one of
    /// operator, then the bytes the generator reads its choices from: the size, the filter, the shapes.
    /// </summary>
    [FuzzTarget("imaging-drawing-effect")]
    [FuzzSeedSource(nameof(GetDrawingEffectSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DrawingEffectTarget(byte formatByte, byte effect, byte operatorByte, ReadOnlySpan<byte> data)
    {
        // The other formats read the layers as these do
        var isWide = (formatByte & 1) != 0;
        var input = new DrawingInput(data.ToArray());
        var width = input.Next(1, 120);
        var height = input.Next(1, 90);
        var filter = CreateDrawingFilter(input);
        var shape = new RectangleD((input.NextDouble() * 1.4 * width) - (0.2 * width), (input.NextDouble() * 1.4 * height) - (0.2 * height), input.NextDouble() * 12, input.NextDouble() * 12);
        var other = new RectangleD((input.NextDouble() * 1.4 * width) - (0.2 * width), (input.NextDouble() * 1.4 * height) - (0.2 * height), input.NextDouble() * 12, input.NextDouble() * 12);
        var color = CreateDrawingColor(input);
        var otherColor = CreateDrawingColor(input);
        var offset = new PointD((input.NextDouble() - 0.5) * 8, (input.NextDouble() - 0.5) * 8);
        var blur = input.NextDouble() * 3;
        var transform = input.Chance(50) ? AffineTransform.Identity : AffineTransform.CreateScale(0.3 + (input.NextDouble() * 2), 0.3 + (input.NextDouble() * 2));
        using Image local = isWide ? new Image<Rgba64>(width, height) : new Image<Rgba32>(width, height);
        using var whole = local.Clone();
        var isLimited = false;
        try
        {
            whole.Draw(canvas => Render(canvas, isCleared: true));
        }
        catch (ImageResourceLimitException)
        {
            isLimited = true;
        }

        try
        {
            local.Draw(canvas => Render(canvas, isCleared: false));
        }
        catch (ImageResourceLimitException)
        {
            // What is computed for a part of the canvas is never more than for the whole of it
            FuzzAssert.True(isLimited, "The effect of a small drawing exceeds a limit that the one of the whole canvas does not");
            return;
        }

        if (!isLimited)
        {
            FuzzAssert.True(GetPixelBytes(local.Frames[0]).AsSpan().SequenceEqual(GetPixelBytes(whole.Frames[0])), $"The effect differs when the whole canvas is drawn on ({local.PixelFormat} {width}x{height})");
        }

        void Render(DrawingCanvas canvas, bool isCleared) => canvas.Transform(transform, inner =>
        {
            switch (effect % 4)
            {
                case 0:
                    inner.Filter(filter, layer => DrawShape(layer, isCleared));
                    break;
                case 1:
                    inner.Mask(mask => mask.FillEllipse(otherColor, new PointD(other.X, other.Y), other.Width, other.Height), layer => DrawShape(layer, isCleared), (MaskMode)((effect >> 2) & 1));
                    break;
                case 2:
                    inner.InnerShadow(otherColor, offset, blur, layer => DrawShape(layer, isCleared));
                    break;
                default:
                    inner.Layer(1, layer =>
                    {
                        DrawShape(layer, isCleared);
                        layer.Layer(0.75, top => top.FillRectangle(otherColor, other), (CompositeMode)(operatorByte % 12));
                    });
                    break;
            }
        });

        void DrawShape(DrawingCanvas canvas, bool isCleared)
        {
            if (isCleared)
            {
                canvas.Fill(new SolidBrush(new Rgba32(0, 0, 0)) { CompositeMode = CompositeMode.Clear });
            }

            canvas.FillRectangle(color, shape);
        }
    }

    /// <summary>
    /// The blurs, the shadows and the filters are computed by several workers when they are large: they must give the pixels
    /// of one worker, bit for bit, whatever the number of workers and the number of lines each of them computes. The passes
    /// are shared whatever their size (<see cref="EffectWorkers.TestIgnoreMinimumSize"/>). The input is a byte of format, a
    /// byte of workers (2 to 17) and a byte of effect, then the bytes the generator reads its choices from: the size, the
    /// backdrop, the filter, the shapes.
    /// </summary>
    [FuzzTarget("imaging-parallel-effect")]
    [FuzzSeedSource(nameof(GetDrawingEffectSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ParallelEffectTarget(byte formatByte, byte workersByte, byte effect, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var format = DrawableFormats[formatByte % DrawableFormats.Length];
        var expected = Render(workers: 1);
        var actual = Render(2 + (workersByte & 15));

        // The scratch of the workers may exceed a limit that the one of one worker does not
        if (expected is not null && actual is not null)
        {
            FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), $"The effect of {2 + (workersByte & 15)} workers differs from the one of one worker ({format}, effect {effect % 7})");
        }

        byte[]? Render(int workers)
        {
            var input = new DrawingInput(bytes);
            var width = input.Next(1, 120);
            var height = input.Next(1, 90);
            using var image = CreateDrawingImage(format, width, height, new ImageConfiguration { MaxDegreeOfParallelism = workers }, input);
            var filter = CreateDrawingFilter(input);
            var clip = new RectangleD((input.NextDouble() * 1.2 * width) - (0.2 * width), (input.NextDouble() * 1.2 * height) - (0.2 * height), input.NextDouble() * width, input.NextDouble() * height);
            var isClipped = input.Chance(50);
            var shape = new RectangleD((input.NextDouble() * 1.4 * width) - (0.2 * width), (input.NextDouble() * 1.4 * height) - (0.2 * height), input.NextDouble() * width, input.NextDouble() * height);
            var color = CreateDrawingColor(input);
            var otherColor = CreateDrawingColor(input);
            var offset = new PointD((input.NextDouble() - 0.5) * 20, (input.NextDouble() - 0.5) * 20);
            var blur = input.Chance(20) ? 5 + (input.NextDouble() * 20) : input.NextDouble() * 5;
            var matrix = ColorMatrix.CreateHueRotation(input.NextDouble() * 360);
            var space = (CompositingSpace)input.Next(2);
            EffectWorkers.TestIgnoreMinimumSize = true;
            try
            {
                image.Draw(canvas => canvas.Compositing(space, inner =>
                {
                    if (isClipped)
                    {
                        inner.Clip(new VectorPathBuilder().AddEllipse(new PointD(clip.X + (clip.Width / 2), clip.Y + (clip.Height / 2)), clip.Width / 2, clip.Height / 2).Build(), Paint);
                    }
                    else
                    {
                        Paint(inner);
                    }
                }));
            }
            catch (ImageResourceLimitException)
            {
                return null;
            }
            finally
            {
                EffectWorkers.TestIgnoreMinimumSize = false;
            }

            return GetPixelBytes(image.Frames[0]);

            void Paint(DrawingCanvas canvas)
            {
                switch (effect % 7)
                {
                    case 0:
                        canvas.Blur(blur, DrawShape);
                        break;
                    case 1:
                        canvas.Shadow(otherColor, offset, blur, DrawShape);
                        break;
                    case 2:
                        canvas.InnerShadow(otherColor, offset, blur, DrawShape);
                        break;
                    case 3:
                        canvas.BlurBackdrop(blur);
                        break;
                    case 4:
                        canvas.FilterBackdrop(matrix);
                        break;
                    case 5:
                        canvas.BackdropLayer(filter, clip, 0.75, DrawShape);
                        break;
                    default:
                        canvas.Filter(filter, DrawShape);
                        break;
                }
            }

            void DrawShape(DrawingCanvas canvas)
            {
                canvas.FillEllipse(color, new PointD(shape.X, shape.Y), shape.Width, shape.Height);
                canvas.FillRectangle(otherColor, shape);
            }
        }
    }

    /// <summary>
    /// The stops of a gradient are converted to the pixels of the frame once for the drawings that follow each other with the same
    /// stops, and the stops around a pixel are found by a binary search: brushes that share their stops must paint the same pixels
    /// as brushes that have their own, and the search must find the stop that a walk of all of them finds. The input is a byte of
    /// format, one of number of stops of each of the two gradients, then the bytes the generator reads the stops and the drawings from.
    /// </summary>
    [FuzzTarget("imaging-gradient-stops")]
    [FuzzSeedSource(nameof(GetGradientStopSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void GradientStopsTarget(byte formatByte, byte firstCount, byte secondCount, ReadOnlySpan<byte> data)
    {
        const int Size = 24;
        var format = FuzzReader.Pick(DrawableFormats, formatByte);
        var input = new DrawingInput(data.ToArray());
        GradientStop[][] stops = [CreateStops(firstCount), CreateStops(secondCount)];
        foreach (var list in stops)
        {
            var values = new double[list.Length * GradientEvaluator.ValuesPerStop];
            for (var i = 0; i < list.Length; i++)
            {
                values[i * GradientEvaluator.ValuesPerStop] = list[i].Offset;
            }

            for (var i = 0; i < 8; i++)
            {
                var t = input.Chance(50) ? list[input.Next(list.Length)].Offset : list[0].Offset + ((1 - list[0].Offset) * input.NextDouble());
                FuzzAssert.Equal(Array.FindLastIndex(list, stop => stop.Offset <= t), GradientEvaluator.FindStop(values, list.Length - 1, t), "The last stop whose offset is not greater than the parameter");
            }
        }

        using var separate = CreateDrawingImage(format, Size, Size, configuration: null, input);
        using var shared = separate.Clone();
        GradientStopList[] lists = [new(stops[0]), new(stops[1])];
        var commands = input.Remaining();
        try
        {
            separate.Draw(canvas => Paint(canvas, new DrawingInput(commands), isShared: false));
            shared.Draw(canvas => Paint(canvas, new DrawingInput(commands), isShared: true));
        }
        catch (UnsupportedImageFeatureException exception) when (PixelFormats.IsFloatingPoint(format) && exception.Feature == DrawingKernels.OutOfRangeColorFeature)
        {
            return;
        }

        FuzzAssert.True(GetPixelBytes(separate.Frames[0]).AsSpan().SequenceEqual(GetPixelBytes(shared.Frames[0])), $"The brushes that share their stops paint other pixels ({format})");

        GradientStop[] CreateStops(int count)
        {
            var offsets = new double[count + 1];
            for (var i = 0; i < offsets.Length; i++)
            {
                offsets[i] = input.Chance(30) ? input.Next(5) / 4.0 : input.NextDouble();
            }

            Array.Sort(offsets);
            return [.. offsets.Select(offset => new GradientStop(offset, CreateDrawingColor(input)))];
        }

        void Paint(DrawingCanvas canvas, DrawingInput input, bool isShared)
        {
            for (var i = 0; i < 6; i++)
            {
                var gradient = input.Next(2);
                var (own, list) = (stops[gradient], lists[gradient]);
                var spreadMode = (GradientSpreadMode)input.Next(4);
                var colorSpace = input.Chance(25) ? (GradientColorSpace)input.Next(Enum.GetValues<GradientColorSpace>().Length) : GradientColorSpace.Encoded;
                var start = new PointD(input.Next(Size), input.Next(Size));
                var end = new PointD(input.Next(Size), input.Next(Size));
                var radius = input.Next(Size);
                GradientBrush brush = input.Next(3) switch
                {
                    0 => isShared ? new LinearGradientBrush(start, end, list) { SpreadMode = spreadMode, ColorSpace = colorSpace } : new LinearGradientBrush(start, end, own) { SpreadMode = spreadMode, ColorSpace = colorSpace },
                    1 => isShared ? new RadialGradientBrush(start, radius, list) { SpreadMode = spreadMode, ColorSpace = colorSpace } : new RadialGradientBrush(start, radius, own) { SpreadMode = spreadMode, ColorSpace = colorSpace },
                    _ => isShared ? new SweepGradientBrush(start, 0, 15 * radius, list) { SpreadMode = spreadMode, ColorSpace = colorSpace } : new SweepGradientBrush(start, 0, 15 * radius, own) { SpreadMode = spreadMode, ColorSpace = colorSpace },
                };
                var rectangle = new RectangleD(input.Next(Size), input.Next(Size), input.Next(1, Size), input.Next(1, Size));
                if (input.Chance(20))
                {
                    canvas.Layer(0.5, layer => layer.FillRectangle(brush, rectangle));
                }
                else
                {
                    canvas.FillRectangle(brush, rectangle);
                }
            }
        }
    }

    /// <summary>The seeds of <see cref="GradientStopsTarget"/>: gradients of one stop to hundreds, in formats of 8 and 16 bits and of floating-point numbers.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetGradientStopSeeds()
    {
        for (var i = 0; i < 24; i++)
        {
            yield return ($"gradients-{i}", [(byte)i, (byte)(i * 11), (byte)(i % 3), .. CreateDrawingSeedBytes((uint)(5000 + i), 4000)]);
        }
    }

    /// <summary>
    /// After the events of a height, the sweep passes quickly over the edges whose winding number did not change and
    /// computes again only the crossings of the pairs of neighbors that are new or that cross: the coverages must be those
    /// of the walk that updates every edge and every pair it passes (<see cref="CoverageRasterizer.WalksEveryEdge"/>), bit
    /// for bit, with and without antialiasing, and those of the pieces of boundary of the rows accumulated apart, with a
    /// limit that sends some rows back to the sweep. The input is a byte of width (1 to 200), one of height (1 to 60), a
    /// byte of options (bit 0: the fill rule, bit 1: aliased, bits 2 and 3: the contours are on a few heights in eighths of
    /// a pixel as the glyphs of a line, anywhere in the frame, or beyond it too, bits 4 to 7: the piece limit, or the
    /// largest one), then the bytes the generator reads the heights and the contours from.
    /// </summary>
    [FuzzTarget("imaging-sweep-walk")]
    [FuzzSeedSource(nameof(GetSweepWalkSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SweepWalkTarget(byte widthByte, byte heightByte, byte options, ReadOnlySpan<byte> data)
    {
        var width = 1 + (widthByte % 200);
        var height = 1 + (heightByte % 60);
        var fillRule = (options & 1) == 0 ? FillRule.NonZero : FillRule.EvenOdd;
        var isAliased = (options & 2) != 0;
        var kind = ((options >> 2) & 3) % 3;
        var pieceLimit = (options >> 4) is var limit && limit >= 12 ? CoverageRasterizer.MaxPiecesPerRow : limit;
        var input = new DrawingInput(data.ToArray());
        var levels = new double[input.Next(2, 6)];
        for (var i = 0; i < levels.Length; i++)
        {
            levels[i] = input.Next(-8, (height * 8) + 8) / 8.0;
        }

        var contours = new List<(double X, double Y)[]>();
        for (var count = input.Next(1, 40); count > 0; count--)
        {
            var points = new (double X, double Y)[input.Next(3, 9)];
            var left = input.Next(-4, width + 4);
            for (var i = 0; i < points.Length; i++)
            {
                points[i] = kind switch
                {
                    0 => (left + (input.Next(0, 80) / 8.0), levels[input.Next(levels.Length)]),
                    1 => (input.Next(0, width * 64) / 64.0, input.Next(0, height * 64) / 64.0),
                    _ => ((input.NextDouble() * (width + 40)) - 20, (input.NextDouble() * (height + 40)) - 20),
                };
            }

            contours.Add(points);
        }

        var exhaustive = RasterizeSweepWalk(contours, width, height, fillRule, isAliased, walksEveryEdge: true, pieceLimit: -1);
        var skipping = RasterizeSweepWalk(contours, width, height, fillRule, isAliased, walksEveryEdge: false, pieceLimit: -1);
        var pieces = RasterizeSweepWalk(contours, width, height, fillRule, isAliased, walksEveryEdge: false, pieceLimit);
        FuzzAssert.Equal(exhaustive.Count, skipping.Count, "The skipping walk gives another number of runs than the walk of every edge");
        FuzzAssert.Equal(exhaustive.Count, pieces.Count, "The pieces of boundary give another number of runs than the walk of every edge");
        for (var i = 0; i < exhaustive.Count; i++)
        {
            FuzzAssert.Equal(exhaustive[i], skipping[i], "The skipping walk gives other coverages than the walk of every edge");
            FuzzAssert.Equal(exhaustive[i], pieces[i], "The pieces of boundary give other coverages than the walk of every edge");
        }
    }

    /// <summary>Rasterizes closed contours: the coverages of the runs of each row. A piece limit of -1 gives the coverages of the sweep.</summary>
    private static List<string> RasterizeSweepWalk(List<(double X, double Y)[]> contours, int width, int height, FillRule fillRule, bool isAliased, bool walksEveryEdge, int pieceLimit)
    {
        var scope = AllocationScope.Create(configuration: null);
        using var edges = new EdgeBuilder(scope, width, height);
        foreach (var points in contours)
        {
            for (var i = 0; i < points.Length; i++)
            {
                var next = points[(i + 1) % points.Length];
                edges.Add(points[i].X, points[i].Y, next.X, next.Y);
            }
        }

        using var rasterizer = new CoverageRasterizer(scope, width, height) { WalksEveryEdge = walksEveryEdge };
        var runs = new List<string>();
        if (!rasterizer.Begin(edges, fillRule, isAliased, CancellationToken.None))
            return runs;

        if (pieceLimit >= 0)
        {
            rasterizer.PieceLimit = pieceLimit;
            rasterizer.RecordPieces();
        }

        var accumulation = new double[width + 2];
        var coverage = new uint[width];
        while (rasterizer.MoveNext())
        {
            if (!rasterizer.HasPieces)
            {
                runs.Add(string.Create(CultureInfo.InvariantCulture, $"{rasterizer.Y}:{rasterizer.X}:{string.Join(',', rasterizer.Coverage.ToArray())}"));
            }
            else if (CoverageRasterizer.ReplayPieces(rasterizer.Pieces, accumulation, coverage, width, out var x, out var count))
            {
                runs.Add(string.Create(CultureInfo.InvariantCulture, $"{rasterizer.Y}:{x}:{string.Join(',', coverage.AsSpan(x, count).ToArray())}"));
            }
        }

        return runs;
    }

    private static void FillWholePixelRectangle(DrawingCanvas canvas, DrawingInput input, DrawingContext context, bool asPolygon)
    {
        var left = input.Next(-5, canvas.Width + 5);
        var top = input.Next(-5, canvas.Height + 5);
        var right = left + input.Next(0, canvas.Width + 5);
        var bottom = top + input.Next(0, canvas.Height + 5);

        // An opaque color, or a color that replaces the pixels: the first row of a rectangle is copied to the others
        // (DrawingSession.TryPaintUniformRectangle)
        var brush = input.Chance(25)
            ? new SolidBrush(CreateDrawingColor(input) with { A = input.Chance(70) ? ushort.MaxValue : (ushort)input.Next(65536) }) { CompositeMode = input.Chance(50) ? CompositeMode.SourceOver : CompositeMode.Source }
            : CreateDrawingBrush(input, canvas, context);
        var antialiasing = !input.Chance(30);
        var clip = input.Next(3) switch
        {
            0 => (RectangleD?)CreateDrawingRectangle(input, canvas),
            1 => CreateWholeDrawingRectangle(input, canvas),
            _ => null,
        };
        var translation = input.Chance(30) ? AffineTransform.CreateTranslation(input.Next(-4, 5), input.Next(-4, 5)) : (AffineTransform?)null;
        canvas.Antialiasing(antialiasing, canvas =>
        {
            if (clip is { } bounds)
            {
                canvas.Clip(bounds, canvas => Fill(canvas));
            }
            else
            {
                Fill(canvas);
            }
        });

        void Fill(DrawingCanvas canvas)
        {
            if (translation is { } transform)
            {
                canvas.Transform(transform, canvas => FillShape(canvas));
            }
            else
            {
                FillShape(canvas);
            }
        }

        void FillShape(DrawingCanvas canvas)
        {
            if (asPolygon)
            {
                // One more corner, halfway up the left side (a whole or a half pixel, exact either way)
                canvas.FillPolygon(brush, [new PointD(left, top), new PointD(right, top), new PointD(right, bottom), new PointD(left, bottom), new PointD(left, (top + bottom) / 2.0)]);
            }
            else
            {
                canvas.FillRectangle(brush, new RectangleD(left, top, right - left, bottom - top));
            }
        }
    }

    private static void PaintDrawing(DrawingCanvas canvas, DrawingInput input, DrawingContext context, int depth)
    {
        var count = input.Next(1, 7);
        for (var i = 0; i < count; i++)
        {
            switch (input.Next(24))
            {
                case 0:
                    canvas.Fill(CreateDrawingBrush(input, canvas, context));
                    break;
                case 1:
                    canvas.Fill(CreateDrawingBrush(input, canvas, context), CreateDrawingPath(input, canvas), input.Chance(50) ? FillRule.EvenOdd : FillRule.NonZero);
                    break;
                case 2:
                    canvas.Stroke(CreateDrawingPen(input, canvas, context, widest: false), CreateDrawingPath(input, canvas));
                    break;
                case 3:
                    canvas.FillRectangle(CreateDrawingBrush(input, canvas, context), CreateDrawingRectangle(input, canvas));
                    break;
                case 4:
                    canvas.StrokeRectangle(CreateDrawingPen(input, canvas, context, widest: true), CreateDrawingRectangle(input, canvas));
                    break;
                case 5:
                    canvas.FillEllipse(CreateDrawingBrush(input, canvas, context), CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input));
                    break;
                case 6:
                    canvas.StrokeEllipse(CreateDrawingPen(input, canvas, context, widest: false), CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input));
                    break;
                case 7:
                    canvas.FillCircle(CreateDrawingBrush(input, canvas, context), CreateDrawingPoint(input, canvas), CreateDrawingLength(input));
                    break;
                case 8:
                    canvas.StrokeCircle(CreateDrawingPen(input, canvas, context, widest: false), CreateDrawingPoint(input, canvas), CreateDrawingLength(input));
                    break;
                case 9:
                    canvas.StrokeLine(CreateDrawingPen(input, canvas, context, widest: true), CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas));
                    break;
                case 10:
                    if (input.Chance(50))
                    {
                        canvas.StrokeBezier(CreateDrawingPen(input, canvas, context, widest: false), CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas));
                    }
                    else
                    {
                        canvas.StrokeBezier(CreateDrawingPen(input, canvas, context, widest: false), CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas));
                    }

                    break;
                case 11:
                    canvas.FillRoundedRectangle(CreateDrawingBrush(input, canvas, context), CreateDrawingRectangle(input, canvas), CreateDrawingLength(input));
                    break;
                case 12:
                    canvas.StrokeRoundedRectangle(CreateDrawingPen(input, canvas, context, widest: false), CreateDrawingRectangle(input, canvas), CreateDrawingLength(input));
                    break;
                case 13:
                    canvas.FillPolygon(CreateDrawingBrush(input, canvas, context), CreateDrawingPoints(input, canvas), input.Chance(50) ? FillRule.EvenOdd : FillRule.NonZero);
                    break;
                case 14:
                    if (input.Chance(50))
                    {
                        canvas.StrokePolygon(CreateDrawingPen(input, canvas, context, widest: true), CreateDrawingPoints(input, canvas));
                    }
                    else
                    {
                        canvas.StrokePolyline(CreateDrawingPen(input, canvas, context, widest: true), CreateDrawingPoints(input, canvas));
                    }

                    break;
                case 15:
                    canvas.FillPie(CreateDrawingBrush(input, canvas, context), CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingAngle(input), CreateDrawingAngle(input));
                    break;
                case 16:
                    canvas.StrokeArc(CreateDrawingPen(input, canvas, context, widest: false), CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingAngle(input), CreateDrawingAngle(input));
                    break;
                case 17:
                    // The drawings of a clip are other drawings; the clips are closed in every case, and three deep at most
                    if (depth >= 3)
                    {
                        canvas.Fill(CreateDrawingBrush(input, canvas, context));
                    }
                    else if (input.Chance(50))
                    {
                        canvas.Clip(input.Chance(50) ? CreateDrawingRectangle(input, canvas) : CreateWholeDrawingRectangle(input, canvas), inner => PaintDrawing(inner, input, context, depth + 1));
                    }
                    else
                    {
                        canvas.Clip(CreateDrawingPath(input, canvas), inner => PaintDrawing(inner, input, context, depth + 1), input.Chance(50) ? FillRule.EvenOdd : FillRule.NonZero);
                    }

                    break;
                case 18:
                    DrawSprite(canvas, input, context);
                    break;
                case 19:
                    if (context.Erases)
                    {
                        canvas.Clear(CreateDrawingColor(input));
                    }
                    else
                    {
                        canvas.Fill(CreateDrawingBrush(input, canvas, context));
                    }

                    break;
                case 20:
                    MeasureDrawingPath(canvas, input, context);
                    break;
                case 21:
                    PaintInPerspective(canvas, input, context, depth);
                    break;
                case 22:
                    PaintEffect(canvas, input, context, depth);
                    break;
                default:
                    {
                        // A pen of the largest width follows lines only: along an ellipse of 2^24 by 14 pixels, no piece
                        // of its stroke covers a canvas near the center alone, and the area of their union took over a
                        // minute (fuzz regression)
                        var pen = CreateDashedDrawingPen(input, canvas, context);
                        canvas.Stroke(pen, pen.Width >= DrawingMaxCoordinate ? CreateDrawingPolyline(input, canvas) : CreateDrawingPath(input, canvas));
                        break;
                    }
            }
        }
    }

    private static void DrawSprite(DrawingCanvas canvas, DrawingInput input, DrawingContext context)
    {
        var sprite = context.Sprite;
        switch (input.Next(4))
        {
            case 3:
                {
                    // A rectangle of the sprite that is not made of whole pixels
                    var left = input.NextDouble() * sprite.Width;
                    var top = input.NextDouble() * sprite.Height;
                    var region = new RectangleD(left, top, input.NextDouble() * (sprite.Width - left), input.NextDouble() * (sprite.Height - top));
                    canvas.DrawImage(sprite, region, CreateDrawingRectangle(input, canvas), (ImageSampling)input.Next(5), CreateDrawingOpacity(input));
                    break;
                }

            case 0:
                canvas.DrawImage(sprite, input.Chance(50) ? CreateDrawingPoint(input, canvas) : new PointD(input.Next(-4, canvas.Width + 2), input.Next(-4, canvas.Height + 2)), CreateDrawingOpacity(input));
                break;
            case 1:
                canvas.DrawImage(sprite, CreateDrawingRectangle(input, canvas), CreateDrawingOpacity(input));
                break;
            default:
                var x = input.Next(sprite.Width);
                var y = input.Next(sprite.Height);
                canvas.DrawImage(sprite, new Rectangle(x, y, input.Next(0, sprite.Width - x + 1), input.Next(0, sprite.Height - y + 1)), CreateDrawingRectangle(input, canvas), CreateDrawingOpacity(input));
                break;
        }
    }

    /// <summary>
    /// A filtered drawing, a blurred drawing, its shadow or a blurred backdrop, a layer that holds the pixels of a rectangle,
    /// a scope of 16-bit samples, or a layer that starts with the filtered backdrop of a rectangle.
    /// </summary>
    private static void PaintEffect(DrawingCanvas canvas, DrawingInput input, DrawingContext context, int depth)
    {
        if (depth >= 3)
        {
            canvas.Fill(CreateDrawingBrush(input, canvas, context));
        }
        else if (input.Chance(20))
        {
            // Sometimes wide enough that more than 32 rows add up to each row of the result. Blurring the backdrop replaces
            // the pixels: only the drawings that erase may lower an alpha
            var blur = input.Chance(20) ? 5 + (input.NextDouble() * 4) : input.NextDouble() * 3;
            switch (input.Next(context.Erases ? 3 : 2))
            {
                case 0:
                    canvas.Blur(blur, inner => PaintDrawing(inner, input, context, depth + 1));
                    break;
                case 1:
                    canvas.Shadow(CreateDrawingColor(input), new PointD((input.NextDouble() - 0.5) * 8, (input.NextDouble() - 0.5) * 8), blur, inner => PaintDrawing(inner, input, context, depth + 1));
                    break;
                default:
                    canvas.BlurBackdrop(blur);
                    break;
            }
        }
        else if (input.Chance(40))
        {
            canvas.Filter(CreateDrawingFilter(input), inner => PaintDrawing(inner, input, context, depth + 1));
        }
        else if (input.Chance(40))
        {
            canvas.Layer(CreateDrawingRectangle(input, canvas), CreateDrawingOpacity(input), inner => PaintDrawing(inner, input, context, depth + 1), CreateDrawingCompositeMode(input, context), (BlendMode)input.Next(16));
        }
        else if (input.Chance(30))
        {
            canvas.HighPrecision(inner => PaintDrawing(inner, input, context, depth + 1));
        }
        else
        {
            canvas.BackdropLayer(input.Chance(10) ? null : CreateDrawingFilter(input), CreateDrawingRectangle(input, canvas), CreateDrawingOpacity(input), inner => PaintDrawing(inner, input, context, depth + 1));
        }
    }

    /// <summary>A plane seen in perspective: what crosses its horizon is cut, nothing is rejected.</summary>
    private static void PaintInPerspective(DrawingCanvas canvas, DrawingInput input, DrawingContext context, int depth)
    {
        if (depth >= 3)
        {
            canvas.Fill(CreateDrawingBrush(input, canvas, context));
            return;
        }

        var previous = s_isDrawingInPerspective;
        s_isDrawingInPerspective = true;
        try
        {
            if (input.Chance(50))
            {
                var transform = CreateDrawingProjectiveTransform(input, canvas);
                canvas.Transform(transform, plane => PaintDrawing(plane, input, context, depth + 1));
            }
            else
            {
                var center = Transform3D.CreateTranslation(-canvas.Width / 2.0, -canvas.Height / 2.0, 0);
                var back = Transform3D.CreateTranslation(canvas.Width / 2.0, canvas.Height / 2.0, 0);

                // Not a multiple of half a turn, which makes the transformation affine (it rejects what it sends beyond the
                // largest coordinate), and not near a quarter turn, which shows the plane from its edge: what is long in the
                // plane is then a few pixels long on the canvas, and a dashed path millions of dashes
                var angle = 1 + (input.NextDouble() * 74);
                angle = input.Chance(50) ? angle : -angle;
                var turn = input.Chance(50) ? Transform3D.CreateRotationX(angle) : Transform3D.CreateRotationY(angle);
                var perspective = center.Then(Transform3D.CreatePerspective(10 + (input.NextDouble() * 100))).Then(back);
                canvas.Transform(perspective, viewer => viewer.Transform(center.Then(turn).Then(back), plane => PaintDrawing(plane, input, context, depth + 1)));
            }
        }
        finally
        {
            s_isDrawingInPerspective = previous;
        }
    }

    /// <summary>Asks a path what a drawing asks about a shape, and draws its stroke as a path.</summary>
    private static void MeasureDrawingPath(DrawingCanvas canvas, DrawingInput input, DrawingContext context)
    {
        var path = CreateDrawingPath(input, canvas);
        _ = path.Contains(CreateDrawingPoint(input, canvas), input.Chance(50) ? FillRule.EvenOdd : FillRule.NonZero);
        var length = path.GetLength();
        FuzzAssert.True(length >= 0 && !double.IsInfinity(length), $"The length of a path is {length}");

        if (path.TryGetPointAtDistance((input.NextDouble() * 1.5 * length) - (0.25 * length), out var point, out var tangent))
        {
            FuzzAssert.True(double.IsFinite(point.X) && double.IsFinite(point.Y) && Math.Abs((tangent.X * tangent.X) + (tangent.Y * tangent.Y) - 1) <= 1e-9, $"The point at a distance is {point}, with the direction {tangent}");
        }

        var bounds = path.Bounds;
        var tight = path.GetTightBounds();
        var slack = 1e-6 * (1 + Math.Abs(bounds.Left) + Math.Abs(bounds.Top) + Math.Abs(bounds.Right) + Math.Abs(bounds.Bottom));
        FuzzAssert.True(tight.Left >= bounds.Left - slack && tight.Top >= bounds.Top - slack && tight.Right <= bounds.Right + slack && tight.Bottom <= bounds.Bottom + slack, $"The tight bounds {tight} are not inside the bounds {bounds}");

        // The stroke as a path, when it is not too large to keep: of a path around the canvas, without dashes
        if (!(bounds.Width <= 500 && bounds.Height <= 500))
            return;

        var pen = new Pen(CreateDrawingBrush(input, canvas, context), 0.25 + (input.NextDouble() * 8)) { LineJoin = (LineJoin)input.Next(3), LineCap = (LineCap)input.Next(3) };
        try
        {
            path = path.Widen(pen);
        }
        catch (ArgumentOutOfRangeException)
        {
            // The stroke goes beyond the largest coordinate
            return;
        }

        canvas.Fill(pen.Brush, path);
    }

    /// <summary>A coordinate: mostly around the canvas, sometimes on a pixel boundary, sometimes far away, sometimes an extreme.</summary>
    private static double CreateDrawingCoordinate(DrawingInput input, int size) => input.Next(20) switch
    {
        0 or 1 or 2 when s_isDrawingInPerspective => (input.NextDouble() - 0.5) * 8 * (size + 1),
        0 => input.Chance(50) ? DrawingMaxCoordinate : -DrawingMaxCoordinate,
        1 => (input.NextDouble() - 0.5) * 2 * DrawingMaxCoordinate,
        2 => (input.NextDouble() - 0.5) * 4000,
        3 or 4 or 5 => input.Next(-2, size + 3),
        6 => input.Next(-8, (size * 4) + 9) / 4.0,
        7 => 0,
        _ => (input.NextDouble() * (size + 6)) - 3,
    };

    private static PointD CreateDrawingPoint(DrawingInput input, DrawingCanvas canvas) => new(CreateDrawingCoordinate(input, canvas.Width), CreateDrawingCoordinate(input, canvas.Height));

    private static PointD[] CreateDrawingPoints(DrawingInput input, DrawingCanvas canvas)
    {
        var points = new PointD[input.Next(1, 7)];
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = i > 0 && input.Chance(15) ? points[i - 1] : CreateDrawingPoint(input, canvas);
        }

        return points;
    }

    /// <summary>An angle, in degrees: mostly a turn or two, sometimes a quarter turn exactly, sometimes many turns.</summary>
    private static double CreateDrawingAngle(DrawingInput input) => input.Next(8) switch
    {
        0 => 0,
        1 => input.Next(-8, 9) * 90,
        2 => (input.NextDouble() - 0.5) * 1e6,
        _ => (input.NextDouble() - 0.5) * 900,
    };

    private static double CreateDrawingOpacity(DrawingInput input) => input.Next(5) switch
    {
        0 => 1,
        1 => 0,
        _ => input.NextDouble(),
    };

    /// <summary>A rectangle of whole pixels, around the canvas.</summary>
    private static Rectangle CreateWholeDrawingRectangle(DrawingInput input, DrawingCanvas canvas)
    {
        var x = input.Next(-3, canvas.Width + 3);
        var y = input.Next(-3, canvas.Height + 3);
        return new Rectangle(x, y, input.Next(0, canvas.Width + 4), input.Next(0, canvas.Height + 4));
    }

    private static RectangleD CreateDrawingRectangle(DrawingInput input, DrawingCanvas canvas)
    {
        var a = CreateDrawingPoint(input, canvas);
        var b = input.Chance(10) ? a : CreateDrawingPoint(input, canvas);
        return RectangleD.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }

    private static double CreateDrawingLength(DrawingInput input) => input.Next(12) switch
    {
        0 => 0,
        1 or 2 when s_isDrawingInPerspective => input.NextDouble() * 60,
        1 => DrawingMaxCoordinate,
        2 => input.NextDouble() * 5000,
        3 => input.NextDouble() * 1e-6,
        _ => input.NextDouble() * 20,
    };

    /// <summary>
    /// The radii of an arc to a point, which are scaled up until the arc reaches the point. In perspective, they are of the
    /// same order: a thin ellipse through two points of the canvas is millions of pixels long, and a dashed pen draws as
    /// many dashes where it converges on a horizon that a filtered layer shows.
    /// </summary>
    private static (double X, double Y) CreateDrawingArcRadii(DrawingInput input)
    {
        var radiusX = CreateDrawingLength(input);
        var radiusY = CreateDrawingLength(input);
        if (s_isDrawingInPerspective && radiusX > 0 && radiusY > 0)
        {
            radiusX = Math.Max(radiusX, radiusY / 10);
            radiusY = Math.Max(radiusY, radiusX / 10);
        }

        return (radiusX, radiusY);
    }

    /// <summary>A transformation: mostly gentle, sometimes one that mirrors, flattens or sends everything far away.</summary>
    private static AffineTransform CreateDrawingTransform(DrawingInput input, DrawingCanvas canvas)
    {
        var transform = AffineTransform.Identity;
        for (var i = input.Next(1, 4); i > 0; i--)
        {
            transform = transform.Then(input.Next(8) switch
            {
                0 => AffineTransform.CreateRotation(CreateDrawingAngle(input), CreateDrawingPoint(input, canvas)),
                1 => AffineTransform.CreateRotation(input.Next(-4, 5) * 90),
                2 => AffineTransform.CreateScale((input.NextDouble() * 6) - 3, (input.NextDouble() * 6) - 3),
                3 => AffineTransform.CreateScale(input.Next(-2, 3), input.Next(-2, 3)),
                4 => AffineTransform.CreateSkew((input.NextDouble() * 170) - 85, (input.NextDouble() * 170) - 85),
                5 => AffineTransform.CreateTranslation(input.Next(-8, 9), input.Next(-8, 9)),
                6 => AffineTransform.CreateScale(input.NextDouble() * 1e-4, 1 + input.NextDouble()),
                _ => AffineTransform.CreateTranslation((input.NextDouble() - 0.5) * 80, (input.NextDouble() - 0.5) * 80),
            });
        }

        return transform;
    }

    /// <summary>
    /// A projective transformation that is never affine: a turn, a scaling by up to 2, a translation, then a perspective
    /// whose horizon may cross the canvas.
    /// </summary>
    private static ProjectiveTransform CreateDrawingProjectiveTransform(DrawingInput input, DrawingCanvas canvas)
    {
        var scale = 0.5 + (input.NextDouble() * 1.5);
        var plane = AffineTransform.CreateRotation(CreateDrawingAngle(input), CreateDrawingPoint(input, canvas))
            .Then(AffineTransform.CreateScale(scale, input.Chance(50) ? scale : 0.5 + (input.NextDouble() * 1.5)))
            .Then(AffineTransform.CreateTranslation(input.Next(-8, 9), input.Next(-8, 9)));
        var p = ((input.NextDouble() * 0.1) - 0.05) + (input.Chance(50) ? 1e-3 : -1e-3);
        var q = input.Chance(30) ? 0 : (input.NextDouble() * 0.1) - 0.05;
        return ((ProjectiveTransform)plane).Then(new ProjectiveTransform(1, 0, p, 0, 1, q, 0, 0, 1));
    }

    /// <summary>A filter of a few pixels of reach: a blur, a color matrix, a shadow, a graph, or a chain of them (possibly ending with a quantization).</summary>
    private static Filter CreateDrawingFilter(DrawingInput input) => input.Next(5) switch
    {
        3 => CreateDrawingFilterGraph(input),
        0 => new BlurFilter(input.NextDouble() * 4, input.Chance(30) ? 0 : input.NextDouble() * 4) { EdgeMode = (FilterEdgeMode)input.Next(4) },
        1 => new ColorMatrixFilter(input.Next(3) switch
        {
            0 => ColorMatrix.CreateInvert(),
            1 => ColorMatrix.CreateSaturation(input.NextDouble() * 3),
            _ => ColorMatrix.CreateOpacity(input.NextDouble()),
        }),
        2 => new DropShadowFilter(CreateDrawingColor(input), new PointD((input.NextDouble() - 0.5) * 8, (input.NextDouble() - 0.5) * 8), input.NextDouble() * 3) { ShadowOnly = input.Chance(30) },
        _ => input.Chance(25) ? new FilterChain(CreateDrawingFilter(input), new QuantizeFilter(1 + input.Next(16))) : new FilterChain(CreateDrawingFilter(input), CreateDrawingFilter(input)),
    };

    private static FilterGraph CreateDrawingFilterGraph(DrawingInput input)
    {
        var primitives = new FilterPrimitive[input.Next(1, 5)];
        for (var index = 0; index < primitives.Length; index++)
        {
            var source = CreateInput(index);
            var source2 = CreateInput(index);
            RectangleD? subregion = input.Chance(33) ? null : new RectangleD((input.NextDouble() - 0.2) * 40, (input.NextDouble() - 0.2) * 40, input.NextDouble() * 40, input.NextDouble() * 40);
            var space = (FilterColorSpace)input.Next(2);
            var drawn = new RectangleD((input.NextDouble() - 0.2) * 40, (input.NextDouble() - 0.2) * 40, input.NextDouble() * 30, input.NextDouble() * 30);
            var drawnColor = CreateDrawingColor(input);
            primitives[index] = input.Next(17) switch
            {
                16 => new ImagePrimitive(canvas => canvas.FillEllipse(drawnColor, new PointD(drawn.X, drawn.Y), drawn.Width, drawn.Height)) { Subregion = subregion },
                14 => new DiffuseLightingPrimitive(CreateLight(), CreateDrawingColor(input)) { Input = source, Subregion = subregion, ColorSpace = space, SurfaceScale = (input.NextDouble() - 0.5) * 20, DiffuseConstant = input.NextDouble() * 3 },
                15 => new SpecularLightingPrimitive(CreateLight(), CreateDrawingColor(input)) { Input = source, Subregion = subregion, ColorSpace = space, SurfaceScale = (input.NextDouble() - 0.5) * 20, SpecularConstant = input.NextDouble() * 3, SpecularExponent = 1 + (input.NextDouble() * 127) },
                13 => new TurbulencePrimitive((FilterTurbulenceType)input.Next(2), input.NextDouble() * 0.5, input.NextDouble() * 0.5, input.Next(5), input.Next(-5, 100)) { Subregion = subregion, ColorSpace = space, StitchTiles = input.Chance(33) },
                10 => new MorphologyPrimitive((FilterMorphologyOperator)input.Next(2), input.NextDouble() * 4, input.NextDouble() * 4) { Input = source, Subregion = subregion, ColorSpace = space },
                11 => CreateConvolveMatrix(source, subregion, space),
                12 => new DisplacementMapPrimitive((input.NextDouble() - 0.5) * 20, source2) { Input = source, Subregion = subregion, ColorSpace = space, XChannel = (FilterChannel)input.Next(4), YChannel = (FilterChannel)input.Next(4) },
                8 => new GaussianBlurPrimitive(input.NextDouble() * 4, input.Chance(30) ? 0 : input.NextDouble() * 4) { Input = source, Subregion = subregion, ColorSpace = space, EdgeMode = (FilterEdgeMode)input.Next(4) },
                9 => new DropShadowPrimitive(CreateDrawingColor(input), new PointD((input.NextDouble() - 0.5) * 8, (input.NextDouble() - 0.5) * 8), input.NextDouble() * 3, input.NextDouble() * 3) { Input = source, Subregion = subregion, ColorSpace = space },
                0 => new FloodPrimitive(CreateDrawingColor(input)) { Subregion = subregion, ColorSpace = space },
                1 => new OffsetPrimitive(new PointD((input.NextDouble() - 0.5) * 8, (input.NextDouble() - 0.5) * 8)) { Input = source, Subregion = subregion, ColorSpace = space },
                2 => new MergePrimitive(source, source2) { Subregion = subregion, ColorSpace = space },
                3 => new TilePrimitive { Input = source, Subregion = subregion, ColorSpace = space },
                4 => new ColorMatrixPrimitive(input.Chance(50) ? ColorMatrix.LuminanceToAlpha : ColorMatrix.CreateHueRotation(input.NextDouble() * 360)) { Input = source, Subregion = subregion, ColorSpace = space },
                5 => new ComponentTransferPrimitive
                {
                    Input = source,
                    Subregion = subregion,
                    ColorSpace = space,
                    Red = TransferFunction.CreateTable(input.NextDouble(), input.NextDouble(), input.NextDouble()),
                    Green = TransferFunction.CreateDiscrete(input.NextDouble(), input.NextDouble()),
                    Blue = TransferFunction.CreateLinear((input.NextDouble() - 0.5) * 4, input.NextDouble() - 0.5),
                    Alpha = TransferFunction.CreateGamma(input.NextDouble() * 2, input.NextDouble() * 4, input.NextDouble() - 0.5),
                },
                6 => new CompositePrimitive((FilterCompositeOperator)input.Next(7), source2)
                {
                    Input = source,
                    Subregion = subregion,
                    ColorSpace = space,
                    K1 = (input.NextDouble() - 0.5) * 4,
                    K2 = (input.NextDouble() - 0.5) * 4,
                    K3 = (input.NextDouble() - 0.5) * 4,
                    K4 = input.NextDouble() - 0.5,
                },
                _ => new BlendPrimitive((BlendMode)input.Next(16), source2) { Input = source, Subregion = subregion, ColorSpace = space },
            };
        }

        return input.Chance(33) ? new FilterGraph(primitives) { Region = new RectangleD((input.NextDouble() - 0.2) * 40, (input.NextDouble() - 0.2) * 40, input.NextDouble() * 60, input.NextDouble() * 60) } : new FilterGraph(primitives);

        FilterLightSource CreateLight() => input.Next(3) switch
        {
            0 => new DistantLight(input.NextDouble() * 360, (input.NextDouble() - 0.2) * 120),
            1 => new PointLight((input.NextDouble() - 0.2) * 40, (input.NextDouble() - 0.2) * 40, (input.NextDouble() - 0.2) * 100),
            _ => new SpotLight((input.NextDouble() - 0.2) * 40, (input.NextDouble() - 0.2) * 40, (input.NextDouble() - 0.2) * 100, input.NextDouble() * 30, input.NextDouble() * 30, 0)
            {
                SpecularExponent = input.NextDouble() * 40,
                LimitingConeAngle = input.Chance(50) ? input.NextDouble() * 90 : null,
            },
        };

        ConvolveMatrixPrimitive CreateConvolveMatrix(FilterInput source, RectangleD? subregion, FilterColorSpace space)
        {
            var orderX = input.Next(1, 5);
            var orderY = input.Next(1, 5);
            var kernel = new double[orderX * orderY];
            for (var i = 0; i < kernel.Length; i++)
            {
                kernel[i] = (input.NextDouble() - 0.3) * 4;
            }

            return new ConvolveMatrixPrimitive(orderX, orderY, kernel)
            {
                Input = source,
                Subregion = subregion,
                ColorSpace = space,
                Bias = input.Chance(33) ? input.NextDouble() - 0.5 : 0,
                Divisor = input.Chance(33) ? input.NextDouble() + 0.5 : null,
                TargetX = input.Next(orderX),
                TargetY = input.Next(orderY),
                EdgeMode = (FilterEdgeMode)input.Next(4),
                PreserveAlpha = input.Chance(50),
            };
        }

        FilterInput CreateInput(int index) => input.Next(4) switch
        {
            0 => FilterInput.SourceGraphic,
            1 => FilterInput.SourceAlpha,
            2 when index > 0 => FilterInput.FromResult(input.Next(index)),
            _ => FilterInput.Previous,
        };
    }

    private static Rgba64 CreateDrawingColor(DrawingInput input)
    {
        var alpha = input.Next(5) switch
        {
            0 => ushort.MaxValue,
            1 => (ushort)0,
            2 => (ushort)input.Next(1, 700),
            _ => (ushort)input.Next(65536),
        };
        return new Rgba64((ushort)input.Next(65536), (ushort)input.Next(65536), (ushort)input.Next(65536), alpha);
    }

    /// <summary>Creates an operator: one that never lowers the alpha of a pixel, unless the drawing erases.</summary>
    private static CompositeMode CreateDrawingCompositeMode(DrawingInput input, DrawingContext context) => context.Erases ? (CompositeMode)input.Next(12) : input.Next(6) switch
    {
        0 => CompositeMode.DestinationOver,
        1 => CompositeMode.SourceAtop,
        _ => CompositeMode.SourceOver,
    };

    private static Brush CreateDrawingBrush(DrawingInput input, DrawingCanvas canvas, DrawingContext context)
    {
        var mode = CreateDrawingCompositeMode(input, context);
        if (input.Chance(35))
            return new SolidBrush(CreateDrawingColor(input)) { CompositeMode = mode, Opacity = input.Chance(20) ? CreateDrawingOpacity(input) : 1 };

        if (input.Chance(20))
        {
            var sprite = context.Sprite;
            var x = input.Next(sprite.Width);
            var y = input.Next(sprite.Height);
            return new ImageBrush(sprite)
            {
                CompositeMode = mode,
                SourceRegion = input.Chance(30) ? new Rectangle(x, y, input.Next(0, sprite.Width - x + 1), input.Next(0, sprite.Height - y + 1)) : null,
                Transform = input.Chance(60) ? CreateDrawingTransform(input, canvas) : AffineTransform.Identity,
                WrapModeX = (ImageWrapMode)input.Next(4),
                WrapModeY = (ImageWrapMode)input.Next(4),
                Sampling = input.Chance(20) ? ImageSampling.Bicubic : (ImageSampling)input.Next(2),
                Opacity = CreateDrawingOpacity(input),
            };
        }

        var offsets = new double[input.Next(1, 7)];
        for (var i = 0; i < offsets.Length; i++)
        {
            offsets[i] = input.Chance(30) ? input.Next(5) / 4.0 : input.NextDouble();
        }

        Array.Sort(offsets);
        var stops = offsets.Select(offset => new GradientStop(offset, CreateDrawingColor(input))).ToArray();
        var spreadMode = (GradientSpreadMode)input.Next(4);
        var transform = input.Chance(25) ? CreateDrawingTransform(input, canvas) : AffineTransform.Identity;
        var opacity = input.Chance(20) ? CreateDrawingOpacity(input) : 1;
        switch (input.Next(5))
        {
            case 4:
                // Two circles anywhere: a cone, or the same circle twice
                var first = CreateDrawingPoint(input, canvas);
                return new RadialGradientBrush(input.Chance(10) ? first : CreateDrawingPoint(input, canvas), CreateDrawingLength(input), stops) { SpreadMode = spreadMode, CompositeMode = mode, Opacity = opacity, Transform = transform, FocalPoint = first, FocalRadius = CreateDrawingLength(input) };

            case 0:
                return new LinearGradientBrush(CreateDrawingPoint(input, canvas), input.Chance(10) ? default : CreateDrawingPoint(input, canvas), stops) { SpreadMode = spreadMode, CompositeMode = mode, Opacity = opacity, Transform = transform };

            case 1:
                return new RadialGradientBrush(CreateDrawingPoint(input, canvas), CreateDrawingLength(input), stops) { SpreadMode = spreadMode, CompositeMode = mode, Opacity = opacity, Transform = transform };

            case 2:
                // A focal point strictly inside the circle, sometimes very close to it
                var center = CreateDrawingPoint(input, canvas);
                var radius = 0.5 + (input.NextDouble() * 40);
                var distance = radius * (input.Chance(20) ? 0.999999 : input.NextDouble() * 0.95);
                var (sin, cos) = Math.SinCos(input.NextDouble() * 2 * Math.PI);
                var focalPoint = new PointD(center.X + (distance * cos), center.Y + (distance * sin));
                if (!(focalPoint.DistanceTo(center) < radius) || Math.Abs(focalPoint.X) > DrawingMaxCoordinate || Math.Abs(focalPoint.Y) > DrawingMaxCoordinate)
                {
                    focalPoint = center;
                }

                return new RadialGradientBrush(center, radius, stops) { SpreadMode = spreadMode, CompositeMode = mode, Opacity = opacity, Transform = transform, FocalPoint = focalPoint };

            default:
                var start = CreateDrawingAngle(input);
                return new SweepGradientBrush(CreateDrawingPoint(input, canvas), start, start + (input.Chance(10) ? 0 : input.NextDouble() * 800), stops) { SpreadMode = spreadMode, CompositeMode = mode, Opacity = opacity, Transform = transform };
        }
    }

    /// <summary>An offset of up to 100 pixels, or up to 1e302 for the largest ones: far more repetitions of the pattern than a double counts.</summary>
    private static double CreateDashOffset(double offset) => Math.Abs(offset) <= 95 ? offset : offset * Math.Pow(10, (Math.Abs(offset) - 95) * 60);

    /// <summary>
    /// A pen that cuts its stroke into dashes, of any width: what is outside the canvas is not cut, so the patterns can be
    /// short on the longest paths. The dashes themselves stay a fraction of a pixel long at least, or the canvas would show
    /// thousands of them.
    /// </summary>
    private static Pen CreateDashedDrawingPen(DrawingInput input, DrawingCanvas canvas, DrawingContext context)
    {
        var pattern = new double[input.Next(1, 6)];
        double total = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            pattern[i] = input.Next(6) switch
            {
                0 => 0,
                1 => input.Next(1, 9),
                2 => input.NextDouble() * 5000,
                _ => 0.25 + (input.NextDouble() * 12),
            };
            total += pattern[i];
        }

        if (total < 0.5)
        {
            pattern[0] = 1 + input.NextDouble();
        }

        var pen = CreateDrawingPen(input, canvas, context, widest: input.Chance(10));

        // In perspective, the round and square caps of the dashes of a curve stay narrower than most of its bends: the widths
        // of 1 to 101 pixels become widths of 1 to 21 pixels
        var width = s_isDrawingInPerspective && pen.LineCap != LineCap.Butt && pen.Width is > 21 and <= 101 ? 1 + ((pen.Width - 1) / 5) : pen.Width;

        // A pen far wider than the canvas with dashes far shorter than its width cuts every curve near the canvas into
        // slivers across the whole canvas, at as many angles: the exact area of their union costs the square of their
        // number, legitimately. Its pattern is at least a thousandth of its width.
        if (pen.Width > 100000 && total < pen.Width / 1000)
        {
            var factor = pen.Width / 1000 / Math.Max(total, 0.5);
            for (var i = 0; i < pattern.Length; i++)
            {
                pattern[i] *= factor;
            }
        }

        return new Pen(pen.Brush, width)
        {
            LineJoin = pen.LineJoin,
            LineCap = pen.LineCap,
            MiterLimit = pen.MiterLimit,
            DashPattern = pattern,
            DashOffset = input.Chance(30) ? 0 : CreateDashOffset((input.NextDouble() - 0.5) * 200),
        };
    }

    private static Pen CreateDrawingPen(DrawingInput input, DrawingCanvas canvas, DrawingContext context, bool widest)
    {
        var width = input.Next(10) switch
        {
            0 => widest ? DrawingMaxCoordinate : 1 + (input.NextDouble() * 100),
            1 => input.Chance(33) ? 0 : 1e-9 + (input.NextDouble() * 1e-3),
            2 => 1 + (input.NextDouble() * (widest ? 100000 : 100)),
            _ => 0.05 + (input.NextDouble() * 6),
        };
        return new Pen(CreateDrawingBrush(input, canvas, context), width)
        {
            LineJoin = (LineJoin)input.Next(3),
            LineCap = (LineCap)input.Next(3),
            MiterLimit = input.Chance(20) ? 1 + (input.NextDouble() * 1000) : 1 + (input.NextDouble() * 9),
        };
    }

    /// <summary>A path of lines: an open or closed polyline, of a few points around the canvas.</summary>
    private static VectorPath CreateDrawingPolyline(DrawingInput input, DrawingCanvas canvas)
    {
        var points = CreateDrawingPoints(input, canvas);
        var builder = new VectorPathBuilder().MoveTo(points[0]);
        foreach (var point in points.AsSpan(1))
        {
            builder.LineTo(point);
        }

        if (input.Chance(50))
        {
            builder.Close();
        }

        return builder.Build();
    }

    private static VectorPath CreateDrawingPath(DrawingInput input, DrawingCanvas canvas)
    {
        var builder = new VectorPathBuilder();
        var elements = input.Next(0, 16);
        var started = false;
        for (var i = 0; i < elements; i++)
        {
            var kind = started ? input.Next(18) : input.Next(9);
            try
            {
                switch (kind)
                {
                    case 0:
                        builder.MoveTo(CreateDrawingPoint(input, canvas));
                        break;
                    case 1:
                        builder.AddRectangle(CreateDrawingRectangle(input, canvas));
                        break;
                    case 2:
                        builder.AddEllipse(CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input));
                        break;
                    case 3:
                        builder.AddCircle(CreateDrawingPoint(input, canvas), CreateDrawingLength(input));
                        break;
                    case 4:
                        builder.AddPolygon(CreateDrawingPoints(input, canvas));
                        break;
                    case 5:
                        builder.AddRoundedRectangle(CreateDrawingRectangle(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input));
                        break;
                    case 6:
                        builder.AddArc(CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input), CreateDrawingAngle(input), CreateDrawingAngle(input));
                        break;
                    case 7:
                        builder.AddPie(CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input), CreateDrawingAngle(input), CreateDrawingAngle(input));
                        break;
                    case 8:
                        builder.AddEllipse(CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input), CreateDrawingAngle(input));
                        break;
                    case 9 or 10 or 11:
                        builder.LineTo(CreateDrawingPoint(input, canvas));
                        break;
                    case 12:
                        builder.QuadraticBezierTo(CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas));
                        break;
                    case 13:
                        builder.CubicBezierTo(CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas), CreateDrawingPoint(input, canvas));
                        break;
                    case 14 or 15:
                        {
                            var (radiusX, radiusY) = CreateDrawingArcRadii(input);
                            builder.ArcTo(radiusX, radiusY, CreateDrawingAngle(input), input.Chance(50), input.Chance(50), CreateDrawingPoint(input, canvas));
                            break;
                        }

                    case 16:
                        builder.ArcTo(CreateDrawingPoint(input, canvas), CreateDrawingLength(input), CreateDrawingLength(input), CreateDrawingAngle(input), CreateDrawingAngle(input));
                        break;
                    default:
                        builder.Close();
                        break;
                }

                started = true;
            }
            catch (ArgumentOutOfRangeException) when (kind is 6 or 7 or 8 or 14 or 15 or 16)
            {
                // An arc, or an ellipse that is turned, which goes beyond the largest coordinate: it is not added
            }
        }

        var path = builder.Build();
        if (input.Chance(20))
        {
            try
            {
                path = path.Transform(CreateDrawingTransform(input, canvas));
            }
            catch (ArgumentOutOfRangeException)
            {
                // The transformed path goes beyond the largest coordinate
            }
            catch (ArgumentException)
            {
                // The transformation itself has a coefficient that is not a finite number
            }
        }

        return path;
    }

    /// <summary>The largest number of pixels of an image that are read from the input, one by one.</summary>
    private const int MaxPixelsReadFromInput = 64;

    /// <summary>
    /// Creates an image whose pixels are read from the input: 16-bit colors whose alpha is often 0 or opaque (always
    /// opaque for a format without alpha), converted to the format, so that the samples of a floating-point format are in
    /// [0, 1]. The pixels of an image larger than <see cref="MaxPixelsReadFromInput"/> are generated from a seed read from
    /// the input: read from the input, they would use all of it, and leave no bytes to the commands.
    /// </summary>
    private static Image CreateDrawingImage(PixelFormat format, int width, int height, ImageConfiguration? configuration, DrawingInput input)
    {
        var hasAlpha = PixelFormats.HasAlpha(format);
        var pixels = new Rgba64[width * height];
        var pixelInput = pixels.Length <= MaxPixelsReadFromInput ? input : new DrawingInput(CreateDrawingSeedBytes((uint)input.Next(int.MaxValue), pixels.Length * 9));
        for (var i = 0; i < pixels.Length; i++)
        {
            var alpha = !hasAlpha ? ushort.MaxValue : pixelInput.Next(4) switch
            {
                0 => (ushort)0,
                1 => ushort.MaxValue,
                _ => (ushort)pixelInput.Next(65536),
            };
            pixels[i] = new Rgba64((ushort)pixelInput.Next(65536), (ushort)pixelInput.Next(65536), (ushort)pixelInput.Next(65536), alpha);
        }

        using var source = Image.ImportPixelData<Rgba64>(pixels, width, height, configuration: configuration);
        return format switch
        {
            PixelFormat.Rgba32 => source.CloneAs<Rgba32>(),
            PixelFormat.Bgra32 => source.CloneAs<Bgra32>(),
            PixelFormat.Rgb24 => source.CloneAs<Rgb24>(),
            PixelFormat.Rgba64 => source.CloneAs<Rgba64>(),
            PixelFormat.Gray8 => source.CloneAs<Gray8>(),
            PixelFormat.Gray16 => source.CloneAs<Gray16>(),
            PixelFormat.RgbaFloat => source.CloneAs<RgbaFloat>(),
            PixelFormat.RgbaHalf => source.CloneAs<RgbaHalf>(),
            PixelFormat.La16 => source.CloneAs<La16>(),
            PixelFormat.La32 => source.CloneAs<La32>(),
            PixelFormat.Rgb48 => source.CloneAs<Rgb48>(),
            PixelFormat.A8 => source.CloneAs<A8>(),
            PixelFormat.Argb32 => source.CloneAs<Argb32>(),
            PixelFormat.Abgr32 => source.CloneAs<Abgr32>(),
            PixelFormat.Bgr565 => source.CloneAs<Bgr565>(),
            PixelFormat.Rgba1010102 => source.CloneAs<Rgba1010102>(),
            PixelFormat.GrayFloat => source.CloneAs<GrayFloat>(),
            PixelFormat.GrayHalf => source.CloneAs<GrayHalf>(),
            PixelFormat.LaFloat => source.CloneAs<LaFloat>(),
            PixelFormat.LaHalf => source.CloneAs<LaHalf>(),
            _ => throw new InvalidOperationException("The format is not drawn on."),
        };
    }

    private static byte[] GetPixelBytes(ImageFrame frame)
    {
        var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
        frame.CopyPixelBytesTo(bytes);
        return bytes;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDrawingSeeds()
    {
        // Inputs of a fixed generator, on every drawable format: each byte of choice is a choice of the drawing
        for (var i = 0; i < DrawableFormats.Length * 2; i++)
        {
            yield return ($"{DrawableFormats[i % DrawableFormats.Length]}-{i}", [(byte)i, (byte)(5 + (i * 7)), (byte)(3 + (i * 5)), (byte)i, (byte)(i / DrawableFormats.Length), .. CreateDrawingSeedBytes((uint)i, 1024)]);
        }

        // Every command once, after the pixels of a small canvas and of the image of the brushes (one choice of 2 bytes each)
        for (var command = 0; command < 24; command++)
        {
            byte[] pixels = [.. CreateDrawingSeedBytes((uint)(100 + command), 256)];
            yield return ($"command-{command}", [0, 3, 3, 0, 0, .. pixels, 0, 0, (byte)command, .. CreateDrawingSeedBytes((uint)(200 + command), 512)]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDrawingEffectSeeds()
    {
        for (var i = 0; i < 48; i++)
        {
            yield return ($"effect-{i}", [(byte)(i >> 2), (byte)(i % 3 == 0 ? 4 + i : i << 2), (byte)i, .. CreateDrawingSeedBytes((uint)(5000 + i), 512)]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWholePixelRectangleSeeds()
    {
        for (var i = 0; i < DrawableFormats.Length * 2; i++)
        {
            yield return ($"{DrawableFormats[i % DrawableFormats.Length]}-{i}", [(byte)i, (byte)(i * 9), .. CreateDrawingSeedBytes((uint)(1000 + i), 2048)]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSweepWalkSeeds()
    {
        for (var i = 0; i < 24; i++)
        {
            yield return ($"contours-{i}", [(byte)(i * 11), (byte)(i * 7), (byte)(i * 37), .. CreateDrawingSeedBytes((uint)(2000 + i), 512)]);
        }

        // Wide frames with 39 contours (the largest count) on 5 heights, as a line of glyphs, or anywhere: the sweep line
        // holds enough edges for the changes of a height to span many positions, which the walk jumps between
        for (var i = 0; i < 8; i++)
        {
            var levels = CreateDrawingSeedBytes((uint)(3000 + i), 10);
            var options = (i & 1) | (((i >> 1) % 3) << 2) | (i < 4 ? 0xF0 : 0x30 + (i << 4));
            yield return ($"many-contours-{i}", [199, (byte)(20 + (i * 5)), (byte)options, 3, .. levels, 38, .. CreateDrawingSeedBytes((uint)(4000 + i), 3072)]);
        }
    }

    /// <summary>Bytes of a fixed generator (xorshift), so that the seeds do not depend on the runtime.</summary>
    private static byte[] CreateDrawingSeedBytes(uint seed, int length)
    {
        var state = (seed * 2654435761u) | 1;
        var bytes = new byte[length];
        for (var i = 0; i < bytes.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            bytes[i] = (byte)(state >> 24);
        }

        return bytes;
    }

    /// <summary>What the drawings of an input share: the image some of them paint with, and whether they may erase.</summary>
    private sealed record DrawingContext(ImageFrame Sprite, bool Erases);

    /// <summary>
    /// The choices of a generator, read from the input: a choice among up to 256 values reads a byte, among up to 65536 two
    /// bytes, and four bytes otherwise. A missing byte reads as 0, so every input ends, and an empty one draws one shape.
    /// </summary>
    private sealed class DrawingInput(byte[] data)
    {
        private int _position;

        /// <summary>Gets the bytes that were not read yet.</summary>
        public byte[] Remaining() => _position >= data.Length ? [] : data[_position..];

        /// <summary>Gets an integer from 0 to <paramref name="maxValue"/> (excluded).</summary>
        public int Next(int maxValue)
        {
            if (maxValue <= 1)
                return 0;

            var value = maxValue <= 256 ? NextByte() : maxValue <= 65536 ? (NextByte() << 8) | NextByte() : (int)(NextUInt32() & int.MaxValue);
            return value % maxValue;
        }

        /// <summary>Gets an integer from <paramref name="minValue"/> to <paramref name="maxValue"/> (excluded).</summary>
        public int Next(int minValue, int maxValue) => minValue + Next(maxValue - minValue);

        public bool Chance(int percent) => Next(100) < percent;

        /// <summary>Gets a number in [0, 1).</summary>
        public double NextDouble() => NextUInt32() / 4294967296.0;

        private uint NextUInt32() => ((uint)NextByte() << 24) | ((uint)NextByte() << 16) | ((uint)NextByte() << 8) | NextByte();

        private byte NextByte() => _position < data.Length ? data[_position++] : (byte)0;
    }
}
