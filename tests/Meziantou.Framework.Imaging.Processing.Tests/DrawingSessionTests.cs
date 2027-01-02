using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Fixtures;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// The <c>Draw</c> entry points: the scope of the canvas, the lease held during the callback, the frames an image-level
/// call paints, argument validation, cancellation, the working storage and the metadata side effects.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
public sealed class DrawingSessionTests
{
    private static readonly Brush White = new SolidBrush(new Rgba32(255, 255, 255));
    private static readonly Pen WhitePen = new(White, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // -----------------------------------------------------------------------------------------------------------------
    // The canvas and the callback
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCallbackRunsOnceWithACanvasOfTheSizeOfTheImage()
    {
        using var image = new Image<Rgba32>(7, 3);
        image.AppendFrame();
        var calls = 0;
        image.Frames[1].Draw(
            canvas =>
            {
                calls++;
                Assert.Equal(7, canvas.Width);
                Assert.Equal(3, canvas.Height);
            },
            Ct);
        image.Draw(
            canvas =>
            {
                calls++;
                Assert.Equal(7, canvas.Width);
                Assert.Equal(3, canvas.Height);
            },
            Ct);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void TheStateOverloadsPassTheStateToTheCallback()
    {
        using var image = new Image<Gray8>(2, 1, new Gray8(0));
        image.Frames[0].Draw((Brush: White, Rectangle: new Rectangle(0, 0, 1, 1)), static (canvas, state) => canvas.FillRectangle(state.Brush, state.Rectangle), Ct);
        Assert.Equal(new Gray8(255), image.Frames[0][0, 0]);
        Assert.Equal(new Gray8(0), image.Frames[0][1, 0]);

        image.Draw((Brush: White, Rectangle: new Rectangle(1, 0, 1, 1)), static (canvas, state) => canvas.FillRectangle(state.Brush, state.Rectangle), Ct);
        Assert.Equal(new Gray8(255), image.Frames[0][1, 0]);

        // The state may be a ref struct
        Span<byte> calls = [0];
        image.Draw(calls, static (_, state) => state[0]++, Ct);
        image.Frames[0].Draw(calls, static (_, state) => state[0]++, Ct);
        Assert.Equal(2, calls[0]);
    }

    [Fact]
    public void ACanvasIsOnlyValidDuringItsCallback()
    {
        using var image = new Image<Gray8>(2, 2, new Gray8(0));
        DrawingCanvas none = default;
        Assert.Equal(0, none.Width);
        Assert.Equal(0, none.Height);
        AssertNotActive(none);

        // A canvas is a ref struct that cannot be stored anywhere by safe code; the session it wraps ends with the
        // callback, which is what makes a canvas kept by other means unusable
        var frame = image.Frames[0];
        var session = DrawingSession.Begin(image, [frame], [frame.GetStorage()], Ct);
        var canvas = new DrawingCanvas(session);
        canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1));
        session.Dispose();
        Assert.Equal(2, canvas.Width);
        AssertNotActive(canvas);
        Assert.Equal(new Gray8(255), frame[0, 0]);
        Assert.Equal(new Gray8(0), frame[1, 1]);
        Assert.Equal(0, image.Owner.ActiveLeaseCount);

        static void AssertNotActive(DrawingCanvas canvas)
        {
            var path = new VectorPathBuilder().AddRectangle(new Rectangle(0, 0, 1, 1)).Build();
            AssertThrows<InvalidOperationException>(canvas, static c => c.Fill(White));
            AssertThrows<InvalidOperationException>(canvas, c => c.Fill(White, path));
            AssertThrows<InvalidOperationException>(canvas, c => c.Stroke(WhitePen, path));
            AssertThrows<InvalidOperationException>(canvas, static c => c.FillRectangle(White, new Rectangle(0, 0, 1, 1)));
            AssertThrows<InvalidOperationException>(canvas, static c => c.StrokeRectangle(WhitePen, new Rectangle(0, 0, 1, 1)));
            AssertThrows<InvalidOperationException>(canvas, static c => c.FillEllipse(White, new PointD(1, 1), 1, 1));
            AssertThrows<InvalidOperationException>(canvas, static c => c.StrokeEllipse(WhitePen, new PointD(1, 1), 1, 1));
            AssertThrows<InvalidOperationException>(canvas, static c => c.FillCircle(White, new PointD(1, 1), 1));
            AssertThrows<InvalidOperationException>(canvas, static c => c.StrokeCircle(WhitePen, new PointD(1, 1), 1));
            AssertThrows<InvalidOperationException>(canvas, static c => c.StrokeLine(WhitePen, default, new PointD(1, 1)));
            AssertThrows<InvalidOperationException>(canvas, static c => c.StrokeBezier(WhitePen, default, new PointD(1, 0), new PointD(1, 1)));
            AssertThrows<InvalidOperationException>(canvas, static c => c.StrokeBezier(WhitePen, default, new PointD(1, 0), new PointD(0, 1), new PointD(1, 1)));
        }
    }

    [Fact]
    public void PixelsAreLeasedDuringTheCallback()
    {
        using var image = new Image<Rgba32>(4, 4);
        image.AppendFrame();
        var first = image.Frames[0];
        var second = image.Frames[1];

        // Frame level: only that frame is leased
        first.Draw(
            outer =>
            {
                Assert.Equal(1, image.Owner.ActiveLeaseCount);
                Assert.Throws<InvalidOperationException>(() => first.ProcessPixelRows(_ => { }));
                Assert.Throws<InvalidOperationException>(() => first.Draw(_ => { }, Ct));
                Assert.Throws<InvalidOperationException>(() => _ = first[0, 0]);
                Assert.Throws<InvalidOperationException>(() => image.Draw(_ => { }, Ct));
                Assert.Throws<InvalidOperationException>(() => image.Resize(new ResizeOptions(2, 2), Ct));
                Assert.Throws<InvalidOperationException>(() => image.Grayscale(Ct));
                Assert.Throws<InvalidOperationException>(image.Dispose);
                second.ProcessPixelRows(_ => { });
                second.Draw(canvas => canvas.Fill(White), Ct);
            },
            Ct);
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
        Assert.Equal(new Rgba32(255, 255, 255), second[0, 0]);

        // Image level: every frame is leased
        image.Draw(
            outer =>
            {
                Assert.Equal(2, image.Owner.ActiveLeaseCount);
                Assert.Throws<InvalidOperationException>(() => first.ProcessPixelRows(_ => { }));
                Assert.Throws<InvalidOperationException>(() => second.Draw(_ => { }, Ct));
                Assert.Throws<InvalidOperationException>(() => image.AppendFrame());
            },
            Ct);
        Assert.Equal(0, image.Owner.ActiveLeaseCount);

        // From inside a pixel callback
        first.ProcessPixelRows(outer =>
        {
            Assert.Throws<InvalidOperationException>(() => first.Draw(_ => { }, Ct));
            Assert.Throws<InvalidOperationException>(() => image.Draw(_ => { }, Ct));
        });
        first.Draw(canvas => canvas.Fill(White), Ct);
    }

    [Fact]
    public void AnExceptionOfTheCallbackReleasesEverything()
    {
        using var image = new Image<Gray8>(4, 4, new Gray8(0));
        var live = image.Owner.Scope.LiveBytes;
        Assert.Throws<FormatException>(() => image.Frames[0].Draw(
            canvas =>
            {
                canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1));
                throw new FormatException("callback");
            },
            Ct));
        Assert.Throws<FormatException>(() => image.Draw(_ => throw new FormatException("callback"), Ct));
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
        Assert.Equal(live, image.Owner.Scope.LiveBytes);

        // What was drawn before the exception stays
        Assert.Equal(new Gray8(255), image.Frames[0][0, 0]);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Frames
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AFrameLevelCallPaintsThatFrameOnly()
    {
        using var image = NewAnimation();
        var before = CopyAll(image);
        image.Frames[1].Draw(canvas => canvas.FillRectangle(new SolidBrush(new Rgba32(9, 8, 7)), new Rectangle(1, 1, 2, 1)), Ct);
        var after = CopyAll(image);
        Assert.Equal(before[0], after[0]);
        Assert.NotEqual(before[1], after[1]);
        Assert.Equal(before[2], after[2]);
        Assert.Equal(new Rgba32(9, 8, 7), image.Frames[1][1, 1]);
        Assert.Equal(new Rgba32(9, 8, 7), image.Frames[1][2, 1]);

        // The poster is a frame like the others
        image.PosterFrame!.Draw(canvas => canvas.Fill(new SolidBrush(new Rgba32(1, 1, 1))), Ct);
        Assert.Equal(new Rgba32(1, 1, 1), image.PosterFrame[3, 2]);
        Assert.Equal(after[0], CopyAll(image)[0]);
        Assert.Equal(after[1], CopyAll(image)[1]);
    }

    [Fact]
    public void AnImageLevelCallPaintsEveryFrameAndThePosterLikeAFrameLevelCall()
    {
        var path = new VectorPathBuilder().MoveTo(0.3, 0.2).CubicBezierTo(1.5, 3.5, 2.5, -1, 3.7, 2.6).Build();
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(4, 3), [new GradientStop(0, new Rgba32(255, 0, 0, 200)), new GradientStop(1, new Rgba32(0, 0, 255, 40))]);
        var pen = new Pen(gradient, 0.8) { LineCap = LineCap.Round };

        static void Paint(DrawingCanvas canvas, (VectorPath Path, Pen Pen) state)
        {
            canvas.FillEllipse(new SolidBrush(new Rgba32(0, 200, 0, 99)), new PointD(2, 1.5), 1.7, 1.1);
            canvas.Stroke(state.Pen, state.Path);
        }

        using var whole = NewAnimation();
        whole.Draw((path, pen), Paint, Ct);

        using var separate = NewAnimation();
        separate.Frames[0].Draw((path, pen), Paint, Ct);
        separate.Frames[1].Draw((path, pen), Paint, Ct);
        separate.PosterFrame!.Draw((path, pen), Paint, Ct);

        using var untouched = NewAnimation();
        var expected = CopyAll(separate);
        var actual = CopyAll(whole);
        var original = CopyAll(untouched);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(expected[i], actual[i]);
            Assert.NotEqual(original[i], actual[i]);
        }
    }

    [Fact]
    public void DetachedFramesAndDisposedImagesAreRejected()
    {
        var image = new Image<Rgba32>(2, 2);
        var removed = image.AppendFrame();
        image.RemoveFrame(1);
        Assert.Throws<ObjectDisposedException>(() => removed.Draw(_ => Assert.Fail("callback"), Ct));

        var frame = image.Frames[0];
        image.Dispose();
        Assert.Throws<ObjectDisposedException>(() => frame.Draw(_ => Assert.Fail("callback"), Ct));
        Assert.Throws<ObjectDisposedException>(() => image.Draw(_ => Assert.Fail("callback"), Ct));
    }

    [Fact]
    public void ContiguousAndSegmentedStoragesGiveTheSamePixels()
    {
        var path = new VectorPathBuilder().AddCircle(new PointD(6, 5), 4.3).AddPolygon([new PointD(0, 0), new PointD(12.5, 3), new PointD(2, 10.5)]).Build();
        var brush = new RadialGradientBrush(new PointD(5, 5), 6, [new GradientStop(0, new Rgba32(255, 255, 0)), new GradientStop(1, new Rgba32(0, 0, 255, 100))]);
        using var contiguous = new Image<Rgba32>(ImageConfiguration.Default, new Size(13, 11), AllocationScope.Create(configuration: null), layoutOptions: null);
        using var segmented = new Image<Rgba32>(ImageConfiguration.Default, new Size(13, 11), AllocationScope.Create(configuration: null), new PixelStorageLayoutOptions { RowAlignment = 64, TargetSlabBytes = 256 });
        Assert.HasCountGreaterThan(1, segmented.Frames[0].Storage.GetSlabCapacities());
        foreach (var image in new[] { contiguous, segmented })
        {
            image.Draw(
                canvas =>
                {
                    canvas.Fill(brush, path, FillRule.EvenOdd);
                    canvas.Stroke(new Pen(new Rgba32(0, 0, 0, 180), 1.5), path);
                },
                Ct);
        }

        Assert.Equal(DrawingTestSupport.ReadSamples(contiguous.Frames[0]), DrawingTestSupport.ReadSamples(segmented.Frames[0]));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Arguments
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void NullArgumentsAreRejected()
    {
        using var image = new Image<Gray8>(2, 2, new Gray8(0));
        Assert.Throws<ArgumentNullException>(() => image.Draw(null!, Ct));
        Assert.Throws<ArgumentNullException>(() => image.Draw(0, null!, Ct));
        Assert.Throws<ArgumentNullException>(() => image.Frames[0].Draw(null!, Ct));
        Assert.Throws<ArgumentNullException>(() => image.Frames[0].Draw(0, null!, Ct));
        image.Frames[0].Draw(
            canvas =>
            {
                AssertThrows<ArgumentNullException>(canvas, static c => c.Fill(null!));
                AssertThrows<ArgumentNullException>(canvas, static c => c.Fill(null!, new VectorPathBuilder().Build()));
                AssertThrows<ArgumentNullException>(canvas, static c => c.Fill(White, null!));
                AssertThrows<ArgumentNullException>(canvas, static c => c.Stroke(null!, new VectorPathBuilder().Build()));
                AssertThrows<ArgumentNullException>(canvas, static c => c.Stroke(WhitePen, null!));
                AssertThrows<ArgumentNullException>(canvas, static c => c.FillRectangle(null!, default));
                AssertThrows<ArgumentNullException>(canvas, static c => c.StrokeRectangle(null!, default));
                AssertThrows<ArgumentNullException>(canvas, static c => c.FillEllipse(null!, default, 1, 1));
                AssertThrows<ArgumentNullException>(canvas, static c => c.StrokeEllipse(null!, default, 1, 1));
                AssertThrows<ArgumentNullException>(canvas, static c => c.FillCircle(null!, default, 1));
                AssertThrows<ArgumentNullException>(canvas, static c => c.StrokeCircle(null!, default, 1));
                AssertThrows<ArgumentNullException>(canvas, static c => c.StrokeLine(null!, default, default));
                AssertThrows<ArgumentNullException>(canvas, static c => c.StrokeBezier(null!, default, default, default));
                AssertThrows<ArgumentNullException>(canvas, static c => c.StrokeBezier(null!, default, default, default, default));
            },
            Ct);
        Assert.Equal(new Gray8(0), image.Frames[0][0, 0]);
        Assert.Throws<ArgumentNullException>(() => new Pen(null!, 1));
    }

    [Fact]
    public void CoordinatesMustBeFiniteAndBounded()
    {
        using var image = new Image<Gray8>(2, 2, new Gray8(0));
        image.Frames[0].Draw(
            canvas =>
            {
                foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                {
                    var point = new PointD(invalid, 0);
                    AssertThrows<ArgumentException>(canvas, c => c.StrokeLine(WhitePen, point, default));
                    AssertThrows<ArgumentException>(canvas, c => c.StrokeLine(WhitePen, default, new PointD(0, invalid)));
                    AssertThrows<ArgumentException>(canvas, c => c.FillCircle(White, point, 1));
                    AssertThrows<ArgumentException>(canvas, c => c.FillCircle(White, default, invalid));
                    AssertThrows<ArgumentException>(canvas, c => c.StrokeCircle(WhitePen, default, invalid));
                    AssertThrows<ArgumentException>(canvas, c => c.FillEllipse(White, default, 1, invalid));
                    AssertThrows<ArgumentException>(canvas, c => c.StrokeEllipse(WhitePen, default, invalid, 1));
                    AssertThrows<ArgumentException>(canvas, c => c.StrokeBezier(WhitePen, default, point, default));
                    AssertThrows<ArgumentException>(canvas, c => c.StrokeBezier(WhitePen, default, default, point, default));
                    if (!double.IsNaN(invalid))
                    {
                        // A rectangle rejects a size that is not a number when it is built
                        AssertThrows<ArgumentException>(canvas, c => c.FillRectangle(White, new RectangleD(invalid, 0, 1, 1)));
                        AssertThrows<ArgumentException>(canvas, c => c.StrokeRectangle(WhitePen, new RectangleD(0, invalid, 1, 1)));
                    }
                }

                const double TooFar = 16777217;
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.StrokeLine(WhitePen, new PointD(TooFar, 0), default));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.StrokeLine(WhitePen, default, new PointD(0, -TooFar)));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.FillRectangle(White, new RectangleD(0, 0, TooFar, 1)));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.FillRectangle(White, new RectangleD(16777216, 0, 1, 1)));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.FillCircle(White, default, TooFar));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.FillCircle(White, default, -1));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.StrokeCircle(WhitePen, default, -1));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.FillEllipse(White, default, -1, 1));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.StrokeEllipse(WhitePen, default, 1, -1));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static c => c.Fill(White, new VectorPathBuilder().Build(), (FillRule)2));

                // The bounds themselves are accepted
                canvas.StrokeLine(WhitePen, new PointD(-16777216, -16777216), new PointD(16777216, 16777216));
                canvas.FillCircle(White, new PointD(16777216, 0), 16777216);
            },
            Ct);
    }

    [Fact]
    public void PensAndBrushesValidateTheirSettings()
    {
        Assert.Equal(0, new Pen(White, 0).Width);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pen(White, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pen(White, 16777217));
        Assert.Throws<ArgumentException>(() => new Pen(White, double.NaN));
        Assert.Throws<ArgumentException>(() => new Pen(White, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pen(White, 1) { LineJoin = (LineJoin)3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pen(White, 1) { LineCap = (LineCap)(-1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pen(White, 1) { MiterLimit = 0.99 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pen(White, 1) { MiterLimit = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pen(White, 1) { MiterLimit = 1048577 });
        Assert.Equal(1, new Pen(White, 1) { MiterLimit = 1 }.MiterLimit);
        Assert.Equal(16777216, new Pen(White, 16777216).Width);

        Assert.Throws<ArgumentOutOfRangeException>(() => new GradientStop(-0.01, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GradientStop(1.01, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GradientStop(double.NaN, default));

        GradientStop[] stops = [new(0, default), new(1, default)];
        GradientStop[] decreasing = [new(0.5, default), new(0.25, default)];
        Assert.Throws<ArgumentException>(() => new LinearGradientBrush(default, default, []));
        Assert.Throws<ArgumentException>(() => new RadialGradientBrush(default, 1, []));
        Assert.Throws<ArgumentException>(() => new LinearGradientBrush(default, default, decreasing));
        Assert.Throws<ArgumentException>(() => new RadialGradientBrush(default, 1, decreasing));
        Assert.Throws<ArgumentException>(() => new LinearGradientBrush(new PointD(double.NaN, 0), default, stops));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearGradientBrush(default, new PointD(0, 16777217), stops));
        Assert.Throws<ArgumentException>(() => new RadialGradientBrush(new PointD(0, double.PositiveInfinity), 1, stops));
        Assert.Throws<ArgumentException>(() => new RadialGradientBrush(default, double.NaN, stops));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadialGradientBrush(default, -1, stops));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearGradientBrush(default, default, stops) { SpreadMode = (GradientSpreadMode)4 });

        // The stops are copied
        var brush = new LinearGradientBrush(new PointD(1, 2), new PointD(3, 4), stops);
        stops[0] = new GradientStop(0.5, new Rgba32(1, 2, 3));
        Assert.Equal(new GradientStop(0, default), brush.Stops.Span[0]);
        Assert.Equal(new PointD(1, 2), brush.Start);
        Assert.Equal(new PointD(3, 4), brush.End);
        var radial = new RadialGradientBrush(new PointD(1, 2), 3, stops);
        Assert.Equal(new PointD(1, 2), radial.Center);
        Assert.Equal(3, radial.Radius);
        Assert.Equal(2, radial.Stops.Length);

        // Colors convert to brushes
        Brush fromRgba32 = new Rgba32(1, 2, 3, 4);
        Brush fromRgba64 = new Rgba64(1, 2, 3, 4);
        Assert.Equal(new Rgba64(257, 514, 771, 1028), Assert.IsType<SolidBrush>(fromRgba32).Color);
        Assert.Equal(new Rgba64(1, 2, 3, 4), Assert.IsType<SolidBrush>(fromRgba64).Color);
        Assert.Equal(new Rgba64(1, 2, 3, 4), Assert.IsType<SolidBrush>(Brush.FromRgba64(new Rgba64(1, 2, 3, 4))).Color);
        Assert.Equal(new Rgba64(257, 514, 771, 1028), Assert.IsType<SolidBrush>(Brush.FromRgba32(new Rgba32(1, 2, 3, 4))).Color);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Cancellation
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ACanceledTokenStopsBeforeTheCallback()
    {
        using var image = new Image<Gray8>(2, 2, new Gray8(0));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => image.Draw(_ => Assert.Fail("callback"), cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => image.Frames[0].Draw(_ => Assert.Fail("callback"), cancellation.Token));
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
    }

    [Fact]
    public void ACancellationBetweenTwoShapesKeepsTheFirstOne()
    {
        using var image = new Image<Gray8>(2, 1, new Gray8(0));
        using var cancellation = new CancellationTokenSource();
        var live = image.Owner.Scope.LiveBytes;
        Assert.Throws<OperationCanceledException>(() => image.Draw(
            canvas =>
            {
                canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1));
                cancellation.Cancel();
                canvas.FillRectangle(White, new Rectangle(1, 0, 1, 1));
                Assert.Fail("not reached");
            },
            cancellation.Token));
        Assert.Equal(new Gray8(255), image.Frames[0][0, 0]);
        Assert.Equal(new Gray8(0), image.Frames[0][1, 0]);
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
        Assert.Equal(live, image.Owner.Scope.LiveBytes);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Working storage
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheScratchIsChargedToTheImageAndReleased()
    {
        var path = new VectorPathBuilder().MoveTo(0.5, 0.5).CubicBezierTo(3, 0, 1, 3, 3.5, 2.5).Build();
        var gradient = new RadialGradientBrush(new PointD(2, 1), 3, [new GradientStop(0, new Rgba32(255, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255))]);
        void Paint(DrawingCanvas canvas)
        {
            canvas.Fill(gradient);
            canvas.Stroke(new Pen(White, 0.75) { LineCap = LineCap.Round }, path);
        }

        long before, peak;
        using (var probe = NewAnimation(new SlabPool(), ImageConfiguration.Default))
        {
            before = probe.Owner.Scope.LiveBytes;
            probe.Draw(
                canvas =>
                {
                    Assert.True(probe.Owner.Scope.GetLiveBytes(AllocationKind.Temporary) > 0, "The scratch of the frame size is rented before the callback");
                    Paint(canvas);
                },
                Ct);
            peak = probe.Owner.Scope.GetDiagnostics().PeakLiveBytes;
            Assert.Equal(before, probe.Owner.Scope.LiveBytes);
            Assert.Equal(0, probe.Owner.Scope.GetLiveBytes(AllocationKind.Temporary));
        }

        Assert.True(peak > before, "The scratch storage is charged in addition to the pixel storages");

        // One byte short: the call that needs it fails before it changes a pixel, and everything is released
        var tight = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = peak - 1 } };
        using (var image = NewAnimation(new SlabPool(), tight))
        {
            var exception = Assert.Throws<ImageResourceLimitException>(() => image.Draw(Paint, Ct));
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
            Assert.Equal(before, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }

        var exact = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = peak } };
        using (var image = NewAnimation(new SlabPool(), exact))
        {
            image.Draw(Paint, Ct);
            Assert.Equal(before, image.Owner.Scope.LiveBytes);
        }
    }

    [Fact]
    public void ACallThatExceedsTheLimitChangesNoPixel()
    {
        // Room for the pixels and for the scratch of the frame size, not for the edges of a shape
        using var probe = new Image<Gray8>(4, 4, new Gray8(0), ImageConfiguration.Default);
        long session = 0;
        probe.Draw(_ => session = probe.Owner.Scope.LiveBytes, Ct);

        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = session } };
        using var image = new Image<Gray8>(4, 4, new Gray8(0), configuration);
        var thrown = false;
        image.Draw(
            canvas =>
            {
                try
                {
                    canvas.FillRectangle(White, new Rectangle(0, 0, 4, 4));
                }
                catch (ImageResourceLimitException)
                {
                    thrown = true;
                }
            },
            Ct);
        Assert.True(thrown);
        Assert.Equal(new int[16], DrawingTestSupport.ReadSamples(image.Frames[0]));
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
    }

    [Fact]
    public void AnAllocationFailureAtAnyRentalLeavesTheImageUnchanged()
    {
        var path = new VectorPathBuilder().MoveTo(0.5, 0.5).CubicBezierTo(3, 0, 1, 3, 3.5, 2.5).Build();
        var pen = new Pen(new LinearGradientBrush(new PointD(0, 0), new PointD(4, 0), [new GradientStop(0, new Rgba32(255, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255))]), 0.75);
        foreach (var frameLevel in new[] { false, true })
        {
            void Draw(Image<Rgba32> image)
            {
                if (frameLevel)
                {
                    image.Frames[1].Draw(canvas => canvas.Stroke(pen, path), Ct);
                }
                else
                {
                    image.Draw(canvas => canvas.Stroke(pen, path), Ct);
                }
            }

            // Fail the first rental, then the second one, and so on until the call goes through
            var completed = false;
            for (var failing = 0; !completed; failing++)
            {
                Assert.True(failing < 64, "Too many rentals for one shape");
                var pool = new SlabPool();
                using var image = NewAnimation(pool, ImageConfiguration.Default);
                var pixels = CopyAll(image);
                var exif = image.Metadata.ExifProfile;
                var live = image.Owner.Scope.LiveBytes;
                var rentals = 0;
                pool.RentFailureInjector = _ => rentals++ == failing ? new InjectedAllocationFailureException() : null;
                try
                {
                    Draw(image);
                    completed = true;
                }
                catch (InjectedAllocationFailureException)
                {
                    // Every rental of a shape happens before its first pixel
                    Assert.Equal(pixels, CopyAll(image));
                    Assert.Same(exif, image.Metadata.ExifProfile);
                }

                pool.RentFailureInjector = null;
                Assert.Equal(live, image.Owner.Scope.LiveBytes);
                Assert.Equal(0, image.Owner.ActiveLeaseCount);

                Draw(image); // still usable
                Assert.NotEqual(pixels, CopyAll(image));
                Assert.Equal(live, image.Owner.Scope.LiveBytes);
                if (completed)
                {
                    // The frame scratch, the edges (grown several times), the sweep and the gradient: more than a few rentals
                    Assert.True(failing >= 6, $"Only {failing} rentals were made");
                }
            }
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Parallel compositing
    // -----------------------------------------------------------------------------------------------------------------

    private static readonly string[] ParallelSceneNames =
    [
        "solid", "whole-pixel-rectangle", "translucent", "aliased", "evenodd-star", "curves", "wide-stroke", "dashed-stroke", "clipped", "rectangle-clip",
        "opacity-layer", "bounded-layer", "source-mode", "xor-mode", "multiply-blend", "horizontal-gradient", "vertical-gradient",
        "rotated-gradient", "radial-gradient", "sweep-gradient", "path-gradient", "dithered-gradient", "brush-opacity",
        "image", "scaled-image", "reduced-image", "bicubic-image", "image-brush", "pattern", "projected-image", "linear-light", "clear",
        "solid-source-mode", "many-edges",
    ];

    // A paint that gives the pixels it covers entirely the same samples, whatever they were, is composited on the calling
    // thread when the rows come as coverages (a rectangle of whole pixels): the workers would write those pixels as fast
    // as the calling thread copies their coverages to them. The rows of the other shapes come as pieces of boundary
    private static readonly string[] CallingThreadSceneNames = ["whole-pixel-rectangle"];

    public static TheoryData<string, PixelFormat> ParallelScenes()
    {
        var data = new TheoryData<string, PixelFormat>();
        foreach (var scene in ParallelSceneNames)
        {
            data.Add(scene, PixelFormat.Rgba32);
        }

        foreach (var format in new[] { PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Rgba64, PixelFormat.La16, PixelFormat.Bgr565, PixelFormat.RgbaFloat })
        {
            foreach (var scene in new[] { "translucent", "clipped", "rotated-gradient", "reduced-image", "opacity-layer", "brush-opacity" })
            {
                data.Add(scene, format);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ParallelScenes))]
    public void ParallelCompositingGivesThePixelsOfOneWorker(string scene, PixelFormat format)
    {
        foreach (var (width, height) in new[] { (613, 509), (1100, 257), (257, 1031) })
        {
            var expected = RenderParallelScene(scene, format, width, height, workers: 1, out var sequentialBatches);
            Assert.Equal(0, sequentialBatches);
            foreach (var workers in new[] { 2, 3, 8 })
            {
                var pixels = RenderParallelScene(scene, format, width, height, workers, out var batches);
                if (CallingThreadSceneNames.Contains(scene))
                {
                    Assert.Equal(0, batches);
                }
                else
                {
                    Assert.True(batches > 0, $"{scene} {width}x{height} with {workers} workers was composited on the calling thread only.");
                }

                Assert.True(expected.AsSpan().SequenceEqual(pixels), $"{scene} {width}x{height} with {workers} workers differs.");
            }

            // The workers given the coverages of the rows rather than their pieces of boundary
            DrawingSession.TestDisablePieces = true;
            try
            {
                var pixels = RenderParallelScene(scene, format, width, height, workers: 3, out _);
                Assert.True(expected.AsSpan().SequenceEqual(pixels), $"{scene} {width}x{height} with the coverages handed to 3 workers differs.");
            }
            finally
            {
                DrawingSession.TestDisablePieces = false;
            }
        }
    }

    [Fact]
    public void ParallelRasterizationGivesThePixelsOfOneThreadForAnyNumberOfWorkers()
    {
        // The sweep finds the pieces of boundary of the rows, and the workers accumulate them and composite the rows: the
        // coverages are those of the sweep on one thread, for a text of many overlapping contours and a stroke whose
        // pieces overlap
        var font = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var text = string.Concat(Enumerable.Repeat("Hamburgefonstiv AV. Ty fi \u20AC42! The quick brown fox jumps over the lazy dog. ", 6));
        var layout = TextLayout.Create(text, new TextStyle(font, 41.3), new TextLayoutOptions { MaxWidth = 1150 });
        var curve = new VectorPathBuilder().MoveTo(3.3, 7.1).CubicBezierTo(1400, -300, -250, 1300, 1190, 890).QuadraticBezierTo(120, 800, 3.3, 600).Close().Build();
        byte[]? expected = null;
        foreach (var workers in new[] { 1, 2, 3, 5, 8, 16 })
        {
            using var image = new Image<Rgba32>(1200, 900, new Rgba32(250, 250, 240), new ImageConfiguration { MaxDegreeOfParallelism = workers });
            image.Draw(
                canvas =>
                {
                    canvas.FillText(new SolidBrush(new Rgba32(20, 30, 120, 230)), layout, new PointD(10.37, 3.61));
                    canvas.Stroke(new Pen(new SolidBrush(new Rgba32(200, 40, 0, 150)), 33.3) { LineJoin = LineJoin.Round, DashPattern = [40, 9.5] }, curve);
                    canvas.FillEllipse(new SolidBrush(new Rgba32(0, 120, 60)), new PointD(600, 450), 590.3, 440.7);
                },
                Ct);
            var pixels = Bytes(image.Frames[0]);
            expected ??= pixels;
            Assert.True(expected.AsSpan().SequenceEqual(pixels), $"{workers} workers differ from one.");
        }
    }

    [Fact]
    public void AnAllocationFailureAtAnyRentalOfAParallelTextLeavesTheImageUnchanged()
    {
        // The small text of the first style is composited on the calling thread, before the large text of the second one,
        // whose rows come as pieces of boundary to the workers: their scratch and the storage of the pieces are rented
        // before the first style is painted
        var font = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var small = new TextStyle(font, 12) { Brush = new SolidBrush(new Rgba32(200, 0, 0)) };
        var large = new TextStyle(font, 96) { Brush = new SolidBrush(new Rgba32(20, 30, 120)) };
        var text = new RichTextBuilder().Append("ab ", small).Append(string.Concat(Enumerable.Repeat("Hamburgefonstiv AV. ", 6)), large).Build();
        var layout = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 1000 });
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = 4 };
        var completed = false;
        for (var failing = 0; !completed; failing++)
        {
            Assert.True(failing < 128, "Too many rentals for one text");
            var pool = new SlabPool();
            using var image = new Image<Rgba32>(configuration, new Size(1000, 700), new AllocationScope(configuration.Limits, pool), layoutOptions: null);
            var pixels = DrawingTestSupport.ReadSamples(image.Frames[0]);
            var live = image.Owner.Scope.LiveBytes;
            var rentals = 0;
            pool.RentFailureInjector = _ => rentals++ == failing ? new InjectedAllocationFailureException() : null;
            try
            {
                image.Draw(canvas => canvas.FillText(new SolidBrush(new Rgba32(0, 0, 0)), layout, new PointD(0, 0)), Ct);
                completed = true;
            }
            catch (InjectedAllocationFailureException)
            {
                Assert.Equal(pixels, DrawingTestSupport.ReadSamples(image.Frames[0]));
            }

            pool.RentFailureInjector = null;
            Assert.Equal(live, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }
    }

    [Fact]
    public void APaintWithoutWorkersRentsNoScratchForWorkers()
    {
        // A gradient converted from a paint profile is evaluated on the calling thread: the parts of a large text painted
        // with it rent no scratch for the workers, and the call fits where it fits with one thread
        var font = Font.Load(FixtureRoot.GetDirectory() / "fonts" / "noto-sans" / "NotoSans-Regular.subset.ttf");
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(1000, 0), [new GradientStop(0, new Rgba32(255, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255))]);
        var small = new TextStyle(font, 12) { Brush = gradient };
        var large = new TextStyle(font, 96) { Brush = gradient };
        var text = new RichTextBuilder().Append("ab ", small).Append(string.Concat(Enumerable.Repeat("Hamburgefonstiv AV. ", 6)), large).Build();
        var layout = TextLayout.Create(text, new TextLayoutOptions { MaxWidth = 1000 });
        long GetPeak(int workers)
        {
            using var image = new Image<Rgba64>(1000, 700, new Rgba64(0, 0, 0, 65535), new ImageConfiguration { MaxDegreeOfParallelism = workers });
            image.Metadata.Cicp = new CicpColorDescription(9, 1, 0, fullRange: true);
            image.Draw(canvas => canvas.PaintProfile(IccProfile.Srgb, inner => inner.FillText(gradient, layout, new PointD(0, 0))), Ct);
            return image.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        }

        Assert.Equal(GetPeak(1), GetPeak(4));
    }

    [Fact]
    public void DrawingWithSeveralThreadsGivesThePixelsOfOne()
    {
        // The configuration of the image lets its draw calls composite large shapes on several threads
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = Environment.ProcessorCount };
        using var poster = new Image<Rgba32>(2400, 1600, new Rgba32(255, 255, 255), configuration);
        using var reference = new Image<Rgba32>(2400, 1600, new Rgba32(255, 255, 255));
        foreach (var image in new[] { poster, reference })
        {
            image.Draw(static canvas =>
            {
                canvas.Fill(new RadialGradientBrush(new PointD(1200, 800), 1400, [new GradientStop(0, new Rgba32(255, 200, 0)), new GradientStop(1, new Rgba32(0, 60, 160))]));
                canvas.FillEllipse(new SolidBrush(new Rgba32(255, 255, 255, 128)), new PointD(1200, 800), 900, 600);
            });
        }

        // The pixels are those of one thread
        var pixels = new Rgba32[poster.Width * poster.Height];
        var referencePixels = new Rgba32[pixels.Length];
        poster.Frames[0].CopyPixelDataTo(pixels);
        reference.Frames[0].CopyPixelDataTo(referencePixels);
        Assert.Equal(referencePixels, pixels);
    }

    [Fact]
    public void ParallelCompositingPaintsEveryFrameAndThePoster()
    {
        byte[][] Render(int workers)
        {
            using var image = new Image<Rgba32>(700, 400, new ImageConfiguration { MaxDegreeOfParallelism = workers });
            image.AppendFrame();
            image.SetPosterFrame(image.Frames[1]);
            image.Frames[1].Draw(static canvas => canvas.Fill(new SolidBrush(new Rgba32(10, 200, 30))), Ct);
            image.Draw(static canvas => canvas.FillEllipse(new LinearGradientBrush(new PointD(0, 0), new PointD(500, 300), [new GradientStop(0, new Rgba32(255, 0, 0, 90)), new GradientStop(1, new Rgba32(0, 0, 255, 200))]), new PointD(350, 200), 330, 190), Ct);
            return [Bytes(image.Frames[0]), Bytes(image.Frames[1]), Bytes(image.PosterFrame!)];
        }

        var expected = Render(1);
        Assert.Equal(expected, Render(4));
    }

    [Fact]
    public void SmallShapesAreCompositedOnTheCallingThread()
    {
        var batches = 0;
        DrawingSession.TestBatchObserver = (_, started) =>
        {
            if (started)
            {
                Interlocked.Increment(ref batches);
            }
        };

        try
        {
            using var image = new Image<Rgba32>(2000, 2000, new ImageConfiguration { MaxDegreeOfParallelism = 8 });
            image.Draw(
                static canvas =>
                {
                    // At most 2 x 128 rows of 128 pixels from the left side of the frame to the right one: below the threshold
                    canvas.FillRectangle(White, new RectangleD(1872, 10, 128, 64));
                    canvas.FillEllipse(White, new PointD(1950, 500), 40, 40);
                    canvas.StrokeLine(WhitePen, new PointD(1990, 900), new PointD(1999, 950));
                },
                Ct);
            Assert.Equal(0, batches);

            // An opaque color on a rectangle of whole pixels is written faster than it would be handed to workers, however
            // large the rectangle
            image.Draw(static canvas => canvas.FillRectangle(White, new RectangleD(0, 0, 2000, 300)), Ct);
            Assert.Equal(0, batches);

            // The rows of other shapes come as their pieces of boundary, which the workers turn into coverages
            image.Draw(static canvas => canvas.FillEllipse(White, new PointD(1000, 1000), 900, 900), Ct);
            Assert.True(batches > 1);
            batches = 0;

            image.Draw(static canvas => canvas.FillRectangle(new SolidBrush(new Rgba32(255, 255, 255, 128)), new RectangleD(0, 0, 2000, 300)), Ct);
            Assert.True(batches > 1);
        }
        finally
        {
            DrawingSession.TestBatchObserver = null;
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.Rgb48)]
    [InlineData(PixelFormat.Gray16)]
    [InlineData(PixelFormat.La16)]
    [InlineData(PixelFormat.Bgr565)]
    [InlineData(PixelFormat.RgbaFloat)]
    public void AWholePixelRectangleOfOneColorPaintsTheRowsOfItsPolygon(PixelFormat format)
    {
        // The first row of the rectangle is composited and copied to the other rows (when the color gives every pixel the
        // same samples); the polygon, with one more corner on its left side, is swept row by row
        Rgba64[] colors = [new Rgba32(30, 120, 200), new Rgba32(30, 120, 200, 90), new Rgba32(0, 0, 0, 0), new Rgba64(1, 65534, 32768, 65535)];
        foreach (var color in colors)
        {
            foreach (var mode in new[] { CompositeMode.SourceOver, CompositeMode.Source, CompositeMode.Xor })
            {
                foreach (var (left, top, right, bottom) in new[] { (3, 2, 60, 35), (-4, -3, 70, 40), (0, 0, 66, 37), (10, 5, 26, 6), (10, 5, 20, 30) })
                {
                    var brush = new SolidBrush(color) { CompositeMode = mode };
                    var rectangle = Render(format, canvas => canvas.FillRectangle(brush, RectangleD.FromLTRB(left, top, right, bottom)));
                    var polygon = Render(format, canvas => canvas.FillPolygon(brush, [new PointD(left, top), new PointD(right, top), new PointD(right, bottom), new PointD(left, bottom), new PointD(left, (top + bottom) / 2.0)]));
                    Assert.Equal(rectangle, polygon, message: $"{format} {color} {mode} [{left}, {right}] x [{top}, {bottom}]");
                }
            }
        }

        static byte[] Render(PixelFormat format, DrawingAction action)
        {
            using var image = CreateParallelImage(format, 66, 37, new ImageConfiguration());
            image.AppendFrame();

            // A backdrop that is not uniform, with alpha
            image.Draw(static canvas => canvas.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(66, 37), [new GradientStop(0, new Rgba32(255, 10, 0, 40)), new GradientStop(1, new Rgba32(0, 250, 90, 230))])), Ct);
            image.Draw(action, Ct);
            return [.. Bytes(image.Frames[0]), .. Bytes(image.Frames[1])];
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 1)]
    [InlineData(4, (int)DrawingSession.MinPixelsForParallelPaint - 1)]
    [InlineData(1, 1 << 24)]
    public void TheNumberOfWorkersOfAShapeIsOneBelowTheThreshold(int maxDegreeOfParallelism, int pixels)
        => Assert.Equal(1, DrawingSession.GetPaintWorkerCount(maxDegreeOfParallelism, pixels));

    [Theory]
    [InlineData(2, DrawingSession.MinPixelsForParallelPaint, 2)]
    [InlineData(16, DrawingSession.MinPixelsForParallelPaint, 4)]
    [InlineData(16, 10L * DrawingSession.PixelsPerBatch, 10)]
    [InlineData(6, 1L << 30, 6)]
    public void TheNumberOfWorkersOfALargeShapeIsBoundedByTheConfiguration(int maxDegreeOfParallelism, long pixels, int expected)
        => Assert.Equal(expected, DrawingSession.GetPaintWorkerCount(maxDegreeOfParallelism, pixels));

    [Theory]
    [InlineData(1, 1L << 30, 1)]
    [InlineData(8, DrawingSession.MinPixelsForParallelBlend - 1, 1)]
    [InlineData(8, DrawingSession.MinPixelsForParallelBlend, 2)]
    [InlineData(4, 6L * DrawingSession.PixelsPerBlendWorker, 4)]
    [InlineData(24, 6L * DrawingSession.PixelsPerBlendWorker, 6)]
    public void TheNumberOfWorkersOfASmallBlendedRectangleDependsOnItsPixels(int maxDegreeOfParallelism, long pixels, int expected)
        => Assert.Equal(expected, DrawingSession.GetBlendWorkerCount(maxDegreeOfParallelism, pixels));

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Bgra32)]
    [InlineData(PixelFormat.Rgb24)]
    [InlineData(PixelFormat.Gray8)]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.RgbaFloat)]
    public void SmallBlendedRectanglesOfSeveralWorkersHaveThePixelsOfOne(PixelFormat format)
    {
        // Below the size from which the other paints are composited by several workers
        const int Width = 300;
        const int Height = 200;
        using var source = new Image<Rgba32>(Width, Height);
        source.Draw(static canvas => canvas.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(Width, Height), [new GradientStop(0, new Rgba32(255, 10, 0, 40)), new GradientStop(1, new Rgba32(0, 250, 90, 255))])), Ct);
        for (var blend = BlendMode.Normal; blend <= BlendMode.Luminosity; blend++)
        {
            var brush = new ImageBrush(source.Frames[0]) { BlendMode = blend, Opacity = 0.8 };
            var expected = Render(brush, workers: 1, out var batches);
            Assert.Equal(0, batches);
            Assert.Equal(expected, Render(brush, workers: 3, out batches));
            if (blend == BlendMode.Normal)
            {
                Assert.Equal(0, batches);
            }
            else
            {
                Assert.True(batches > 1);
            }
        }

        byte[] Render(Brush brush, int workers, out int batches)
        {
            using var image = CreateParallelImage(format, Width, Height, new ImageConfiguration { MaxDegreeOfParallelism = workers });
            image.Draw(static canvas => canvas.Fill(new LinearGradientBrush(new PointD(Width, 0), new PointD(0, Height), [new GradientStop(0, new Rgba32(20, 10, 200)), new GradientStop(1, new Rgba32(250, 220, 90))])), Ct);
            var count = 0;
            DrawingSession.TestBatchObserver = (_, started) =>
            {
                if (started)
                {
                    Interlocked.Increment(ref count);
                }
            };
            try
            {
                // Clipped too: each worker multiplies the coverages by the mask in a row of its own
                image.Draw(
                    canvas =>
                    {
                        canvas.FillRectangle(brush, new RectangleD(0, 0, Width, Height));
                        canvas.Clip(new RectangleD(20.5, 10.25, 240, 150), canvas => canvas.FillRectangle(brush, new RectangleD(10, 5, 280, 190)));
                    },
                    Ct);
            }
            finally
            {
                DrawingSession.TestBatchObserver = null;
            }

            batches = count;
            return Bytes(image.Frames[0]);
        }
    }

    [Fact]
    public void ASmallBlendedRectangleNeedsNoMemoryForWorkers()
    {
        // The workers only save time: a draw call that fits the memory limit with one thread fits it with several
        using var source = new Image<Rgba32>(300, 200, new Rgba32(200, 100, 50, 128));
        var brush = new ImageBrush(source.Frames[0]) { BlendMode = BlendMode.Multiply };
        var expected = Render(workers: 1, ImageResourceLimits.Default.MaxLiveAllocationBytes, out var peak, out _);

        Assert.Equal(expected, Render(workers: 4, peak, out var limitedPeak, out var batches));
        Assert.Equal(peak, limitedPeak);
        Assert.Equal(0, batches);

        Assert.Equal(expected, Render(workers: 4, ImageResourceLimits.Default.MaxLiveAllocationBytes, out _, out batches));
        Assert.True(batches > 1);

        byte[] Render(int workers, long limit, out long peak, out int batches)
        {
            var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers, Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } };
            using var image = new Image<Rgba32>(300, 200, new Rgba32(90, 150, 220), configuration);
            var live = image.Owner.Scope.LiveBytes;
            var count = 0;
            DrawingSession.TestBatchObserver = (_, started) =>
            {
                if (started)
                {
                    Interlocked.Increment(ref count);
                }
            };
            try
            {
                image.Draw(canvas => canvas.FillRectangle(brush, new RectangleD(0, 0, 300, 200)), Ct);
            }
            finally
            {
                DrawingSession.TestBatchObserver = null;
            }

            Assert.Equal(live, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
            peak = image.Owner.Scope.GetDiagnostics().PeakLiveBytes;
            batches = count;
            return Bytes(image.Frames[0]);
        }
    }

    [Theory]
    [InlineData(300, 200)]
    [InlineData(1000, 700)]
    public void AFailureOrACancellationOfABlendedRectangleIsTheOneOfTheCallingThread(int width, int height)
    {
        using var source = new Image<RgbaFloat>(width, height, new RgbaFloat(0.5f, 0.25f, 1, 1));
        source.Frames[0][10, height / 2] = new RgbaFloat(float.NaN, 0, 0, 1);
        source.Frames[0][20, height - 10] = new RgbaFloat(4, 0, 0, 1);
        var brush = new ImageBrush(source.Frames[0]) { BlendMode = BlendMode.Screen };
        Exception? expected = null;
        foreach (var workers in new[] { 1, 2, 4, 8 })
        {
            using var image = new Image<Rgba32>(width, height, new Rgba32(1, 2, 3), new ImageConfiguration { MaxDegreeOfParallelism = workers });
            var exception = Record.Exception(() => image.Draw(canvas => canvas.FillRectangle(brush, new RectangleD(0, 0, width, height)), Ct));
            Assert.NotNull(exception);
            expected ??= exception;
            Assert.Equal(expected.GetType(), exception.GetType());
            Assert.Equal(expected.Message, exception.Message);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);

            using var cancellation = new CancellationTokenSource();
            var valid = new SolidBrush(new Rgba32(9, 8, 7, 128)) { BlendMode = BlendMode.Screen };
            Assert.Throws<OperationCanceledException>(() => image.Draw(
                canvas =>
                {
                    cancellation.Cancel();
                    canvas.FillRectangle(valid, new RectangleD(0, 0, width, height));
                },
                cancellation.Token));
        }
    }

    [Fact]
    public void ParallelCompositingNeverExceedsTheConfiguredBound()
    {
        foreach (var workers in new[] { 2, 3, 5 })
        {
            var active = 0;
            var maxActive = 0;
            var threads = new System.Collections.Concurrent.ConcurrentDictionary<int, bool>();
            var callingThread = Environment.CurrentManagedThreadId;
            using var otherThreadStarted = new ManualResetEventSlim();
            DrawingSession.TestBatchObserver = (count, started) =>
            {
                Assert.Equal(workers, count);
                if (started)
                {
                    threads[Environment.CurrentManagedThreadId] = true;
                    if (Environment.CurrentManagedThreadId != callingThread)
                    {
                        otherThreadStarted.Set();
                    }
                    else
                    {
                        // The calling thread composites a batch only after handing one off, and nothing else can run that
                        // one while it waits here: the thread pool starts it, however long it takes on a loaded machine
                        Assert.True(otherThreadStarted.Wait(TimeSpan.FromMinutes(2)), "No batch started on another thread");
                    }

                    var now = Interlocked.Increment(ref active);
                    int seen;
                    do
                    {
                        seen = Volatile.Read(ref maxActive);
                    }
                    while (now > seen && Interlocked.CompareExchange(ref maxActive, now, seen) != seen);

                    Thread.Sleep(2); // keep the batches overlapping when they can
                }
                else
                {
                    Interlocked.Decrement(ref active);
                }
            };

            try
            {
                using var image = new Image<Rgba32>(1500, 1200, new ImageConfiguration { MaxDegreeOfParallelism = workers });
                image.Draw(static canvas => canvas.Fill(new RadialGradientBrush(new PointD(700, 600), 800, [new GradientStop(0, new Rgba32(255, 255, 0)), new GradientStop(1, new Rgba32(0, 0, 255, 100))])), Ct);
            }
            finally
            {
                DrawingSession.TestBatchObserver = null;
            }

            Assert.InRange(maxActive, 1, workers);
            Assert.HasCountGreaterThan(1, threads);
        }
    }

    [Fact]
    public void ParallelCompositingReleasesItsScratchWithTheSession()
    {
        using var image = new Image<Rgba32>(1200, 900, new ImageConfiguration { MaxDegreeOfParallelism = 4 });
        using var source = new Image<Rgba32>(300, 200, new Rgba32(1, 2, 3, 200));
        var live = image.Owner.Scope.LiveBytes;
        image.Draw(
            canvas =>
            {
                canvas.Clip(new RectangleD(5, 5, 1100, 800), canvas => canvas.Layer(0.5, canvas =>
                {
                    canvas.Fill(new ImageBrush(source.Frames[0]) { Transform = AffineTransform.CreateRotation(10), WrapMode = ImageWrapMode.Repeat, Opacity = 0.7 });
                    canvas.FillEllipse(new SweepGradientBrush(new PointD(600, 450), [new GradientStop(0, new Rgba32(255, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255, 0))]) { Opacity = 0.5 }, new PointD(600, 450), 500, 400);
                }));
                Assert.True(image.Owner.Scope.LiveBytes > live);
            },
            Ct);
        Assert.Equal(live, image.Owner.Scope.LiveBytes);
    }

    [Fact]
    public void ParallelCompositingIsCanceledLikeTheCallingThread()
    {
        using var cancellation = new CancellationTokenSource();
        using var image = new Image<Rgba32>(1000, 3000, new ImageConfiguration { MaxDegreeOfParallelism = 4 });
        var batches = 0;
        DrawingSession.TestBatchObserver = (_, started) =>
        {
            if (started && Interlocked.Increment(ref batches) == 3)
            {
                cancellation.Cancel();
            }
        };

        try
        {
            Assert.Throws<OperationCanceledException>(() => image.Draw(static canvas => canvas.Fill(new SolidBrush(new Rgba32(9, 8, 7, 128))), cancellation.Token));
        }
        finally
        {
            DrawingSession.TestBatchObserver = null;
        }

        // The rows that were composited are those of whole batches, from the top
        var pixels = new Rgba32[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(pixels);
        Assert.NotEqual(default, pixels[0]);
        Assert.Equal(default, pixels[^1]);
        image.Draw(static canvas => canvas.Fill(White), Ct);
    }

    [Fact]
    public void AFailureOfAWorkerIsTheFailureOfTheEarliestRow()
    {
        // A floating-point image with samples that a 16-bit color cannot hold fails where a row first reads one, as on the
        // calling thread: the sample of the lower row has another failure
        using var source = new Image<RgbaFloat>(64, 64, new RgbaFloat(0.5f, 0.25f, 1, 1));
        source.Frames[0][10, 30] = new RgbaFloat(float.NaN, 0, 0, 1);
        source.Frames[0][20, 50] = new RgbaFloat(4, 0, 0, 1);
        Exception? expected = null;
        foreach (var workers in new[] { 1, 2, 4, 8 })
        {
            using var image = new Image<Rgba32>(1000, 1000, new ImageConfiguration { MaxDegreeOfParallelism = workers });
            var exception = Record.Exception(() => image.Draw(canvas => canvas.DrawImage(source.Frames[0], new RectangleD(0, 0, 1000, 1000)), Ct));
            Assert.NotNull(exception);
            expected ??= exception;
            Assert.Equal(expected.GetType(), exception.GetType());
            Assert.Equal(expected.Message, exception.Message);
            image.Draw(static canvas => canvas.Fill(White), Ct);
        }
    }

    private static readonly string[] ParallelEffectNames =
    [
        "blur", "large-blur", "linear-light-blur", "clipped-blur", "blur-backdrop", "clipped-blur-backdrop", "shadow", "clipped-shadow", "sharp-shadow", "inner-shadow",
        "color-matrix", "color-matrix-backdrop", "clipped-color-matrix-backdrop", "weights-filter", "weights-filter-clamp", "boxes-filter", "boxes-filter-repeat",
        "drop-shadow-filter", "shadow-only-filter", "far-shadow-filter", "color-matrix-filter", "quantize-filter", "filter-chain", "backdrop-layer",
        "blend", "color-matrix-primitive", "component-transfer", "composite", "arithmetic-composite", "convolution", "convolution-alpha", "diffuse-lighting", "specular-lighting",
        "displacement", "drop-shadow-primitive", "flood", "blur-primitive", "image-primitive", "merge", "morphology", "offset", "tile", "turbulence", "stitched-turbulence", "subregions",
    ];

    public static TheoryData<string, PixelFormat> ParallelEffects()
    {
        var data = new TheoryData<string, PixelFormat>();
        foreach (var effect in ParallelEffectNames)
        {
            data.Add(effect, PixelFormat.Rgba32);
        }

        foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Rgba64, PixelFormat.RgbaFloat })
        {
            foreach (var effect in new[] { "blur", "blur-backdrop", "shadow", "inner-shadow", "color-matrix", "color-matrix-backdrop", "boxes-filter", "backdrop-layer" })
            {
                data.Add(effect, format);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ParallelEffects))]
    public void ParallelEffectsGiveThePixelsOfOneWorker(string effect, PixelFormat format)
    {
        // The passes are shared whatever their size, by chunks of a line: the images are small, and some have fewer lines
        // than workers
        foreach (var (width, height) in new[] { (97, 71), (131, 5), (3, 90) })
        {
            var expected = RenderParallelEffect(effect, format, width, height, workers: 1, new SlabPool(), out var sequentialPasses);
            Assert.Equal(0, sequentialPasses);
            foreach (var workers in new[] { 2, 3, 8, 16 })
            {
                // The buffers of the second image hold what the first one left in them: what is not cleared must be written
                var pool = new SlabPool();
                RenderParallelEffect(effect, format, width + 1, height + 1, workers, pool, out _);
                var pixels = RenderParallelEffect(effect, format, width, height, workers, pool, out var passes);
                Assert.True(passes > 0, $"{effect} {width}x{height} with {workers} workers was computed on the calling thread only.");
                Assert.True(expected.AsSpan().SequenceEqual(pixels), $"{effect} {width}x{height} with {workers} workers differs.");
            }
        }
    }

    [Theory]
    [InlineData("blur")]
    [InlineData("blur-backdrop")]
    [InlineData("shadow")]
    [InlineData("inner-shadow")]
    [InlineData("color-matrix-backdrop")]
    [InlineData("weights-filter")]
    [InlineData("boxes-filter")]
    [InlineData("backdrop-layer")]
    [InlineData("specular-lighting")]
    public void LargeParallelEffectsGiveThePixelsOfOneWorker(string effect)
    {
        var expected = RenderParallelEffect(effect, PixelFormat.Rgba32, 613, 509, workers: 1, new SlabPool(), out _, ignoreMinimumSize: false);
        foreach (var workers in new[] { 2, 7 })
        {
            var pixels = RenderParallelEffect(effect, PixelFormat.Rgba32, 613, 509, workers, new SlabPool(), out var passes, ignoreMinimumSize: false);
            Assert.True(passes > 0, $"{effect} with {workers} workers was computed on the calling thread only.");
            Assert.True(expected.AsSpan().SequenceEqual(pixels), $"{effect} with {workers} workers differs.");
        }
    }

    [Fact]
    public void ParallelEffectsPaintEveryFrame()
    {
        byte[][] Render(int workers)
        {
            using var image = new Image<Rgba32>(90, 60, new Rgba32(200, 220, 255), new ImageConfiguration { MaxDegreeOfParallelism = workers });
            image.AppendFrame();
            image.Frames[1].Draw(static canvas => canvas.Fill(new SolidBrush(new Rgba32(10, 200, 30))), Ct);
            EffectWorkers.TestIgnoreMinimumSize = true;
            try
            {
                foreach (var effect in new[] { "blur-backdrop", "blur", "shadow", "inner-shadow", "color-matrix-backdrop", "backdrop-layer" })
                {
                    image.Draw(canvas => DrawParallelEffect(canvas, effect, 90, 60), Ct);
                }
            }
            finally
            {
                EffectWorkers.TestIgnoreMinimumSize = false;
            }

            return [Bytes(image.Frames[0]), Bytes(image.Frames[1])];
        }

        var expected = Render(1);
        Assert.Equal(expected, Render(4));
    }

    [Theory]
    [InlineData(1, 4096, 4096, 1)]
    [InlineData(8, 512, 255, 1)]
    [InlineData(8, 0, 100, 1)]
    [InlineData(8, 512, 256, 4)]
    [InlineData(8, 1024, 768, 8)]
    [InlineData(3, 4096, 4096, 3)]
    public void TheNumberOfWorkersOfAnEffectIsBoundedByItsPixelsAndTheConfiguration(int maxDegreeOfParallelism, int width, int height, int expected)
        => Assert.Equal(expected, EffectWorkers.GetWorkerCount(width, height, maxDegreeOfParallelism));

    [Fact]
    public void SmallEffectsAreComputedOnTheCallingThread()
    {
        foreach (var effect in ParallelEffectNames)
        {
            RenderParallelEffect(effect, PixelFormat.Rgba32, 97, 71, workers: 8, new SlabPool(), out var passes, ignoreMinimumSize: false);
            Assert.Equal(0, passes, message: effect);
        }
    }

    // Not an outer shadow: it is a paint of its own, and the drawing over it is another one, which rents after it
    [Theory]
    [InlineData("blur")]
    [InlineData("clipped-blur-backdrop")]
    [InlineData("inner-shadow")]
    [InlineData("clipped-color-matrix-backdrop")]
    [InlineData("weights-filter")]
    [InlineData("boxes-filter")]
    [InlineData("morphology")]
    public void AnAllocationFailureAtAnyRentalOfAParallelEffectLeavesTheImageUnchanged(string effect)
    {
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = 4 };
        var completed = false;
        for (var failing = 0; !completed; failing++)
        {
            Assert.True(failing < 128, "Too many rentals for one effect");
            var pool = new SlabPool();
            using var image = new Image<Rgba32>(configuration, new Size(97, 71), new AllocationScope(configuration.Limits, pool), layoutOptions: null);
            image.Draw(DrawParallelEffectBackdrop, Ct);
            var pixels = DrawingTestSupport.ReadSamples(image.Frames[0]);
            var live = image.Owner.Scope.LiveBytes;
            var rentals = 0;
            pool.RentFailureInjector = _ => rentals++ == failing ? new InjectedAllocationFailureException() : null;
            EffectWorkers.TestIgnoreMinimumSize = true;
            try
            {
                image.Draw(canvas => DrawParallelEffect(canvas, effect, 97, 71), Ct);
                completed = true;
            }
            catch (InjectedAllocationFailureException)
            {
                Assert.Equal(pixels, DrawingTestSupport.ReadSamples(image.Frames[0]));
            }
            finally
            {
                EffectWorkers.TestIgnoreMinimumSize = false;
            }

            pool.RentFailureInjector = null;
            Assert.Equal(live, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }
    }

    [Fact]
    public void ParallelEffectsAreCanceledAndReleaseTheirScratch()
    {
        foreach (var effect in new[] { "blur", "blur-backdrop", "shadow", "weights-filter", "boxes-filter", "specular-lighting", "turbulence" })
        {
            using var cancellation = new CancellationTokenSource();
            using var image = new Image<Rgba32>(97, 71, new ImageConfiguration { MaxDegreeOfParallelism = 4 });
            var live = image.Owner.Scope.LiveBytes;
            EffectWorkers.TestIgnoreMinimumSize = true;
            EffectWorkers.TestPassObserver = _ => cancellation.Cancel();
            try
            {
                Assert.Throws<OperationCanceledException>(() => image.Draw(canvas => DrawParallelEffect(canvas, effect, 97, 71), cancellation.Token));
            }
            finally
            {
                EffectWorkers.TestPassObserver = null;
                EffectWorkers.TestIgnoreMinimumSize = false;
            }

            Assert.Equal(live, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
            image.Draw(static canvas => canvas.Fill(White), Ct);
        }
    }

    /// <summary>Renders an effect on an image of a pixel format, and gives its bytes and the number of passes that workers shared.</summary>
    private static byte[] RenderParallelEffect(string effect, PixelFormat format, int width, int height, int workers, SlabPool pool, out int passes, bool ignoreMinimumSize = true)
    {
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers };
        var scope = new AllocationScope(configuration.Limits, pool);
        var size = new Size(width, height);
        using Image image = format switch
        {
            PixelFormat.Rgba32 => new Image<Rgba32>(configuration, size, scope, layoutOptions: null),
            PixelFormat.Rgb24 => new Image<Rgb24>(configuration, size, scope, layoutOptions: null),
            PixelFormat.Gray8 => new Image<Gray8>(configuration, size, scope, layoutOptions: null),
            PixelFormat.Rgba64 => new Image<Rgba64>(configuration, size, scope, layoutOptions: null),
            PixelFormat.RgbaFloat => new Image<RgbaFloat>(configuration, size, scope, layoutOptions: null),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "The format is not a format of the parallel effects."),
        };
        image.Draw(DrawParallelEffectBackdrop, Ct);
        var count = 0;
        EffectWorkers.TestIgnoreMinimumSize = ignoreMinimumSize;
        EffectWorkers.TestPassObserver = passWorkers =>
        {
            Assert.InRange(passWorkers, 2, workers);
            count++;
        };

        try
        {
            image.Draw(canvas => DrawParallelEffect(canvas, effect, width, height), Ct);
        }
        finally
        {
            EffectWorkers.TestPassObserver = null;
            EffectWorkers.TestIgnoreMinimumSize = false;
        }

        passes = count;
        return Bytes(image.Frames[0]);
    }

    private static void DrawParallelEffectBackdrop(DrawingCanvas canvas)
    {
        canvas.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(canvas.Width, canvas.Height), [new GradientStop(0, new Rgba32(255, 10, 0, 90)), new GradientStop(0.5, new Rgba32(30, 200, 250)), new GradientStop(1, new Rgba32(0, 250, 90, 230))]));
        for (var x = 0; x < canvas.Width; x += 11)
        {
            canvas.FillRectangle(new SolidBrush(new Rgba32((byte)(x * 5), 40, (byte)(255 - x), 170)), new RectangleD(x, 0, 4.5, canvas.Height));
        }
    }

    private static void DrawParallelEffect(DrawingCanvas canvas, string effect, int width, int height)
    {
        var center = new PointD(width / 2.0, height / 2.0);
        var region = new VectorPathBuilder().AddEllipse(center, width * 0.42, height * 0.45).Build();
        var color = new Rgba32(20, 40, 160, 200);
        var offset = new PointD(3.4, -2.6);
        var gamma = new ComponentTransferPrimitive { Red = TransferFunction.CreateGamma(1, 0.7, 0), Green = TransferFunction.CreateTable(0.1, 0.9, 0.4), Alpha = TransferFunction.CreateLinear(0.9, 0) };
        switch (effect)
        {
            case "blur":
                canvas.Blur(2.7, DrawShape);
                break;
            case "large-blur":
                canvas.Blur(14, DrawShape);
                break;
            case "linear-light-blur":
                canvas.Compositing(CompositingSpace.LinearSrgb, inner => inner.Blur(2.7, DrawShape));
                break;
            case "clipped-blur":
                canvas.Clip(region, inner => inner.Blur(2.7, DrawShape));
                break;
            case "blur-backdrop":
                canvas.BlurBackdrop(3.1);
                break;
            case "clipped-blur-backdrop":
                canvas.Clip(region, static inner => inner.BlurBackdrop(3.1));
                break;
            case "shadow":
                canvas.Shadow(color, offset, 2.2, DrawShape);
                break;
            case "clipped-shadow":
                canvas.Clip(region, inner => inner.Shadow(color, offset, 2.2, DrawShape));
                break;
            case "sharp-shadow":
                canvas.Shadow(color, offset, 0.4, DrawShape);
                break;
            case "inner-shadow":
                canvas.InnerShadow(color, offset, 2.2, DrawShape);
                break;
            case "color-matrix":
                canvas.Filter(ColorMatrix.CreateHueRotation(70), DrawShape);
                break;
            case "color-matrix-backdrop":
                canvas.FilterBackdrop(ColorMatrix.CreateSepia(0.8));
                break;
            case "clipped-color-matrix-backdrop":
                canvas.Clip(region, static inner => inner.FilterBackdrop(ColorMatrix.CreateSepia(0.8)));
                break;
            case "weights-filter":
                canvas.Filter(new BlurFilter(1.3, 0.8), DrawShape);
                break;
            case "weights-filter-clamp":
                canvas.Filter(new BlurFilter(1.3) { EdgeMode = FilterEdgeMode.Duplicate }, DrawShape);
                break;
            case "boxes-filter":
                canvas.Filter(new BlurFilter(5.2, 3.7), DrawShape);
                break;
            case "boxes-filter-repeat":
                canvas.Filter(new BlurFilter(5.2) { EdgeMode = FilterEdgeMode.Wrap }, DrawShape);
                break;
            case "drop-shadow-filter":
                canvas.Filter(new DropShadowFilter(color, offset, 2.4), DrawShape);
                break;
            case "shadow-only-filter":
                canvas.Filter(new DropShadowFilter(color, offset, 1.1) { ShadowOnly = true }, DrawShape);
                break;
            case "far-shadow-filter":
                canvas.Filter(new DropShadowFilter(color, new PointD(3000.5, 1.25), 2.4), inner =>
                {
                    DrawShape(inner);
                    inner.FillRectangle(new SolidBrush(new Rgba32(250, 90, 10)), new RectangleD(-3000, 0, width * 0.8, height * 0.9));
                });
                break;
            case "color-matrix-filter":
                canvas.Filter(new ColorMatrixFilter(ColorMatrix.CreateSaturation(0.2)), DrawShape);
                break;
            case "quantize-filter":
                canvas.Filter(new QuantizeFilter(7), DrawShape);
                break;
            case "filter-chain":
                canvas.Filter(new FilterChain(new BlurFilter(2.5), new ColorMatrixFilter(ColorMatrix.CreateHueRotation(120)), new DropShadowFilter(color, offset, 1)), DrawShape);
                break;
            case "backdrop-layer":
                canvas.BackdropLayer(new BlurFilter(3.3), new RectangleD(1, 1, width - 2, height - 2), 0.8, DrawShape);
                break;
            case "blend":
                Graph(canvas, gamma, new BlendPrimitive(BlendMode.SoftLight, FilterInput.SourceGraphic));
                break;
            case "color-matrix-primitive":
                Graph(canvas, new ColorMatrixPrimitive(ColorMatrix.CreateHueRotation(40)));
                break;
            case "component-transfer":
                Graph(canvas, gamma);
                break;
            case "composite":
                Graph(canvas, new OffsetPrimitive(offset), new CompositePrimitive(FilterCompositeOperator.Xor, FilterInput.SourceGraphic));
                break;
            case "arithmetic-composite":
                Graph(canvas, new OffsetPrimitive(offset), new CompositePrimitive(FilterCompositeOperator.Arithmetic, FilterInput.SourceGraphic) { K1 = 0.4, K2 = 0.5, K3 = 0.3, K4 = 0.05 });
                break;
            case "convolution":
                Graph(canvas, new ConvolveMatrixPrimitive(3, 2, [0.2, -1, 0.4, 0.3, 2, -0.6]) { Bias = 0.1 });
                break;
            case "convolution-alpha":
                Graph(canvas, new ConvolveMatrixPrimitive(2, 3, [0.2, -1, 0.4, 0.3, 2, -0.6]) { PreserveAlpha = true, EdgeMode = FilterEdgeMode.Wrap });
                break;
            case "diffuse-lighting":
                Graph(canvas, new DiffuseLightingPrimitive(new DistantLight(40, 50), new Rgba32(255, 240, 200)) { Input = FilterInput.SourceAlpha, SurfaceScale = 6 });
                break;
            case "specular-lighting":
                Graph(canvas, new GaussianBlurPrimitive(2) { Input = FilterInput.SourceAlpha }, new SpecularLightingPrimitive(new PointLight(width * 0.3, 4, 30), new Rgba32(255, 240, 200)) { SurfaceScale = 6, SpecularExponent = 9 });
                break;
            case "displacement":
                Graph(canvas, new DisplacementMapPrimitive(17, FilterInput.SourceGraphic) { XChannel = FilterChannel.Red, YChannel = FilterChannel.Blue });
                break;
            case "drop-shadow-primitive":
                Graph(canvas, new DropShadowPrimitive(color, offset, 2.6, 1.2));
                break;
            case "flood":
                Graph(canvas, new FloodPrimitive(color));
                break;
            case "blur-primitive":
                Graph(canvas, new GaussianBlurPrimitive(2.6, 1.2) { EdgeMode = FilterEdgeMode.Mirror });
                break;
            case "image-primitive":
                Graph(canvas, new ImagePrimitive(DrawShape), new OffsetPrimitive(offset));
                break;
            case "merge":
                Graph(canvas, new OffsetPrimitive(offset), new MergePrimitive(FilterInput.SourceAlpha, FilterInput.Previous, FilterInput.SourceGraphic));
                break;
            case "morphology":
                Graph(canvas, new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 2, 3), new MorphologyPrimitive(FilterMorphologyOperator.Erode, 4, 1));
                break;
            case "offset":
                Graph(canvas, new OffsetPrimitive(offset));
                break;
            case "tile":
                Graph(canvas, new OffsetPrimitive(default) { Subregion = new RectangleD(width * 0.3, height * 0.3, 14, 9) }, new TilePrimitive());
                break;
            case "turbulence":
                Graph(canvas, new TurbulencePrimitive(FilterTurbulenceType.Turbulence, 0.05, 0.08, 3, 11));
                break;
            case "stitched-turbulence":
                Graph(canvas, new TurbulencePrimitive(FilterTurbulenceType.FractalNoise, 0.05, 0.08, 2, 3) { StitchTiles = true });
                break;
            case "subregions":
                // Results that cover a part of the surfaces, or nothing: the other pixels are transparent
                Graph(
                    canvas,
                    new FloodPrimitive(color) { Subregion = new RectangleD(width * 0.2, height * 0.1, width * 0.5, height * 0.6) },
                    new GaussianBlurPrimitive(3) { Subregion = new RectangleD(width * 0.1, 0, width * 0.7, height * 0.5) },
                    new DisplacementMapPrimitive(9, FilterInput.SourceGraphic) { Input = FilterInput.SourceGraphic, Subregion = new RectangleD(width * 0.4, height * 0.2, width, height) },
                    new FloodPrimitive(color) { Subregion = new RectangleD(-50, -50, 10, 10) },
                    new MergePrimitive(FilterInput.FromResult(3), FilterInput.FromResult(1), FilterInput.FromResult(2)) { Subregion = new RectangleD(0, 0, width * 0.9, height * 0.8) });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(effect), effect, "Unknown effect.");
        }

        void Graph(DrawingCanvas canvas, params FilterPrimitive[] primitives) => canvas.Filter(new FilterGraph(primitives), DrawShape);

        void DrawShape(DrawingCanvas inner)
        {
            inner.FillEllipse(new LinearGradientBrush(new PointD(0, 0), new PointD(width, height), [new GradientStop(0, new Rgba32(250, 200, 0)), new GradientStop(1, new Rgba32(120, 0, 200, 120))]), center, width * 0.46, height * 0.44);
            inner.FillRectangle(new SolidBrush(new Rgba32(0, 90, 40, 180)), new RectangleD(-2, height * 0.4, width * 0.7, 6.5));
        }
    }

    /// <summary>Renders a scene on an image of a pixel format, and gives its bytes and the number of batches that workers composited.</summary>
    private static byte[] RenderParallelScene(string scene, PixelFormat format, int width, int height, int workers, out int batches)
    {
        var configuration = new ImageConfiguration { MaxDegreeOfParallelism = workers };
        using var image = CreateParallelImage(format, width, height, configuration);
        using var source = new Image<Rgba32>(97, 61);
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                source.Frames[0][x, y] = new Rgba32((byte)(x * 13), (byte)(y * 7), (byte)((x * y) + 31), (byte)(255 - (x + y)));
            }
        }

        // A backdrop that is not uniform, drawn on the calling thread
        image.Draw(
            canvas =>
            {
                for (var i = 0; i < 12; i++)
                {
                    canvas.FillRectangle(new SolidBrush(new Rgba32((byte)(i * 20), (byte)(255 - (i * 15)), (byte)(i * 7), (byte)(100 + (i * 10)))), new RectangleD(i * width / 12.0, 0, 9, height));
                }
            },
            Ct);

        var count = 0;
        DrawingSession.TestBatchObserver = (_, started) =>
        {
            if (started)
            {
                Interlocked.Increment(ref count);
            }
        };

        try
        {
            image.Draw(canvas => DrawParallelScene(canvas, scene, width, height, source.Frames[0]), Ct);
        }
        finally
        {
            DrawingSession.TestBatchObserver = null;
        }

        batches = count;
        return Bytes(image.Frames[0]);
    }

    private static void DrawParallelScene(DrawingCanvas canvas, string scene, int width, int height, ImageFrame source)
    {
        var center = new PointD(width / 2.0, height / 2.0);
        var translucent = new SolidBrush(new Rgba32(200, 40, 90, 140));
        GradientStop[] stops = [new GradientStop(0, new Rgba32(255, 0, 0, 255)), new GradientStop(0.4, new Rgba32(20, 230, 40, 120)), new GradientStop(1, new Rgba32(0, 0, 255, 200))];
        var star = new PointD[11];
        for (var i = 0; i < star.Length; i++)
        {
            var angle = i * 4 * Math.PI / 11;
            star[i] = new PointD(center.X + (Math.Cos(angle) * width * 0.48), center.Y + (Math.Sin(angle) * height * 0.48));
        }

        var curve = new VectorPathBuilder().MoveTo(3.3, 7.1).CubicBezierTo(width * 1.2, -height * 0.3, -width * 0.2, height * 1.3, width - 2.7, height - 4.1).QuadraticBezierTo(width * 0.1, height * 0.9, 3.3, height * 0.6).Close().Build();
        switch (scene)
        {
            case "solid":
                canvas.FillRectangle(new SolidBrush(new Rgba32(30, 60, 90)), new RectangleD(0.25, 0.75, width - 0.5, height - 1.5));
                break;
            case "whole-pixel-rectangle":
                // Not swept: every row is the same run of full coverage (CoverageRasterizer.TryGetWholePixelRectangle)
                canvas.FillRectangle(new SolidBrush(new Rgba32(30, 60, 90)), new RectangleD(-3, 2, width - 1, height - 5));
                break;
            case "translucent":
                canvas.FillEllipse(translucent, center, width * 0.47, height * 0.46);
                break;
            case "aliased":
                canvas.Antialiasing(false, canvas => canvas.FillPolygon(translucent, star, FillRule.EvenOdd));
                break;
            case "evenodd-star":
                canvas.FillPolygon(translucent, star, FillRule.EvenOdd);
                break;
            case "curves":
                canvas.Fill(translucent, curve);
                break;
            case "wide-stroke":
                canvas.Stroke(new Pen(translucent, 37.5) { LineJoin = LineJoin.Round }, curve);
                break;
            case "dashed-stroke":
                canvas.StrokeEllipse(new Pen(translucent, 21) { DashPattern = [30, 7.5], LineCap = LineCap.Round }, center, width * 0.4, height * 0.4);
                break;
            case "clipped":
                canvas.Clip(curve, canvas => canvas.FillPolygon(new LinearGradientBrush(new PointD(0, 0), new PointD(width, height * 0.3), stops), star), FillRule.EvenOdd);
                break;
            case "rectangle-clip":
                canvas.Clip(new RectangleD(10.5, 20.25, width - 31, height - 40.5), canvas => canvas.FillEllipse(translucent, center, width * 0.6, height * 0.6));
                break;
            case "opacity-layer":
                canvas.Layer(0.6, canvas =>
                {
                    canvas.FillEllipse(translucent, center, width * 0.45, height * 0.45);
                    canvas.FillRectangle(new SolidBrush(new Rgba32(0, 200, 100, 200)), new RectangleD(0, height * 0.3, width, height * 0.4));
                });
                break;
            case "bounded-layer":
                canvas.Layer(new RectangleD(20, 30, width - 60, height - 50), 0.8, canvas => canvas.Fill(new RadialGradientBrush(center, width * 0.5, stops)), CompositeMode.SourceAtop, BlendMode.Screen);
                break;
            case "source-mode":
                canvas.FillEllipse(new LinearGradientBrush(new PointD(0, 0), new PointD(width, height), stops) { CompositeMode = CompositeMode.Source }, center, width * 0.45, height * 0.4);
                break;
            case "solid-source-mode":
                canvas.FillEllipse(new SolidBrush(new Rgba32(10, 250, 10, 60)) { CompositeMode = CompositeMode.Source }, center, width * 0.45, height * 0.4);
                break;
            case "xor-mode":
                canvas.FillPolygon(new LinearGradientBrush(new PointD(0, height), new PointD(width, 0), stops) { CompositeMode = CompositeMode.Xor }, star);
                break;
            case "multiply-blend":
                canvas.Fill(new SolidBrush(new Rgba32(250, 120, 60, 200)) { BlendMode = BlendMode.Multiply }, curve);
                break;
            case "horizontal-gradient":
                canvas.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(width, 0), stops));
                break;
            case "vertical-gradient":
                canvas.FillEllipse(new LinearGradientBrush(new PointD(0, 0), new PointD(0, height), stops), center, width * 0.5, height * 0.5);
                break;
            case "rotated-gradient":
                canvas.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(width * 0.2, height * 0.1), stops) { SpreadMode = GradientSpreadMode.Reflect, Transform = AffineTransform.CreateRotation(31) });
                break;
            case "radial-gradient":
                canvas.Fill(new RadialGradientBrush(center, Math.Min(width, height) * 0.4, stops) { SpreadMode = GradientSpreadMode.Repeat });
                break;
            case "sweep-gradient":
                canvas.Fill(new SweepGradientBrush(center, stops));
                break;
            case "path-gradient":
                var colors = new Rgba64[star.Length];
                for (var i = 0; i < colors.Length; i++)
                {
                    colors[i] = new Rgba32((byte)(i * 23), (byte)(250 - (i * 20)), (byte)(i * 11), (byte)(120 + (i * 12)));
                }

                canvas.Fill(new PathGradientBrush(star, colors, new Rgba32(255, 255, 255, 60)));
                break;
            case "dithered-gradient":
                canvas.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(width, height), [new GradientStop(0, new Rgba32(10, 20, 30)), new GradientStop(1, new Rgba32(14, 26, 33))]) { Dither = true });
                break;
            case "brush-opacity":
                canvas.FillEllipse(new RadialGradientBrush(center, width * 0.3, stops) { Opacity = 0.35 }, center, width * 0.48, height * 0.48);
                break;
            case "image":
                canvas.DrawImage(source, new RectangleD(0, 0, width, height), 0.8);
                break;
            case "scaled-image":
                canvas.DrawImage(source, AffineTransform.CreateScale(width / 80.0, height / 55.0) * AffineTransform.CreateRotation(13, center));
                break;
            case "reduced-image":
                canvas.DrawImage(source, new RectangleD(width * 0.1, height * 0.1, 40.5, 30.25));
                canvas.Fill(new ImageBrush(source) { Transform = AffineTransform.CreateScale(0.37, 0.41), WrapMode = ImageWrapMode.Reflect });
                break;
            case "bicubic-image":
                canvas.DrawImage(source, new RectangleD(-3.5, 2.25, width + 7, height - 4), ImageSampling.Bicubic, 0.9);
                break;
            case "image-brush":
                canvas.Fill(new ImageBrush(source) { Transform = AffineTransform.CreateRotation(-21) * AffineTransform.CreateScale(2.5, 1.5), WrapMode = ImageWrapMode.Repeat, Opacity = 0.75 }, curve);
                break;
            case "pattern":
                canvas.Fill(new PatternBrush(new RectangleD(0, 0, 23.5, 17.25), static tile =>
                {
                    tile.FillEllipse(new SolidBrush(new Rgba32(250, 200, 0, 180)), new PointD(10, 8), 9, 6);
                    tile.StrokeLine(new Pen(new SolidBrush(new Rgba32(0, 0, 0)), 2), new PointD(0, 0), new PointD(23.5, 17.25));
                }));
                break;
            case "projected-image":
                canvas.DrawImage(source, new PointD(10, 20), new PointD(width - 5, 0), new PointD(width * 0.8, height - 10), new PointD(30, height * 0.9), ImageSampling.Bilinear, 0.95);
                break;
            case "linear-light":
                canvas.Compositing(CompositingSpace.LinearSrgb, canvas =>
                {
                    canvas.FillEllipse(translucent, center, width * 0.45, height * 0.45);
                    canvas.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(width, height), stops) { Opacity = 0.5 });
                });
                break;
            case "many-edges":
                // A comb whose rows cross more edges than CoverageRasterizer.MaxPiecesPerRow: the sweep accumulates them
                var comb = new PointD[(2 * 700) + 2];
                for (var i = 0; i <= 2 * 700; i++)
                {
                    comb[i] = new PointD(1.3 + (i * (width - 3.0) / (2 * 700)), i % 2 == 0 ? 2.25 : height - 3.5);
                }

                comb[^1] = new PointD(width * 0.5, -10);
                canvas.FillPolygon(translucent, comb, FillRule.EvenOdd);
                break;
            case "clear":
                canvas.Clip(curve, canvas => canvas.Clear(new Rgba64(1000, 30000, 65535, 20000)));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scene), scene, "Unknown scene.");
        }
    }

    private static Image CreateParallelImage(PixelFormat format, int width, int height, ImageConfiguration configuration) => format switch
    {
        PixelFormat.Rgba32 => new Image<Rgba32>(width, height, configuration),
        PixelFormat.Bgra32 => new Image<Bgra32>(width, height, configuration),
        PixelFormat.Rgb24 => new Image<Rgb24>(width, height, configuration),
        PixelFormat.Gray8 => new Image<Gray8>(width, height, configuration),
        PixelFormat.Rgba64 => new Image<Rgba64>(width, height, configuration),
        PixelFormat.La16 => new Image<La16>(width, height, configuration),
        PixelFormat.Bgr565 => new Image<Bgr565>(width, height, configuration),
        PixelFormat.RgbaFloat => new Image<RgbaFloat>(width, height, configuration),
        PixelFormat.Rgb48 => new Image<Rgb48>(width, height, configuration),
        PixelFormat.Gray16 => new Image<Gray16>(width, height, configuration),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "The format is not a format of the parallel scenes."),
    };

    private static byte[] Bytes(ImageFrame frame)
    {
        var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
        frame.CopyPixelBytesTo(bytes);
        return bytes;
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Metadata
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheExifThumbnailIsRemovedByTheFirstShapeThatChangesPixels()
    {
        using var image = NewAnimation();
        var exif = image.Metadata.ExifProfile;
        Assert.True(ExifTiff.HasThumbnail(exif!.Data.Span));

        // No shape, a shape outside the canvas, a transparent paint, an empty path: nothing changes
        image.Draw(_ => { }, Ct);
        image.Draw(
            canvas =>
            {
                canvas.FillRectangle(White, new Rectangle(10, 10, 5, 5));
                canvas.Fill(new SolidBrush(new Rgba32(1, 2, 3, 0)));
                canvas.Fill(White, new VectorPathBuilder().Build());
                canvas.Stroke(WhitePen, new VectorPathBuilder().Build());
            },
            Ct);
        Assert.Same(exif, image.Metadata.ExifProfile);

        image.Frames[1].Draw(canvas => canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1)), Ct);
        Assert.NotSame(exif, image.Metadata.ExifProfile);
        Assert.False(ExifTiff.HasThumbnail(image.Metadata.ExifProfile!.Data.Span));
    }

    [Fact]
    public void HotspotsAndOtherMetadataAreKept()
    {
        using var image = new Image<Rgba32>(4, 4);
        image.Frames[0].Metadata.Hotspot = new Point(2, 1);
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Draw(canvas => canvas.Fill(White), Ct);
        Assert.Equal(new Point(2, 1), image.Frames[0].Metadata.Hotspot);
        Assert.Equal(ExifOrientation.RightTop, image.Metadata.Orientation);
        Assert.Equal(new Size(4, 4), image.Size);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Clipping
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AClipOfWholePixelsKeepsTheDrawingsInsideIt()
    {
        using var image = new Image<Gray8>(4, 4, new Gray8(0));
        image.Draw(
            canvas =>
            {
                canvas.Clip(new Rectangle(1, 1, 2, 2), inner =>
                {
                    inner.Fill(White);
                    inner.StrokeLine(new Pen(White, 2), new PointD(0, 0), new PointD(4, 0));
                    inner.FillCircle(White, new PointD(3.5, 3.5), 0.5);
                });

                // The clip is over when the callback returns
                canvas.FillRectangle(White, new Rectangle(3, 3, 1, 1));
            },
            Ct);
        Assert.Equal([0, 0, 0, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 0, 0, 255], DrawingTestSupport.ReadSamples(image.Frames[0]));

        // Beyond the canvas, and empty
        using var other = new Image<Gray8>(2, 2, new Gray8(0));
        other.Draw(
            canvas =>
            {
                canvas.Clip(new Rectangle(-5, 1, 6, 100), inner => inner.Fill(White));
                canvas.Clip(new Rectangle(1, 0, 0, 2), inner => inner.Fill(White));
                canvas.Clip(new Rectangle(5, 5, 2, 2), inner => inner.Fill(White));
            },
            Ct);
        Assert.Equal([0, 0, 255, 0], DrawingTestSupport.ReadSamples(other.Frames[0]));
    }

    [Fact]
    public void AClipMultipliesTheCoverageOfWhatIsDrawn()
    {
        // A rectangle that is not on whole pixels has an antialiased edge, like a shape: from x = 0.5 to x = 2.5
        using (var image = new Image<Gray8>(3, 1, new Gray8(0)))
        {
            image.Draw(canvas => canvas.Clip(new RectangleD(0.5, 0, 2, 1), inner => inner.Fill(White)), Ct);
            Assert.Equal([128, 255, 128], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // The left half of a pixel as a clip, the top half as a shape: a quarter, 63.75 -> 64
        Assert.Equal(64, PaintClipped(new RectangleD(0, 0, 0.5, 1), new RectangleD(0, 0, 1, 0.5)));

        // The coverages are multiplied, whatever the shapes have in common: the left half in the left half is a quarter too
        Assert.Equal(64, PaintClipped(new RectangleD(0, 0, 0.5, 1), new RectangleD(0, 0, 0.5, 1)));
        Assert.Equal(64, PaintClipped(new RectangleD(0, 0, 0.5, 1), new RectangleD(0.5, 0, 0.5, 1)));

        // A shape that covers the pixel has the coverage of the clip, and a clip that covers it changes nothing
        Assert.Equal(128, PaintClipped(new RectangleD(0, 0, 0.5, 1), new RectangleD(0, 0, 1, 1)));
        Assert.Equal(128, PaintClipped(new RectangleD(-3, -3, 8, 8.5), new RectangleD(0, 0, 0.5, 1)));
        Assert.Equal(128, PaintClipped(new RectangleD(-3.5, -3.5, 8, 8), new RectangleD(0, 0, 0.5, 1)));

        // Three quarters of three quarters: 0.5625 -> 143.4 -> 143
        Assert.Equal(143, PaintClipped(new RectangleD(0, 0, 0.75, 1), new RectangleD(0, 0, 1, 0.75)));

        static int PaintClipped(RectangleD clip, RectangleD shape)
        {
            using var image = new Image<Gray8>(1, 1, new Gray8(0));
            image.Draw(canvas => canvas.Clip(clip, inner => inner.FillRectangle(White, shape)), Ct);
            return image.Frames[0][0, 0].Value;
        }
    }

    [Fact]
    public void FillingInsideTheClipOfAPathIsFillingThePath()
    {
        var circle = new VectorPathBuilder().AddCircle(new PointD(4.25, 3.5), 3.1).Build();
        var rings = new VectorPathBuilder().AddRectangle(new RectangleD(0.5, 0.5, 7, 7)).AddRectangle(new RectangleD(2.25, 2.25, 3.5, 3.5)).AddCircle(new PointD(4, 4), 1.2).Build();
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(8, 8), [new GradientStop(0, new Rgba32(255, 0, 0, 40)), new GradientStop(1, new Rgba32(0, 0, 255))]);
        var translucent = new SolidBrush(new Rgba32(10, 200, 30, 120));
        foreach (var brush in new Brush[] { White, translucent, gradient })
        {
            foreach (var (path, fillRule) in new[] { (circle, FillRule.NonZero), (rings, FillRule.NonZero), (rings, FillRule.EvenOdd) })
            {
                var expected = Paint(canvas => canvas.Fill(brush, path, fillRule));
                Assert.Equal(expected, Paint(canvas => canvas.Clip(path, inner => inner.Fill(brush), fillRule)));

                // With a state, and from the whole canvas as a rectangle
                Assert.Equal(expected, Paint(canvas => canvas.Clip(path, brush, static (inner, brush) => inner.FillRectangle(brush, new Rectangle(0, 0, 8, 8)), fillRule)));
            }
        }

        static int[] Paint(DrawingAction action)
        {
            using var image = DrawingTestSupport.CreateRandom(PixelFormat.Rgba32, 8, 8, new Random(11).Next);
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void AClipInsideAnotherOneKeepsWhatBothLetThrough()
    {
        var circle = new VectorPathBuilder().AddCircle(new PointD(4.25, 3.5), 3.1).Build();
        using var whole = new Image<Gray8>(8, 8, new Gray8(0));
        whole.Draw(canvas => canvas.Fill(White, circle), Ct);
        var filled = DrawingTestSupport.ReadSamples(whole.Frames[0]);

        // A rectangle of whole pixels inside the clip of a path, and the other way around: the right half of the circle
        var expected = filled.Select((value, index) => index % 8 >= 4 ? value : 0).ToArray();
        using (var image = new Image<Gray8>(8, 8, new Gray8(0)))
        {
            image.Draw(canvas => canvas.Clip(circle, inner => inner.Clip(new Rectangle(4, 0, 4, 8), innermost => innermost.Fill(White))), Ct);
            Assert.Equal(expected, DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        using (var image = new Image<Gray8>(8, 8, new Gray8(0)))
        {
            image.Draw(canvas => canvas.Clip(new Rectangle(4, 0, 4, 8), inner => inner.Clip(circle, innermost => innermost.Fill(White))), Ct);
            Assert.Equal(expected, DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // Two rectangles of whole pixels: their intersection
        using (var image = new Image<Gray8>(4, 4, new Gray8(0)))
        {
            image.Draw(
                canvas => canvas.Clip(new Rectangle(0, 0, 2, 2), inner =>
                {
                    inner.Clip(new Rectangle(1, 1, 3, 3), innermost => innermost.Fill(White));

                    // The inner clip is over: the outer one applies again
                    inner.FillRectangle(new SolidBrush(new Rgba32(100, 100, 100)), new Rectangle(0, 0, 4, 1));
                }),
                Ct);
            Assert.Equal([100, 100, 0, 0, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // Two halves of a pixel: a quarter (63.75 -> 64); three halves in each other: an eighth (31.875 -> 32)
        using (var image = new Image<Gray8>(1, 1, new Gray8(0)))
        {
            image.Draw(canvas => canvas.Clip(new RectangleD(0, 0, 0.5, 1), inner => inner.Clip(new RectangleD(0, 0, 1, 0.5), innermost => innermost.Fill(White))), Ct);
            Assert.Equal(new Gray8(64), image.Frames[0][0, 0]);
        }

        using (var image = new Image<Gray8>(1, 1, new Gray8(0)))
        {
            var half = new VectorPathBuilder().AddRectangle(new RectangleD(0, 0, 0.5, 1)).Build();
            image.Draw(canvas => canvas.Clip(half, inner => inner.Clip(new RectangleD(0, 0, 1, 0.5), innermost => innermost.Clip(half, last => last.Fill(White)))), Ct);
            Assert.Equal(new Gray8(32), image.Frames[0][0, 0]);
        }
    }

    [Fact]
    public void AClipAppliesToEveryDrawingAndToEveryFrame()
    {
        using var image = NewAnimation();
        var before = CopyAll(image);
        var triangle = new VectorPathBuilder().AddPolygon([new PointD(0, 0), new PointD(4, 0), new PointD(0, 3)]).Build();
        image.Draw(
            canvas => canvas.Clip(new Rectangle(1, 0, 2, 2), inner =>
            {
                inner.Clear(new Rgba32(1, 2, 3, 4));
                inner.Stroke(new Pen(White, 1), triangle);
                inner.StrokeRectangle(new Pen(new Rgba32(9, 9, 9), 3) { DashPattern = [1, 1] }, new Rectangle(-2, -2, 10, 10));
            }),
            Ct);
        var after = CopyAll(image);
        for (var frame = 0; frame < 3; frame++)
        {
            for (var pixel = 0; pixel < 12; pixel++)
            {
                var inside = pixel % 4 is 1 or 2 && pixel / 4 < 2;
                var changed = !before[frame].AsSpan(pixel * 4, 4).SequenceEqual(after[frame].AsSpan(pixel * 4, 4));
                Assert.Equal(inside, changed, $"frame {frame}, pixel {pixel}");
            }

            // The same pixels on every frame
            Assert.Equal(after[0].AsSpan(4, 8).ToArray(), after[frame].AsSpan(4, 8).ToArray());
        }
    }

    [Fact]
    public void AClipEndsWhenItsCallbackThrows()
    {
        using var image = new Image<Gray8>(2, 2, new Gray8(0));
        image.Draw(
            canvas =>
            {
                try
                {
                    canvas.Clip(new Rectangle(0, 0, 1, 1), _ => throw new FormatException("stop"));
                }
                catch (FormatException)
                {
                }

                try
                {
                    canvas.Clip(new VectorPathBuilder().AddCircle(default, 1).Build(), 5, static (_, _) => throw new FormatException("stop"));
                }
                catch (FormatException)
                {
                }

                canvas.Fill(White);
            },
            Ct);
        Assert.Equal([255, 255, 255, 255], DrawingTestSupport.ReadSamples(image.Frames[0]));
    }

    [Fact]
    public void AClipThatLetsNothingThroughDrawsNothing()
    {
        using var image = new Image<Gray8>(4, 4, new Gray8(0));
        var ran = 0;
        image.Draw(
            canvas =>
            {
                canvas.Clip(new VectorPathBuilder().Build(), inner => Fill(inner));
                canvas.Clip(new VectorPathBuilder().AddCircle(new PointD(50, 50), 3).Build(), inner => Fill(inner));
                canvas.Clip(new VectorPathBuilder().MoveTo(1, 1).LineTo(3, 3).Build(), inner => Fill(inner));
                canvas.Clip(new RectangleD(1.5, 1.5, 0, 2), inner => Fill(inner));
                canvas.Clip(new RectangleD(-9.5, -9.5, 2, 2), inner => Fill(inner));
            },
            Ct);
        Assert.Equal(5, ran);
        Assert.Equal(new int[16], DrawingTestSupport.ReadSamples(image.Frames[0]));

        void Fill(DrawingCanvas canvas)
        {
            ran++;
            canvas.Fill(White);
            canvas.Clear(Colors.White);
            canvas.Clip(new Rectangle(0, 0, 4, 4), inner => inner.Fill(White));
        }
    }

    [Fact]
    public void AClipValidatesItsArgumentsAndIsChargedToTheImage()
    {
        using (var image = new Image<Gray8>(4, 4, new Gray8(0)))
        {
            image.Draw(
                canvas =>
                {
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Clip((VectorPath)null!, static _ => { }));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Clip(new VectorPathBuilder().Build(), null!));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Clip(new VectorPathBuilder().Build(), 1, null!));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Clip(new Rectangle(0, 0, 1, 1), null!));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Clip(new Rectangle(0, 0, 1, 1), 1, null!));
                    AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Clip(new VectorPathBuilder().Build(), static _ => Assert.Fail("The callback ran."), (FillRule)2));
                    AssertThrows<ArgumentException>(canvas, static canvas => canvas.Clip(new RectangleD(double.NaN, 0, 1, 1), static _ => Assert.Fail("The callback ran.")));
                    AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Clip(new RectangleD(16777216, 0, 1, 1), static _ => Assert.Fail("The callback ran.")));

                    // A rejected clip leaves the canvas without clip
                    canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1));
                },
                Ct);
            Assert.Equal(new Gray8(255), image.Frames[0][0, 0]);
        }

        // Room for the pixels and for the scratch of the frame size, not for the edges and the mask of a clip: the
        // callback is not run, and the canvas can still be drawn on once there is room
        using var probe = new Image<Gray8>(64, 64, new Gray8(0), ImageConfiguration.Default);
        long session = 0;
        probe.Draw(_ => session = probe.Owner.Scope.LiveBytes, Ct);
        var large = new VectorPathBuilder().AddCircle(new PointD(32, 32), 30).Build();
        var small = new VectorPathBuilder().AddCircle(new PointD(32, 32), 5).Build();
        long before;
        using (var image = new Image<Gray8>(64, 64, new Gray8(0), new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = session } }))
        {
            before = image.Owner.Scope.LiveBytes;
            var thrown = false;
            image.Draw(
                canvas =>
                {
                    try
                    {
                        canvas.Clip(large, static _ => Assert.Fail("The callback ran."));
                    }
                    catch (ImageResourceLimitException)
                    {
                        thrown = true;
                    }
                },
                Ct);
            Assert.True(thrown);
            Assert.Equal(new int[64 * 64], DrawingTestSupport.ReadSamples(image.Frames[0]));
            Assert.Equal(before, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }

        // The mask is released with the session
        using (var image = new Image<Gray8>(64, 64, new Gray8(0), ImageConfiguration.Default))
        {
            before = image.Owner.Scope.LiveBytes;
            image.Draw(canvas => canvas.Clip(large, inner => inner.Clip(small, innermost => innermost.Fill(White))), Ct);
            Assert.Equal(before, image.Owner.Scope.LiveBytes);
            Assert.Equal(new Gray8(255), image.Frames[0][32, 32]);
            Assert.Equal(new Gray8(0), image.Frames[0][40, 32]);
            Assert.Equal(new Gray8(0), image.Frames[0][2, 2]);
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Layers
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ALayerFadesADrawingAsAWhole()
    {
        // Two white rectangles that overlap on two pixels, each at 128/255 of its opacity: where they overlap, the
        // second one is over the first, (255 * 128 + 128 * 127) / 255 = 191.75 -> 192
        var translucent = new SolidBrush(new Rgba32(255, 255, 255, 128));
        using var direct = new Image<Gray8>(4, 1, new Gray8(0));
        direct.Draw(
            canvas =>
            {
                canvas.FillRectangle(translucent, new Rectangle(0, 0, 3, 1));
                canvas.FillRectangle(translucent, new Rectangle(1, 0, 3, 1));
            },
            Ct);
        Assert.Equal([128, 192, 192, 128], DrawingTestSupport.ReadSamples(direct.Frames[0]));

        // In a layer, the rectangles are drawn as they are, then the whole is faded: 255 / 2 = 127.5 -> 128 everywhere
        using var layered = new Image<Gray8>(4, 1, new Gray8(0));
        layered.Draw(
            canvas => canvas.Layer(0.5, layer =>
            {
                layer.FillRectangle(White, new Rectangle(0, 0, 3, 1));
                layer.FillRectangle(White, new Rectangle(1, 0, 3, 1));
            }),
            Ct);
        Assert.Equal([128, 128, 128, 128], DrawingTestSupport.ReadSamples(layered.Frames[0]));

        // On transparent pixels, the layer keeps its colors and gets its opacity; a quarter is 63.75 -> 64
        using var transparent = new Image<Rgba32>(2, 1);
        transparent.Draw(canvas => canvas.Layer(0.25, layer => layer.FillRectangle(new Rgba32(10, 20, 30), new Rectangle(0, 0, 1, 1))), Ct);
        Assert.Equal(new Rgba32(10, 20, 30, 64), transparent.Frames[0][0, 0]);
        Assert.Equal(default, transparent.Frames[0][1, 0]);

        // A layer in a layer: black at half its opacity over white is 127.5 -> 128, and that gray at half its opacity
        // over the black of the canvas is 64. The state overloads pass their state.
        using var nested = new Image<Gray8>(1, 1, new Gray8(0));
        nested.Draw(
            canvas => canvas.Layer(0.5, White, static (outer, white) =>
            {
                outer.Fill(white);
                outer.Layer(0.5, new SolidBrush(new Rgba32(0, 0, 0)), static (inner, black) => inner.Fill(black));
            }),
            Ct);
        Assert.Equal([64], DrawingTestSupport.ReadSamples(nested.Frames[0]));

        // Without opacity nothing is drawn, and the callback still runs
        var ran = false;
        layered.Draw(
            canvas => canvas.Layer(0, layer =>
            {
                ran = true;
                layer.Clear(Colors.White);
            }),
            Ct);
        Assert.True(ran);
        Assert.Equal([128, 128, 128, 128], DrawingTestSupport.ReadSamples(layered.Frames[0]));
    }

    [Theory]
    [MemberData(nameof(DrawingTestSupport.AllFormats), MemberType = typeof(DrawingTestSupport))]
    public void ALayerIsDrawnAsAnImageOfItsDrawings(PixelFormat format)
    {
        // Whole pixels and opaque colors: the layer is the drawing itself, in every pixel format
        var color = new Rgba64(0x1234, 0x5678, 0x9ABC);
        using var direct = DrawingTestSupport.Create(format, 4, 3);
        using var layered = DrawingTestSupport.Create(format, 4, 3);
        direct.Draw(canvas => Paint(canvas, color), Ct);
        layered.Draw(canvas => canvas.Layer(1, layer => Paint(layer, color)), Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(direct.Frames[0]), DrawingTestSupport.ReadSamples(layered.Frames[0]));

        // Any drawing: the layer has the samples of the canvas and its own alpha, so each pixel is the drawing to one
        // unit of an 8-bit sample (the alpha of the layer is rounded before it is drawn)
        var path = new VectorPathBuilder().MoveTo(0.5, 2.25).CubicBezierTo(1, -3, 2.5, 5, 3.75, 0.5).Close().AddCircle(new PointD(2, 1.5), 1.2).Build();
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(4, 3), [new GradientStop(0, new Rgba32(255, 40, 0)), new GradientStop(1, new Rgba32(0, 90, 255))]);
        using var first = DrawingTestSupport.CreateRandom(format, 4, 3, new Random(5).Next);
        using var second = DrawingTestSupport.CreateRandom(format, 4, 3, new Random(5).Next);
        first.Draw(canvas => canvas.Fill(gradient, path), Ct);
        second.Draw(canvas => canvas.Layer(1, layer => layer.Fill(gradient, path)), Ct);
        var expected = DrawingTestSupport.ReadSamples(first.Frames[0]);
        var actual = DrawingTestSupport.ReadSamples(second.Frames[0]);
        var unit = PixelFormats.GetBitsPerComponent(format) == 8 ? 1 : 257;
        Assert.Contains(expected, sample => sample != 0);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.InRange(actual[i], expected[i] - (2 * unit), expected[i] + (2 * unit), message: $"sample {i}");
        }

        static void Paint(DrawingCanvas canvas, Rgba64 color)
        {
            canvas.FillRectangle(color, new Rectangle(1, 0, 2, 2));
            canvas.FillRectangle(new Rgba32(255, 255, 255), new Rectangle(2, 1, 2, 2));
        }
    }

    [Fact]
    public void ALayerIsCombinedWithTheCanvasByItsOperator()
    {
        // A mask made of two shapes: the canvas is kept where the layer is opaque, and erased elsewhere
        var red = new Rgba32(255, 0, 0);
        using var image = new Image<Rgba32>(5, 1, red);
        image.Draw(
            canvas => canvas.Layer(
                1,
                layer =>
                {
                    layer.FillRectangle(White, new Rectangle(1, 0, 1, 1));
                    layer.FillRectangle(new SolidBrush(new Rgba32(0, 0, 0, 128)), new Rectangle(3, 0, 1, 1));
                },
                CompositeMode.DestinationIn),
            Ct);
        Assert.Equal(default, image.Frames[0][0, 0]);
        Assert.Equal(red, image.Frames[0][1, 0]);
        Assert.Equal(default, image.Frames[0][2, 0]);
        Assert.Equal(new Rgba32(255, 0, 0, 128), image.Frames[0][3, 0]);
        Assert.Equal(default, image.Frames[0][4, 0]);

        // An eraser made of a drawing, and a drawing put behind the pixels
        using var erased = new Image<Rgba32>(3, 1, red);
        erased.Draw(canvas => canvas.Layer(1, layer => layer.FillRectangle(White, new Rectangle(1, 0, 1, 1)), CompositeMode.DestinationOut), Ct);
        Assert.Equal([red, default, red], [erased.Frames[0][0, 0], erased.Frames[0][1, 0], erased.Frames[0][2, 0]]);
        erased.Draw(canvas => canvas.Layer(1, new Rgba32(0, 0, 255), static (layer, blue) => layer.Fill(blue), CompositeMode.DestinationOver), Ct);
        Assert.Equal([red, new Rgba32(0, 0, 255), red], [erased.Frames[0][0, 0], erased.Frames[0][1, 0], erased.Frames[0][2, 0]]);

        // The operator applies inside the clip the layer started in, and nowhere else
        using var clipped = new Image<Rgba32>(4, 1, red);
        clipped.Draw(
            canvas => canvas.Clip(new Rectangle(0, 0, 2, 1), inner => inner.Layer(1, layer => layer.FillRectangle(White, new Rectangle(1, 0, 3, 1)), CompositeMode.DestinationIn)),
            Ct);
        Assert.Equal([default, red, red, red], [clipped.Frames[0][0, 0], clipped.Frames[0][1, 0], clipped.Frames[0][2, 0], clipped.Frames[0][3, 0]]);
    }

    [Fact]
    public void ClipsAndLayersCombine()
    {
        // The clip a layer starts in applies to the layer as a whole: its mask multiplies the coverage of the layer
        using (var image = new Image<Gray8>(4, 1, new Gray8(0)))
        {
            image.Draw(canvas => canvas.Clip(new RectangleD(0.5, 0, 2, 1), inner => inner.Layer(1, layer => layer.Fill(White))), Ct);
            Assert.Equal([128, 255, 128, 0], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // A clip started in a layer ends in it, and what the layer draws after it is not clipped
        using (var image = new Image<Gray8>(4, 1, new Gray8(0)))
        {
            image.Draw(
                canvas => canvas.Layer(0.5, layer =>
                {
                    layer.Clip(new Rectangle(0, 0, 1, 1), inner => inner.Fill(White));
                    layer.FillRectangle(White, new Rectangle(3, 0, 1, 1));
                }),
                Ct);
            Assert.Equal([128, 0, 0, 128], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // A clip around a layer around a clip: what both clips let through
        using (var image = new Image<Gray8>(4, 1, new Gray8(0)))
        {
            image.Draw(
                canvas => canvas.Clip(new Rectangle(1, 0, 3, 1), outer => outer.Layer(1, layer => layer.Clip(new Rectangle(0, 0, 3, 1), inner => inner.Fill(White)))),
                Ct);
            Assert.Equal([0, 255, 255, 0], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Rgba64)]
    public void ALayerThatDrawsNothingTheClipShowsChangesNoPixel(PixelFormat format)
    {
        // The clip shows the pixels from y = 6 to y = 14 and from x = 0 to x = 10: a layer that draws nothing, or only
        // above, below or on the right of them, has no pixel that may not be transparent where it is drawn. The
        // drawings are far enough from the clip for a blur of 0.5 not to reach it.
        var red = new SolidBrush(new Rgba64(65535, 0, 0, 65535));
        var clip = new RectangleD(0, 6, 10, 8);
        DrawingAction[] outside =
        [
            static _ => { },
            layer => layer.FillRectangle(red, new RectangleD(0, 17, 10, 3)),
            layer => layer.FillRectangle(red, new RectangleD(0, 0, 10, 3)),
            layer => layer.FillRectangle(red, new RectangleD(13, 6, 7, 8)),
        ];

        DrawingAction[] layers =
        [
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Layer(1, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Layer(0.5, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Layer(0.5, action, CompositeMode.Xor))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Layer(new RectangleD(0, 0, 20, 20), 1, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Layer(new RectangleD(0, 16, 20, 4), 0.5, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Filter(ColorMatrix.CreateInvert(), action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Filter(new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0.5, 0]), action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Filter(new BlurFilter(0.5), action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Filter(new ColorMatrixFilter(ColorMatrix.CreateInvert()), action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Blur(0.5, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Shadow(new Rgba64(0, 0, 0, 65535), new PointD(0, 0), 0.5, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.Shadow(new Rgba64(0, 0, 0, 65535), new PointD(40, 0), 0.5, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.BackdropLayer(new ColorMatrixFilter(ColorMatrix.CreateInvert()), new RectangleD(0, 17, 20, 3), 1, action))),
            .. outside.Select(static action => (DrawingAction)(canvas => canvas.BackdropLayer(null, new RectangleD(12, 0, 8, 20), 0.5, action))),
        ];

        for (var i = 0; i < layers.Length; i++)
        {
            using var image = DrawingTestSupport.Create(format, 20, 20);
            image.Draw(canvas => canvas.Fill(new SolidBrush(new Rgba64(0x1234, 0x5678, 0x9ABC, 0xC000))), Ct);
            var expected = DrawingTestSupport.ReadSamples(image.Frames[0]);
            var layer = layers[i];
            image.Frames[0].Draw(canvas => canvas.Clip(clip, clipped => layer(clipped)), Ct);
            Assert.Equal(expected, DrawingTestSupport.ReadSamples(image.Frames[0]));
        }
    }

    [Fact]
    public void ALayerThatStartsAgainAtItsDepthStartsTransparent()
    {
        // The image of a layer is kept for the next layer of its depth: what a layer drew, blurred, filtered or cast
        // a shadow with is gone when the next one starts, as in a session of its own
        DrawingAction[] steps =
        [
            canvas => canvas.Layer(0.5, layer => layer.FillCircle(new Rgba32(200, 20, 20), new PointD(12, 10), 9)),
            canvas => canvas.Clip(new RectangleD(20, 4, 15, 20), clip => clip.Layer(0.8, layer => layer.FillRectangle(new Rgba32(20, 200, 20, 150), new RectangleD(18, 8, 10, 6)))),
            canvas => canvas.Layer(0.9, layer => layer.FillEllipse(new Rgba32(99, 9, 199, 200), new PointD(10, 24), 9, 4), CompositeMode.Xor),
            canvas => canvas.Layer(0.6, layer => layer.FillCircle(new Rgba32(1, 2, 3), new PointD(34, 25), 3), CompositeMode.Source),
            canvas => canvas.Blur(2.5, layer => layer.FillCircle(new Rgba32(250, 120, 0), new PointD(30, 8), 4)),
            canvas => canvas.Shadow(new Rgba64(0, 0, 0, 50000), new PointD(3.5, -2.25), 2, layer => layer.FillRectangle(new Rgba32(0, 0, 250), new RectangleD(4, 14, 8, 6))),
            canvas => canvas.Filter(new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0.1, 0, 0, 0, 0.5, 0.2]), layer => layer.FillCircle(new Rgba32(9, 99, 199), new PointD(20, 15), 3)),
            canvas => canvas.Layer(1, layer => layer.FillCircle(new Rgba32(9, 199, 99, 128), new PointD(36, 4), 3)),
            canvas => canvas.Shadow(new Rgba64(0, 0, 0, 65535), new PointD(0, 0), 3, layer => layer.FillRectangle(new Rgba32(10, 10, 10), new RectangleD(-10, 26, 60, 10))),
            canvas => canvas.Mask(mask => mask.FillCircle(new Rgba32(0, 0, 0), new PointD(20, 15), 8), content => content.FillRectangle(new Rgba32(200, 0, 200), new RectangleD(10, 10, 20, 10))),
        ];

        using var together = new Image<Rgba32>(40, 30, new Rgba32(250, 250, 250));
        using var apart = new Image<Rgba32>(40, 30, new Rgba32(250, 250, 250));
        together.Draw(canvas =>
        {
            foreach (var step in steps)
            {
                step(canvas);
            }
        }, Ct);
        foreach (var step in steps)
        {
            apart.Draw(step, Ct);
        }

        Assert.Equal(DrawingTestSupport.ReadSamples(apart.Frames[0]), DrawingTestSupport.ReadSamples(together.Frames[0]));
    }

    [Fact]
    public void ALayerIsDrawnOnEveryFrameAndDiscardedWhenItsCallbackThrows()
    {
        using var image = NewAnimation();
        image.Draw(canvas => canvas.Layer(1, layer => layer.FillRectangle(new Rgba32(9, 8, 7), new Rectangle(1, 1, 2, 1))), Ct);
        foreach (var frame in new[] { image.Frames[0], image.Frames[1], image.PosterFrame! })
        {
            Assert.Equal(new Rgba32(9, 8, 7), frame[1, 1]);
            Assert.Equal(new Rgba32(9, 8, 7), frame[2, 1]);
            Assert.NotEqual(new Rgba32(9, 8, 7), frame[0, 1]);
        }

        Assert.False(ExifTiff.HasThumbnail(image.Metadata.ExifProfile!.Data.Span));
        Assert.Equal(0, image.Owner.ActiveLeaseCount);

        // A callback that throws ends its layer, and the clips it started; nothing of the layer is drawn
        using var gray = new Image<Gray8>(2, 1, new Gray8(0));
        gray.Draw(
            canvas =>
            {
                try
                {
                    canvas.Layer(1, layer =>
                    {
                        layer.Fill(White);
                        layer.Clip(new Rectangle(0, 0, 1, 1), _ => throw new FormatException("stop"));
                    });
                }
                catch (FormatException)
                {
                }

                try
                {
                    canvas.Layer(1, 5, static (layer, _) => layer.Layer(1, static _ => throw new FormatException("stop")));
                }
                catch (FormatException)
                {
                }

                canvas.FillRectangle(White, new Rectangle(1, 0, 1, 1));
            },
            Ct);
        Assert.Equal([0, 255], DrawingTestSupport.ReadSamples(gray.Frames[0]));
        Assert.Equal(0, gray.Owner.ActiveLeaseCount);
    }

    [Fact]
    public void ALayerOfARectangleHoldsItsPixelsOnly()
    {
        // Drawings inside the rectangle: the pixels of a layer of the whole canvas, through a transformation, a clip, an
        // opacity, a blend mode, a nested layer and a filter
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(30, 20), [new GradientStop(0, new Rgba32(250, 40, 10)), new GradientStop(1, new Rgba32(10, 60, 240, 180))]);
        var transform = AffineTransform.CreateScale(1.5, 1.25).Then(AffineTransform.CreateTranslation(3.25, 2.5));
        foreach (var format in (PixelFormat[])[PixelFormat.Rgba32, PixelFormat.Rgba64, PixelFormat.Gray8])
        {
            var whole = Draw(format, canvas => canvas.Layer(0.6, layer => Paint(layer), CompositeMode.SourceOver, BlendMode.Multiply));
            var bounded = Draw(format, canvas => canvas.Layer(new RectangleD(4, 2, 23, 19), 0.6, layer => Paint(layer), CompositeMode.SourceOver, BlendMode.Multiply));
            Assert.Equal(whole, bounded);
        }

        // What is drawn outside the box of the rectangle on the canvas is not kept: from 6.25 to 12.25 by 3.75 to 7.5
        using (var image = new Image<Gray8>(16, 12, new Gray8(0)))
        {
            image.Draw(canvas => canvas.Transform(transform, moved => moved.Layer(new RectangleD(2, 1, 4, 4), 1, static layer => layer.Fill(White))), Ct);
            Assert.Equal(new Gray8(255), image.Frames[0][7, 5]);
            Assert.Equal(new Gray8(0), image.Frames[0][13, 5]);
            Assert.Equal(new Gray8(0), image.Frames[0][7, 9]);
            Assert.Equal(new Gray8(0), image.Frames[0][5, 5]);
        }

        // Drawn on every frame; discarded when the callback throws; a rectangle outside the clip is an empty layer
        using (var animation = new Image<Rgba32>(4, 4, new Rgba32(0, 0, 0)))
        {
            animation.AppendFrame();
            animation.Draw(static canvas => canvas.Fill(new Rgba32(0, 0, 0)), Ct);
            animation.Draw(canvas => canvas.Layer(new RectangleD(0, 0, 2, 2), 0.5, static layer => layer.Fill(White)), Ct);
            Assert.Equal(new Rgba32(128, 128, 128), animation.Frames[0][1, 1]);
            Assert.Equal(new Rgba32(128, 128, 128), animation.Frames[1][1, 1]);
            Assert.Equal(new Rgba32(0, 0, 0), animation.Frames[1][2, 2]);
            animation.Draw(canvas => AssertThrows<InvalidOperationException>(canvas, static canvas => canvas.Layer(new RectangleD(0, 0, 4, 4), 1, static layer =>
            {
                layer.Fill(White);
                throw new InvalidOperationException("callback");
            })), Ct);
            Assert.Equal(new Rgba32(0, 0, 0), animation.Frames[0][3, 3]);
            animation.Draw(canvas => canvas.Clip(new RectangleD(0, 0, 1, 1), clipped => clipped.Layer(new RectangleD(2, 2, 2, 2), 1, static layer => layer.Fill(White))), Ct);
            Assert.Equal(new Rgba32(0, 0, 0), animation.Frames[0][3, 3]);
        }

        // The memory of the layer is the one of its rectangle: a layer of 20 by 20 pixels on a canvas of 400 by 400
        // rents far less than the 640,000 bytes of a layer of the whole canvas
        using var large = new Image<Rgba32>(400, 400);
        long wholeBytes = 0;
        long boundedBytes = 0;
        large.Draw(
            canvas =>
            {
                // The image of a layer of the whole canvas is kept until the drawing ends: the bounded layer comes first
                var before = large.Owner.Scope.LiveBytes;
                canvas.Layer(new RectangleD(100, 100, 20, 20), 1, layer =>
                {
                    layer.FillRectangle(White, new RectangleD(105, 105, 5, 5));
                    boundedBytes = large.Owner.Scope.LiveBytes - before;
                });
                before = large.Owner.Scope.LiveBytes;
                canvas.Layer(1, layer => wholeBytes = large.Owner.Scope.LiveBytes - before);
            },
            Ct);
        Assert.True(wholeBytes >= 640000, $"{wholeBytes}");
        Assert.True(boundedBytes < 64000, $"{boundedBytes}");

        // The layer rejects what the canvas rejects, and nothing more: a pen as wide as the largest coordinate, which
        // the canvas does not transform, draws there as it does on the canvas
        large.Draw(canvas => canvas.Layer(new RectangleD(100, 100, 20, 20), 1, static layer => layer.StrokeLine(new Pen(White, 16777216), new PointD(-16777216, 105), new PointD(16777216, 105))), Ct);
        Assert.Equal(new Rgba32(255, 255, 255), large.Frames[0][110, 110]);

        large.Draw(canvas => AssertThrows<ArgumentException>(canvas, static canvas => canvas.Layer(new RectangleD(double.NaN, 0, 1, 1), 1, static _ => Assert.Fail("The callback ran."))), Ct);
        large.Draw(canvas => AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Layer(new RectangleD(0, 0, 1, 1), 2, static _ => Assert.Fail("The callback ran."))), Ct);
        large.Draw(canvas => AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Layer(new RectangleD(0, 0, 1, 1), 1, null!)), Ct);

        void Paint(DrawingCanvas layer)
        {
            layer.Transform(transform, moved => moved.Clip(new VectorPathBuilder().AddCircle(new PointD(8, 7), 6.5).Build(), clipped =>
            {
                clipped.FillRectangle(gradient, new RectangleD(2.5, 1.25, 12, 9));
                clipped.Layer(0.7, inner => inner.FillEllipse(new Rgba32(30, 200, 90), new PointD(9, 8), 4.5, 3));
            }));
            layer.Filter(new ColorMatrixFilter(ColorMatrix.CreateSaturation(0.3)), filtered => filtered.FillCircle(new Rgba32(200, 30, 200), new PointD(10, 9), 3.25));
        }

        int[] Draw(PixelFormat format, DrawingAction action)
        {
            using var image = DrawingTestSupport.Create(format, 30, 24);
            image.Draw(canvas => canvas.FillRectangle(new Rgba32(220, 220, 120), new RectangleD(0, 0, 30, 24)), Ct);
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void DrawingsInHighPrecisionAreRoundedOnce()
    {
        // Ten fills of a translucent color, a layer and a blend mode: on an 8-bit canvas, each draw call rounds to 8 bits;
        // in high precision, the pixels are those of the same drawings on a 16-bit image, rounded once to the nearest
        // 8-bit sample (v / 257)
        DrawingAction drawings = static canvas =>
        {
            for (var i = 0; i < 10; i++)
            {
                canvas.FillRectangle(new Rgba32(250, 120, 30, 26), new RectangleD(0.5, 0, 6, 4));
            }

            canvas.Layer(0.35, static layer => layer.FillCircle(new SolidBrush(new Rgba32(20, 90, 250, 200)) { BlendMode = BlendMode.Screen }, new PointD(4, 2), 2.5));
        };

        using var wide = new Image<Rgba64>(8, 4, new Rgba64(0, 0, 0, 65535));
        wide.Draw(drawings, Ct);
        using var precise = new Image<Rgba32>(8, 4, new Rgba32(0, 0, 0));
        precise.Draw(canvas => canvas.HighPrecision(drawings), Ct);
        using var plain = new Image<Rgba32>(8, 4, new Rgba32(0, 0, 0));
        plain.Draw(drawings, Ct);
        var differs = false;
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var source = wide.Frames[0][x, y];
                var expected = new Rgba32(Round(source.R), Round(source.G), Round(source.B), Round(source.A));
                Assert.Equal(expected, precise.Frames[0][x, y], message: $"pixel ({x}, {y})");
                differs |= plain.Frames[0][x, y] != expected;
            }
        }

        Assert.True(differs);

        // Through the clip: what it does not show is unchanged, and its edge is blended as a paint of Source would be
        using var clipped = new Image<Gray8>(8, 1, new Gray8(100));
        clipped.Draw(canvas => canvas.Clip(new RectangleD(2.5, 0, 3, 1), inner => inner.HighPrecision(static scope => scope.Fill(White))), Ct);
        Assert.Equal([100, 100, 178, 255, 255, 178, 100, 100], Enumerable.Range(0, 8).Select(x => (int)clipped.Frames[0][x, 0].Value));

        // Each frame starts with its own pixels; a 16-bit canvas is drawn on as it is
        using var animation = new Image<Rgba32>(2, 1, new Rgba32(255, 0, 0));
        animation.AppendFrame();
        animation.Frames[1].Draw(static canvas => canvas.Fill(new Rgba32(0, 0, 255)), Ct);
        animation.Draw(static canvas => canvas.HighPrecision(static scope => scope.Fill(new Rgba32(255, 255, 255, 128))), Ct);
        Assert.Equal(new Rgba32(255, 128, 128), animation.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(128, 128, 255), animation.Frames[1][0, 0]);
        using var sixteen = new Image<Rgba64>(8, 4, new Rgba64(0, 0, 0, 65535));
        sixteen.Draw(canvas => canvas.HighPrecision(drawings), Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(wide.Frames[0]), DrawingTestSupport.ReadSamples(sixteen.Frames[0]));

        static byte Round(ushort value) => (byte)Math.Floor((value / 257.0) + 0.5);
    }

    [Fact]
    public void TheOpacityOfABrushMultipliesTheAlphaOfItsPaint()
    {
        // Replacing a red pixel with white at half its opacity gives white at half its opacity, as globalAlpha does: the
        // opacity is the one of the paint, not a coverage (which would mix the white with the red)
        using var image = new Image<Rgba32>(4, 1, new Rgba32(255, 0, 0));
        image.Draw(static canvas => canvas.Fill(new SolidBrush(new Rgba32(255, 255, 255)) { Opacity = 0.5, CompositeMode = CompositeMode.Source }), Ct);
        Assert.Equal(new Rgba32(255, 255, 255, 128), image.Frames[0][0, 0]);

        // Over a pixel, as a translucent color; a gradient, a pattern and a pen too: floor(255 / 4 + 1/2) = 64
        image.Draw(static canvas => canvas.Clear(Colors.Transparent), Ct);
        image.Draw(static canvas => canvas.FillRectangle(new LinearGradientBrush(new PointD(0, 0), new PointD(4, 0), [new GradientStop(0, new Rgba32(0, 0, 255)), new GradientStop(1, new Rgba32(0, 255, 0))]) { Opacity = 0.25 }, new RectangleD(0, 0, 2, 1)), Ct);
        image.Draw(static canvas => canvas.FillRectangle(new PatternBrush(new RectangleD(0, 0, 1, 1), static tile => tile.Fill(new Rgba32(255, 255, 0))) { Opacity = 0.25 }, new RectangleD(2, 0, 1, 1)), Ct);
        image.Draw(static canvas => canvas.StrokeLine(new Pen(new SolidBrush(new Rgba32(0, 255, 255)) { Opacity = 0.25 }, 1), new PointD(3, 0.5), new PointD(4, 0.5)), Ct);
        Assert.All(Enumerable.Range(0, 4), x => Assert.Equal(64, image.Frames[0][x, 0].A));
        Assert.Equal(new Rgba32(255, 255, 0, 64), image.Frames[0][2, 0]);

        // Without opacity, a paint changes nothing with the operators that keep what is under a transparent paint
        image.Draw(static canvas => canvas.Fill(new SolidBrush(new Rgba32(255, 255, 255)) { Opacity = 0 }), Ct);
        Assert.Equal(new Rgba32(255, 255, 0, 64), image.Frames[0][2, 0]);

        Assert.Throws<ArgumentOutOfRangeException>(() => new SolidBrush(new Rgba32(0, 0, 0)) { Opacity = 1.5 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SolidBrush(new Rgba32(0, 0, 0)) { Opacity = double.NaN });
        Assert.Equal(0.5, new ImageBrush(image.Frames[0]) { Opacity = 0.5 }.Opacity);
        Assert.Equal(0.5, ((Brush)new ImageBrush(image.Frames[0]) { Opacity = 0.5 }).Opacity);
    }

    [Fact]
    public void ALayerValidatesItsArgumentsAndIsChargedToTheImage()
    {
        using (var image = new Image<Gray8>(4, 4, new Gray8(0)))
        {
            image.Draw(
                canvas =>
                {
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Layer(1, null!));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Layer(1, 1, null!));
                    AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Layer(-0.1, static _ => Assert.Fail("The callback ran.")));
                    AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Layer(1.5, static _ => Assert.Fail("The callback ran.")));
                    AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Layer(double.NaN, 1, static (_, _) => Assert.Fail("The callback ran.")));
                    AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Layer(1, static _ => Assert.Fail("The callback ran."), (CompositeMode)12));

                    // A rejected layer leaves the canvas as it was
                    canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1));
                },
                Ct);
            Assert.Equal(new Gray8(255), image.Frames[0][0, 0]);
        }

        // Room for the pixels and for the scratch of a rectangle, not for the image of a layer: the callback is not
        // run, and the canvas can still be drawn on
        using var probe = new Image<Gray8>(64, 64, new Gray8(0), ImageConfiguration.Default);
        long session = 0;
        probe.Draw(
            canvas =>
            {
                canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1));
                session = probe.Owner.Scope.LiveBytes;
            },
            Ct);
        long before;
        using (var image = new Image<Gray8>(64, 64, new Gray8(0), new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = session } }))
        {
            before = image.Owner.Scope.LiveBytes;
            var thrown = false;
            image.Draw(
                canvas =>
                {
                    try
                    {
                        canvas.Layer(1, static _ => Assert.Fail("The callback ran."));
                    }
                    catch (ImageResourceLimitException)
                    {
                        thrown = true;
                    }

                    canvas.FillRectangle(White, new Rectangle(0, 0, 1, 1));
                },
                Ct);
            Assert.True(thrown);
            Assert.Equal(new Gray8(255), image.Frames[0][0, 0]);
            Assert.Equal(new Gray8(0), image.Frames[0][1, 0]);
            Assert.Equal(before, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }

        // The image of a layer is kept while the canvas lasts, used again by the next layer, and released with it
        using (var image = new Image<Gray8>(64, 64, new Gray8(0), ImageConfiguration.Default))
        {
            before = image.Owner.Scope.LiveBytes;
            image.Draw(
                canvas =>
                {
                    canvas.Layer(0.75, layer => layer.Layer(1, inner => inner.FillRectangle(White, new Rectangle(0, 0, 2, 2))));
                    var live = image.Owner.Scope.LiveBytes;
                    Assert.True(live >= before + (2 * 64 * 64 * 8));
                    canvas.Layer(0.5, layer => layer.Layer(1, inner => inner.FillRectangle(White, new Rectangle(1, 1, 2, 2))));
                    Assert.Equal(live, image.Owner.Scope.LiveBytes);
                },
                Ct);
            Assert.Equal(before, image.Owner.Scope.LiveBytes);

            // The second layer started transparent: what the first one drew is not drawn again. White at 3/4 is
            // 191.25 -> 191, and white at half over it (255 + 191) / 2 = 223
            Assert.Equal(new Gray8(191), image.Frames[0][0, 0]);
            Assert.Equal(new Gray8(223), image.Frames[0][1, 1]);
            Assert.Equal(new Gray8(128), image.Frames[0][2, 2]);
            Assert.Equal(new Gray8(0), image.Frames[0][3, 3]);
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Shadows
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AShadowHasTheShapeOfTheDrawingMovedByItsOffset()
    {
        // A white square of 2 pixels and its black shadow, 2 pixels to the right and 1 down, without blur
        var black = new Rgba32(0, 0, 0);
        var white = new Rgba32(255, 255, 255);
        using var image = new Image<Rgba32>(6, 5);
        image.Draw(canvas => canvas.Shadow(black, new PointD(2, 1), 0, layer => layer.FillRectangle(White, new Rectangle(1, 1, 2, 2))), Ct);
        for (var y = 0; y < 5; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                var expected = x is 1 or 2 && y is 1 or 2 ? white : x is 3 or 4 && y is 2 or 3 ? black : default;
                Assert.Equal(expected, image.Frames[0][x, y]);
            }
        }

        // The drawing is over its shadow, and the shadow of several shapes is one shadow: where two translucent
        // shapes overlap, the alpha of the drawing is 0.5 + 0.5 * 0.5 = 0.75, and so is its shadow (191.75 -> 192)
        using var overlapping = new Image<Rgba32>(4, 3);
        var half = new SolidBrush(new Rgba32(255, 255, 255, 128));
        overlapping.Draw(
            canvas => canvas.Shadow(black, new PointD(0, 1), 0, layer =>
            {
                layer.FillRectangle(half, new Rectangle(0, 1, 2, 1));
                layer.FillRectangle(half, new Rectangle(1, 1, 2, 1));
            }),
            Ct);
        Assert.Equal([0, 0, 0, 0], Enumerable.Range(0, 4).Select(x => (int)overlapping.Frames[0][x, 0].A));
        Assert.Equal([128, 192, 128, 0], Enumerable.Range(0, 4).Select(x => (int)overlapping.Frames[0][x, 1].A));
        Assert.Equal([128, 192, 128, 0], Enumerable.Range(0, 4).Select(x => (int)overlapping.Frames[0][x, 2].A));
        Assert.Equal(new Rgba32(0, 0, 0, 192), overlapping.Frames[0][1, 2]);

        // An offset that is not whole: the shadow is between two pixels, half on each
        using var between = new Image<Rgba32>(6, 4);
        between.Draw(canvas => canvas.Shadow(new Rgba32(200, 0, 0), new PointD(0.5, 1), 0, layer => layer.FillRectangle(White, new Rectangle(1, 1, 1, 1))), Ct);
        Assert.Equal([default, new Rgba32(200, 0, 0, 128), new Rgba32(200, 0, 0, 128), default, default, default], Enumerable.Range(0, 6).Select(x => between.Frames[0][x, 2]));
        between.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        between.Draw(canvas => canvas.Shadow(new Rgba32(200, 0, 0), new PointD(-1.25, 0.5), 0, layer => layer.FillRectangle(White, new Rectangle(3, 1, 2, 1))), Ct);

        // 1.25 pixel to the left: a quarter of the pixel 1, the pixel 2 and three quarters of the pixel 3; half a pixel
        // down: half of the rows 1 and 2. The drawing is over its shadow.
        Assert.Equal([0, 0, 0, 0, 0, 0], Enumerable.Range(0, 6).Select(x => (int)between.Frames[0][x, 0].A));
        Assert.Equal([default, new Rgba32(200, 0, 0, 32), new Rgba32(200, 0, 0, 128), white, white, default], Enumerable.Range(0, 6).Select(x => between.Frames[0][x, 1]));
        Assert.Equal([default, new Rgba32(200, 0, 0, 32), new Rgba32(200, 0, 0, 128), new Rgba32(200, 0, 0, 96), default, default], Enumerable.Range(0, 6).Select(x => between.Frames[0][x, 2]));
        Assert.Equal([0, 0, 0, 0, 0, 0], Enumerable.Range(0, 6).Select(x => (int)between.Frames[0][x, 3].A));

        // A drawing that reaches an edge of the canvas is taken to continue beyond it: its shadow comes from there too
        using var edge = new Image<Rgba32>(2, 2);
        edge.Draw(canvas => canvas.Shadow(black, new PointD(1, 1), 0, layer => layer.FillRectangle(new SolidBrush(new Rgba32(255, 255, 255, 128)), new Rectangle(0, 0, 1, 1))), Ct);
        Assert.Equal([192, 128, 128, 128], DrawingTestSupport.ReadSamples(edge.Frames[0]).Where((_, index) => index % 4 == 3));

        // The alpha of the color is the opacity of the shadow of an opaque drawing; without it there is no shadow
        using var faint = new Image<Rgba32>(2, 1);
        faint.Draw(canvas => canvas.Shadow(new Rgba32(0, 0, 0, 51), new PointD(1, 0), 0, layer => layer.FillRectangle(White, new Rectangle(0, 0, 1, 1))), Ct);
        Assert.Equal(new Rgba32(0, 0, 0, 51), faint.Frames[0][1, 0]);
        faint.Draw(canvas => canvas.Shadow(new Rgba32(9, 9, 9, 0), new PointD(1, 0), 3, layer => layer.FillRectangle(new Rgba32(1, 2, 3), new Rectangle(0, 0, 1, 1))), Ct);
        Assert.Equal(new Rgba32(1, 2, 3), faint.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(0, 0, 0, 51), faint.Frames[0][1, 0]);
    }

    [Fact]
    public void AShadowIsBlurredByTheWeightsOfABell()
    {
        // One opaque pixel and a glow of deviation 1: the alpha of the glow is the product of the weights of its
        // column and of its row, 0.004433, 0.054006, 0.242036 and 0.399050. In the row of the pixel, 255 times
        // 0.399050 times each: 0.45, 5.5, 24.6, 40.6; on the diagonal, the squares: 0.005, 0.74, 14.9, 40.6
        var red = new Rgba32(255, 0, 0);
        using var image = new Image<Rgba32>(7, 7);
        image.Draw(canvas => canvas.Shadow(red, default, 1, layer => layer.FillRectangle(new Rgba32(0, 0, 255), new Rectangle(3, 3, 1, 1))), Ct);
        Assert.Equal([0, 5, 25, 255, 25, 5, 0], Enumerable.Range(0, 7).Select(x => (int)image.Frames[0][x, 3].A));
        Assert.Equal([0, 5, 25, 255, 25, 5, 0], Enumerable.Range(0, 7).Select(y => (int)image.Frames[0][3, y].A));
        Assert.Equal([0, 1, 15, 255, 15, 1, 0], Enumerable.Range(0, 7).Select(i => (int)image.Frames[0][i, i].A));
        Assert.Equal(new Rgba32(255, 0, 0, 25), image.Frames[0][2, 3]);
        Assert.Equal(new Rgba32(0, 0, 255), image.Frames[0][3, 3]);

        // Moved by 4 pixels: the whole glow, 41 at its center, beside the pixel
        using var moved = new Image<Rgba32>(12, 7);
        moved.Draw(canvas => canvas.Shadow(red, new PointD(5, 0), 1, 7, static (layer, _) => layer.FillRectangle(new Rgba32(0, 0, 255), new Rectangle(3, 3, 1, 1))), Ct);
        Assert.Equal([0, 5, 25, 41, 25, 5, 0], Enumerable.Range(5, 7).Select(x => (int)moved.Frames[0][x, 3].A));
        Assert.Equal(new Rgba32(0, 0, 255), moved.Frames[0][3, 3]);

        // A bar across the whole canvas and its shadow under it: the bar continues beyond the edges of the canvas, so
        // its shadow is the same along the whole row. Two rows down from the bar, the rows the blur reads are opaque
        // for the weights that add up to 0.9416, then 0.6995, 0.3005, 0.0584 and 0.0044
        using var bar = new Image<Rgba32>(5, 8);
        bar.Draw(canvas => canvas.Shadow(new Rgba32(0, 0, 0), new PointD(0, 2), 1, layer => layer.FillRectangle(White, new Rectangle(0, 0, 5, 2))), Ct);
        for (var x = 0; x < 5; x++)
        {
            Assert.Equal([255, 255, 240, 178, 77, 15, 1, 0], Enumerable.Range(0, 8).Select(y => (int)bar.Frames[0][x, y].A));
            Assert.Equal(new Rgba32(0, 0, 0, 178), bar.Frames[0][x, 3]);
        }
    }

    [Fact]
    public void AShadowCombinesWithClipsLayersAndFrames()
    {
        // What is drawn outside the clip is not drawn, and still casts its shadow in it
        var black = new Rgba32(0, 0, 0);
        using (var image = new Image<Rgba32>(4, 6))
        {
            image.Draw(
                canvas => canvas.Clip(new Rectangle(0, 3, 4, 3), clipped => clipped.Shadow(black, new PointD(0, 3), 0, layer => layer.FillRectangle(White, new Rectangle(1, 0, 2, 2)))),
                Ct);
            for (var y = 0; y < 6; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    Assert.Equal(x is 1 or 2 && y is 3 or 4 ? black : default, image.Frames[0][x, y]);
                }
            }
        }

        // In a layer, the drawing and its shadow are faded together; on a format without alpha, the shadow darkens
        using (var image = new Image<Gray8>(3, 1, new Gray8(200)))
        {
            image.Draw(canvas => canvas.Layer(0.5, layer => layer.Shadow(black, new PointD(1, 0), 0, inner => inner.FillRectangle(White, new Rectangle(0, 0, 1, 1)))), Ct);

            // (255 + 200) / 2 = 227.5 -> 228 and (0 + 200) / 2 = 100
            Assert.Equal([228, 100, 200], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // Every frame gets the same shadow
        using (var image = NewAnimation())
        {
            image.Draw(canvas => canvas.Shadow(black, new PointD(1, 1), 0, layer => layer.FillRectangle(new Rgba32(9, 8, 7), new Rectangle(1, 0, 1, 1))), Ct);
            foreach (var frame in new[] { image.Frames[0], image.Frames[1], image.PosterFrame! })
            {
                Assert.Equal(new Rgba32(9, 8, 7), frame[1, 0]);
                Assert.Equal(black, frame[2, 1]);
            }

            Assert.False(ExifTiff.HasThumbnail(image.Metadata.ExifProfile!.Data.Span));
        }

        // A callback that throws draws nothing, not even a shadow
        using (var image = new Image<Gray8>(2, 1, new Gray8(100)))
        {
            image.Draw(
                canvas =>
                {
                    try
                    {
                        canvas.Shadow(black, new PointD(1, 0), 0, layer =>
                        {
                            layer.Fill(White);
                            throw new FormatException("stop");
                        });
                    }
                    catch (FormatException)
                    {
                    }
                },
                Ct);
            Assert.Equal([100, 100], DrawingTestSupport.ReadSamples(image.Frames[0]));
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }
    }

    [Fact]
    public void AShadowValidatesItsArgumentsAndIsChargedToTheImage()
    {
        using var image = new Image<Gray8>(16, 16, new Gray8(200), ImageConfiguration.Default);
        var before = image.Owner.Scope.LiveBytes;
        image.Draw(
            canvas =>
            {
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Shadow(default, default, 1, null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Shadow(default, default, 1, 1, null!));
                AssertThrows<ArgumentException>(canvas, static canvas => canvas.Shadow(default, new PointD(double.NaN, 0), 1, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Shadow(default, new PointD(0, 16777217), 1, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentException>(canvas, static canvas => canvas.Shadow(default, default, double.NaN, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Shadow(default, default, -1, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Shadow(default, default, 10001, 1, static (_, _) => Assert.Fail("The callback ran.")));

                // The storage of a shadow is kept for the next one
                canvas.Shadow(new Rgba32(0, 0, 0), new PointD(2, 2), 1.5, layer => layer.FillCircle(White, new PointD(6, 6), 3));
                var live = image.Owner.Scope.LiveBytes;
                Assert.True(live > before);
                canvas.Shadow(new Rgba32(0, 0, 0, 128), new PointD(-1, 3.5), 1, layer => layer.FillCircle(White, new PointD(9, 6), 2));
                Assert.Equal(live, image.Owner.Scope.LiveBytes);
            },
            Ct);
        Assert.Equal(before, image.Owner.Scope.LiveBytes);
        Assert.Equal(new Gray8(255), image.Frames[0][9, 6]);
        Assert.InRange(image.Frames[0][6, 6].Value, 201, 255);
        Assert.InRange(image.Frames[0][8, 10].Value, 1, 150);
        Assert.Equal(new Gray8(200), image.Frames[0][0, 15]);
    }

    [Fact]
    public void AShadowOfTheLargestBlurSpreadsASmallDrawingTooThinToShow()
    {
        // The 16 pixels of the square spread over a bell of deviation 10000: at most 16 / (2 pi 10000^2) = 2.5e-8, below
        // half a coverage step of 1 / 65536. The layer keeps a margin of the size of the canvas, not of the blur.
        var black = new Rgba32(0, 0, 0);
        var gray = new Rgba32(200, 200, 200);
        var square = new Rectangle(4, 4, 4, 4);
        using var plain = new Image<Rgba32>(16, 16, gray);
        plain.Draw(canvas => canvas.FillRectangle(White, square), Ct);
        using var image = new Image<Rgba32>(16, 16, gray);
        var before = image.Owner.Scope.LiveBytes;
        image.Draw(canvas => canvas.Shadow(black, new PointD(1, 1), 10000, layer => layer.FillRectangle(White, square)), Ct);
        Assert.Equal(before, image.Owner.Scope.LiveBytes);
        Assert.Equal(DrawingTestSupport.ReadSamples(plain.Frames[0]), DrawingTestSupport.ReadSamples(image.Frames[0]));

        // What is around the square is everything else, beyond the canvas too: its inner shadow covers the whole square
        using var inner = new Image<Rgba32>(16, 16, gray);
        inner.Draw(canvas => canvas.InnerShadow(black, new PointD(1, 1), 10000, layer => layer.FillRectangle(White, square)), Ct);
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                Assert.Equal(x is >= 4 and < 8 && y is >= 4 and < 8 ? black : gray, inner.Frames[0][x, y]);
            }
        }
    }

    [Fact]
    public void AShadowBlurBeyondTheLargestUnderATransformationIsTheLargest()
    {
        // A bar across the top of the canvas: its shadow below it is close to half its opacity, and still depends on the
        // deviation in 16 bits (1 - Phi(d / 10000) is 0.5 - 4e-5 d). Twice as large, the deviation of 5000 of the drawing is
        // 10000 on the canvas, the largest: 10000 is clamped to it, 4000 is not.
        var black = new Rgba32(0, 0, 0);
        using var reference = new Image<Rgba64>(16, 16);
        reference.Draw(canvas => canvas.Shadow(black, default, 10000, layer => layer.FillRectangle(White, new Rectangle(0, 0, 16, 4))), Ct);
        var expected = DrawingTestSupport.ReadSamples(reference.Frames[0]);
        Assert.InRange(reference.Frames[0][5, 15].A, 32000, 32767);
        Assert.Equal(expected, DrawScaled(5000));
        Assert.Equal(expected, DrawScaled(10000));
        Assert.NotEqual(expected, DrawScaled(4000));

        int[] DrawScaled(double blur)
        {
            using var image = new Image<Rgba64>(16, 16);
            image.Draw(
                canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), inner => inner.Shadow(black, default, blur, layer => layer.FillRectangle(White, new Rectangle(0, 0, 8, 2)))),
                Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void ADropShadowFilterOfTheLargestBlurSpreadsASmallDrawingTooThinToShow()
    {
        // The filter reads transparent pixels beyond its layer: the shadow of the square, spread by three boxes of 18,799
        // pixels on each axis, rounds to nothing. Under a transformation that doubles the drawing, a deviation of 10000 is
        // clamped to the largest on the canvas, as 5000 is.
        var black = new Rgba64(0, 0, 0, 65535);
        var gray = new Rgba64(40000, 40000, 40000, 65535);
        using var plain = new Image<Rgba64>(16, 16, gray);
        plain.Draw(canvas => canvas.FillRectangle(White, new Rectangle(4, 4, 8, 8)), Ct);
        var expected = DrawingTestSupport.ReadSamples(plain.Frames[0]);
        Assert.Equal(expected, Draw(scale: 1, sigma: 10000));
        Assert.Equal(expected, Draw(scale: 2, sigma: 5000));
        Assert.Equal(expected, Draw(scale: 2, sigma: 10000));

        int[] Draw(double scale, double sigma)
        {
            using var image = new Image<Rgba64>(16, 16, gray);
            var before = image.Owner.Scope.LiveBytes;
            var square = new RectangleD(4 / scale, 4 / scale, 8 / scale, 8 / scale);
            image.Draw(
                canvas => canvas.Transform(AffineTransform.CreateScale(scale, scale), inner => inner.Filter(new DropShadowFilter(black, new PointD(1, 1), sigma), layer => layer.FillRectangle(White, square))),
                Ct);
            Assert.Equal(before, image.Owner.Scope.LiveBytes);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // The transformation of the canvas
    // -----------------------------------------------------------------------------------------------------------------

    public static TheoryData<double, double, double, double, double, double> Transforms => new()
    {
        { 1, 0, 0, 1, 3, 2 },
        { 1, 0, 0, 1, 2.25, -1.5 },
        { 1.5, 0, 0, 1.5, 1, 1 },
        { 2, 0, 0, 0.5, 0, 6 },
        { 0, 1, -1, 0, 20, 2 },
        { -1, 0, 0, 1, 22, 1 },
        { 0.8, 0.6, -0.6, 0.8, 9, -3 },
        { 1.2, 0.3, 0.5, 0.9, -2, 1.5 },
        { 0.6, -0.9, 1.1, 0.4, 3, 12 },
    };

    [Theory]
    [MemberData(nameof(Transforms))]
    public void ATransformedDrawingIsTheDrawingOfTheTransformedShapes(double m11, double m12, double m21, double m22, double dx, double dy)
    {
        var transform = new AffineTransform(m11, m12, m21, m22, dx, dy);
        var polygon = new VectorPathBuilder().AddPolygon([new PointD(2, 1), new PointD(13.5, 3), new PointD(9, 12.25), new PointD(1.5, 8)]).AddRectangle(new RectangleD(4, 4, 3, 3)).Build();
        var curve = new VectorPathBuilder().MoveTo(2, 9).CubicBezierTo(3, -4, 9, 16, 13, 2).AddEllipse(new PointD(7, 7), 5, 3, 25).AddRoundedRectangle(new RectangleD(1, 1, 12, 9), new CornerRadii(2, 4, 0, 3)).Build();
        GradientStop[] stops = [new(0, new Rgba32(255, 0, 0)), new(1, new Rgba32(0, 0, 255, 60))];
        var gradient = new LinearGradientBrush(new PointD(1, 2), new PointD(12, 9), stops) { Transform = AffineTransform.CreateSkew(10, 0) };
        var radial = new RadialGradientBrush(new PointD(6, 6), 7, stops) { SpreadMode = GradientSpreadMode.Reflect };
        using var texture = DrawingTestSupport.CreateRandom(PixelFormat.Rgba32, 5, 4, new Random(3).Next);
        var tile = new ImageBrush(texture.Frames[0]) { WrapMode = ImageWrapMode.Repeat, Transform = AffineTransform.CreateScale(1.5, 2) };

        // Straight sides: the vertices are transformed as those of a path are, and the pixels are the same, bit for
        // bit. The brushes are placed by their own transformation, then by the one of the canvas.
        AssertSame(canvas => canvas.Fill(White, polygon.Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Fill(White, polygon)));
        AssertSame(canvas => canvas.Fill(White, polygon.Transform(transform), FillRule.EvenOdd), canvas => canvas.Transform(transform, inner => inner.Fill(White, polygon, FillRule.EvenOdd)));
        AssertSame(
            canvas => canvas.Fill(new LinearGradientBrush(new PointD(1, 2), new PointD(12, 9), stops) { Transform = AffineTransform.CreateSkew(10, 0).Then(transform) }, polygon.Transform(transform)),
            canvas => canvas.Transform(transform, inner => inner.Fill(gradient, polygon)));
        AssertSame(
            canvas => canvas.Fill(new RadialGradientBrush(new PointD(6, 6), 7, stops) { SpreadMode = GradientSpreadMode.Reflect, Transform = transform }, polygon.Transform(transform)),
            canvas => canvas.Transform(transform, inner => inner.Fill(radial, polygon)));
        AssertSame(
            canvas => canvas.Fill(new ImageBrush(texture.Frames[0]) { WrapMode = ImageWrapMode.Repeat, Transform = AffineTransform.CreateScale(1.5, 2).Then(transform) }, polygon.Transform(transform)),
            canvas => canvas.Transform(transform, inner => inner.Fill(tile, polygon)));
        AssertSame(
            canvas => canvas.FillPolygon(White, [transform.Transform(new PointD(1, 1)), transform.Transform(new PointD(9, 2)), transform.Transform(new PointD(4, 11))]),
            canvas => canvas.Transform(transform, 3, static (inner, _) => inner.FillPolygon(White, [new PointD(1, 1), new PointD(9, 2), new PointD(4, 11)])));
        AssertSame(
            canvas => canvas.Fill(White, new VectorPathBuilder().AddRectangle(new RectangleD(2.5, 1, 8, 6.25)).Build().Transform(transform)),
            canvas => canvas.Transform(transform, inner => inner.FillRectangle(White, new RectangleD(2.5, 1, 8, 6.25))));

        // An image, to a rectangle or with a transformation of its own
        AssertSame(
            canvas => canvas.DrawImage(texture.Frames[0], AffineTransform.CreateScale(2, 1.5).Then(AffineTransform.CreateTranslation(1, 2)).Then(transform), 0.75),
            canvas => canvas.Transform(transform, inner => inner.DrawImage(texture.Frames[0], new RectangleD(1, 2, 10, 6), 0.75)));
        AssertSame(
            canvas => canvas.DrawImage(texture.Frames[0], AffineTransform.CreateRotation(20).Then(transform), ImageSampling.Smooth),
            canvas => canvas.Transform(transform, inner => inner.DrawImage(texture.Frames[0], AffineTransform.CreateRotation(20), ImageSampling.Smooth)));

        // The stroke of a pen is the stroke of the path, transformed: the pen is transformed with it. With straight
        // joins and ends, the pieces are the same, bit for bit.
        var pen = new Pen(White, 2.5) { LineJoin = LineJoin.Miter, LineCap = LineCap.Square };
        var dashed = new Pen(White, 1.5) { LineJoin = LineJoin.Bevel, DashPattern = [3, 2, 1, 2], DashOffset = 1.25 };
        AssertSame(canvas => canvas.Fill(White, polygon.Widen(pen).Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Stroke(pen, polygon)));
        AssertSame(canvas => canvas.Fill(White, polygon.Widen(dashed).Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Stroke(dashed, polygon)));
        AssertSame(
            canvas => canvas.Fill(White, new VectorPathBuilder().MoveTo(2, 3).LineTo(11, 9).Build().Widen(pen).Transform(transform)),
            canvas => canvas.Transform(transform, inner => inner.StrokeLine(pen, new PointD(2, 3), new PointD(11, 9))));

        // A clip is the clip of the transformed path, and a rectangle is a path
        AssertSame(canvas => canvas.Fill(White, polygon.Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Clip(polygon, clipped => clipped.Fill(White))));
        AssertSame(
            canvas => canvas.Fill(White, new VectorPathBuilder().AddRectangle(new Rectangle(2, 1, 8, 6)).Build().Transform(transform)),
            canvas => canvas.Transform(transform, inner => inner.Clip(new Rectangle(2, 1, 8, 6), clipped => clipped.Fill(White))));

        // Curves are flattened for the size the transformation gives them, before their vertices are transformed: the
        // chords are not those of the transformed path, and both stay within 1/16 of a pixel of the curve. Along an
        // edge that crosses a pixel, that is at most 2 * sqrt(2) / 16 of the pixel: 45 levels.
        var round = new Pen(White, 2) { LineJoin = LineJoin.Round, LineCap = LineCap.Round };
        AssertClose(canvas => canvas.Fill(White, curve.Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Fill(White, curve)), 46);
        AssertClose(canvas => canvas.Stroke(round, curve.Transform(transform)), canvas => canvas.Transform(AffineTransform.CreateTranslation(dx, dy), inner => inner.Stroke(round, curve.Transform(new AffineTransform(m11, m12, m21, m22, 0, 0)))), 46);

        // The stroke of a curve with a round pen: the pieces of the stroke, transformed. The pieces of a widened path
        // are cut for the size the path has, so their chords are as far from the stroke as the transformation makes
        // them (up to 2.3 / 16 of a pixel here), and those of the canvas within 1/16
        AssertClose(canvas => canvas.Fill(White, curve.Widen(round).Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Stroke(round, curve)), 96);
        AssertClose(
            canvas => canvas.Fill(White, new VectorPathBuilder().AddEllipse(new PointD(7, 6), 5, 3).Build().Transform(transform)),
            canvas => canvas.Transform(transform, inner => inner.FillEllipse(White, new PointD(7, 6), 5, 3)),
            46);

        // A transformation inside another one applies first
        var inner = AffineTransform.CreateRotation(15, new PointD(6, 6)).Then(AffineTransform.CreateScale(0.9, 1.1));
        AssertSame(
            canvas => canvas.Transform(inner.Then(transform), nested => nested.Fill(gradient, polygon)),
            canvas => canvas.Transform(transform, outer => outer.Transform(inner, nested => nested.Fill(gradient, polygon))));

        static void AssertSame(DrawingAction expected, DrawingAction actual) => AssertClose(expected, actual, 0);

        static void AssertClose(DrawingAction expected, DrawingAction actual, int tolerance)
        {
            using var first = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30, 200));
            using var second = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30, 200));
            first.Draw(expected, Ct);
            second.Draw(actual, Ct);
            var left = DrawingTestSupport.ReadSamples(first.Frames[0]);
            var right = DrawingTestSupport.ReadSamples(second.Frames[0]);
            if (tolerance == 0)
            {
                Assert.Equal(left, right);
                return;
            }

            for (var i = 0; i < left.Length; i++)
            {
                Assert.InRange(right[i], left[i] - tolerance, left[i] + tolerance, message: $"sample {i}");
            }
        }
    }

    [Fact]
    public void ATransformationAppliesToTheDrawingsOfItsCallbackOnly()
    {
        // Enlarged 40 times, a circle of radius 1 is the circle of radius 40: its curve is not the octagon a circle
        // of radius 1 is drawn with
        using (var direct = new Image<Gray8>(100, 100, new Gray8(0)))
        using (var scaled = new Image<Gray8>(100, 100, new Gray8(0)))
        {
            direct.Draw(canvas => canvas.FillCircle(White, new PointD(50, 50), 40), Ct);
            scaled.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(40, 40).Then(AffineTransform.CreateTranslation(10, 10)), inner => inner.FillCircle(White, new PointD(1, 1), 1)), Ct);
            var expected = DrawingTestSupport.ReadSamples(direct.Frames[0]);
            var actual = DrawingTestSupport.ReadSamples(scaled.Frames[0]);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.InRange(actual[i], expected[i] - 2, expected[i] + 2, message: $"pixel {i}");
            }

            // The pen is enlarged with the path: a circle of radius 1 stroked with a pen of 0.1 is a ring 4 pixels wide
            scaled.Draw(
                canvas =>
                {
                    canvas.Clear(Colors.Black);
                    canvas.Transform(AffineTransform.CreateScale(40, 40).Then(AffineTransform.CreateTranslation(10, 10)), inner => inner.StrokeCircle(new Pen(White, 0.1), new PointD(1, 1), 1));
                },
                Ct);
            Assert.Equal(new Gray8(255), scaled.Frames[0][50, 10]);
            Assert.Equal(new Gray8(255), scaled.Frames[0][50, 11]);
            Assert.Equal(new Gray8(0), scaled.Frames[0][50, 14]);
            Assert.Equal(new Gray8(0), scaled.Frames[0][50, 6]);
            Assert.Equal(2 * Math.PI * 40 * 4, DrawingTestSupport.ReadSamples(scaled.Frames[0]).Sum() / 255.0, 3.0);
        }

        using var image = new Image<Gray8>(8, 4, new Gray8(0));
        image.Draw(
            canvas =>
            {
                canvas.Transform(AffineTransform.CreateTranslation(4, 0), inner => inner.FillRectangle(White, new Rectangle(0, 0, 1, 1)));

                // The transformation ended with its callback, also when the callback throws
                canvas.FillRectangle(White, new Rectangle(0, 1, 1, 1));
                try
                {
                    canvas.Transform(AffineTransform.CreateTranslation(4, 0), 1, static (_, _) => throw new FormatException("stop"));
                }
                catch (FormatException)
                {
                }

                canvas.FillRectangle(White, new Rectangle(0, 2, 1, 1));

                // The size of the canvas does not change, and filling the canvas fills all of it: only the brush moves
                canvas.Transform(AffineTransform.CreateScale(2, 2), inner =>
                {
                    Assert.Equal(8, inner.Width);
                    Assert.Equal(4, inner.Height);
                    inner.Clip(new Rectangle(0, 3, 8, 1), row => row.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(4, 0), [new GradientStop(0, new Rgba32(0, 0, 0)), new GradientStop(1, new Rgba32(255, 255, 255))])));
                });
            },
            Ct);

        // The gradient goes from 0 to 4 before the transformation, so from 0 to 8 on the canvas: the parameters of the
        // centers are 1/16, 3/16, ... 15/16, and the clip of the row 3 is the rows 6 and 7 of the canvas, outside it
        Assert.Equal(
            [
                0, 0, 0, 0, 255, 0, 0, 0,
                255, 0, 0, 0, 0, 0, 0, 0,
                255, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0,
            ],
            DrawingTestSupport.ReadSamples(image.Frames[0]));
        image.Draw(
            canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), inner => inner.Clip(new RectangleD(0, 1.5, 4, 0.5), row => row.Fill(new LinearGradientBrush(new PointD(0, 0), new PointD(4, 0), [new GradientStop(0, new Rgba32(0, 0, 0)), new GradientStop(1, new Rgba32(255, 255, 255))])))),
            Ct);
        Assert.Equal([16, 48, 80, 112, 143, 175, 207, 239], DrawingTestSupport.ReadSamples(image.Frames[0])[24..]);

        // A transformation that flattens the plane draws nothing; one that sends a shape beyond the range of the
        // coordinates draws what the canvas shows of it (nothing here), one that sends it beyond the finite numbers is
        // rejected, and the canvas can still be drawn on
        using var gray = new Image<Gray8>(4, 4, new Gray8(0));
        gray.Draw(
            canvas =>
            {
                canvas.Transform(AffineTransform.CreateScale(0, 1), inner => inner.FillRectangle(White, new Rectangle(0, 0, 4, 4)));
                canvas.Transform(AffineTransform.CreateScale(1, 0), inner => inner.Stroke(WhitePen, new VectorPathBuilder().AddCircle(new PointD(2, 2), 1).Build()));
                canvas.Transform(AffineTransform.CreateScale(1e6, 1e6), inner =>
                {
                    inner.FillRectangle(White, new Rectangle(1, 0, 100, 100));
                    inner.StrokeLine(WhitePen, new PointD(1, 1), new PointD(100, 100));
                    inner.Shadow(Colors.White, new PointD(100, 0), 1, static canvas => canvas.FillRectangle(White, new RectangleD(1, 1, 1, 1)));
                    AssertThrows<ArgumentException>(inner, static canvas => canvas.FillRectangle(White, new RectangleD(double.NaN, 0, 1, 1)));
                });
                canvas.Transform(AffineTransform.CreateScale(1e305, 1e305), inner => AssertThrows<ArgumentOutOfRangeException>(inner, static canvas => canvas.FillRectangle(White, new Rectangle(1, 1, 10000, 10000))));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Transform(AffineTransform.Identity, null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Transform(AffineTransform.Identity, 1, null!));
                canvas.FillRectangle(White, new Rectangle(3, 3, 1, 1));
            },
            Ct);
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255], DrawingTestSupport.ReadSamples(gray.Frames[0]));
    }

    [Fact]
    public void WhatATransformationSendsBeyondTheRangeOfTheCoordinatesIsCutByIt()
    {
        // Each drawing goes beyond 16777216 once it is transformed, which the rasterizer does not take: it is cut by
        // that range, and the canvas shows what it shows of the same drawing made within it. A shape that stays in the
        // range is drawn as it is.
        var red = new Rgba32(255, 0, 0);
        var blue = new Rgba32(0, 0, 255);

        // The box of a page of 33,554,400 pixels, moved by 100 pixels, fills the canvas
        AssertSame(
            static canvas => canvas.Fill(White),
            static canvas => canvas.Transform(AffineTransform.CreateTranslation(100, 0), moved => moved.FillRectangle(White, RectangleD.FromLTRB(-16777200, -16777200, 16777200, 16777200))));

        // A rectangle whose left side is 2^20 times further than 20 pixels, and a band between two lines of slope 1/4
        // whose far ends are 25,165,824 pixels to the left of the canvas
        AssertSame(
            static canvas => canvas.FillRectangle(White, RectangleD.FromLTRB(-1, 2, 12.5, 6.5)),
            static canvas => canvas.Transform(AffineTransform.CreateScale(1048576, 1), scaled => scaled.FillRectangle(White, RectangleD.FromLTRB(-20, 2, 12.5 / 1048576, 6.5))));
        AssertSame(
            static canvas => canvas.FillPolygon(White, [new PointD(-8, 0.5), new PointD(24, 8.5), new PointD(24, 16.5), new PointD(-8, 8.5)]),
            static canvas => canvas.Transform(AffineTransform.CreateTranslation(-8388608, 0), moved => moved.FillPolygon(White, [new PointD(-16777216, -6291453.5), new PointD(8388632, 8.5), new PointD(8388632, 16.5), new PointD(-16777216, -6291445.5)])));

        // A stroke whose pen scales, and one whose pen does not, with dashes that start 25,165,824 pixels to the left
        // (a multiple of their period, as -16777216 is)
        AssertSame(
            static canvas => canvas.FillRectangle(White, new Rectangle(0, 4, 32, 2)),
            static canvas => canvas.Transform(AffineTransform.CreateScale(1048576, 1), scaled => scaled.StrokeLine(new Pen(White, 2), new PointD(-20, 5), new PointD(20, 5))));
        var dashes = new Pen(White, 2) { ScalesWithTransform = false, DashPattern = [3, 5] };
        AssertSame(
            canvas => canvas.StrokeLine(dashes, new PointD(-16777216, 5), new PointD(64, 5)),
            canvas => canvas.Transform(AffineTransform.CreateTranslation(-8388608, 0), moved => moved.StrokeLine(dashes, new PointD(-16777216, 5), new PointD(8388672, 5))));
        AssertSame(
            static canvas => canvas.StrokeCircle(WhitePen, new PointD(16, 8), 6),
            static canvas => canvas.Transform(AffineTransform.CreateTranslation(-8388608, 0), moved =>
            {
                moved.StrokeCircle(WhitePen, new PointD(8388624, 8), 6);
                moved.StrokeLine(new Pen(White, 2) { ScalesWithTransform = false }, new PointD(-16777216, -5), new PointD(-16777216, 30));
            }));

        // A clip path, and the destination of an image whose middle is at x = 16
        var band = new VectorPathBuilder().AddRectangle(RectangleD.FromLTRB(-16777216, 2, 16777216, 6)).Build();
        AssertSame(
            static canvas => canvas.FillRectangle(White, new Rectangle(0, 2, 32, 4)),
            canvas => canvas.Transform(AffineTransform.CreateTranslation(8388608, 0), moved => moved.Clip(band, clipped => clipped.Fill(White))));
        using var halves = new Image<Rgba32>(2, 1);
        halves.Frames[0][0, 0] = red;
        halves.Frames[0][1, 0] = blue;
        var frame = halves.Frames[0];
        AssertSame(
            canvas =>
            {
                canvas.FillRectangle(red, new Rectangle(0, 0, 16, 16));
                canvas.FillRectangle(blue, new Rectangle(16, 0, 16, 16));
            },
            canvas => canvas.Transform(AffineTransform.CreateTranslation(16, 0), moved => moved.DrawImage(frame, new RectangleD(-16777216, 0, 33554432, 16), ImageSampling.Nearest)));

        static void AssertSame(DrawingAction expected, DrawingAction actual)
        {
            using var reference = new Image<Rgba32>(32, 16);
            reference.Draw(expected, Ct);
            using var image = new Image<Rgba32>(32, 16);
            image.Draw(actual, Ct);
            Assert.Equal(DrawingTestSupport.ReadSamples(reference.Frames[0]), DrawingTestSupport.ReadSamples(image.Frames[0]));
        }
    }

    [Theory]
    [MemberData(nameof(Transforms))]
    public void APenThatDoesNotScaleStrokesThePathAsItIsOnTheCanvas(double m11, double m12, double m21, double m22, double dx, double dy)
    {
        var transform = new AffineTransform(m11, m12, m21, m22, dx, dy);
        var polygon = new VectorPathBuilder().AddPolygon([new PointD(2, 1), new PointD(13.5, 3), new PointD(9, 12.25), new PointD(1.5, 8)]).MoveTo(3, 4).LineTo(8, 5).LineTo(6, 9).Build();
        var curve = new VectorPathBuilder().MoveTo(2, 9).CubicBezierTo(3, -4, 9, 16, 13, 2).AddEllipse(new PointD(7, 7), 5, 3, 25).Build();
        Pen[] pens =
        [
            new(White, 2.5) { LineJoin = LineJoin.Miter, LineCap = LineCap.Square, ScalesWithTransform = false },
            new(White, 1.5) { LineJoin = LineJoin.Bevel, DashPattern = [3, 2, 1, 2], DashOffset = 1.25, ScalesWithTransform = false },
            new(White, 2) { StartMarker = LineMarker.Arrow, EndMarker = LineMarker.Diamond, ScalesWithTransform = false },
            new(White, 2) { Alignment = PenAlignment.Inside, ScalesWithTransform = false },
            new(White, 2) { Alignment = PenAlignment.Outside, DashPattern = [4, 1], ScalesWithTransform = false },
        ];

        // The path is transformed, then stroked: the width, the dashes and the markers are those of the pen. With
        // straight sides, the vertices are those of the transformed path, and the pixels are the same, bit for bit.
        foreach (var pen in pens)
        {
            AssertClose(canvas => canvas.Stroke(pen, polygon.Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Stroke(pen, polygon)), 0);
        }

        AssertClose(
            canvas => canvas.StrokeLine(pens[0], transform.Transform(new PointD(2, 3)), transform.Transform(new PointD(11, 9))),
            canvas => canvas.Transform(transform, inner => inner.StrokeLine(pens[0], new PointD(2, 3), new PointD(11, 9))),
            0);
        AssertClose(
            canvas => canvas.StrokePolygon(pens[1], [transform.Transform(new PointD(1, 1)), transform.Transform(new PointD(9, 2)), transform.Transform(new PointD(4, 11))]),
            canvas => canvas.Transform(transform, 3, (inner, _) => inner.StrokePolygon(pens[1], [new PointD(1, 1), new PointD(9, 2), new PointD(4, 11)])),
            0);

        // Curves are flattened for the size the transformation gives them, before their vertices are transformed:
        // the chords are not those of the transformed path, and both stay within 1/16 of a pixel of the curve
        var round = new Pen(White, 2) { LineJoin = LineJoin.Round, LineCap = LineCap.Round, ScalesWithTransform = false };
        AssertClose(canvas => canvas.Stroke(round, curve.Transform(transform)), canvas => canvas.Transform(transform, inner => inner.Stroke(round, curve)), 46);

        // Inside a transformation that is inside another one, the path goes through both
        var first = AffineTransform.CreateRotation(15, new PointD(6, 6)).Then(AffineTransform.CreateScale(0.9, 1.1));
        AssertClose(
            canvas => canvas.Stroke(pens[1], polygon.Transform(first.Then(transform))),
            canvas => canvas.Transform(transform, outer => outer.Transform(first, nested => nested.Stroke(pens[1], polygon))),
            0);

        static void AssertClose(DrawingAction expected, DrawingAction actual, int tolerance)
        {
            using var first = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30, 200));
            using var second = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30, 200));
            first.Draw(expected, Ct);
            second.Draw(actual, Ct);
            var left = DrawingTestSupport.ReadSamples(first.Frames[0]);
            var right = DrawingTestSupport.ReadSamples(second.Frames[0]);
            if (tolerance == 0)
            {
                Assert.Equal(left, right);
                return;
            }

            for (var i = 0; i < left.Length; i++)
            {
                Assert.InRange(right[i], left[i] - tolerance, left[i] + tolerance, message: $"sample {i}");
            }
        }
    }

    [Fact]
    public void APenThatDoesNotScaleKeepsItsWidthAtEveryScale()
    {
        // Enlarged 40 times, a circle of radius 1 stroked with a pen of 4 pixels is a ring 4 pixels wide: the pen a
        // transformation applies to draws it 160 pixels wide, which covers the whole circle
        var enlarge = AffineTransform.CreateScale(40, 40).Then(AffineTransform.CreateTranslation(10, 10));
        var pen = new Pen(White, 4) { ScalesWithTransform = false };
        using var scaled = new Image<Gray8>(100, 100, new Gray8(0));
        using var direct = new Image<Gray8>(100, 100, new Gray8(0));
        scaled.Draw(canvas => canvas.Transform(enlarge, inner => inner.StrokeCircle(pen, new PointD(1, 1), 1)), Ct);
        direct.Draw(canvas => canvas.StrokeCircle(pen, new PointD(50, 50), 40), Ct);
        Assert.Equal(new Gray8(255), scaled.Frames[0][50, 9]);
        Assert.Equal(new Gray8(255), scaled.Frames[0][50, 10]);
        Assert.Equal(new Gray8(0), scaled.Frames[0][50, 13]);
        Assert.Equal(new Gray8(0), scaled.Frames[0][50, 6]);
        Assert.Equal(2 * Math.PI * 40 * 4, DrawingTestSupport.ReadSamples(scaled.Frames[0]).Sum() / 255.0, 3.0);
        var expected = DrawingTestSupport.ReadSamples(direct.Frames[0]);
        var actual = DrawingTestSupport.ReadSamples(scaled.Frames[0]);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.InRange(actual[i], expected[i] - 2, expected[i] + 2, message: $"pixel {i}");
        }

        // A scaling along one axis makes the stroke of a pen that scales wider in that direction only; the other pen
        // draws the two sides of a square as wide as each other
        using var stretched = new Image<Gray8>(40, 12, new Gray8(0));
        stretched.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(4, 1), inner => inner.StrokeRectangle(new Pen(White, 2) { ScalesWithTransform = false }, new RectangleD(1, 3, 8, 6))), Ct);
        var samples = DrawingTestSupport.ReadSamples(stretched.Frames[0]);

        // The rectangle is from 4 to 36 and from 3 to 9: its left side covers the columns 3 and 4, its top side the rows 2 and 3
        Assert.Equal([0, 0, 0, 255, 255, 0, 0], samples.AsSpan(6 * 40, 7).ToArray());
        Assert.Equal([0, 0, 255, 255, 0, 0], Enumerable.Range(0, 6).Select(y => samples[(y * 40) + 20]).ToArray());

        // Without transformation the value changes nothing, and the pieces of a widened path do not depend on it
        var path = new VectorPathBuilder().MoveTo(2, 9).CubicBezierTo(3, -4, 9, 16, 13, 2).Build();
        var plain = new Pen(White, 3) { DashPattern = [2, 1.5], EndMarker = LineMarker.Arrow };
        var same = new Pen(White, 3) { DashPattern = [2, 1.5], EndMarker = LineMarker.Arrow, ScalesWithTransform = false };
        Assert.True(plain.ScalesWithTransform);
        Assert.False(same.ScalesWithTransform);
        using var one = new Image<Gray8>(16, 16, new Gray8(0));
        using var other = new Image<Gray8>(16, 16, new Gray8(0));
        one.Draw(canvas => canvas.Stroke(plain, path), Ct);
        other.Draw(canvas => canvas.Stroke(same, path), Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(one.Frames[0]), DrawingTestSupport.ReadSamples(other.Frames[0]));
        Assert.Equal(path.Widen(plain).ToSvgPathData(), path.Widen(same).ToSvgPathData());

        // A transformation that flattens the plane leaves a line, which the pen strokes; one that sends the path
        // beyond the range of the coordinates draws what the canvas shows of it: nothing here
        using var flat = new Image<Gray8>(8, 8, new Gray8(0));
        flat.Draw(
            canvas =>
            {
                canvas.Transform(AffineTransform.CreateScale(1, 0).Then(AffineTransform.CreateTranslation(0, 4)), inner => inner.StrokeLine(new Pen(White, 2) { ScalesWithTransform = false }, new PointD(2, 1), new PointD(6, 7)));
                canvas.Transform(AffineTransform.CreateScale(1, 0).Then(AffineTransform.CreateTranslation(0, 4)), inner => inner.StrokeRectangle(new Pen(White, 2) { ScalesWithTransform = false, Alignment = PenAlignment.Outside }, new RectangleD(2, 1, 4, 5)));
                canvas.Transform(AffineTransform.CreateScale(1e6, 1e6), inner => inner.StrokeLine(new Pen(White, 1) { ScalesWithTransform = false }, new PointD(1, 1), new PointD(100, 100)));
            },
            Ct);
        var line = DrawingTestSupport.ReadSamples(flat.Frames[0]);
        Assert.Equal([0, 0, 255, 255, 255, 255, 0, 0], line.AsSpan(3 * 8, 8).ToArray());
        Assert.Equal([0, 0, 255, 255, 255, 255, 0, 0], line.AsSpan(4 * 8, 8).ToArray());
    }

    [Fact]
    public void ATransformationCombinesWithLayersAndShadows()
    {
        // A layer keeps the pixels of the canvas: what is drawn in it is transformed, and the layer itself is not
        using (var image = new Image<Gray8>(6, 2, new Gray8(0)))
        {
            image.Draw(
                canvas => canvas.Transform(AffineTransform.CreateTranslation(2, 0), inner => inner.Layer(0.5, layer => layer.FillRectangle(White, new Rectangle(0, 0, 2, 1)))),
                Ct);
            Assert.Equal([0, 0, 128, 128, 0, 0, 0, 0, 0, 0, 0, 0], DrawingTestSupport.ReadSamples(image.Frames[0]));
            image.Draw(
                canvas => canvas.Layer(1, layer => layer.Transform(AffineTransform.CreateScale(2, 2), inner => inner.FillRectangle(White, new Rectangle(0, 0, 1, 1)))),
                Ct);
            Assert.Equal([255, 255, 128, 128, 0, 0, 255, 255, 0, 0, 0, 0], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // The offset and the blur of a shadow are distances of the drawing: twice as large when the drawing is
        using var plain = new Image<Rgba32>(24, 24);
        using var scaled = new Image<Rgba32>(24, 24);
        var black = new Rgba32(0, 0, 0);
        plain.Draw(canvas => canvas.Shadow(black, new PointD(6, 4), 2, layer => layer.FillRectangle(White, new Rectangle(4, 4, 8, 8))), Ct);
        scaled.Draw(
            canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), inner => inner.Shadow(black, new PointD(3, 2), 1, layer => layer.FillRectangle(White, new Rectangle(2, 2, 4, 4)))),
            Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(plain.Frames[0]), DrawingTestSupport.ReadSamples(scaled.Frames[0]));
        Assert.Equal(new Rgba32(255, 255, 255), scaled.Frames[0][5, 5]);
        Assert.InRange(scaled.Frames[0][14, 13].A, 200, 255);

        // A quarter turn moves the shadow with the drawing
        using var turned = new Image<Rgba32>(6, 6);
        turned.Draw(
            canvas => canvas.Transform(AffineTransform.CreateRotation(90).Then(AffineTransform.CreateTranslation(6, 0)), inner => inner.Shadow(black, new PointD(2, 0), 0, layer => layer.FillRectangle(White, new Rectangle(1, 1, 1, 1)))),
            Ct);

        // The pixel (1, 1) goes to the column 6 - 2 = 4 and the row 1; its shadow, 2 to the right, goes 2 down
        Assert.Equal(new Rgba32(255, 255, 255), turned.Frames[0][4, 1]);
        Assert.Equal(black, turned.Frames[0][4, 3]);
        Assert.Equal(2, DrawingTestSupport.ReadSamples(turned.Frames[0]).Where((_, index) => index % 4 == 3).Count(alpha => alpha != 0));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Projective transformations and transformations of space
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AnAffineProjectiveTransformationDrawsWhatTheAffineOneDraws()
    {
        var transform = new AffineTransform(0.8, 0.3, -0.4, 1.1, 9, 2);
        var polygon = new VectorPathBuilder().AddPolygon([new PointD(2, 1), new PointD(13.5, 3), new PointD(9, 12.25), new PointD(1.5, 8)]).Build();
        var curve = new VectorPathBuilder().MoveTo(2, 9).CubicBezierTo(3, -4, 9, 16, 13, 2).AddEllipse(new PointD(7, 7), 5, 3, 25).Build();
        GradientStop[] stops = [new(0, new Rgba32(255, 0, 0)), new(1, new Rgba32(0, 0, 255, 60))];
        var gradient = new LinearGradientBrush(new PointD(1, 2), new PointD(12, 9), stops);
        using var texture = DrawingTestSupport.CreateRandom(PixelFormat.Rgba32, 5, 4, new Random(3).Next);
        var round = new Pen(White, 2) { LineJoin = LineJoin.Round, LineCap = LineCap.Round, DashPattern = [3, 1] };
        var fixedPen = new Pen(gradient, 1.5) { ScalesWithTransform = false };
        DrawingAction drawing = canvas =>
        {
            canvas.Fill(gradient, curve);
            canvas.Stroke(round, polygon);
            canvas.Stroke(fixedPen, curve);
            canvas.DrawImage(texture.Frames[0], new RectangleD(1, 2, 10, 6), ImageSampling.Smooth);
            canvas.Clip(polygon, clipped => clipped.Fill(new ImageBrush(texture.Frames[0]) { WrapMode = ImageWrapMode.Reflect }));
            canvas.Shadow(new Rgba32(0, 0, 0, 128), new PointD(2, 1), 1.5, shadowed => shadowed.FillCircle(gradient, new PointD(8, 8), 4));
            canvas.Blur(1, blurred => blurred.FillRectangle(White, new RectangleD(3, 3, 4, 2)));
        };

        var expected = Draw(canvas => canvas.Transform(transform, drawing));

        // The third column is (0, 0, 1): the transformation is the affine one, and so is a multiple of it by 2, or the
        // transformation of space it is
        Assert.Equal(expected, Draw(canvas => canvas.Transform((ProjectiveTransform)transform, drawing)));
        Assert.Equal(expected, Draw(canvas => canvas.Transform(new ProjectiveTransform(1.6, 0.6, 0, -0.8, 2.2, 0, 18, 4, 2), drawing)));
        Assert.Equal(expected, Draw(canvas => canvas.Transform((Transform3D)transform, drawing)));
        Assert.Equal(expected, Draw(canvas => canvas.Transform(Transform3D.CreateTranslation(0, 0, 40), outer => outer.Transform((Transform3D)transform, drawing))));

        static int[] Draw(DrawingAction action)
        {
            using var image = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30, 200));
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void APlaneInPerspectiveIsDrawnFromTheImagesOfItsPoints()
    {
        var transform = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 10, 10), new PointD(3, 2), new PointD(27, 5), new PointD(22, 21), new PointD(6, 25));
        PointD[] points = [new(1, 1), new(9, 2), new(8.5, 9), new(4, 6.5), new(2, 8)];
        var projected = points.Select(point => transform.TryTransform(point, out var image) ? image : throw new InvalidOperationException()).ToArray();

        // A straight side stays straight: a polygon is the polygon of the images of its vertices, bit for bit, and so
        // is the stroke of a pen that does not scale. A pen that scales is the stroke of the plane, seen in perspective:
        // the pieces of the stroke, transformed.
        var miter = new Pen(White, 1.25) { LineJoin = LineJoin.Miter };
        var fixedPen = new Pen(White, 1.5) { ScalesWithTransform = false, LineJoin = LineJoin.Bevel, LineCap = LineCap.Square };
        var polygon = new VectorPathBuilder().AddPolygon(points).Build();
        AssertSame(canvas => canvas.FillPolygon(White, projected), canvas => canvas.Transform(transform, inner => inner.FillPolygon(White, points)));
        AssertSame(canvas => canvas.StrokePolygon(fixedPen, projected), canvas => canvas.Transform(transform, inner => inner.StrokePolygon(fixedPen, points)));
        AssertSame(canvas => canvas.Transform(transform, inner => inner.Fill(White, polygon.Widen(miter))), canvas => canvas.Transform(transform, inner => inner.Stroke(miter, polygon)));
        AssertSame(canvas => canvas.FillPolygon(White, projected), canvas => canvas.Transform(transform, inner => inner.Clip(polygon, clipped => clipped.Fill(White))));

        // An image on the rectangle is the image on the quadrilateral, up to the rounding of two ways of computing
        // the same transformation
        using var texture = DrawingTestSupport.CreateRandom(PixelFormat.Rgba32, 5, 4, new Random(5).Next);
        AssertClose(
            canvas => canvas.DrawImage(texture.Frames[0], new PointD(3, 2), new PointD(27, 5), new PointD(22, 21), new PointD(6, 25), ImageSampling.Smooth),
            canvas => canvas.Transform(transform, inner => inner.DrawImage(texture.Frames[0], new RectangleD(0, 0, 10, 10), ImageSampling.Smooth)),
            1);
        AssertClose(
            canvas => canvas.DrawImage(texture.Frames[0], new PointD(3, 2), new PointD(27, 5), new PointD(22, 21), new PointD(6, 25)),
            canvas => canvas.DrawImage(texture.Frames[0], ((ProjectiveTransform)AffineTransform.CreateScale(2, 2.5)).Then(transform), ImageSampling.Bilinear),
            1);

        // The color of a brush is the one of the point of the plane the center of the pixel comes from
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(10, 0), [new GradientStop(0, new Rgba32(0, 0, 0)), new GradientStop(1, new Rgba32(255, 255, 255))]);
        using var image = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30));
        image.Draw(canvas => canvas.Transform(transform, inner => inner.Fill(gradient)), Ct);
        Assert.True(transform.TryInvert(out var inverse));
        for (var y = 0; y < 28; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                Assert.True(inverse.TryTransform(new PointD(x + 0.5, y + 0.5), out var point));
                var level = 255 * Math.Clamp(point.X / 10, 0, 1);
                Assert.InRange(image.Frames[0][x, y].R, Math.Floor(level), Math.Ceiling(level));
            }
        }

        static void AssertSame(DrawingAction expected, DrawingAction actual) => AssertClose(expected, actual, 0);

        static void AssertClose(DrawingAction expected, DrawingAction actual, int tolerance)
        {
            using var first = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30, 200));
            using var second = new Image<Rgba32>(32, 28, new Rgba32(10, 20, 30, 200));
            first.Draw(expected, Ct);
            second.Draw(actual, Ct);
            var left = DrawingTestSupport.ReadSamples(first.Frames[0]);
            var right = DrawingTestSupport.ReadSamples(second.Frames[0]);
            Assert.NotEqual(Enumerable.Repeat<int[]>([10, 20, 30, 200], 32 * 28).SelectMany(pixel => pixel).ToArray(), left);
            for (var i = 0; i < left.Length; i++)
            {
                Assert.InRange(right[i], left[i] - tolerance, left[i] + tolerance, message: $"sample {i}");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWidePenNearTheHorizonIsCutWhereItsOutlineLands(bool isDashed)
    {
        // A plane seen nearly edge-on: almost every point goes within 1e-4 pixel of the vanishing point (50.31, 2), and the
        // horizon is the line x = -21.88 of the plane. A pen 84.5 pixels wide on a circle of radius 13.76 and arcs of
        // ellipses reaches the horizon from every part of them, while the outline of its stroke lands near the horizon
        // at a few places only: cut for the reach of the pen, every part was cut 65,536 times finer, in 195,000 edges
        // that cross each other at the vanishing point, for minutes (fuzz regression). The path is the one of the fuzz
        // case, arcs included.
        var path = new VectorPath(
            [PathCommand.MoveTo, PathCommand.LineTo, PathCommand.Arc, PathCommand.Close, PathCommand.MoveTo, PathCommand.Arc, PathCommand.ArcContinuation, PathCommand.ArcContinuation, PathCommand.Ellipse, PathCommand.MoveTo, PathCommand.LineTo, PathCommand.Arc, PathCommand.ArcContinuation, PathCommand.ArcContinuation, PathCommand.ArcContinuation, PathCommand.Close, PathCommand.MoveTo, PathCommand.QuadraticTo],
            [
            7.01310829002704, 28.467758171676813,
            7.013108302025602, 12.725965439784396,
            7.01310829002704, 28.467758171676813, 2.130573808136149E-08, 0, 0, 19.049854120672126, 0.5631610617718658, -0.826347153745921, 0.9266637419686288, -0.3758913530805127, 7.013108309770295, 21.307082730270988,
            7.01310829002704, 28.467758171676813,
            26.602955758409102, 23.975477140000542, -4.651513261143416, 11.454756290148561, -42.32450462299675, -17.187008569925837, 0.9328247904029937, 0.36033027961803443, 0.48699568796165965, -0.8734043736475962, 61.30409630792905, 44.56510251484653,
            26.602955758409102, 23.975477140000542, -4.651513261143416, 11.454756290148561, -42.32450462299675, -17.187008569925837, 0.48699568796165965, -0.8734043736475962, -0.7968871434885282, -0.6041281987647108, 55.87911361548039, 25.230485650089747,
            26.602955758409102, 23.975477140000542, -4.651513261143416, 11.454756290148561, -42.32450462299675, -17.187008569925837, -0.7968871434885282, -0.6041281987647108, -0.7094349534829372, 0.7047709179418961, 0.07382187786816097, 3.7361688376387416,
            9.668886760578427, 25.83879465978018, 13.759682995967317, 13.759682995967317,
            0, 6.65504793638903,
            6.6647651510190355, 6.65504793638903,
            0, 6.65504793638903, 6.678613145346393, 0, 0, 0, 0.9979265164749052, 0.0643635589154356, 0.18642772547845846, 0.9824686779602333, 1.2450786580374613, 6.65504793638903,
            0, 6.65504793638903, 6.678613145346393, 0, 0, 0, 0.18642772547845846, 0.9824686779602333, -0.9049824700989729, 0.42544885569661783, -6.04402782111105, 6.65504793638903,
            0, 6.65504793638903, 6.678613145346393, 0, 0, 0, -0.9049824700989729, 0.42544885569661783, -0.6376091817474399, -0.7703600011367154, -4.258345062812009, 6.65504793638903,
            0, 6.65504793638903, 6.678613145346393, 0, 0, 0, -0.6376091817474399, -0.7703600011367154, 0.5871006893393724, -0.8095139162344486, 3.9210183814638615, 6.65504793638903,
            0, 6.65504793638903,
            4.7363442309631525, 8.036818417743234, -2.795966062021799, -108.92981615788426,
            ],
            new RectangleD(-200, -200, 400, 400));
        var transform = new ProjectiveTransform(1.7422965749764903, 0.06924918865877217, 0.03463023903403511, 0, 7.710559872308175E-06, 0, 38.11527381090911, 1.5148101671147525, 0.7575883267617542);
        var pen = new Pen(new SolidBrush(new Rgba32(10, 20, 30, 200)), 84.50908653919112)
        {
            LineJoin = LineJoin.Miter,
            MiterLimit = 5.321953753531635,
            DashPattern = isDashed ? [6.699129033815458, 4.691417125969625, 3335.991986191077, 3404.172261707723] : [],
            DashOffset = 8.836639374064625,
        };
        using var image = new Image<Rgba32>(58, 134);
        // A few tens of milliseconds: cut for the reach of the pen, the stroke took more than 20 seconds
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        image.Draw(canvas => canvas.Transform(transform, plane => plane.Stroke(pen, path)), timeout.Token);

        // The stroke is a wedge from the vanishing point down to the left of the canvas
        Assert.Equal(new Rgba32(10, 20, 30, 200), image.Frames[0][10, 100]);
        Assert.Equal(default, image.Frames[0][55, 100]);
    }

    [Fact]
    public void WhatIsBeyondTheHorizonOfThePlaneIsNotDrawn()
    {
        // W = 1 - x / 10, then a translation by 20: the plane goes to infinity at x = 10, whose image is the vertical
        // line x = 10 of the canvas, and x becomes (20 - x) / (1 - x / 10) on the canvas. What is on the other side of
        // the horizon (x > 10) is behind the viewer and has no image.
        var transform = new ProjectiveTransform(1, 0, -0.1, 0, 1, 0, 0, 0, 1).Then(AffineTransform.CreateTranslation(20, 0));
        var gray = new Rgba32(50, 50, 50);
        using var image = new Image<Rgba32>(32, 4, gray);

        // A rectangle that crosses the horizon is cut there, whatever the size of its image, and nothing is
        // rejected. Its left side, x = -100, is at 20 - 10 + 100 / 11 on the canvas: it covers 1 / 11 of the pixel 10.
        image.Draw(canvas => canvas.Transform(transform, inner => inner.FillRectangle(White, new RectangleD(-100, -1000, 200, 2000))), Ct);
        for (var x = 0; x < 32; x++)
        {
            var pixel = image.Frames[0][x, 1];
            if (x < 10)
            {
                Assert.Equal(gray, pixel);
            }
            else if (x == 10)
            {
                Assert.Equal(69, pixel.R);
            }
            else
            {
                Assert.Equal(new Rgba32(255, 255, 255), pixel);
            }
        }

        // A drawing that is entirely beyond the horizon draws nothing, and a brush has no color beyond it
        image.Draw(canvas => canvas.Clear(gray), Ct);
        image.Draw(canvas => canvas.Transform(transform, inner => inner.FillRectangle(White, new RectangleD(12, 0, 4, 4))), Ct);
        for (var x = 0; x < 32; x++)
        {
            Assert.Equal(gray, image.Frames[0][x, 1]);
        }

        var stops = new[] { new GradientStop(0, new Rgba32(255, 0, 0)), new GradientStop(1, new Rgba32(0, 0, 255)) };
        using var texture = new Image<Rgba32>(2, 2, new Rgba32(0, 255, 0));
        foreach (var brush in new Brush[] { new LinearGradientBrush(new PointD(0, 0), new PointD(1, 0), stops), new ImageBrush(texture.Frames[0]) { WrapMode = ImageWrapMode.Repeat } })
        {
            image.Draw(canvas => canvas.Clear(gray), Ct);
            image.Draw(canvas => canvas.Transform(transform, inner => inner.Fill(brush)), Ct);
            Assert.Equal(gray, image.Frames[0][9, 1]);
            Assert.NotEqual(gray, image.Frames[0][10, 1]);
            Assert.NotEqual(gray, image.Frames[0][31, 1]);
        }

        // Lines across the horizon, stroked with a pen that scales or not, and images: they go through the vanishing
        // point of the canvas, (10, 0)
        image.Draw(canvas => canvas.Clear(gray), Ct);
        image.Draw(
            canvas => canvas.Transform(transform, inner =>
            {
                inner.StrokeLine(new Pen(White, 1) { ScalesWithTransform = false }, new PointD(-100, 1.5), new PointD(100, 1.5));
                inner.StrokeLine(new Pen(White, 0.5), new PointD(-100, 3), new PointD(100, 3));
                inner.DrawImage(texture.Frames[0], new RectangleD(-100, 0, 200, 1));
                inner.DrawImage(texture.Frames[0], new ProjectiveTransform(1, 0, 0.5, 0, 1, 0, 0, 0, 1), ImageSampling.Bilinear);
            }),
            Ct);
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 10; x++)
            {
                Assert.Equal(gray, image.Frames[0][x, y]);
            }
        }

        // At x = 0 of the plane, the canvas is the plane moved by 20: the image covers the rows from 0 to 1, the
        // line of the pen that does not scale is one pixel wide around 1.5 there
        Assert.Equal(new Rgba32(0, 255, 0), image.Frames[0][20, 0]);
        Assert.Equal(new Rgba32(0, 255, 0), image.Frames[0][25, 0]);
        Assert.NotEqual(gray, image.Frames[0][28, 2]);
    }

    [Fact]
    public void TransformationsOfSpaceInsideEachOtherKeepTheirDepth()
    {
        // A rotation around the vertical axis through the center of the canvas, inside a perspective seen from its
        // center: as the 3D transforms of two nested elements of CSS
        var toCenter = Transform3D.CreateTranslation(-16, -14, 0);
        var fromCenter = Transform3D.CreateTranslation(16, 14, 0);
        var perspective = toCenter.Then(Transform3D.CreatePerspective(40)).Then(fromCenter);
        var rotation = toCenter.Then(Transform3D.CreateRotationY(50)).Then(fromCenter);
        var square = new RectangleD(6, 4, 20, 20);
        var nested = Draw(canvas => canvas.Transform(perspective, outer => outer.Transform(rotation, inner => inner.FillRectangle(White, square))));

        // The two transformations of space are combined: the one of their product
        Assert.Equal(nested, Draw(canvas => canvas.Transform(rotation.Then(perspective), inner => inner.FillRectangle(White, square))));
        Assert.Equal(nested, Draw(canvas => canvas.Transform(rotation.Then(perspective).ToProjectiveTransform(), inner => inner.FillRectangle(White, square))));

        // Each flattened to the plane on its own, the rotation is a horizontal scaling that the perspective does not
        // see: the depth it gives to the right side is lost
        Assert.NotEqual(nested, Draw(canvas => canvas.Transform(perspective.ToProjectiveTransform(), outer => outer.Transform(rotation.ToProjectiveTransform(), inner => inner.FillRectangle(White, square)))));

        // The right side turns away from the viewer: it is smaller than the left one
        Assert.True(CountColumn(nested, 10) > CountColumn(nested, 21) + 2);

        static int CountColumn(int[] samples, int x)
        {
            var count = 0;
            for (var y = 0; y < 28; y++)
            {
                count += samples[(((y * 32) + x) * 4) + 3] == 255 ? 1 : 0;
            }

            return count;
        }

        static int[] Draw(DrawingAction action)
        {
            using var image = new Image<Rgba32>(32, 28);
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void TheTilesOfNestedPatternsCountTowardTheTotalPixels()
    {
        // Each pattern paints 6 squares, each at another scale, with the next one: a tile of each size is drawn, 6^levels
        // tiles of at least 1,024 pixels each
        static Brush Nest(int levels)
        {
            Brush brush = new SolidBrush(new Rgba32(200, 30, 30));
            for (var level = 0; level < levels; level++)
            {
                var inner = brush;
                brush = new PatternBrush(new RectangleD(0, 0, 8, 8), tile =>
                {
                    for (var i = 0; i < 6; i++)
                    {
                        tile.Transform(AffineTransform.CreateScale(1 + (i * 0.25), 1 + (i * 0.25)), scaled => scaled.FillRectangle(inner, new RectangleD(0, 0, 4, 4)));
                    }
                });
            }

            return brush;
        }

        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = 100_000 } };
        using var image = new Image<Rgba32>(16, 16, configuration);
        image.Draw(canvas => canvas.FillRectangle(Nest(2), new RectangleD(0, 0, 16, 16)), Ct);
        var exception = Assert.Throws<ImageResourceLimitException>(() => image.Draw(canvas => canvas.FillRectangle(Nest(7), new RectangleD(0, 0, 16, 16)), Ct));
        Assert.Equal(ImageResourceLimitKind.TotalPixels, exception.Kind);
    }

    [Fact]
    public void ShadowsAndBlursInPerspectiveAreDrawnInThePlane()
    {
        // A transformation whose W changes by a billionth across the canvas: the shadow, the blur and the inner shadow
        // are drawn on an image of the plane, at the scale of the transformation, then that image in perspective. The
        // image is on the pixels of the canvas, so the result is the one of the affine transformation, up to rounding.
        var affine = new AffineTransform(2, 0, 0, 2, 4, 2);
        var projective = new ProjectiveTransform(2, 0, 1e-9, 0, 2, 0, 4, 2, 1);
        var black = new Rgba32(0, 0, 0, 160);
        var pattern = new PatternBrush(new RectangleD(0, 0, 2, 2), tile => tile.FillRectangle(new Rgba32(200, 30, 30), new RectangleD(0, 0, 1, 1)));
        DrawingAction drawing = canvas =>
        {
            canvas.Shadow(black, new PointD(1, 1.5), 1, shadowed => shadowed.FillRectangle(White, new RectangleD(2, 2, 5, 4)));
            canvas.InnerShadow(black, new PointD(0.5, 0.5), 0.75, shadowed => shadowed.FillRectangle(new Rgba32(30, 200, 30), new RectangleD(8, 1, 4, 6)));
            canvas.Blur(0.8, blurred => blurred.FillRectangle(new Rgba32(30, 30, 200), new RectangleD(2, 8, 4, 3)));
            canvas.FillRectangle(pattern, new RectangleD(8, 8, 4, 3));
        };

        using var expected = new Image<Rgba32>(32, 28, new Rgba32(240, 240, 240));
        using var actual = new Image<Rgba32>(32, 28, new Rgba32(240, 240, 240));
        expected.Draw(canvas => canvas.Transform(affine, drawing), Ct);
        actual.Draw(canvas => canvas.Transform(projective, drawing), Ct);
        var left = DrawingTestSupport.ReadSamples(expected.Frames[0]);
        var right = DrawingTestSupport.ReadSamples(actual.Frames[0]);
        for (var i = 0; i < left.Length; i++)
        {
            Assert.InRange(right[i], left[i] - 2, left[i] + 2, message: $"sample {i}");
        }

        // The canvas of the callback is the canvas, whatever it is drawn on
        actual.Draw(canvas => canvas.Transform(projective, inner => inner.Shadow(black, default, 1, shadowed => Assert.Equal((32, 28), (shadowed.Width, shadowed.Height)))), Ct);

        // What the image of the plane enlarges beyond the largest coordinate is cut, as in perspective, not rejected:
        // a triangle 9 million pixels long, twice as long on the image
        var triangle = new VectorPathBuilder().MoveTo(0, 0).LineTo(9000000, 0).LineTo(0, 5).Close().Build();
        using var direct = new Image<Rgba32>(32, 28);
        using var filtered = new Image<Rgba32>(32, 28);
        direct.Draw(canvas => canvas.Transform(projective, inner => inner.Fill(White, triangle)), Ct);
        filtered.Draw(canvas => canvas.Transform(projective, inner => inner.Filter(new BlurFilter(0), layer => layer.Fill(White, triangle))), Ct);
        left = DrawingTestSupport.ReadSamples(direct.Frames[0]);
        right = DrawingTestSupport.ReadSamples(filtered.Frames[0]);
        Assert.Equal(255, left[((5 * 32) + 6) * 4 + 3]);
        for (var i = 0; i < left.Length; i++)
        {
            Assert.InRange(right[i], left[i] - 2, left[i] + 2, message: $"sample {i}");
        }
    }

    [Theory]
    [InlineData(50)]
    [InlineData(55)]
    [InlineData(60)]
    [InlineData(70)]
    [InlineData(80)]
    public void AShadowUnderAStrongPerspectiveDoesNotHideWhatCastsIt(double degrees)
    {
        // A card in the middle of the canvas, turned around its horizontal axis and seen from 400 units: from 54 degrees,
        // the canvas shows the horizon of its plane
        var angle = degrees * Math.PI / 180;
        var (sine, cosine) = (Math.Sin(angle), Math.Cos(angle));
        var transform = new ProjectiveTransform(1, 0, 0, 0, 1, 0, -400, -300, 1)
            .Then(new ProjectiveTransform(1, 0, 0, 0, cosine, -sine / 400, 0, 0, 1))
            .Then(new ProjectiveTransform(1, 0, 0, 0, 1, 0, 400, 300, 1));
        var red = new Rgba32(255, 0, 0);
        var card = new RectangleD(300, 225, 200, 150);
        var alone = Count(canvas => canvas.FillRectangle(red, card));
        Assert.InRange(alone, 5000, 30000);

        // The edges of the card are less sharp on the image of the plane, at a quarter of its resolution at least
        Assert.InRange(Count(canvas => canvas.Shadow(new Rgba32(0, 0, 0, 160), new PointD(4, 6), 5, shadowed => shadowed.FillRectangle(red, card))), alone * 0.93, alone * 1.07);
        Assert.InRange(Count(canvas => canvas.Blur(0.5, blurred => blurred.FillRectangle(red, card))), alone * 0.93, alone * 1.07);
        Assert.InRange(Count(canvas => canvas.Filter(new BlurFilter(0), layer => layer.FillRectangle(red, card))), alone * 0.93, alone * 1.07);

        int Count(DrawingAction drawing)
        {
            using var image = new Image<Rgba32>(800, 600);
            image.Draw(canvas => canvas.Transform(transform, drawing), Ct);
            var count = 0;
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    if (image.Frames[0][x, y] is { R: >= 128, A: >= 128 })
                    {
                        count++;
                    }
                }
            }

            return count;
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Masks
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AMaskKeepsADrawingInProportionToItsAlphaOrToItsLuminance()
    {
        var red = new Rgba32(255, 0, 0);

        // By its alpha, whatever its colors: a blue at half its opacity keeps half of the red
        using var image = new Image<Rgba32>(4, 2);
        image.Draw(canvas => canvas.Mask(mask => mask.FillRectangle(new Rgba32(0, 0, 255, 128), new Rectangle(1, 0, 2, 2)), content => content.Fill(red)), Ct);
        Assert.Equal([default, new Rgba32(255, 0, 0, 128), new Rgba32(255, 0, 0, 128), default], Enumerable.Range(0, 4).Select(x => image.Frames[0][x, 1]));

        // By its luminance: the luma of each color times its alpha. White keeps, black removes; the gray 128 and a
        // white at half its opacity keep 128 of 255; red has the luma round(0.2126 * 255) = 54.
        Rgba32[] colors = [new(255, 255, 255), new(0, 0, 0), new(128, 128, 128), new(255, 255, 255, 128), default, new(255, 0, 0)];
        using var luminance = new Image<Rgba32>(6, 1);
        luminance.Draw(
            canvas => canvas.Mask(
                mask =>
                {
                    for (var x = 0; x < colors.Length; x++)
                    {
                        mask.FillRectangle(colors[x], new Rectangle(x, 0, 1, 1));
                    }
                },
                content => content.Fill(red),
                MaskMode.Luminance),
            Ct);
        Assert.Equal([255, 0, 128, 128, 0, 54], Enumerable.Range(0, 6).Select(x => (int)luminance.Frames[0][x, 0].A));
        Assert.Equal(new Rgba32(255, 0, 0, 54), luminance.Frames[0][5, 0]);
        Assert.Equal(default, luminance.Frames[0][1, 0]);

        // On a 16-bit canvas, the layers have 16-bit samples
        using var wide = new Image<Rgba64>(2, 1);
        wide.Draw(new Rgba64(65535, 0, 0), static (canvas, color) => canvas.Mask(
            color,
            static (mask, _) => mask.FillRectangle(new Rgba64(32768, 32768, 32768), new Rectangle(0, 0, 1, 1)),
            static (content, color) => content.Fill(color),
            MaskMode.Luminance), Ct);
        Assert.Equal(new Rgba64(65535, 0, 0, 32768), wide.Frames[0][0, 0]);
        Assert.Equal(default, wide.Frames[0][1, 0]);
    }

    [Fact]
    public void AMaskIsALayerKeptByAnotherLayer()
    {
        // A mask by its alpha is what two layers do: the content, and the mask drawn on it with DestinationIn
        var random = new Random(4321);
        var path = new VectorPathBuilder().AddCircle(new PointD(5.25, 4.5), 3.3).Build();
        var gradient = new LinearGradientBrush(new PointD(0, 0), new PointD(10, 0), [new GradientStop(0, new Rgba32(255, 255, 255)), new GradientStop(1, new Rgba32(0, 0, 0, 0))]);
        foreach (var format in PixelFormats.All.Where(format => !PixelFormats.IsCmyk(format)))
        {
            using var expected = DrawingTestSupport.CreateRandom(format, 10, 8, random.Next);
            using var actual = expected.Clone();
            using var clipped = expected.Clone();
            void Content(DrawingCanvas canvas) => canvas.FillEllipse(new Rgba32(40, 200, 90, 220), new PointD(5, 4), 4.6, 3.1);
            void Shape(DrawingCanvas canvas)
            {
                canvas.Fill(gradient, path);
                canvas.StrokeLine(new Pen(new Rgba32(1, 2, 3, 99), 1.5), new PointD(0, 7), new PointD(10, 1));
            }

            expected.Draw(
                canvas => canvas.Layer(1, layer =>
                {
                    Content(layer);
                    layer.Layer(1, Shape, CompositeMode.DestinationIn);
                }),
                Ct);
            actual.Draw(canvas => canvas.Mask(Shape, Content), Ct);
            Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(actual.Frames[0]));

            // A clip applies to the result, and a mask inside a mask to its content
            var before = DrawingTestSupport.ReadSamples(clipped.Frames[0]);
            clipped.Draw(canvas => canvas.Clip(new Rectangle(3, 2, 4, 4), inner => inner.Mask(Shape, content => content.Mask(Shape, Content, MaskMode.Luminance))), Ct);
            var after = DrawingTestSupport.ReadSamples(clipped.Frames[0]);
            var channels = after.Length / 80;
            for (var i = 0; i < after.Length; i++)
            {
                var (x, y) = (i / channels % 10, i / channels / 10);
                if (x is < 3 or >= 7 || y is < 2 or >= 6)
                {
                    Assert.Equal(before[i], after[i]);
                }
            }

            Assert.NotEqual(before, after);
        }
    }

    [Fact]
    public void AMaskValidatesItsArgumentsAndDrawsNothingWhenACallbackFails()
    {
        using var image = NewAnimation();
        var before = CopyAll(image);
        image.Draw(
            canvas =>
            {
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Mask(null!, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Mask(static _ => Assert.Fail("The callback ran."), null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Mask(1, null!, static (_, _) => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Mask(1, static (_, _) => Assert.Fail("The callback ran."), null!));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Mask(static _ => Assert.Fail("The callback ran."), static _ => Assert.Fail("The callback ran."), (MaskMode)2));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Mask(1, static (_, _) => Assert.Fail("The callback ran."), static (_, _) => Assert.Fail("The callback ran."), (MaskMode)(-1)));
                AssertThrows<InvalidOperationException>(canvas, static canvas => canvas.Mask(static _ => throw new InvalidOperationException("mask"), static content => content.Fill(White)));
                AssertThrows<InvalidOperationException>(canvas, static canvas => canvas.Mask(static mask => mask.Fill(White), static _ => throw new InvalidOperationException("content")));
            },
            Ct);
        Assert.Equal(before, CopyAll(image));

        // Nothing is left of the masks that failed: the next drawing is drawn on the frames
        image.Draw(static canvas => canvas.Mask(static mask => mask.FillRectangle(White, new Rectangle(0, 0, 1, 1)), static content => content.Fill(new Rgba32(9, 8, 7))), Ct);
        Assert.Equal(new Rgba32(9, 8, 7), image.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(9, 8, 7), image.Frames[1][0, 0]);
        Assert.Equal(new Rgba32(9, 8, 7), image.PosterFrame![0, 0]);
        Assert.Equal(before[0].AsSpan(4).ToArray(), DrawingTestSupport.ReadSamples(image.Frames[0]).AsSpan(4).ToArray());
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Blurs
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ABlurredDrawingIsSpreadByTheWeightsOfABell()
    {
        // One opaque pixel blurred with a deviation of 1: its alpha is spread by the products of the weights 0.004433,
        // 0.054006, 0.242036 and 0.399050 of its row and of its column. In its row, 255 times 0.399050 times each:
        // 0.45, 5.5, 24.6, 40.6; on the diagonal, the squares: 0.005, 0.74, 14.9, 40.6. The color is not spread thinner:
        // it is the blue of the pixel wherever something of it is.
        var blue = new Rgba32(0, 0, 255);
        using var image = new Image<Rgba32>(7, 7);
        image.Draw(canvas => canvas.Blur(1, layer => layer.FillRectangle(blue, new Rectangle(3, 3, 1, 1))), Ct);
        Assert.Equal([0, 5, 25, 41, 25, 5, 0], Enumerable.Range(0, 7).Select(x => (int)image.Frames[0][x, 3].A));
        Assert.Equal([0, 5, 25, 41, 25, 5, 0], Enumerable.Range(0, 7).Select(y => (int)image.Frames[0][3, y].A));
        Assert.Equal([0, 1, 15, 41, 15, 1, 0], Enumerable.Range(0, 7).Select(i => (int)image.Frames[0][i, i].A));
        Assert.Equal(new Rgba32(0, 0, 255, 25), image.Frames[0][2, 3]);
        Assert.Equal(default, image.Frames[0][0, 3]);

        // Without deviation, the drawing is drawn as it is; with the state overload too
        using var sharp = new Image<Rgba32>(7, 7);
        sharp.Draw(blue, static (canvas, color) => canvas.Blur(0, color, static (layer, color) => layer.FillRectangle(color, new Rectangle(3, 3, 1, 1))), Ct);
        Assert.Equal(blue, sharp.Frames[0][3, 3]);
        Assert.Single(DrawingTestSupport.ReadSamples(sharp.Frames[0]).Chunk(4), pixel => pixel[3] != 0);

        // A drawing that covers the canvas continues beyond its edges: nothing of it fades along them
        var random = new Random(77);
        foreach (var format in PixelFormats.All.Where(format => !PixelFormats.IsCmyk(format)))
        {
            using var full = DrawingTestSupport.CreateRandom(format, 9, 5, random.Next);
            using var expected = full.Clone();
            var color = new Rgba64(40000, 12345, 999, 65535);
            full.Draw(canvas => canvas.Blur(2.5, layer => layer.Fill(color)), Ct);
            expected.Draw(canvas => canvas.Fill(color), Ct);
            Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(full.Frames[0]));
        }

        // A clip applies to the result: what is drawn around it still spreads into it
        using var clipped = new Image<Rgba32>(7, 7);
        clipped.Draw(canvas => canvas.Clip(new Rectangle(0, 0, 3, 7), inner => inner.Blur(1, layer => layer.FillRectangle(blue, new Rectangle(3, 3, 1, 1)))), Ct);
        Assert.Equal([0, 5, 25, 0, 0, 0, 0], Enumerable.Range(0, 7).Select(x => (int)clipped.Frames[0][x, 3].A));

        // A transformation enlarges the blur with the drawing: twice the size, twice the deviation
        using var direct = new Image<Rgba32>(20, 20);
        direct.Draw(canvas => canvas.Blur(2, layer => layer.FillRectangle(blue, new Rectangle(8, 8, 4, 4))), Ct);
        using var scaled = new Image<Rgba32>(20, 20);
        scaled.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), inner => inner.Blur(1, layer => layer.FillRectangle(blue, new Rectangle(4, 4, 2, 2)))), Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(direct.Frames[0]), DrawingTestSupport.ReadSamples(scaled.Frames[0]));
    }

    [Fact]
    public void TheBackdropIsBlurredWhereTheClipLetsADrawingThrough()
    {
        // On opaque pixels, the blur of the whole canvas is the Gaussian blur of the image, to one unit: both read the
        // pixels beyond the edges as the pixels on the edges
        var random = new Random(2468);
        foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Gray8, PixelFormat.Gray16 })
        {
            using var image = DrawingTestSupport.CreateRandom(format, 16, 12, random.Next);
            using var reference = image.Clone();
            using var clipped = image.Clone();
            var before = DrawingTestSupport.ReadSamples(image.Frames[0]);
            reference.GaussianBlur(1.5, cancellationToken: Ct);
            image.Draw(canvas => canvas.BlurBackdrop(1.5), Ct);
            var expected = DrawingTestSupport.ReadSamples(reference.Frames[0]);
            var actual = DrawingTestSupport.ReadSamples(image.Frames[0]);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.InRange(actual[i], expected[i] - 1, expected[i] + 1, message: $"{format}, sample {i}");
            }

            // Inside a clip, the pixels of the clip get the same blur, which reads the pixels around the clip, and the
            // others are untouched
            clipped.Draw(canvas => canvas.Clip(new Rectangle(4, 3, 7, 5), inner => inner.BlurBackdrop(1.5)), Ct);
            var partial = DrawingTestSupport.ReadSamples(clipped.Frames[0]);
            var channels = partial.Length / (16 * 12);
            for (var i = 0; i < partial.Length; i++)
            {
                var (x, y) = (i / channels % 16, i / channels / 16);
                Assert.Equal(x is >= 4 and < 11 && y is >= 3 and < 8 ? actual[i] : before[i], partial[i]);
            }
        }

        // The edge of a clip is antialiased: a pixel that is half inside is half way to its blur
        using var edge = new Image<Gray8>(8, 1);
        for (var x = 0; x < 8; x++)
        {
            edge.Frames[0][x, 0] = new Gray8((byte)(x < 4 ? 0 : 200));
        }

        using var whole = edge.Clone();
        whole.Draw(static canvas => canvas.BlurBackdrop(1), Ct);
        edge.Draw(static canvas => canvas.Clip(new RectangleD(0, 0, 4.5, 1), static inner => inner.BlurBackdrop(1)), Ct);
        Assert.Equal(whole.Frames[0][3, 0], edge.Frames[0][3, 0]);
        Assert.InRange(edge.Frames[0][4, 0].Value, ((200 + whole.Frames[0][4, 0].Value) / 2) - 1, ((200 + whole.Frames[0][4, 0].Value) / 2) + 1);
        Assert.Equal(new Gray8(200), edge.Frames[0][5, 0]);

        // Transparent pixels do not darken their neighbors, and every frame is blurred
        using var animation = new Image<Rgba32>(7, 7);
        animation.AppendFrame();
        animation.Frames[0][3, 3] = new Rgba32(255, 0, 0);
        animation.Frames[1][3, 3] = new Rgba32(0, 255, 0);
        animation.Draw(static canvas => canvas.BlurBackdrop(1), Ct);
        Assert.Equal([0, 5, 25, 41, 25, 5, 0], Enumerable.Range(0, 7).Select(x => (int)animation.Frames[0][x, 3].A));
        Assert.Equal(new Rgba32(255, 0, 0, 25), animation.Frames[0][2, 3]);
        Assert.Equal(new Rgba32(0, 255, 0, 25), animation.Frames[1][3, 2]);

        // In a layer, what is blurred is what the layer holds: blurring a layer as it ends is the same
        using var layered = new Image<Rgba32>(9, 9, new Rgba32(10, 20, 30));
        using var blurred = layered.Clone();
        layered.Draw(
            static canvas => canvas.Layer(1, static layer =>
            {
                layer.FillRectangle(new Rgba32(200, 100, 0), new Rectangle(3, 3, 3, 2));
                layer.BlurBackdrop(1.25);
            }),
            Ct);
        blurred.Draw(static canvas => canvas.Blur(1.25, static layer => layer.FillRectangle(new Rgba32(200, 100, 0), new Rectangle(3, 3, 3, 2))), Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(blurred.Frames[0]), DrawingTestSupport.ReadSamples(layered.Frames[0]));

        // Uniform pixels stay what they are, and a blur without deviation changes nothing
        using var uniform = new Image<Rgba64>(6, 6, new Rgba64(1234, 40000, 65535, 30000));
        uniform.Draw(
            static canvas =>
            {
                canvas.BlurBackdrop(3);
                canvas.BlurBackdrop(0);
            },
            Ct);
        Assert.All(Enumerable.Range(0, 36), i => Assert.Equal(new Rgba64(1234, 40000, 65535, 30000), uniform.Frames[0][i % 6, i / 6]));
    }

    [Fact]
    public void ABlurValidatesItsArgumentsAndIsChargedToTheImage()
    {
        using var image = NewAnimation();
        var before = CopyAll(image);
        var live = image.Owner.Scope.LiveBytes;
        image.Draw(
            canvas =>
            {
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Blur(1, null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Blur(1, 1, null!));
                AssertThrows<ArgumentException>(canvas, static canvas => canvas.Blur(double.NaN, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Blur(-1, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Blur(10001, 1, static (_, _) => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentException>(canvas, static canvas => canvas.BlurBackdrop(double.PositiveInfinity));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.BlurBackdrop(-0.5));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.BlurBackdrop(10001));
                AssertThrows<InvalidOperationException>(canvas, static canvas => canvas.Blur(2, static layer =>
                {
                    layer.Fill(White);
                    throw new InvalidOperationException("layer");
                }));
            },
            Ct);
        Assert.Equal(before, CopyAll(image));
        Assert.Equal(live, image.Owner.Scope.LiveBytes);

        // A blur that would exceed the limit changes no pixel: room for the pixels and for the scratch of the frame
        // size, not for the rows a blur keeps
        using var probe = new Image<Rgba32>(64, 64, new Rgba32(1, 2, 3), ImageConfiguration.Default);
        long session = 0;
        probe.Draw(_ => session = probe.Owner.Scope.LiveBytes, Ct);
        using var limited = new Image<Rgba32>(64, 64, new Rgba32(1, 2, 3), new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = session + 4096 } });
        limited.Frames[0][5, 5] = new Rgba32(255, 255, 255);
        var pixels = DrawingTestSupport.ReadSamples(limited.Frames[0]);
        Assert.Throws<ImageResourceLimitException>(() => limited.Draw(static canvas => canvas.BlurBackdrop(40), Ct));
        Assert.Throws<ImageResourceLimitException>(() => limited.Draw(static canvas => canvas.Blur(40, static layer => layer.Fill(White)), Ct));
        Assert.Equal(pixels, DrawingTestSupport.ReadSamples(limited.Frames[0]));
        Assert.Equal(0, limited.Owner.ActiveLeaseCount);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Inner shadows
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AnInnerShadowIsCastOnADrawingByWhatIsAroundIt()
    {
        var white = new Rgba32(255, 255, 255);
        var black = new Rgba32(0, 0, 0);

        // Without blur, the shadow is what is around the drawing, moved: two columns along the left side of the rectangle
        using var image = new Image<Rgba32>(10, 6);
        image.Draw(canvas => canvas.InnerShadow(black, new PointD(2, 0), 0, layer => layer.FillRectangle(white, new Rectangle(2, 1, 6, 4))), Ct);
        for (var y = 0; y < 6; y++)
        {
            for (var x = 0; x < 10; x++)
            {
                var expected = x is < 2 or >= 8 || y is < 1 or >= 5 ? default : x < 4 ? black : white;
                Assert.Equal(expected, image.Frames[0][x, y]);
            }
        }

        // With a blur of deviation 1, a pixel is shadowed by the weights of the columns of its row that are not in the
        // drawing: 0.3005 for the first column of a bar (255 * 0.6995 = 178), then 0.0584 (240) and 0.0044 (254). The
        // bar continues beyond the top and the bottom of the canvas: no shadow comes from there.
        using var bar = new Image<Rgba32>(14, 4);
        bar.Draw(canvas => canvas.InnerShadow(black, default, 1, 0, static (layer, _) => layer.FillRectangle(new Rgba32(255, 255, 255), new Rectangle(3, 0, 8, 4))), Ct);
        for (var y = 0; y < 4; y++)
        {
            Assert.Equal([0, 0, 0, 178, 240, 254, 255, 255, 254, 240, 178, 0, 0, 0], Enumerable.Range(0, 14).Select(x => (int)bar.Frames[0][x, y].R));
            Assert.Equal([0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0, 0], Enumerable.Range(0, 14).Select(x => (int)bar.Frames[0][x, y].A));
        }

        // The alpha of the drawing is kept, and the color of the shadow is the one that is given, at its opacity: 128
        // of 255 where the shadow is whole. A translucent drawing is shadowed all over by what it lacks of opacity,
        // 155 of 255 here: the red is mixed at (155 / 255) (128 / 255) = 0.305 -> 77.8, and the blue is left at 177.2
        using var translucent = new Image<Rgba32>(10, 6);
        translucent.Draw(canvas => canvas.InnerShadow(new Rgba32(255, 0, 0, 128), new PointD(2, 0), 0, layer => layer.FillRectangle(new Rgba32(0, 0, 255, 100), new Rectangle(2, 1, 6, 4))), Ct);
        Assert.Equal(new Rgba32(128, 0, 127, 100), translucent.Frames[0][2, 2]);
        Assert.Equal(new Rgba32(78, 0, 177, 100), translucent.Frames[0][5, 2]);
        Assert.Equal(default, translucent.Frames[0][1, 2]);

        // A drawing that covers the canvas has nothing around it
        using var full = NewAnimation();
        full.Draw(canvas => canvas.InnerShadow(black, new PointD(1, 1), 2, layer => layer.Fill(white)), Ct);
        Assert.All(CopyAll(full), samples => Assert.All(samples, sample => Assert.Equal(255, sample)));

        // A shadow that fails draws nothing, and its arguments are those of a shadow
        using var failed = NewAnimation();
        var before = CopyAll(failed);
        failed.Draw(
            canvas =>
            {
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.InnerShadow(default, default, 1, null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.InnerShadow(default, default, 1, 1, null!));
                AssertThrows<ArgumentException>(canvas, static canvas => canvas.InnerShadow(default, new PointD(double.NaN, 0), 1, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.InnerShadow(default, default, -1, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.InnerShadow(default, default, 10001, 1, static (_, _) => Assert.Fail("The callback ran.")));
                AssertThrows<InvalidOperationException>(canvas, static canvas => canvas.InnerShadow(new Rgba32(0, 0, 0), new PointD(1, 0), 1, static layer =>
                {
                    layer.Fill(White);
                    throw new InvalidOperationException("layer");
                }));
            },
            Ct);
        Assert.Equal(before, CopyAll(failed));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Antialiasing and the space of compositing
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AFinerToleranceBringsTheChordsOfACurveCloserToIt()
    {
        // The area of a disk of radius 20 is 1256.6 pixels. Its chords stay within 1/16 of a pixel of the circle by
        // default, and its polygon misses 2 pixels of it; within 1/1024, almost nothing.
        var exact = Math.PI * 400;
        Assert.InRange(exact - Area(canvas => canvas.FillCircle(White, new PointD(25, 25), 20)), 1, 4);
        Assert.InRange(exact - Area(canvas => canvas.Flattening(1.0 / 1024, inner => inner.FillCircle(White, new PointD(25, 25), 20))), -0.3, 0.3);

        // So do strokes, their round joins and caps, and texts on a path; the canvas has its tolerance again after the callback
        var pen = new Pen(White, 6) { LineCap = LineCap.Round };
        var arc = new VectorPathBuilder().AddArc(new PointD(25, 25), 15, 15, 0, 180).Build();
        var coarse = Area(canvas => canvas.Stroke(pen, arc));
        var fine = Area(canvas => canvas.Flattening(1.0 / 256, inner => inner.Stroke(pen, arc)));
        Assert.True(fine > coarse, $"{fine} {coarse}");
        Assert.Equal(coarse, Area(canvas =>
        {
            canvas.Flattening(1.0 / 256, static _ => { });
            canvas.Stroke(pen, arc);
        }));

        using var image = new Image<Rgba32>(4, 4);
        image.Draw(
            canvas =>
            {
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Flattening(1.0 / 2048, static _ => { }));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Flattening(0.125, static _ => { }));
                AssertThrows<ArgumentException>(canvas, static canvas => canvas.Flattening(double.NaN, static _ => { }));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Flattening(1.0 / 64, null!));
            },
            Ct);

        static double Area(DrawingAction action)
        {
            using var image = new Image<Rgba64>(50, 50);
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]).Chunk(4).Sum(pixel => pixel[3] / 65535.0);
        }
    }

    [Theory]
    [InlineData(3, 9)]
    [InlineData(128, 257)]
    public void WithoutAntialiasingAPixelIsPaintedWhenItsCenterIsInside(int minPoints, int maxPoints)
    {
        // Random polygons on a grid of a quarter of a pixel, whose sides often go through the centers of pixels, with
        // both fill rules. The oracle counts, in integers, the sides that cross the row of centers (top excluded,
        // bottom included) strictly on the left of each center.
        var random = new Random(12);
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var points = new (int X, int Y)[random.Next(minPoints, maxPoints)];
            for (var i = 0; i < points.Length; i++)
            {
                points[i] = (random.Next(-8, 4 * 12 + 8), random.Next(-8, 4 * 10 + 8));
            }

            var fillRule = random.Next(2) == 0 ? FillRule.NonZero : FillRule.EvenOdd;
            var builder = new VectorPathBuilder().MoveTo(points[0].X / 4.0, points[0].Y / 4.0);
            foreach (var point in points.AsSpan(1))
            {
                builder.LineTo(point.X / 4.0, point.Y / 4.0);
            }

            var path = builder.Close().Build();
            using var image = new Image<Gray8>(12, 10, new Gray8(0));
            image.Draw(canvas => canvas.Antialiasing(enabled: false, hard => hard.Fill(White, path, fillRule)), Ct);
            for (var y = 0; y < 10; y++)
            {
                for (var x = 0; x < 12; x++)
                {
                    var expected = IsCenterInside(points, (4 * x) + 2, (4 * y) + 2, fillRule) ? 255 : 0;
                    Assert.Equal(expected, (int)image.Frames[0][x, y].Value, message: $"iteration {iteration}, pixel ({x}, {y})");
                }
            }
        }

        static bool IsCenterInside((int X, int Y)[] points, long centerX, long centerY, FillRule fillRule)
        {
            var winding = 0;
            for (var i = 0; i < points.Length; i++)
            {
                var (x0, y0) = points[i];
                var (x1, y1) = points[(i + 1) % points.Length];
                var direction = 1;
                if (y0 > y1)
                {
                    (x0, y0, x1, y1) = (x1, y1, x0, y0);
                    direction = -1;
                }

                // The crossing x0 + (cy - y0) (x1 - x0) / (y1 - y0), strictly on the left of the center
                if (y0 < centerY && centerY <= y1 && ((long)x0 * (y1 - y0)) + ((centerY - y0) * (x1 - x0)) < centerX * (y1 - y0))
                {
                    winding += direction;
                }
            }

            return fillRule == FillRule.EvenOdd ? (winding & 1) != 0 : winding != 0;
        }
    }

    [Theory]
    [InlineData(FillRule.NonZero, false)]
    [InlineData(FillRule.EvenOdd, false)]
    [InlineData(FillRule.NonZero, true)]
    [InlineData(FillRule.EvenOdd, true)]
    public void ManyCoincidentAliasedCrossingsAreIndependentOfContourOrder(FillRule fillRule, bool clip)
    {
        const int Count = 256;
        var order = Enumerable.Range(0, Count).ToArray();
        var random = new Random(3754);
        for (var iteration = 0; iteration < 3; iteration++)
        {
            if (iteration == 1)
            {
                Array.Reverse(order);
            }
            else if (iteration == 2)
            {
                random.Shuffle(order);
            }

            var builder = new VectorPathBuilder();
            foreach (var i in order)
            {
                var left = (i % 16) + 0.5;
                var top = (i % 4) + 0.5;
                PointD[] points = [new(left, top), new(left + 3, top), new(left + 3, top + 5), new(left, top + 5)];
                if (i % 3 == 0)
                {
                    Array.Reverse(points);
                }

                builder.AddPolygon(points);
            }

            var path = builder.Build();
            using var image = new Image<Gray8>(20, 10, new Gray8(0));
            image.Draw(canvas => canvas.Antialiasing(enabled: false, hard =>
            {
                if (clip)
                {
                    hard.Clip(path, clipped => clipped.Fill(White), fillRule);
                }
                else
                {
                    hard.Fill(White, path, fillRule);
                }
            }), Ct);

            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    var winding = 0;
                    for (var i = 0; i < Count; i++)
                    {
                        if (x > i % 16 && x <= (i % 16) + 3 && y > i % 4 && y <= (i % 4) + 5)
                        {
                            winding += i % 3 == 0 ? -1 : 1;
                        }
                    }

                    var inside = fillRule == FillRule.NonZero ? winding != 0 : (winding & 1) != 0;
                    Assert.Equal(inside ? 255 : 0, (int)image.Frames[0][x, y].Value);
                }
            }
        }
    }

    [Fact]
    public void WithoutAntialiasingAPixelIsPaintedEntirelyOrNotAtAll()
    {
        // A pixel is painted when its center is inside, as browsers draw hard edges. A rectangle from 0.4 to 10.4
        // contains the centers of the pixels 0 to 9. From 0.5 to 10.5, the center of the first pixel is on its left side,
        // outside, and the one of the pixel 10 on its right side, inside: the pixels 1 to 10, as positions rounded half up.
        using var image = new Image<Gray8>(12, 4, new Gray8(0));
        image.Draw(
            canvas =>
            {
                canvas.Antialiasing(enabled: false, hard =>
                {
                    hard.FillRectangle(White, new RectangleD(0.4, 0, 10, 1));
                    hard.FillRectangle(White, new RectangleD(0.5, 1, 10, 1));

                    // Antialiasing can be turned on again inside
                    hard.Antialiasing(enabled: true, 0.4, static (soft, left) => soft.FillRectangle(White, new RectangleD(left, 2, 10, 1)));
                });

                // And it is on again after the callback
                canvas.FillRectangle(White, new RectangleD(0.4, 3, 10, 1));
            },
            Ct);
        Assert.Equal([255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0], Enumerable.Range(0, 12).Select(x => (int)image.Frames[0][x, 0].Value));
        Assert.Equal([0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0], Enumerable.Range(0, 12).Select(x => (int)image.Frames[0][x, 1].Value));
        Assert.Equal([153, 255, 255, 255, 255, 255, 255, 255, 255, 255, 102, 0], Enumerable.Range(0, 12).Select(x => (int)image.Frames[0][x, 2].Value));
        Assert.Equal([153, 255, 255, 255, 255, 255, 255, 255, 255, 255, 102, 0], Enumerable.Range(0, 12).Select(x => (int)image.Frames[0][x, 3].Value));

        // Any shape, stroke or clip: every pixel is the paint or what it was
        using var shapes = new Image<Rgb24>(40, 40, new Rgb24(10, 20, 30));
        var paint = new Rgba32(200, 100, 50);
        shapes.Draw(
            canvas => canvas.Antialiasing(enabled: false, hard =>
            {
                hard.FillEllipse(paint, new PointD(24.3, 17.6), 11.4, 6.7);
                hard.StrokeLine(new Pen(paint, 2.5) { LineCap = LineCap.Round }, new PointD(2.2, 36.1), new PointD(37.4, 33.3));
                hard.Clip(new VectorPathBuilder().AddCircle(new PointD(6.4, 6.2), 4.7).Build(), clipped => clipped.Fill(paint));
            }),
            Ct);
        var samples = DrawingTestSupport.ReadSamples(shapes.Frames[0]).Chunk(3).ToArray();
        Assert.All(samples, pixel => Assert.True(pixel is [200, 100, 50] or [10, 20, 30], string.Join(' ', pixel)));
        Assert.Contains(samples, pixel => pixel is [200, 100, 50]);

        // A disk has the pixels of its area, to a part of those its edge goes through
        using var disk = new Image<Gray8>(40, 40, new Gray8(0));
        disk.Draw(static canvas => canvas.Antialiasing(enabled: false, static hard => hard.FillCircle(White, new PointD(20.3, 19.6), 12.4)), Ct);
        var painted = DrawingTestSupport.ReadSamples(disk.Frames[0]);
        Assert.All(painted, sample => Assert.True(sample is 0 or 255));
        Assert.InRange(painted.Count(sample => sample == 255), (Math.PI * 12.4 * 12.4) - 12, (Math.PI * 12.4 * 12.4) + 12);

        // What is not an edge is unchanged: the opacity of a paint, and a clip that started with antialiasing
        using var opacity = new Image<Gray8>(3, 1, new Gray8(0));
        opacity.Draw(
            canvas => canvas.Clip(new RectangleD(0, 0, 1.6, 1), clipped => clipped.Antialiasing(enabled: false, hard =>
            {
                hard.Fill(new Rgba32(255, 255, 255, 128));

                // A line 0.4 wide on the centers of the row covers all of them: white, through the antialiased clip
                hard.StrokeLine(new Pen(White, 0.4), new PointD(0, 0.5), new PointD(3, 0.5));
            })),
            Ct);
        Assert.Equal([255, 184, 0], Enumerable.Range(0, 3).Select(x => (int)opacity.Frames[0][x, 0].Value));

        // The rows follow the same rule, and so does a clip that starts without antialiasing: from 0.5 to 2.5 along
        // both axes, the pixels 1 and 2
        using var clip = new Image<Gray8>(4, 4, new Gray8(0));
        clip.Draw(canvas => canvas.Antialiasing(enabled: false, hard => hard.Clip(new RectangleD(0.5, 0.5, 2, 2), clipped => clipped.Fill(White))), Ct);
        Assert.Equal([0, 0, 0, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 0, 0, 0], DrawingTestSupport.ReadSamples(clip.Frames[0]));
        clip.Draw(canvas => canvas.Clear(new Rgba32(0, 0, 0)), Ct);
        clip.Draw(canvas => canvas.Antialiasing(enabled: false, hard => hard.Clip(new VectorPathBuilder().AddRectangle(new RectangleD(0.5, 0.5, 2, 2)).Build(), clipped => clipped.Fill(White))), Ct);
        Assert.Equal([0, 0, 0, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 0, 0, 0], DrawingTestSupport.ReadSamples(clip.Frames[0]));

        // A callback that fails leaves antialiasing as it was
        using var restored = new Image<Gray8>(2, 1, new Gray8(0));
        restored.Draw(
            canvas =>
            {
                AssertThrows<InvalidOperationException>(canvas, static canvas => canvas.Antialiasing(enabled: false, static _ => throw new InvalidOperationException("callback")));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Antialiasing(enabled: false, null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Antialiasing(enabled: false, 1, null!));
                canvas.FillRectangle(White, new RectangleD(0, 0, 1.2, 1));
            },
            Ct);
        Assert.Equal(new Gray8(51), restored.Frames[0][1, 0]);
    }

    [Fact]
    public void InLinearLightPaintsAreMixedAsLightIs()
    {
        // Half of a pixel in white over black. On the stored values: 127.5 -> 128. In linear light, half of the light
        // of white: 1.055 * 0.5^(1 / 2.4) - 0.055 = 0.7354 -> 187.5 -> 188
        using var image = new Image<Rgb24>(3, 1, new Rgb24(0, 0, 0));
        image.Draw(
            canvas =>
            {
                canvas.FillRectangle(White, new RectangleD(0, 0, 0.5, 1));
                canvas.Compositing(CompositingSpace.LinearSrgb, linear =>
                {
                    linear.FillRectangle(White, new RectangleD(1, 0, 0.5, 1));

                    // The stored values again, inside, and with the state overload
                    linear.Compositing(CompositingSpace.Encoded, 2, static (encoded, left) => encoded.FillRectangle(White, new RectangleD(left, 0, 0.5, 1)));
                });
            },
            Ct);
        Assert.Equal([new Rgb24(128, 128, 128), new Rgb24(188, 188, 188), new Rgb24(128, 128, 128)], Enumerable.Range(0, 3).Select(x => image.Frames[0][x, 0]));

        // A red at half its opacity over green: (128, 127, 0) on the stored values, and in linear light the light of
        // each, 128 / 255 of the red and 127 / 255 of the green: (188, 187, 0)
        using var colors = new Image<Rgba32>(2, 1, new Rgba32(0, 255, 0));
        colors.Draw(
            canvas =>
            {
                canvas.FillRectangle(new Rgba32(255, 0, 0, 128), new Rectangle(0, 0, 1, 1));
                canvas.Compositing(CompositingSpace.LinearSrgb, linear => linear.FillRectangle(new Rgba32(255, 0, 0, 128), new Rectangle(1, 0, 1, 1)));
            },
            Ct);
        Assert.Equal(new Rgba32(128, 127, 0), colors.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(188, 187, 0), colors.Frames[0][1, 0]);

        // With 16-bit samples: 0.735357 * 65535 = 48191.6
        using var wide = new Image<Gray16>(1, 1, new Gray16(0));
        wide.Draw(canvas => canvas.Compositing(CompositingSpace.LinearSrgb, linear => linear.FillRectangle(White, new RectangleD(0, 0, 0.5, 1))), Ct);
        Assert.InRange(wide.Frames[0][0, 0].Value, 48191, 48193);
    }

    [Theory]
    [MemberData(nameof(DrawingTestSupport.IntegerFormats), MemberType = typeof(DrawingTestSupport))]
    public void InLinearLightTheExactCasesStayExact(PixelFormat format)
    {
        var random = new Random(1357 + (int)format);
        using var image = DrawingTestSupport.CreateRandom(format, 24, 16, random.Next);
        var before = DrawingTestSupport.ReadSamples(image.Frames[0]);
        var layout = Meziantou.Framework.Imaging.TestHarness.Drawing.ReferencePixelLayout.FromPixelFormat(format);

        // A paint that leaves every pixel as it is writes the samples it read: decoding and encoding a sample gives it back
        image.Draw(
            canvas => canvas.Compositing(CompositingSpace.LinearSrgb, linear =>
            {
                linear.Fill(new SolidBrush(new Rgba32(1, 2, 3)) { CompositeMode = CompositeMode.DestinationIn });
                linear.Fill(new SolidBrush(new Rgba32(200, 100, 50, 0)));
                linear.Fill(new SolidBrush(new Rgba32(200, 100, 50, 0)) { BlendMode = BlendMode.Multiply });
                linear.FillRectangle(new Rgba32(200, 100, 50), new RectangleD(30, 30, 5, 5));
            }),
            Ct);
        Assert.Equal(before, DrawingTestSupport.ReadSamples(image.Frames[0]));

        // An opaque paint that covers pixels entirely writes its color, exactly; the pixels around are untouched
        using var expected = image.Clone();
        var color = new Rgba64(51400, 25700, 12850, 65535);
        expected.Draw(canvas => canvas.FillRectangle(color, new Rectangle(3, 2, 9, 7)), Ct);
        image.Draw(canvas => canvas.Compositing(CompositingSpace.LinearSrgb, linear => linear.FillRectangle(color, new Rectangle(3, 2, 9, 7))), Ct);
        Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(image.Frames[0]));

        // Any paint, operator and blend mode stays within the samples of the format, and transparent pixels stay
        // transparent black or untouched
        image.Draw(
            canvas => canvas.Compositing(CompositingSpace.LinearSrgb, linear =>
            {
                foreach (var mode in Enum.GetValues<CompositeMode>())
                {
                    foreach (var blend in new[] { BlendMode.Normal, BlendMode.Multiply, BlendMode.SoftLight, BlendMode.Luminosity })
                    {
                        var brush = new SolidBrush(new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536))) { CompositeMode = mode, BlendMode = blend };
                        linear.FillEllipse(brush, new PointD(random.Next(24), random.Next(16)), 1 + (random.NextDouble() * 9), 1 + (random.NextDouble() * 7));
                    }
                }
            }),
            Ct);
        var after = DrawingTestSupport.ReadSamples(image.Frames[0]);
        Assert.All(after, sample => Assert.InRange(sample, 0, layout.MaxValue));
        if (layout.HasAlpha)
        {
            for (var i = 0; i < after.Length; i += layout.ChannelCount)
            {
                if (after[i + layout.ColorChannels] == 0 && before[i + layout.ColorChannels] != 0)
                {
                    Assert.Equal(new int[layout.ChannelCount], after.AsSpan(i, layout.ChannelCount).ToArray());
                }
            }
        }
    }

    [Fact]
    public void EverySampleIsItselfThroughLinearLight()
    {
        // Every 16-bit gray level, and every 8-bit one, rewritten by a paint that keeps the pixel: none changes
        using var wide = new Image<Gray16>(256, 256);
        using var narrow = new Image<Gray8>(256, 1);
        for (var i = 0; i < 65536; i++)
        {
            wide.Frames[0][i % 256, i / 256] = new Gray16((ushort)i);
        }

        for (var i = 0; i < 256; i++)
        {
            narrow.Frames[0][i, 0] = new Gray8((byte)i);
        }

        var keep = new SolidBrush(new Rgba32(9, 9, 9)) { CompositeMode = CompositeMode.DestinationIn };
        wide.Draw(canvas => canvas.Compositing(CompositingSpace.LinearSrgb, linear => linear.Fill(keep)), Ct);
        narrow.Draw(canvas => canvas.Compositing(CompositingSpace.LinearSrgb, linear => linear.Fill(keep)), Ct);
        Assert.Equal(Enumerable.Range(0, 65536), DrawingTestSupport.ReadSamples(wide.Frames[0]));
        Assert.Equal(Enumerable.Range(0, 256), DrawingTestSupport.ReadSamples(narrow.Frames[0]));
    }

    [Fact]
    public void LinearLightIsTheLightOfTheTransferFunctionOfTheImage()
    {
        // A profile that only has lookup tables has no function of one channel: no light to combine
        using var image = new Image<Rgb24>(1, 1, new Rgb24(0, 0, 0));
        image.Metadata.IccProfile = IccTestProfiles.RgbLabLut8();
        image.Draw(
            canvas =>
            {
                AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, 1, static (_, _) => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.Compositing((CompositingSpace)2, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Compositing(CompositingSpace.Encoded, 1, null!));

                // The stored values never need the profile
                canvas.Compositing(CompositingSpace.Encoded, static encoded => encoded.FillRectangle(White, new RectangleD(0, 0, 0.5, 1)));
            },
            Ct);
        Assert.Equal(new Rgb24(128, 128, 128), image.Frames[0][0, 0]);

        // Samples that are linear light already are combined as they are
        using var linear = new Image<Rgb24>(1, 1, new Rgb24(0, 0, 0));
        linear.Metadata.TransferFunction = ColorTransferFunction.Linear;
        linear.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.FillRectangle(White, new RectangleD(0, 0, 0.5, 1))), Ct);
        Assert.Equal(new Rgb24(128, 128, 128), linear.Frames[0][0, 0]);

        // Without ICC profile, the transfer characteristics of a CICP description give the function, as for a resize:
        // a gamma of 2.2 encodes half of the light of white as 0.5^(1 / 2.2) = 0.7297 -> 186.08, linear
        // characteristics are light already, and reserved ones have no function
        foreach (var (transfer, expected) in new[] { ((byte)4, 186), ((byte)13, 188), ((byte)2, 188), ((byte)8, 128) })
        {
            using var described = new Image<Rgb24>(1, 1, new Rgb24(0, 0, 0));
            described.Metadata.Cicp = new CicpColorDescription(9, transfer, 0, fullRange: true);
            described.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.FillRectangle(White, new RectangleD(0, 0, 0.5, 1))), Ct);
            Assert.Equal(new Rgb24((byte)expected, (byte)expected, (byte)expected), described.Frames[0][0, 0]);
        }

        using var reserved = new Image<Rgb24>(1, 1, new Rgb24(0, 0, 0));
        reserved.Metadata.Cicp = new CicpColorDescription(1, 3, 0, fullRange: true);
        reserved.Draw(static canvas => AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static _ => Assert.Fail("The callback ran."))), Ct);
        Assert.Equal(new Rgb24(0, 0, 0), reserved.Frames[0][0, 0]);

        // A layer and a shadow are combined in linear light with what is under them. A layer at half its opacity:
        // white over black is 188, as a paint at half its opacity is
        using var layered = new Image<Rgb24>(2, 1, new Rgb24(0, 0, 0));
        layered.Draw(
            static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner =>
            {
                inner.Layer(32768 / 65536.0, static layer => layer.FillRectangle(White, new Rectangle(0, 0, 1, 1)));
                inner.Shadow(new Rgba32(255, 255, 255, 128), new PointD(1, 0), 0, static layer => layer.FillRectangle(new Rgba32(0, 0, 0), new Rectangle(0, 0, 1, 1)));
            }),
            Ct);
        Assert.Equal(new Rgb24(0, 0, 0), layered.Frames[0][0, 0]);
        Assert.Equal(new Rgb24(188, 188, 188), layered.Frames[0][1, 0]);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Color filters
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AColorMatrixGivesEachSampleASumOfTheSamplesOfItsPixel()
    {
        // R' = 0.5 R + 0.25 G + 0.1 A, G' = B, B' = 1 - R, A' = 0.5 A + 0.2, on 8-bit samples:
        //   (200, 100, 40, 255): 100 + 25 + 25.5 = 150.5 -> 151 (halves upward); 40; 255 - 200 = 55; 127.5 + 51 = 178.5 -> 179
        //   (10, 255, 0, 0): 5 + 63.75 = 68.75 -> 69; 0; 245; 51
        var matrix = new ColorMatrix(
        [
            0.5, 0.25, 0, 0.1, 0,
            0, 0, 1, 0, 0,
            -1, 0, 0, 0, 1,
            0, 0, 0, 0.5, 0.2,
        ]);
        Assert.Equal(0.25, matrix[0, 1]);
        Assert.Equal(0.2, matrix[3, 4]);
        Assert.False(matrix.IsIdentity);
        using (var image = new Image<Rgba32>(2, 1))
        {
            image.Frames[0][0, 0] = new Rgba32(200, 100, 40, 255);
            image.Frames[0][1, 0] = new Rgba32(10, 255, 0, 0);
            image.ApplyColorMatrix(matrix, Ct);
            Assert.Equal(new Rgba32(151, 40, 55, 179), image.Frames[0][0, 0]);
            Assert.Equal(new Rgba32(69, 0, 245, 51), image.Frames[0][1, 0]);
        }

        // The same pixel in the other formats: blue first, 16-bit samples (25700 + 6425 + 6553.5 = 38678.5 -> 38679,
        // 10280, 65535 - 51400 = 14135, 32767.5 + 13107 = 45874.5 -> 45875), and without alpha (an alpha of 255, and the result over black:
        // 151 * 179 / 255 = 106, 40 * 179 / 255 = 28.08, 55 * 179 / 255 = 38.6)
        using (var bgra = new Image<Bgra32>(1, 1, new Bgra32(200, 100, 40, 255)))
        using (var wide = new Image<Rgba64>(1, 1, new Rgba64(51400, 25700, 10280, 65535)))
        using (var opaque = new Image<Rgb24>(1, 1, new Rgb24(200, 100, 40)))
        {
            bgra.ApplyColorMatrix(matrix, Ct);
            wide.ApplyColorMatrix(matrix, Ct);
            opaque.Frames[0].ApplyColorMatrix(matrix, Ct);
            Assert.Equal(new Bgra32(151, 40, 55, 179), bgra.Frames[0][0, 0]);
            Assert.Equal(new Rgba64(38679, 10280, 14135, 45875), wide.Frames[0][0, 0]);
            Assert.Equal(new Rgb24(106, 28, 39), opaque.Frames[0][0, 0]);
        }

        // A gray level is red, green and blue, with an alpha of 255, and gets the luma of the result over black:
        // (100, 100, 100, 255) gives (101, 100, 155, 179), whose luma is (2126 * 101 + 7152 * 100 + 722 * 155 + 5000) / 10000 = 104,
        // and 104 * 179 / 255 = 73
        using (var gray = new Image<Gray8>(1, 1, new Gray8(100)))
        using (var gray16 = new Image<Gray16>(1, 1, new Gray16(25700)))
        {
            gray.ApplyColorMatrix(matrix, Ct);
            gray16.ApplyColorMatrix(matrix, Ct);
            Assert.Equal(new Gray8(73), gray.Frames[0][0, 0]);
            Assert.InRange(gray16.Frames[0][0, 0].Value, (73 * 257) - 200, (73 * 257) + 200);
        }

        // The samples are kept between 0 and the largest one, and every pixel gets its samples: the color of a
        // pixel that is, or becomes, fully transparent too
        using (var image = new Image<Rgba32>(3, 1))
        {
            image.Frames[0][0, 0] = new Rgba32(200, 100, 40, 255);
            image.Frames[0][1, 0] = new Rgba32(100, 100, 40, 0);
            image.Frames[0][2, 0] = new Rgba32(3, 100, 250, 128);
            image.ApplyColorMatrix(new ColorMatrix([2, 0, 0, 0, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0.5, 0, 0, 0, 0, 0]), Ct);
            Assert.Equal(new Rgba32(255, 0, 168, 0), image.Frames[0][0, 0]);
            Assert.Equal(new Rgba32(200, 0, 168, 0), image.Frames[0][1, 0]);
            Assert.Equal(new Rgba32(6, 0, 255, 0), image.Frames[0][2, 0]);
            image.ApplyColorMatrix(new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 3, 0.25]), Ct);
            Assert.Equal(new Rgba32(6, 0, 255, 64), image.Frames[0][2, 0]);
            image.ApplyColorMatrix(new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 30, 0]), Ct);
            Assert.Equal(new Rgba32(6, 0, 255, 255), image.Frames[0][2, 0]);
        }

        // The identity changes nothing, in any format, bit for bit
        var random = new Random(11);
        foreach (var format in PixelFormats.All.Where(format => !PixelFormats.IsCmyk(format)))
        {
            using var image = DrawingTestSupport.CreateRandom(format, 9, 5, random.Next);
            var before = DrawingTestSupport.ReadSamples(image.Frames[0]);
            image.ApplyColorMatrix(ColorMatrix.Identity, Ct);
            image.ApplyColorMatrix(new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0]), Ct);
            image.Draw(static canvas => canvas.Filter(ColorMatrix.Identity, static layer => layer.FilterBackdrop(ColorMatrix.Identity)), Ct);
            Assert.Equal(before, DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        Assert.True(ColorMatrix.Identity.IsIdentity);
        Assert.True(new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0]).IsIdentity);
        Assert.Throws<ArgumentException>(() => new ColorMatrix(new double[19]));
        Assert.Throws<ArgumentException>(() => new ColorMatrix(new double[21]));
        Assert.Throws<ArgumentException>(() => new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, double.NaN, 0]));
        Assert.Throws<ArgumentException>(() => new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, double.PositiveInfinity, 0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => matrix[4, 0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => matrix[-1, 0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => matrix[0, 5]);
        Assert.Throws<ArgumentOutOfRangeException>(() => matrix[0, -1]);
    }

    [Fact]
    public void TheReadyMadeColorMatricesAreTheFilterFunctionsOfCss()
    {
        // grayscale(): the luma of the library, with its rounding. The other functions keep the gray levels gray.
        var random = new Random(5);
        foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Bgra32, PixelFormat.Rgb24, PixelFormat.Rgba64 })
        {
            using var expected = DrawingTestSupport.CreateRandom(format, 64, 64, random.Next);
            using var actual = expected.Clone();
            expected.Grayscale(Ct);
            actual.ApplyColorMatrix(ColorMatrix.CreateGrayscale(), Ct);
            Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(actual.Frames[0]));
        }

        // Every sum of the luma coefficients that is half way between two samples goes up, as the integers do
        using (var ties = new Image<Rgb24>(256, 256))
        using (var reference = new Image<Rgb24>(256, 256))
        {
            for (var y = 0; y < 256; y++)
            {
                for (var x = 0; x < 256; x++)
                {
                    ties.Frames[0][x, y] = reference.Frames[0][x, y] = new Rgb24((byte)x, (byte)y, (byte)((x * 7) + (y * 13)));
                }
            }

            reference.Grayscale(Ct);
            ties.ApplyColorMatrix(ColorMatrix.CreateGrayscale(), Ct);
            Assert.Equal(DrawingTestSupport.ReadSamples(reference.Frames[0]), DrawingTestSupport.ReadSamples(ties.Frames[0]));
        }

        // The luma of (200, 100, 40) is 42.52 + 71.52 + 2.888 = 116.93, and half way to it is 158.46, 108.46, 78.46
        var pixel = new Rgba32(200, 100, 40, 128);
        Assert.Equal(new Rgba32(117, 117, 117, 128), Apply(ColorMatrix.CreateGrayscale(), pixel));
        Assert.Equal(new Rgba32(158, 108, 78, 128), Apply(ColorMatrix.CreateGrayscale(0.5), pixel));
        Assert.Equal(pixel, Apply(ColorMatrix.CreateGrayscale(0), pixel));

        // brightness(1.5): 300 is kept at 255, 150, 60. contrast(2): 2 c - 127.5 = 272.5, 72.5 -> 73, -47.5 -> 0
        Assert.Equal(new Rgba32(255, 150, 60, 128), Apply(ColorMatrix.CreateBrightness(1.5), pixel));
        Assert.Equal(new Rgba32(0, 0, 0, 128), Apply(ColorMatrix.CreateBrightness(0), pixel));
        Assert.Equal(new Rgba32(255, 73, 0, 128), Apply(ColorMatrix.CreateContrast(2), pixel));
        Assert.Equal(new Rgba32(128, 128, 128, 128), Apply(ColorMatrix.CreateContrast(0), pixel));

        // invert(): 255 - c; invert(0.25): 0.5 c + 63.75 = 163.75, 113.75, 83.75
        Assert.Equal(new Rgba32(55, 155, 215, 128), Apply(ColorMatrix.CreateInvert(), pixel));
        Assert.Equal(new Rgba32(164, 114, 84, 128), Apply(ColorMatrix.CreateInvert(0.25), pixel));
        Assert.Equal(new Rgba32(128, 128, 128, 128), Apply(ColorMatrix.CreateInvert(0.5), pixel));

        // opacity(0.5): 64; a tint keeps the alpha, multiplied by the one of its color: 128 * 128 / 255 = 64.25
        Assert.Equal(new Rgba32(200, 100, 40, 64), Apply(ColorMatrix.CreateOpacity(0.5), pixel));
        Assert.Equal(new Rgba32(1, 2, 3, 128), Apply(ColorMatrix.CreateTint(new Rgba32(1, 2, 3)), pixel));
        Assert.Equal(new Rgba32(1, 2, 3, 64), Apply(ColorMatrix.CreateTint(new Rgba32(1, 2, 3, 128)), pixel));

        // saturate(0) is the gray level of the coefficients of feColorMatrix: 0.213 * 200 + 0.715 * 100 + 0.072 * 40 = 116.98;
        // saturate(2) moves each color twice as far from it: 2 * 200 - 116.98 = 283, 83.02, -36.98
        Assert.Equal(new Rgba32(117, 117, 117, 128), Apply(ColorMatrix.CreateSaturation(0), pixel));
        Assert.Equal(new Rgba32(255, 83, 0, 128), Apply(ColorMatrix.CreateSaturation(2), pixel));
        Assert.True(ColorMatrix.CreateSaturation(1).IsIdentity);

        // sepia(): 0.393 * 200 + 0.769 * 100 + 0.189 * 40 = 163.06, 0.349 * 200 + 0.686 * 100 + 0.168 * 40 = 145.12,
        // 0.272 * 200 + 0.534 * 100 + 0.131 * 40 = 113.04
        Assert.Equal(new Rgba32(163, 145, 113, 128), Apply(ColorMatrix.CreateSepia(), pixel));
        Assert.Equal(pixel, Apply(ColorMatrix.CreateSepia(0), pixel));

        // hue-rotate(): a turn changes nothing, half a turn is 2 L - c for a luminance L that a gray level keeps, and
        // a third of a turn nearly sends red to green and green to blue (the matrix of the specification is not a
        // rotation of the colors, but of their hues around the gray axis)
        Assert.True(ColorMatrix.CreateHueRotation(0).IsIdentity);
        Assert.True(ColorMatrix.CreateHueRotation(360).IsIdentity);
        Assert.True(ColorMatrix.CreateHueRotation(-720).IsIdentity);
        Assert.Equal(new Rgba32(34, 134, 194, 128), Apply(ColorMatrix.CreateHueRotation(180), pixel));
        Assert.Equal(new Rgba32(90, 90, 90, 255), Apply(ColorMatrix.CreateHueRotation(77), new Rgba32(90, 90, 90)));
        var turned = Apply(ColorMatrix.CreateHueRotation(120), new Rgba32(255, 0, 0));
        Assert.True(turned.G > turned.R && turned.G > turned.B);
        Assert.Equal(Apply(ColorMatrix.CreateHueRotation(90), pixel), Apply(ColorMatrix.CreateHueRotation(450), pixel));

        // Two inks: black is the dark one, white the light one, and a gray is that far between them
        var duotone = ColorMatrix.CreateDuotone(new Rgba32(20, 40, 100), new Rgba32(250, 240, 200, 7));
        Assert.Equal(new Rgba32(20, 40, 100, 255), Apply(duotone, new Rgba32(0, 0, 0)));
        Assert.Equal(new Rgba32(250, 240, 200, 255), Apply(duotone, new Rgba32(255, 255, 255)));
        Assert.Equal(new Rgba32(135, 140, 150, 77), Apply(duotone, new Rgba32(128, 128, 128, 77)), new SampleComparer(1));
        Assert.Equal(Apply(duotone, new Rgba32(0, 255, 0)).R, (byte)Math.Round(20 + (230 * 0.7152), MidpointRounding.AwayFromZero));

        // One matrix made of two is both of them, without the rounding and the clamping in between
        var both = ColorMatrix.CreateBrightness(2).Then(ColorMatrix.CreateInvert());
        Assert.Equal(new Rgba32(0, 55, 175, 128), Apply(both, pixel));
        Assert.Equal(Apply(ColorMatrix.CreateInvert(), Apply(ColorMatrix.CreateBrightness(2), pixel)), Apply(both, pixel));
        Assert.Equal(new Rgba32(110, 255, 255, 128), Apply(ColorMatrix.CreateInvert().Then(ColorMatrix.CreateBrightness(2)), pixel));
        Assert.Same(both, both.Then(ColorMatrix.Identity));
        Assert.Same(both, ColorMatrix.Identity.Then(both));

        // Brighter then darker comes back where clamping in between would not
        Assert.Equal(pixel, Apply(ColorMatrix.CreateBrightness(4).Then(ColorMatrix.CreateBrightness(0.25)), pixel));
        Assert.Equal(new Rgba32(64, 64, 40, 128), Apply(ColorMatrix.CreateBrightness(0.25), Apply(ColorMatrix.CreateBrightness(4), pixel)));

        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateBrightness(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateBrightness(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateContrast(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateSaturation(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateGrayscale(1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateSepia(-0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateInvert(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateOpacity(1.01));
        Assert.Throws<ArgumentException>(() => ColorMatrix.CreateHueRotation(double.NaN));
        Assert.Throws<ArgumentNullException>(() => both.Then(null!));

        static Rgba32 Apply(ColorMatrix matrix, Rgba32 color)
        {
            using var image = new Image<Rgba32>(1, 1, color);
            image.ApplyColorMatrix(matrix, Ct);
            return image.Frames[0][0, 0];
        }
    }

    [Fact]
    public void ThePhotoPresetsAreTheMatricesOfTheirSources()
    {
        // The polaroid() and kodachrome() presets of the ColorMatrixFilter of PixiJS 8.6.6 (src/filters/defaults/color-matrix/ColorMatrixFilter.ts,
        // commit 6f453df5e78fec090294eb57649a8aa9cbdc3825), as published: the same row-by-row layout, the constants on the 0 to 255 scale
        AssertMatrix(
            [
                1.438, -0.062, -0.062, 0, 0,
                -0.122, 1.378, -0.122, 0, 0,
                -0.016, -0.016, 1.483, 0, 0,
                0, 0, 0, 1, 0,
            ],
            ColorMatrix.Polaroid,
            constantScale: 255);
        AssertMatrix(
            [
                1.1285582396593525, -0.3967382283601348, -0.03992559172921793, 0, 63.72958762196502,
                -0.16404339962244616, 1.0835251566291304, -0.05498805115633132, 0, 24.732407896706203,
                -0.16786010706155763, -0.5603416277695248, 1.6014850761964943, 0, 35.62982807460946,
                0, 0, 0, 1, 0,
            ],
            ColorMatrix.Kodachrome,
            constantScale: 255);

        // The Lomograph and BlackWhite matrices of ImageProcessor (src/ImageProcessor/Imaging/Filters/Photo/ColorMatrixes.cs, commit
        // a94fb903e49f6fa5f47c6ea58d27af55ce8ff89c), as published: System.Drawing matrices, whose rows are the inputs (red, green,
        // blue, alpha, then the constants) and whose columns are the outputs, so that they are the transposes of ours
        AssertTransposedMatrix(
            [
                [1.50f, 0, 0, 0, 0],
                [0, 1.45f, 0, 0, 0],
                [0, 0, 1.09f, 0, 0],
                [0, 0, 0, 1, 0],
                [-0.10f, 0.05f, -0.08f, 0, 1],
            ],
            ColorMatrix.Lomograph);
        AssertTransposedMatrix(
            [
                [1.5f, 1.5f, 1.5f, 0, 0],
                [1.5f, 1.5f, 1.5f, 0, 0],
                [1.5f, 1.5f, 1.5f, 0, 0],
                [0, 0, 0, 1, 0],
                [-1, -1, -1, 0, 1],
            ],
            ColorMatrix.BlackWhite);

        // On (200, 100, 40, 128). Polaroid: 1.438 * 200 - 0.062 * 100 - 0.062 * 40 = 278.92 -> 255, -24.4 + 137.8 - 4.88 = 108.52,
        // -3.2 - 1.6 + 59.32 = 54.52. Kodachrome: 225.71 - 39.67 - 1.60 + 63.73 = 248.17, -32.81 + 108.35 - 2.20 + 24.73 = 98.08,
        // -33.57 - 56.03 + 64.06 + 35.63 = 10.08. Lomograph: 300 - 25.5 = 274.5 -> 255, 145 + 12.75 = 157.75, 43.6 - 20.4 = 23.2.
        // BlackWhite: 1.5 * 340 - 255 = 255; (20, 30, 40): 135 - 255 < 0, so black
        var pixel = new Rgba32(200, 100, 40, 128);
        Assert.Equal(new Rgba32(255, 109, 55, 128), Apply(ColorMatrix.Polaroid, pixel));
        Assert.Equal(new Rgba32(248, 98, 10, 128), Apply(ColorMatrix.Kodachrome, pixel));
        Assert.Equal(new Rgba32(255, 158, 23, 128), Apply(ColorMatrix.Lomograph, pixel));
        Assert.Equal(new Rgba32(255, 255, 255, 128), Apply(ColorMatrix.BlackWhite, pixel));
        Assert.Equal(new Rgba32(0, 0, 0, 255), Apply(ColorMatrix.BlackWhite, new Rgba32(20, 30, 40)));

        // Lightness adds the amount to the colors: 0.2 * 255 = 51
        Assert.Equal(new Rgba32(251, 151, 91, 128), Apply(ColorMatrix.CreateLightness(0.2), pixel));
        Assert.Equal(new Rgba32(149, 49, 0, 128), Apply(ColorMatrix.CreateLightness(-0.2), pixel));
        Assert.Equal(new Rgba32(0, 0, 0, 128), Apply(ColorMatrix.CreateLightness(-1), pixel));
        Assert.Equal(new Rgba32(255, 255, 255, 128), Apply(ColorMatrix.CreateLightness(1), pixel));
        Assert.True(ColorMatrix.CreateLightness(0).IsIdentity);
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateLightness(1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateLightness(-1.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateLightness(double.NaN));

        static void AssertMatrix(double[] published, ColorMatrix matrix, double constantScale)
        {
            for (var row = 0; row < 4; row++)
            {
                for (var column = 0; column < 5; column++)
                {
                    var expected = published[(row * 5) + column];
                    Assert.Equal(column == 4 ? expected / constantScale : expected, matrix[row, column], 1e-15);
                }
            }
        }

        static void AssertTransposedMatrix(float[][] published, ColorMatrix matrix)
        {
            for (var row = 0; row < 4; row++)
            {
                for (var column = 0; column < 5; column++)
                {
                    Assert.Equal(published[column][row], matrix[row, column], 1e-6);
                }
            }
        }

        static Rgba32 Apply(ColorMatrix matrix, Rgba32 color)
        {
            using var image = new Image<Rgba32>(1, 1, color);
            image.ApplyColorMatrix(matrix, Ct);
            return image.Frames[0][0, 0];
        }
    }

    [Fact]
    public void TheColorBlindnessMatricesAreTheTableOfMachadoOliveiraAndFernandes()
    {
        // Table 1 of G. M. Machado, M. M. Oliveira and L. A. F. Fernandes, "A Physiologically-based Model for Simulation of Color
        // Vision Deficiency" (IEEE TVCG 15(6), 2009), from https://www.inf.ufrgs.br/~oliveira/pubs_files/CVD_Simulation/CVD_Simulation.html:
        // the 3x3 matrices of the severities 0.1, 0.5, 0.8, 0.9 and 1.0, row by row
        double[] protan01 = [0.856167, 0.182038, -0.038205, 0.029342, 0.955115, 0.015544, -0.002880, -0.001563, 1.004443];
        double[] protan05 = [0.458064, 0.679578, -0.137642, 0.092785, 0.846313, 0.060902, -0.007494, -0.016807, 1.024301];
        double[] protan08 = [0.259411, 0.923008, -0.182420, 0.110296, 0.804340, 0.085364, -0.006276, -0.034346, 1.040622];
        double[] protan09 = [0.203876, 0.990338, -0.194214, 0.112975, 0.794542, 0.092483, -0.005222, -0.041043, 1.046265];
        double[] protan10 = [0.152286, 1.052583, -0.204868, 0.114503, 0.786281, 0.099216, -0.003882, -0.048116, 1.051998];
        double[] deutan05 = [0.547494, 0.607765, -0.155259, 0.181692, 0.781742, 0.036566, -0.010410, 0.027275, 0.983136];
        double[] deutan10 = [0.367322, 0.860646, -0.227968, 0.280085, 0.672501, 0.047413, -0.011820, 0.042940, 0.968881];
        double[] tritan03 = [0.905871, 0.127791, -0.033662, 0.026856, 0.941251, 0.031893, 0.013410, 0.148296, 0.838294];
        double[] tritan05 = [1.017277, 0.027029, -0.044306, -0.006113, 0.958479, 0.047634, 0.006379, 0.248708, 0.744913];
        double[] tritan10 = [1.255528, -0.076749, -0.178779, -0.078411, 0.930809, 0.147602, 0.004733, 0.691367, 0.303900];

        // A dichromacy is the severity 1.0, an anomaly without a severity the severity 0.5
        AssertColorMatrix(protan10, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Protanopia));
        AssertColorMatrix(deutan10, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Deuteranopia));
        AssertColorMatrix(tritan10, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Tritanopia));
        AssertColorMatrix(protan05, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Protanomaly));
        AssertColorMatrix(deutan05, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Deuteranomaly));
        AssertColorMatrix(tritan05, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Tritanomaly));
        AssertColorMatrix(protan01, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Protanomaly, 0.1));
        AssertColorMatrix(tritan03, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Tritanomaly, 0.3));
        AssertColorMatrix(protan10, ColorMatrix.CreateColorBlindness(ColorBlindnessType.Protanomaly, 1));
        Assert.True(ColorMatrix.CreateColorBlindness(ColorBlindnessType.Deuteranomaly, 0).IsIdentity);

        // Between two severities, the interpolation the authors recommend: 0.873 is 0.73 of the way from 0.8 to 0.9
        AssertColorMatrix([.. protan08.Zip(protan09, static (low, high) => low + (0.73 * (high - low)))], ColorMatrix.CreateColorBlindness(ColorBlindnessType.Protanomaly, 0.873));

        // On pure red, a deuteranope sees 0.367322 * 255 = 93.67, 0.280085 * 255 = 71.42, and no blue; the alpha is kept
        using (var image = new Image<Rgba32>(1, 1, new Rgba32(255, 0, 0, 77)))
        {
            image.ApplyColorMatrix(ColorMatrix.CreateColorBlindness(ColorBlindnessType.Deuteranopia), Ct);
            Assert.Equal(new Rgba32(94, 71, 0, 77), image.Frames[0][0, 0]);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateColorBlindness((ColorBlindnessType)6));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateColorBlindness((ColorBlindnessType)(-1), 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateColorBlindness(ColorBlindnessType.Protanomaly, 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ColorMatrix.CreateColorBlindness(ColorBlindnessType.Protanomaly, double.NaN));
        Assert.Throws<ArgumentException>(() => ColorMatrix.CreateColorBlindness(ColorBlindnessType.Tritanopia, 0.5));

        static void AssertColorMatrix(double[] published, ColorMatrix matrix)
        {
            for (var row = 0; row < 4; row++)
            {
                for (var column = 0; column < 5; column++)
                {
                    var expected = row < 3 && column < 3 ? published[(row * 3) + column] : row == 3 && column == 3 ? 1 : 0;
                    Assert.Equal(expected, matrix[row, column], 1e-12);
                }
            }
        }
    }

    [Fact]
    public void AColorFilterAppliesToADrawingAsAWholeOrToWhatIsAlreadyDrawn()
    {
        // A layer whose pixels get a color: the drawing of the callback, with its antialiasing and its alpha, in
        // another color. The tint is the one of a solid paint of that color wherever the drawing is opaque.
        var circle = new VectorPathBuilder().AddCircle(new PointD(8, 8), 6).Build();
        var tint = ColorMatrix.CreateTint(new Rgba32(30, 90, 200));
        using (var tinted = new Image<Rgba32>(16, 16, new Rgba32(250, 250, 250)))
        using (var painted = new Image<Rgba32>(16, 16, new Rgba32(250, 250, 250)))
        {
            tinted.Draw(canvas => canvas.Filter(tint, layer => layer.Fill(new Rgba32(0, 0, 0), circle)), Ct);
            painted.Draw(canvas => canvas.Layer(1, layer => layer.Fill(new Rgba32(30, 90, 200), circle)), Ct);
            Assert.Equal(DrawingTestSupport.ReadSamples(painted.Frames[0]), DrawingTestSupport.ReadSamples(tinted.Frames[0]));
            Assert.Equal(new Rgba32(30, 90, 200), tinted.Frames[0][8, 8]);
            Assert.Equal(new Rgba32(250, 250, 250), tinted.Frames[0][0, 0]);
        }

        // The matrix applies to the pixels of the layer, drawn or not: one that gives an alpha to transparent pixels
        // paints all of them, inside the clip
        using (var image = new Image<Rgb24>(4, 2, new Rgb24(0, 0, 0)))
        {
            var opaque = new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0.5, 0, 0, 0, 0, 1]);
            image.Draw(canvas => canvas.Clip(new Rectangle(1, 0, 2, 2), clipped => clipped.Filter(opaque, layer => layer.FillRectangle(new Rgba32(255, 0, 0), new Rectangle(0, 0, 2, 1)))), Ct);
            Assert.Equal([0, 0, 0, 255, 0, 128, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 0, 128, 0, 0, 128, 0, 0, 0], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // What is already drawn: every pixel without a clip, the inside of the clip with one, and a pixel on its edge
        // in proportion to what the clip covers of it
        using (var image = new Image<Gray8>(4, 1, new Gray8(200)))
        {
            image.Draw(
                canvas =>
                {
                    canvas.Clip(new RectangleD(1, 0, 1.5, 1), clipped => clipped.FilterBackdrop(ColorMatrix.CreateInvert()));
                },
                Ct);

            // 255 - 200 = 55 where the clip is, and half way from 200 to 55 where it covers half of the pixel
            Assert.Equal([200, 55, 128, 200], DrawingTestSupport.ReadSamples(image.Frames[0]));
            image.Draw(canvas => canvas.FilterBackdrop(ColorMatrix.CreateBrightness(0.5)), Ct);
            Assert.Equal([100, 28, 64, 100], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // Inside a layer, the pixels of the layer; with clips and layers of any depth, on every frame and the poster
        using (var image = NewAnimation())
        {
            var before = image.Frames[1][2, 1];
            var poster = image.PosterFrame![2, 1];
            image.Draw(
                canvas =>
                {
                    canvas.Layer(1, layer =>
                    {
                        layer.FillRectangle(new Rgba32(10, 20, 30), new Rectangle(0, 0, 4, 3));
                        layer.Clip(new Rectangle(0, 0, 2, 3), left => left.FilterBackdrop(ColorMatrix.CreateInvert()));
                    });
                    canvas.Clip(new Rectangle(2, 1, 1, 1), one => one.FilterBackdrop(ColorMatrix.CreateOpacity(0)));
                },
                Ct);
            Assert.Equal(new Rgba32(245, 235, 225), image.Frames[0][0, 0]);
            Assert.Equal(new Rgba32(245, 235, 225), image.Frames[1][1, 2]);
            Assert.Equal(new Rgba32(10, 20, 30), image.Frames[0][3, 0]);
            Assert.Equal(new Rgba32(10, 20, 30, 0), image.Frames[0][2, 1]);
            Assert.Equal(new Rgba32(10, 20, 30, 0), image.Frames[1][2, 1]);
            Assert.Equal(new Rgba32(10, 20, 30, 0), image.PosterFrame![2, 1]);
            Assert.NotEqual(before, image.Frames[1][2, 1]);
            Assert.NotEqual(poster, image.PosterFrame![2, 1]);
            Assert.False(ExifTiff.HasThumbnail(image.Metadata.ExifProfile!.Data.Span));
        }

        // A filter whose callback throws draws nothing, and the canvas can still be drawn on
        using (var image = new Image<Gray8>(2, 1, new Gray8(0)))
        {
            image.Draw(
                canvas =>
                {
                    try
                    {
                        canvas.Filter(ColorMatrix.CreateInvert(), layer =>
                        {
                            layer.Fill(White);
                            throw new FormatException("stop");
                        });
                    }
                    catch (FormatException)
                    {
                    }

                    canvas.Filter(ColorMatrix.CreateInvert(), 1, static (layer, _) => layer.FillRectangle(new Rgba32(55, 55, 55), new Rectangle(1, 0, 1, 1)));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Filter((ColorMatrix)null!, static _ => { }));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Filter(ColorMatrix.Identity, null!));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Filter((ColorMatrix)null!, 1, static (_, _) => { }));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Filter(ColorMatrix.Identity, 1, null!));
                    AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.FilterBackdrop(null!));
                },
                Ct);
            Assert.Equal([0, 200], DrawingTestSupport.ReadSamples(image.Frames[0]));
        }

        // The working storage is charged to the image: with room for the pixels and for the scratch of a session
        // only, a filter is rejected before a pixel changes
        using var probe = new Image<Rgba32>(40, 40);
        long session = 0;
        probe.Draw(_ => session = probe.Owner.Scope.LiveBytes, Ct);
        using var small = new Image<Rgba32>(40, 40, new Rgba32(255, 255, 255), new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = session } });
        small.Draw(
            static canvas =>
            {
                AssertThrows<ImageResourceLimitException>(canvas, static canvas => canvas.Filter(ColorMatrix.CreateInvert(), static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ImageResourceLimitException>(canvas, static canvas => canvas.FilterBackdrop(ColorMatrix.CreateInvert()));
            },
            Ct);
        Assert.Throws<ImageResourceLimitException>(() => small.ApplyColorMatrix(ColorMatrix.CreateInvert(), Ct));
        Assert.All(DrawingTestSupport.ReadSamples(small.Frames[0]), sample => Assert.Equal(255, sample));
        Assert.Equal(0, small.Owner.ActiveLeaseCount);

        Assert.Throws<ArgumentNullException>(() => small.ApplyColorMatrix(null!, Ct));
        Assert.Throws<ArgumentNullException>(() => small.Frames[0].ApplyColorMatrix(null!, Ct));
        Assert.Throws<ArgumentNullException>("image", () => ((Image)null!).ApplyColorMatrix(ColorMatrix.Identity, Ct));
        Assert.Throws<ArgumentNullException>("frame", () => ((ImageFrame)null!).ApplyColorMatrix(ColorMatrix.Identity, Ct));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => probe.ApplyColorMatrix(ColorMatrix.CreateInvert(), canceled.Token));
        Assert.Equal(default, probe.Frames[0][5, 5]);
    }

    /// <summary>Compares two colors to a number of levels per sample.</summary>
    private sealed class SampleComparer(int tolerance) : IEqualityComparer<Rgba32>
    {
        public bool Equals(Rgba32 x, Rgba32 y)
            => Math.Abs(x.R - y.R) <= tolerance && Math.Abs(x.G - y.G) <= tolerance && Math.Abs(x.B - y.B) <= tolerance && Math.Abs(x.A - y.A) <= tolerance;

        public int GetHashCode(Rgba32 obj) => 0;
    }

    [Fact]
    public void LinearLightIsTheLightOfTheToneCurvesOfAProfileThatIsNotSrgb()
    {
        // The curves of the profile decode the samples: with the curve of sRGB, half of the light of white is 188,
        // as without profile; with a gamma of 2, it is sqrt(0.5) = 0.7071 -> 180.3
        foreach (var (curve, expected) in new[] { (IccTestProfiles.SrgbCurve(), 188), (IccTestProfiles.Gamma(0x0200), 180), (IccTestProfiles.Gamma(0x0100), 128) })
        {
            using var image = new Image<Rgb24>(1, 1, new Rgb24(0, 0, 0));
            image.Metadata.IccProfile = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, curve);
            image.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.FillRectangle(White, new RectangleD(0, 0, 0.5, 1))), Ct);
            Assert.Equal(new Rgb24((byte)expected, (byte)expected, (byte)expected), image.Frames[0][0, 0]);
        }

        // Each channel has its curve, whatever the order of the samples: gammas of 1, 2 and 3 give 127.5 -> 128,
        // 180.3 and 0.5^(1 / 3) = 0.7937 -> 202.4; the alpha is not a color
        var perChannel = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.Gamma(0x0100), IccTestProfiles.Gamma(0x0200), IccTestProfiles.Gamma(0x0300));
        using (var rgba = new Image<Rgba32>(2, 1, new Rgba32(0, 0, 0)))
        using (var bgra = new Image<Bgra32>(1, 1, new Bgra32(0, 0, 0)))
        using (var wide = new Image<Rgba64>(1, 1, new Rgba64(0, 0, 0)))
        {
            rgba.Metadata.IccProfile = bgra.Metadata.IccProfile = wide.Metadata.IccProfile = perChannel;
            rgba.Frames[0][1, 0] = default;
            rgba.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.FillRectangle(White, new RectangleD(0, 0, 1.5, 1))), Ct);
            bgra.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.FillRectangle(White, new RectangleD(0, 0, 0.5, 1))), Ct);
            wide.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.FillRectangle(White, new RectangleD(0, 0, 0.5, 1))), Ct);
            Assert.Equal(new Rgba32(255, 255, 255), rgba.Frames[0][0, 0]);
            Assert.Equal(new Rgba32(255, 255, 255, 128), rgba.Frames[0][1, 0]);
            Assert.Equal(new Bgra32(128, 180, 202), bgra.Frames[0][0, 0]);
            Assert.Equal(new Rgba64(32768, (ushort)Math.Floor((Math.Sqrt(0.5) * 65535) + 0.5), (ushort)Math.Floor((Math.Cbrt(0.5) * 65535) + 0.5)), wide.Frames[0][0, 0]);
        }

        // A monochrome profile has one curve
        using (var gray = new Image<Gray8>(1, 1, new Gray8(0)))
        {
            gray.Metadata.IccProfile = IccTestProfiles.Gray(IccTestProfiles.Gamma(0x0200));
            gray.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.FillRectangle(White, new RectangleD(0, 0, 0.5, 1))), Ct);
            Assert.Equal(new Gray8(180), gray.Frames[0][0, 0]);
        }

        // Layers, shadows and the tiles of the patterns hold samples of the image: they are combined with its curves
        using (var layered = new Image<Rgb24>(3, 1, new Rgb24(0, 0, 0)))
        {
            layered.Metadata.IccProfile = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.Gamma(0x0200));
            var tile = new PatternBrush(new Rectangle(0, 0, 1, 1), static canvas =>
            {
                canvas.Fill(new Rgba32(0, 0, 0));
                canvas.FillRectangle(White, new RectangleD(0, 0, 0.5, 1));
            });
            layered.Draw(
                canvas => canvas.Compositing(CompositingSpace.LinearSrgb, inner =>
                {
                    inner.Layer(32768 / 65536.0, static layer => layer.FillRectangle(White, new Rectangle(0, 0, 1, 1)));
                    inner.Shadow(new Rgba32(255, 255, 255, 128), new PointD(1, 0), 0, static layer => layer.FillRectangle(new Rgba32(0, 0, 0), new Rectangle(0, 0, 1, 1)));
                    inner.FillRectangle(tile, new Rectangle(2, 0, 1, 1));
                }),
                Ct);
            // The shadow is white at 128 / 255 of its opacity: sqrt(0.50196) = 0.7085 -> 180.7
            Assert.Equal(new Rgb24(0, 0, 0), layered.Frames[0][0, 0]);
            Assert.Equal(new Rgb24(181, 181, 181), layered.Frames[0][1, 0]);

            // Half of the tile is white over black: its pixel is half the light of white, with the curve of the image
            // and not the function of sRGB, which would give 188
            Assert.Equal(new Rgb24(180, 180, 180), layered.Frames[0][2, 0]);
        }

        // The tables of the curves are charged to the image
        using var probe = new Image<Rgb24>(4, 4, new Rgb24(0, 0, 0));
        probe.Metadata.IccProfile = perChannel;
        long before = 0;
        long inside = 0;
        probe.Draw(
            canvas =>
            {
                before = probe.Owner.Scope.LiveBytes;
                canvas.Compositing(CompositingSpace.LinearSrgb, _ => inside = probe.Owner.Scope.LiveBytes);
            },
            Ct);
        Assert.True(inside >= before + (3 * 65792 * sizeof(double)));
        Assert.Equal(0, probe.Owner.ActiveLeaseCount);
        using var tight = new Image<Rgb24>(4, 4, new Rgb24(0, 0, 0), new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = before + 1024 } });
        tight.Metadata.IccProfile = perChannel;
        tight.Draw(static canvas => AssertThrows<ImageResourceLimitException>(canvas, static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static _ => Assert.Fail("The callback ran."))), Ct);
    }

    [Fact]
    public void ABlurAddsLightWhenPaintsAreCombinedInLinearLight()
    {
        // Red next to green, blurred so much that every pixel is half of each: on the stored values, half way is the
        // dark olive (128, 128, 0); in linear light, it is the yellow that half of the light of each color makes, 188
        using var encoded = new Image<Rgb24>(4, 1);
        using var linear = new Image<Rgb24>(4, 1);
        foreach (var image in new[] { encoded, linear })
        {
            image.Draw(
                static canvas =>
                {
                    canvas.FillRectangle(new Rgba32(255, 0, 0), new Rectangle(0, 0, 2, 1));
                    canvas.FillRectangle(new Rgba32(0, 255, 0), new Rectangle(2, 0, 2, 1));
                },
                Ct);
        }

        encoded.Draw(static canvas => canvas.BlurBackdrop(60), Ct);
        linear.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.BlurBackdrop(60)), Ct);
        for (var x = 0; x < 4; x++)
        {
            Assert.InRange(encoded.Frames[0][x, 0].R, 124, 132);
            Assert.InRange(encoded.Frames[0][x, 0].G, 124, 132);
            Assert.InRange(linear.Frames[0][x, 0].R, 185, 191);
            Assert.InRange(linear.Frames[0][x, 0].G, 185, 191);
            Assert.Equal(0, linear.Frames[0][x, 0].B);
        }

        // The red side keeps a little more red, as on the stored values
        Assert.True(linear.Frames[0][0, 0].R > linear.Frames[0][3, 0].R);
        Assert.Equal(linear.Frames[0][0, 0].R, linear.Frames[0][3, 0].G);

        // The same for a drawing that is blurred as a whole, in every format: the light of each pixel is what the
        // blur of the stored values would give of white, w, decoded: with 16-bit samples, encode(w) to a few units
        using var white = new Image<Rgba64>(9, 1, new Rgba64(0, 0, 0));
        using var light = new Image<Rgba64>(9, 1, new Rgba64(0, 0, 0));
        white.Draw(static canvas => canvas.Blur(1.5, static layer => layer.Clear(Colors.Black)), Ct);
        white.Draw(static canvas => canvas.FillRectangle(White, new Rectangle(4, 0, 1, 1)), Ct);
        light.Draw(static canvas => canvas.FillRectangle(White, new Rectangle(4, 0, 1, 1)), Ct);
        white.Draw(static canvas => canvas.BlurBackdrop(1.5), Ct);
        light.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.BlurBackdrop(1.5)), Ct);
        for (var x = 0; x < 9; x++)
        {
            var weight = white.Frames[0][x, 0].R / 65535.0;
            var expected = (weight <= 0.0031308 ? 12.92 * weight : (1.055 * Math.Pow(weight, 1 / 2.4)) - 0.055) * 65535;
            Assert.InRange(light.Frames[0][x, 0].R, expected - 40, expected + 40);
            Assert.Equal(light.Frames[0][x, 0].R, light.Frames[0][x, 0].G);
            Assert.Equal(65535, light.Frames[0][x, 0].A);
        }

        Assert.True(light.Frames[0][3, 0].R > white.Frames[0][3, 0].R + 10000);

        // With the tone curves of a profile, and on a gray image: gamma 2, so half the light is 180
        using var gray = new Image<Gray8>(4, 1, new Gray8(0));
        gray.Metadata.IccProfile = IccTestProfiles.Gray(IccTestProfiles.Gamma(0x0200));
        gray.Draw(
            static canvas =>
            {
                canvas.FillRectangle(White, new Rectangle(0, 0, 2, 1));
                canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.BlurBackdrop(60));
            },
            Ct);
        Assert.All(DrawingTestSupport.ReadSamples(gray.Frames[0]), sample => Assert.InRange(sample, 177, 183));

        // A blurred layer of one color keeps that color: only its alpha is spread, and it is combined in linear light
        using var layer = new Image<Rgb24>(5, 1, new Rgb24(0, 0, 0));
        layer.Draw(static canvas => canvas.Compositing(CompositingSpace.LinearSrgb, static inner => inner.Blur(60, static blurred => blurred.FillRectangle(White, new Rectangle(0, 0, 5, 1)))), Ct);
        Assert.All(DrawingTestSupport.ReadSamples(layer.Frames[0]), sample => Assert.Equal(255, sample));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Filters and backdrops
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AFilteredDrawingIsBlurredByTheWeightsOfABellAlongEachAxis()
    {
        // One opaque white pixel, blurred with a deviation of 1: the weights are exp(-i^2 / 2) for i from -3 to 3,
        // divided by their sum. The middle one is 1 / 2.505964..., so the pixel keeps 0.159244... of its alpha (41 of
        // 255) and its neighbor along an axis 0.159244 * exp(-1/2) (25 of 255); the color stays white.
        var center = 1 / (1 + (2 * (Math.Exp(-0.5) + Math.Exp(-2) + Math.Exp(-4.5))));
        using var image = new Image<Rgba32>(9, 9);
        image.Draw(canvas => canvas.Filter(new BlurFilter(1), layer => layer.FillRectangle(White, new Rectangle(4, 4, 1, 1))), Ct);
        Assert.Equal(new Rgba32(255, 255, 255, (byte)Math.Floor((255 * center * center) + 0.5)), image.Frames[0][4, 4]);
        Assert.Equal(new Rgba32(255, 255, 255, (byte)Math.Floor((255 * center * center * Math.Exp(-0.5)) + 0.5)), image.Frames[0][5, 4]);
        Assert.Equal(41, image.Frames[0][4, 4].A);
        Assert.Equal(image.Frames[0][5, 4], image.Frames[0][4, 3]);

        // One deviation per axis: along x only, the rows above and below stay transparent
        image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        image.Draw(canvas => canvas.Filter(new BlurFilter(1, 0), layer => layer.FillRectangle(White, new Rectangle(4, 4, 1, 1))), Ct);
        Assert.Equal((byte)Math.Floor((255 * center) + 0.5), image.Frames[0][4, 4].A);
        Assert.Equal((byte)Math.Floor((255 * center * Math.Exp(-0.5)) + 0.5), image.Frames[0][5, 4].A);
        Assert.Equal(0, image.Frames[0][4, 3].A);

        // The edges of the canvas: transparent beyond them by default (a drawing that covers the canvas fades at its
        // edges), or the drawing continued, wrapped or mirrored
        using var full = new Image<Rgba32>(10, 10);
        full.Draw(canvas => canvas.Filter(new BlurFilter(1), layer => layer.Fill(White)), Ct);
        Assert.InRange(full.Frames[0][0, 0].A, 1, 254);
        Assert.Equal(255, full.Frames[0][5, 5].A);
        foreach (var mode in new[] { FilterEdgeMode.Duplicate, FilterEdgeMode.Wrap, FilterEdgeMode.Mirror })
        {
            full.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
            full.Draw(canvas => canvas.Filter(new BlurFilter(1) { EdgeMode = mode }, layer => layer.Fill(White)), Ct);
            Assert.Equal(new Rgba32(255, 255, 255), full.Frames[0][0, 0]);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new BlurFilter(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlurFilter(1, 10001));
        Assert.Throws<ArgumentException>(() => new BlurFilter(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlurFilter(1) { EdgeMode = (FilterEdgeMode)4 });
        Assert.Equal((2d, 3d, FilterEdgeMode.Transparent), (new BlurFilter(2, 3).SigmaX, new BlurFilter(2, 3).SigmaY, new BlurFilter(2, 3).EdgeMode));
    }

    [Fact]
    public void BlurWindowRunsSumTheSamePositionsAsTheWholeWindow()
    {
        Span<FilterProcessor.WindowRun> buffer = stackalloc FilterProcessor.WindowRun[FilterProcessor.MaxWindowRuns];
        foreach (var mode in new[] { FilterEdgeMode.Transparent, FilterEdgeMode.Duplicate, FilterEdgeMode.Wrap, FilterEdgeMode.Mirror })
        {
            foreach (var (edgeStart, edgeEnd) in new[] { (0, 20), (5, 25), (-7, 1), (3, 4), (3, 3) })
            {
                foreach (var start in new[] { edgeStart, edgeStart + 2, edgeStart - 4 })
                {
                    foreach (var (before, after) in new[] { (0, 0), (2, 1), (30, 29), (41, 40), (1000, 999), (9400, 9399) })
                    {
                        // Position by position, as the window is defined
                        var expected = new SortedDictionary<int, double>();
                        for (var offset = -before; offset <= after; offset++)
                        {
                            var position = start + offset;
                            if (FilterProcessor.TryMap(ref position, edgeStart, edgeEnd, mode))
                            {
                                expected[position] = expected.GetValueOrDefault(position) + 1;
                            }
                        }

                        var runs = buffer[..FilterProcessor.GetFirstWindow(before, after, start, edgeStart, edgeEnd, mode, buffer)];
                        var actual = new SortedDictionary<int, double>();
                        var steps = 0;
                        foreach (var run in runs)
                        {
                            for (var offset = run.First; offset <= run.Last; offset++)
                            {
                                steps++;
                                var position = start + offset;
                                if (FilterProcessor.TryMap(ref position, edgeStart, edgeEnd, mode))
                                {
                                    actual[position] = actual.GetValueOrDefault(position) + run.Weight;
                                }
                            }
                        }

                        Assert.Equal(expected, actual);

                        // A window far wider than the edges takes at most two periods of steps (a mirror repeats every
                        // twice the size of the edges)
                        var size = Math.Max(edgeEnd - edgeStart, 0);
                        Assert.InRange(steps, 0, Math.Min(before + after + 1, 4 * size));
                    }
                }
            }
        }
    }

    [Fact]
    public void CurvesEnlargedFarBeyondTheCanvasKeepTheirVisiblePart()
    {
        // A lens of two quadratic curves, enlarged 10^12 times along y: the canvas shows a thin slice of its middle,
        // where it spans x from 5 to 15. Only that slice is cut finely; the rest of the curves, far from the canvas,
        // does not change a pixel
        var lens = new VectorPathBuilder().MoveTo(5, 0).QuadraticBezierTo(10, -1, 15, 0).QuadraticBezierTo(10, 1, 5, 0).Close().Build();
        using var image = new Image<Rgba32>(20, 20);
        image.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(1, 1e12), inner => inner.Fill(White, lens)), Ct);
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                Assert.Equal(x is >= 5 and < 15 ? (byte)255 : (byte)0, image.Frames[0][x, y].A);
            }
        }
    }

    [Fact]
    public void BlurOfALargeDeviationAveragesTheEdgeModes()
    {
        // A deviation far larger than the canvas: the window of each pixel holds the whole row many times over (wrap,
        // mirror) or mostly its two ends (duplicate), so every pixel gets close to the mean of the row
        using var image = new Image<Rgba32>(20, 4);
        foreach (var mode in new[] { FilterEdgeMode.Duplicate, FilterEdgeMode.Wrap, FilterEdgeMode.Mirror })
        {
            image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
            image.Draw(
                canvas => canvas.Filter(new BlurFilter(5000, 0) { EdgeMode = mode }, layer =>
                {
                    for (var x = 0; x < 20; x++)
                    {
                        layer.FillRectangle(new SolidBrush(new Rgba32((byte)(x * 12), 0, 0)), new Rectangle(x, 0, 1, 4));
                    }
                }),
                Ct);

            for (var x = 0; x < 20; x++)
            {
                Assert.InRange(image.Frames[0][x, 2].R, 112, 116);
                Assert.Equal(255, image.Frames[0][x, 2].A);
            }
        }
    }

    [Fact]
    public void TryGetBoundsGivesWhereAFilterPaints()
    {
        var bounds = new RectangleD(10, 10, 4, 4);

        // A blur spreads by three deviations along each axis, rounded up
        Assert.True(new BlurFilter(1).TryGetBounds(bounds, out var blurred));
        Assert.Equal(RectangleD.FromLTRB(7, 7, 17, 17), blurred);
        Assert.True(new BlurFilter(0.5, 0).TryGetBounds(bounds, out blurred));
        Assert.Equal(RectangleD.FromLTRB(8, 10, 16, 14), blurred);
        Assert.False(new BlurFilter(1) { EdgeMode = FilterEdgeMode.Duplicate }.TryGetBounds(bounds, out blurred));
        Assert.Equal(RectangleD.Empty, blurred);

        // A shadow covers what casts it and its own rectangle, moved and blurred; a shadow alone, only its own
        var black = new Rgba64(0, 0, 0);
        var shadow = new DropShadowFilter(black, new PointD(5, 3), 1);
        Assert.True(shadow.TryGetBounds(bounds, out var shadowed));
        Assert.Equal(RectangleD.FromLTRB(10, 10, 22, 20), shadowed);
        Assert.True(new DropShadowFilter(black, new PointD(5, 3), 1) { ShadowOnly = true }.TryGetBounds(bounds, out shadowed));
        Assert.Equal(RectangleD.FromLTRB(12, 10, 22, 20), shadowed);

        // A color matrix keeps transparent pixels transparent, unless it adds to the alpha
        var addsAlpha = new ColorMatrixFilter(new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0.5]));
        Assert.True(new ColorMatrixFilter(ColorMatrix.CreateInvert()).TryGetBounds(bounds, out var colored));
        Assert.Equal(bounds, colored);
        Assert.False(addsAlpha.TryGetBounds(bounds, out _));

        // A chain spreads each filter from the rectangle of the one before it
        Assert.True(new FilterChain(new BlurFilter(1), shadow).TryGetBounds(bounds, out var chained));
        Assert.Equal(RectangleD.FromLTRB(7, 7, 25, 23), chained);
        Assert.False(new FilterChain(new BlurFilter(1), addsAlpha).TryGetBounds(bounds, out _));

        // A graph stays in its region; without one, a flood fills the canvas
        var flood = new FloodPrimitive(new Rgba64(65535, 0, 0));
        Assert.False(new FilterGraph(flood).TryGetBounds(bounds, out _));
        Assert.True(new FilterGraph(flood) { Region = new RectangleD(0, 0, 50, 40) }.TryGetBounds(bounds, out var region));
        Assert.Equal(new RectangleD(0, 0, 50, 40), region);

        Assert.Throws<ArgumentException>("bounds", () => new BlurFilter(1).TryGetBounds(new RectangleD(double.NaN, 0, 1, 1), out _));

        // The pixels a filter paints are inside its bounds rounded out to whole pixels, and beyond what is drawn
        var drawn = new RectangleD(24.5, 22.25, 7, 5);
        Filter[] filters =
        [
            new BlurFilter(1.3),
            new BlurFilter(0.6, 2),
            new DropShadowFilter(new Rgba64(0, 0, 0, 40000), new PointD(-2.5, 4.25), 0.7),
            new DropShadowFilter(black, new PointD(6, -3), 1.5) { ShadowOnly = true },
            new FilterChain(new BlurFilter(0.8), new DropShadowFilter(black, new PointD(3.5, 3.5), 1)),
        ];
        foreach (var filter in filters)
        {
            Assert.True(filter.TryGetBounds(drawn, out var painted));
            var left = (int)Math.Floor(painted.Left);
            var top = (int)Math.Floor(painted.Top);
            var right = (int)Math.Ceiling(painted.Right);
            var bottom = (int)Math.Ceiling(painted.Bottom);
            using var image = new Image<Rgba32>(64, 64);
            image.Draw(canvas => canvas.Filter(filter, layer => layer.FillRectangle(White, drawn)), Ct);
            var outside = 0;
            for (var y = 0; y < 64; y++)
            {
                for (var x = 0; x < 64; x++)
                {
                    if (image.Frames[0][x, y].A == 0)
                        continue;

                    Assert.True(x >= left && x < right && y >= top && y < bottom, $"The pixel ({x}, {y}) is outside {painted}");
                    outside += x < 24 || x >= 32 || y < 22 || y >= 28 ? 1 : 0;
                }
            }

            Assert.True(outside > 0, "The filter paints nothing beyond what is drawn");
        }
    }

    [Fact]
    public void AFilterCanChangeColorsCastAShadowAndBeChained()
    {
        // A color matrix on the straight colors: the gray of the matrix of the canvas, up to the rounding of the
        // single precision values
        var photo = new LinearGradientBrush(new PointD(0, 0), new PointD(8, 0), [new GradientStop(0, new Rgba32(200, 30, 90)), new GradientStop(1, new Rgba32(20, 160, 240, 180))]);
        var expected = Draw(canvas => canvas.Filter(ColorMatrix.CreateGrayscale(), layer => layer.Fill(photo)));
        var actual = Draw(canvas => canvas.Filter(new ColorMatrixFilter(ColorMatrix.CreateGrayscale()), layer => layer.Fill(photo)));
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.InRange(actual[i], expected[i] - 1, expected[i] + 1, message: $"sample {i}");
        }

        // Inverted twice: the colors back
        var twice = Draw(canvas => canvas.Filter(new FilterChain(new ColorMatrixFilter(ColorMatrix.CreateInvert()), new ColorMatrixFilter(ColorMatrix.CreateInvert())), layer => layer.Fill(photo)));
        var plain = Draw(canvas => canvas.Fill(photo));
        for (var i = 0; i < plain.Length; i++)
        {
            Assert.InRange(twice[i], plain[i] - 1, plain[i] + 1, message: $"sample {i}");
        }

        // A shadow without blur 3 pixels to the right, under the drawing: a white square of 2 at (2, 2), its black
        // shadow at (5, 2); with half a pixel, the shadow is half on its first and its last column
        using var image = new Image<Rgba32>(10, 6);
        var square = new Rectangle(2, 2, 2, 2);
        image.Draw(canvas => canvas.Filter(new DropShadowFilter(new Rgba32(0, 0, 0), new PointD(3, 0), 0), layer => layer.FillRectangle(White, square)), Ct);
        Assert.Equal(new Rgba32(255, 255, 255), image.Frames[0][2, 2]);
        Assert.Equal(new Rgba32(0, 0, 0, 0), image.Frames[0][4, 2]);
        Assert.Equal(new Rgba32(0, 0, 0), image.Frames[0][5, 2]);
        Assert.Equal(new Rgba32(0, 0, 0), image.Frames[0][6, 3]);
        image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        image.Draw(canvas => canvas.Filter(new DropShadowFilter(new Rgba32(0, 0, 0), new PointD(2.5, 0), 0) { ShadowOnly = true }, layer => layer.FillRectangle(White, square)), Ct);
        Assert.Equal(new Rgba32(0, 0, 0, 0), image.Frames[0][2, 2]);
        Assert.Equal(new Rgba32(0, 0, 0, 128), image.Frames[0][4, 2]);
        Assert.Equal(new Rgba32(0, 0, 0), image.Frames[0][5, 2]);
        Assert.Equal(new Rgba32(0, 0, 0, 128), image.Frames[0][6, 2]);

        Assert.Throws<ArgumentException>(() => new DropShadowFilter(default, new PointD(double.NaN, 0), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DropShadowFilter(default, default, -1));
        Assert.Throws<ArgumentNullException>(() => new ColorMatrixFilter(null!));
        Assert.Throws<ArgumentNullException>(() => new FilterChain(new BlurFilter(1), null!));
        Assert.Equal(2, new FilterChain(new BlurFilter(1), new BlurFilter(2)).Filters.Count);

        static int[] Draw(DrawingAction action)
        {
            using var image = new Image<Rgba32>(8, 2);
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void AQuantizeFilterRoundsTheColorsMultipliedByTheirAlpha()
    {
        // 128 of an alpha of 254 is 127.498 multiplied by its alpha: rounded to 127, which is 32767.5 of 16 bits divided by the alpha
        var teal = new SolidBrush(new Rgba32(0, 128, 128, 254));
        using var wide = new Image<Rgba64>(2, 1);
        wide.Draw(canvas => canvas.Filter(new QuantizeFilter(8), layer => layer.FillRectangle(teal, new Rectangle(0, 0, 1, 1))), Ct);
        wide.Draw(canvas => canvas.Filter(new QuantizeFilter(16), layer => layer.FillRectangle(teal, new Rectangle(1, 0, 1, 1))), Ct);
        Assert.Equal(new Rgba64(0, 32768, 32768, 65278), wide.Frames[0][0, 0]);
        Assert.Equal(new Rgba64(0, 32896, 32896, 65278), wide.Frames[0][1, 0]);

        // On 8 bits, the straight color rounded from the rounded value: 127 * 255 / 254 = 127.5
        using var narrow = new Image<Rgba32>(1, 1);
        narrow.Draw(canvas => canvas.Filter(new QuantizeFilter(8), layer => layer.FillRectangle(teal, new Rectangle(0, 0, 1, 1))), Ct);
        Assert.Equal(new Rgba32(0, 128, 128, 254), narrow.Frames[0][0, 0]);

        // After a shadow cast from further than a layer can hold, the shadow is the same
        var shadow = new DropShadowFilter(new Rgba32(0, 0, 0), new PointD(5000, 0), 0);
        Assert.Equal(DrawFar(shadow), DrawFar(new FilterChain(shadow, new QuantizeFilter(8))));
        using (var far = DrawFarImage(new FilterChain(shadow, new QuantizeFilter(8))))
        {
            Assert.Equal(new Rgba32(0, 0, 0), far.Frames[0][3, 1]);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new QuantizeFilter(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuantizeFilter(17));
        Assert.Equal(8, new QuantizeFilter(8).BitsPerSample);
        Assert.True(new QuantizeFilter(8).TryGetBounds(new RectangleD(1, 2, 3, 4), out var bounds));
        Assert.Equal(new RectangleD(1, 2, 3, 4), bounds);

        static int[] DrawFar(Filter filter)
        {
            using var image = DrawFarImage(filter);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }

        static Image<Rgba32> DrawFarImage(Filter filter)
        {
            var image = new Image<Rgba32>(8, 4);
            image.Draw(canvas => canvas.Filter(filter, layer => layer.FillRectangle(White, new Rectangle(-4998, 0, 3, 3))), Ct);
            return image;
        }
    }

    [Fact]
    public void TheLengthsOfAFilterAreLengthsOfTheDrawing()
    {
        // Scaled by 2: a blur of 1 is a blur of 2, and a shadow 1 pixel away is 2 pixels away
        var filter = new FilterChain(new BlurFilter(1), new DropShadowFilter(new Rgba32(0, 0, 0, 128), new PointD(1, 0.5), 0.5));
        var expected = Draw(canvas => canvas.Filter(new FilterChain(new BlurFilter(2), new DropShadowFilter(new Rgba32(0, 0, 0, 128), new PointD(2, 1), 1)), layer => layer.FillRectangle(White, new Rectangle(6, 6, 6, 6))));
        Assert.Equal(expected, Draw(canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), scaled => scaled.Filter(filter, layer => layer.FillRectangle(White, new Rectangle(3, 3, 3, 3))))));

        // Turned by a quarter of a turn: the filter applies in the plane of the drawing, which is then turned. The
        // square is symmetric and its shadow is below it: turned, the shadow is on its left.
        var turned = Draw(canvas => canvas.Transform(AffineTransform.CreateRotation(90, new PointD(12, 12)), plane => plane.Filter(new DropShadowFilter(new Rgba32(0, 0, 0), new PointD(0, 4), 0), layer => layer.FillRectangle(White, new Rectangle(8, 8, 8, 8)))));
        Assert.Equal(255, turned[((12 * 24) + 6) * 4 + 3]);
        Assert.Equal(0, turned[((12 * 24) + 6) * 4]);
        Assert.Equal(0, turned[((12 * 24) + 18) * 4 + 3]);

        static int[] Draw(DrawingAction action)
        {
            using var image = new Image<Rgba32>(24, 24);
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void AFilterThatKeepsTransparentPixelsAppliesOnlyWhereItsReachMovesTheDrawing()
    {
        // Erasing the whole layer first makes every pixel of it drawn on: the filter then applies to the whole layer.
        // A blur, a shadow and their chains leave transparent what is beyond their reach, and are applied to the
        // pixels around the drawing only: the same pixels. So is a filter that may give a color to transparent
        // pixels, which applies to the whole layer anyway.
        var luminanceToAlpha = new ColorMatrix([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.2125, 0.7154, 0.0721, 0, 0]);
        var stops = new GradientStop[] { new(0, new Rgba64(65535, 0, 0, 65535)), new(1, new Rgba64(0, 0, 65535, 20000)) };
        var erase = new SolidBrush(new Rgba64(0, 0, 0, 0)) { CompositeMode = CompositeMode.Source };
        Filter[] filters =
        [
            new BlurFilter(0.8),
            new BlurFilter(3.3, 2),
            new DropShadowFilter(new Rgba64(0, 0, 0, 40000), new PointD(-4.5, 2.25), 2),
            new FilterChain(new ColorMatrixFilter(ColorMatrix.CreateSepia()), new BlurFilter(2.5), new DropShadowFilter(new Rgba64(65535, 0, 0, 30000), new PointD(3, 3.5), 1.2)),
            new FilterChain(new BlurFilter(2.5), new ColorMatrixFilter(luminanceToAlpha)),
            new ColorMatrixFilter(ColorMatrix.CreateOpacity(0.5)),
        ];

        foreach (var filter in filters)
        {
            DrawingAction drawing = layer =>
            {
                layer.FillCircle(new Rgba32(250, 30, 30, 200), new PointD(50.3, 30.6), 14);
                layer.FillRectangle(new LinearGradientBrush(new PointD(70, 40), new PointD(110, 70), stops), new RectangleD(70, 40, 40, 30));
                layer.FillCircle(new Rgba32(10, 20, 30), new PointD(2, 77), 3.5);
            };

            DrawingAction erased = layer =>
            {
                layer.Fill(erase);
                drawing(layer);
            };

            // A layer of the canvas (under a clip), and a layer larger than it, which holds the pixels its reach brings into it
            var clip = new RectangleD(4, 3, 112, 74);
            Assert.Equal(Draw<Rgba32>(canvas => canvas.Clip(clip, clipped => clipped.Filter(filter, erased))), Draw<Rgba32>(canvas => canvas.Clip(clip, clipped => clipped.Filter(filter, drawing))));
            Assert.Equal(Draw<Rgba32>(canvas => canvas.Filter(filter, erased)), Draw<Rgba32>(canvas => canvas.Filter(filter, drawing)));
            Assert.Equal(Draw<Rgba64>(canvas => canvas.Filter(filter, erased)), Draw<Rgba64>(canvas => canvas.Filter(filter, drawing)));
        }

        static int[] Draw<TPixel>(DrawingAction action)
            where TPixel : unmanaged
        {
            using var image = new Image<TPixel>(120, 80);
            image.Draw(canvas => canvas.FillRectangle(new Rgba32(200, 220, 240, 160), new RectangleD(0, 0, 60, 80)), Ct);
            image.Draw(action, Ct);
            return DrawingTestSupport.ReadSamples(image.Frames[0]);
        }
    }

    [Fact]
    public void AFilterMovesAndBlursWhatIsDrawnBeyondTheCanvasIntoIt()
    {
        // A square entirely above and to the left of the canvas casts its shadow on it, as the element of a page that is
        // scrolled out of view does
        var green = new Rgba32(0, 255, 0);
        using var image = new Image<Rgba32>(40, 40);
        image.Draw(canvas => canvas.Filter(new DropShadowFilter(green, new PointD(15, 15), 0), layer => layer.FillRectangle(new Rgba32(255, 0, 0), new RectangleD(-10, -10, 5, 5))), Ct);
        Assert.Equal(green, image.Frames[0][7, 7]);
        Assert.Equal(default, image.Frames[0][4, 4]);
        Assert.Equal(default, image.Frames[0][11, 11]);

        // A white rectangle that goes beyond the left edge stays white there when it is blurred, and fades where it ends
        // on the canvas. Filling the canvas fills the canvas only: it fades at its edges (see above).
        using var band = new Image<Rgba32>(40, 6);
        band.Draw(canvas => canvas.Filter(new BlurFilter(1), layer => layer.FillRectangle(White, new RectangleD(-5, -5, 35, 16))), Ct);
        Assert.Equal(new Rgba32(255, 255, 255), band.Frames[0][0, 3]);
        Assert.Equal(new Rgba32(255, 255, 255), band.Frames[0][0, 0]);
        Assert.InRange(band.Frames[0][29, 3].A, 1, 254);

        // The other edge modes extend the canvas as they do without such drawings: what is drawn beyond it is replaced.
        // Two columns of white end a pixel before the canvas: a blur of 1 brings some of them in, the edge pixel of the
        // canvas, which is transparent, does not.
        foreach (var (mode, isSeen) in new[] { (FilterEdgeMode.Transparent, true), (FilterEdgeMode.Duplicate, false), (FilterEdgeMode.Mirror, false) })
        {
            band.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
            band.Draw(canvas => canvas.Filter(new BlurFilter(1) { EdgeMode = mode }, layer => layer.FillRectangle(White, new RectangleD(-3, 0, 2, 6))), Ct);
            Assert.Equal(isSeen, band.Frames[0][0, 3].A != 0, $"{mode}");
        }

        // A filter graph reads them within its region: by default the canvas, where an offset brings nothing in
        var offset = new OffsetPrimitive(new PointD(10, 0));
        using var graph = new Image<Rgba32>(20, 4);
        graph.Draw(canvas => canvas.Filter(new FilterGraph(offset), layer => layer.FillRectangle(White, new RectangleD(-8, 0, 4, 4))), Ct);
        Assert.Equal(default, graph.Frames[0][4, 1]);
        graph.Draw(canvas => canvas.Filter(new FilterGraph(offset) { Region = new RectangleD(-10, -10, 40, 24) }, layer => layer.FillRectangle(White, new RectangleD(-8, 0, 4, 4))), Ct);
        Assert.Equal(new Rgba32(255, 255, 255), graph.Frames[0][4, 1]);
        Assert.Equal(default, graph.Frames[0][1, 1]);

        // Moved by a transformation, the drawing is beyond the canvas as well
        image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        image.Draw(canvas => canvas.Transform(AffineTransform.CreateTranslation(-30, -30), moved => moved.Filter(new DropShadowFilter(green, new PointD(15, 15), 0), layer => layer.FillRectangle(new Rgba32(255, 0, 0), new RectangleD(20, 20, 5, 5)))), Ct);
        Assert.Equal(green, image.Frames[0][7, 7]);
    }

    [Fact]
    public void TheFiltersOfAChainReadWhatIsDrawnBeyondTheCanvasAfterTheBlurOfAGraph()
    {
        // A blur or a drop shadow of a graph whose region holds what is drawn beyond the canvas leaves it to the next
        // filter: a blur that reads beyond the canvas keeps white the rectangle that goes beyond the left edge, and an
        // offset brings in the square drawn beyond it, as they do alone
        var region = new RectangleD(-10, -10, 60, 26);
        foreach (var primitive in new FilterPrimitive[] { new GaussianBlurPrimitive(1), new GaussianBlurPrimitive(0), new DropShadowPrimitive(new Rgba32(255, 255, 255), default, 1, 1) })
        {
            using var band = new Image<Rgba32>(40, 6);
            band.Draw(canvas => canvas.Filter(new FilterChain(new FilterGraph(primitive) { Region = region }, new BlurFilter(1)), layer => layer.FillRectangle(White, new RectangleD(-5, -5, 35, 16))), Ct);
            Assert.Equal(new Rgba32(255, 255, 255), band.Frames[0][0, 3]);
            Assert.Equal(new Rgba32(255, 255, 255), band.Frames[0][0, 0]);

            using var graph = new Image<Rgba32>(20, 4);
            graph.Draw(canvas => canvas.Filter(new FilterChain(new FilterGraph(primitive) { Region = region }, new FilterGraph(new OffsetPrimitive(new PointD(10, 0))) { Region = region }), layer => layer.FillRectangle(White, new RectangleD(-8, 0, 4, 4))), Ct);
            Assert.NotEqual(0, graph.Frames[0][4, 1].A);
        }
    }

    [Theory]
    [InlineData(0, 150, 1, 1)]
    [InlineData(0, -150, 1, 1)]
    [InlineData(150, 0, 1, 1)]
    [InlineData(-150, 0, 1, 1)]
    [InlineData(150, -150, -1, 1)]
    [InlineData(150, -150, 1, -1)]
    public void TheLayerOfADropShadowOnlyGrowsOnTheSideTheShadowIsCastFrom(double x, double y, int scaleX, int scaleY)
    {
        // A square out of the canvas casts its shadow on the center of it. The next shadows are cast from beyond the drawing:
        // their layers need a side of the canvas more in one direction only, and the largest of them stays within the limit
        var green = new Rgba32(0, 255, 0);
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 72 * 1024 * 1024 } };
        using var image = new Image<Rgba32>(200, 200, configuration);
        image.Draw(canvas => canvas.Transform(new AffineTransform(scaleX, 0, 0, scaleY, 100, 100), centered => Draw(centered, 8)), Ct);
        Assert.Equal(green, image.Frames[0][100, 100]);
        Assert.Equal(default, image.Frames[0][120, 120]);

        void Draw(DrawingCanvas canvas, int depth) => canvas.Filter(new DropShadowFilter(green, new PointD(x, y), 0), layer =>
        {
            if (depth == 1)
            {
                layer.FillRectangle(new Rgba32(255, 0, 0), new RectangleD(-5 - x, -5 - y, 10, 10));
            }
            else
            {
                Draw(layer, depth - 1);
            }
        });
    }

    [Fact]
    public void AShadowCastFromFartherThanTheCanvasIsCastFromAWindowOfItsOwn()
    {
        // WPT css/filter-effects/filters-drop-shadow-003.html: a square 1000 pixels above and to the left of the canvas,
        // further than the largest side of the canvas, casts its shadow on it. The callback draws twice: the layer of
        // what the clip shows, then the window the shadow is cast from.
        var green = new Rgba32(0, 255, 0);
        var red = new Rgba32(255, 0, 0);
        using var image = new Image<Rgba32>(800, 600);
        var calls = 0;
        image.Draw(
            canvas => canvas.Filter(new DropShadowFilter(green, new PointD(1000, 1000), 0), layer =>
            {
                calls++;
                layer.FillRectangle(red, new RectangleD(-1000, -1000, 300, 300));
            }),
            Ct);
        Assert.Equal(2, calls);
        Assert.Equal(green, image.Frames[0][100, 100]);
        Assert.Equal(green, image.Frames[0][0, 0]);
        Assert.Equal(green, image.Frames[0][299, 299]);
        Assert.Equal(default, image.Frames[0][300, 299]);
        Assert.Equal(default, image.Frames[0][400, 400]);

        // A shadow alone draws once, on the window, and what casts it is not drawn
        image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        calls = 0;
        image.Draw(
            canvas => canvas.Filter(new DropShadowFilter(green, new PointD(1000, -1000), 0) { ShadowOnly = true }, 0, (layer, _) =>
            {
                calls++;
                layer.FillRectangle(red, new RectangleD(-950, 1100, 300, 300));
                layer.FillRectangle(red, new RectangleD(10, 10, 5, 5));
            }),
            Ct);
        Assert.Equal(1, calls);
        Assert.Equal(green, image.Frames[0][50, 100]);
        Assert.Equal(green, image.Frames[0][50, 399]);
        Assert.Equal(default, image.Frames[0][50, 400]);
        Assert.Equal(default, image.Frames[0][12, 12]);

        // Under a scaling, the offset is scaled, and so is what casts the shadow; a clip shows the part it lets through
        image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        image.Draw(canvas => canvas.Clip(new Rectangle(0, 0, 200, 200), clipped => clipped.Transform(AffineTransform.CreateScale(2, 2), scaled => scaled.Filter(new DropShadowFilter(green, new PointD(600, 0), 0), layer => layer.FillRectangle(red, new RectangleD(-550, 0, 100, 50))))), Ct);
        Assert.Equal(green, image.Frames[0][150, 50]);
        Assert.Equal(green, image.Frames[0][199, 99]);
        Assert.Equal(default, image.Frames[0][150, 100]);
        Assert.Equal(default, image.Frames[0][250, 50]);

        // A filter graph of the window reads what the window holds within its region, beyond the canvas: the shadow of a
        // filtered drawing is cast from as far as its offset
        image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        image.Draw(
            canvas => canvas.Filter(new DropShadowFilter(green, new PointD(1000, 0), 0) { ShadowOnly = true }, shadowed =>
                shadowed.Filter(new FilterGraph(new ColorMatrixPrimitive(new ColorMatrix([0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0]))) { Region = new RectangleD(-1100, -100, 2000, 800) }, layer => layer.FillRectangle(red, new RectangleD(-1000, 0, 100, 100)))),
            Ct);
        Assert.Equal(green, image.Frames[0][50, 50]);
        Assert.Equal(default, image.Frames[0][150, 50]);

        // A shadow cast from beyond anything that can be drawn is transparent, and what casts it is still drawn
        image.Draw(canvas => canvas.Clear(Colors.Transparent), Ct);
        image.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(16, 16), scaled => scaled.Filter(new DropShadowFilter(green, new PointD(16777216, 0), 0), layer => layer.FillRectangle(red, new RectangleD(1, 1, 1, 1)))), Ct);
        Assert.Equal(red, image.Frames[0][20, 20]);
        Assert.Equal(default, image.Frames[0][40, 20]);
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
    }

    [Theory]
    [InlineData(1.5, false)]
    [InlineData(1.5, true)]
    [InlineData(4, false)]
    public void AShadowCastFromAWindowHasThePixelsOfALayerThatHoldsEverything(double sigma, bool shadowOnly)
    {
        // The same drawing on a canvas large enough for a layer of the canvas to hold the shape that casts the shadow,
        // and on a small one that shows a part of it, the shape far beyond its edge. The offset is a whole number of
        // pixels and quarters: the positions the shadow is interpolated at are the same. Below a deviation of 2, the blur
        // adds the same weights in the same order, and the pixels are the same; from 2, its box sums start elsewhere.
        // The shapes are rectangles on quarters of pixels: moved by whole pixels, their coverages are the same.
        var filter = new DropShadowFilter(new Rgba32(20, 40, 200, 220), new PointD(100.25, 90.75), sigma) { ShadowOnly = shadowOnly };
        void Shapes(DrawingCanvas layer)
        {
            layer.FillRectangle(new Rgba32(250, 120, 10, 200), new RectangleD(110.25, 113.5, 17.75, 15.25));
            layer.FillRectangle(new Rgba32(255, 255, 255), new RectangleD(201, 196, 30, 12));
        }

        using var large = new Image<Rgba32>(320, 320);
        large.Draw(canvas => canvas.Filter(filter, Shapes), Ct);
        using var small = new Image<Rgba32>(48, 48);
        var calls = 0;
        small.Draw(
            canvas => canvas.Transform(AffineTransform.CreateTranslation(-196, -186), moved => moved.Filter(filter, layer =>
            {
                calls++;
                Shapes(layer);
            })),
            Ct);
        Assert.Equal(shadowOnly ? 1 : 2, calls);
        var tolerance = sigma < 2 ? 0 : 1;
        var hasShadow = false;
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
            {
                var expected = large.Frames[0][x + 196, y + 186];
                var actual = small.Frames[0][x, y];
                hasShadow |= expected.A != 0 && expected.B > 150;
                Assert.InRange(actual.R, expected.R - tolerance, expected.R + tolerance);
                Assert.InRange(actual.G, expected.G - tolerance, expected.G + tolerance);
                Assert.InRange(actual.B, expected.B - tolerance, expected.B + tolerance);
                Assert.InRange(actual.A, expected.A - tolerance, expected.A + tolerance);
            }
        }

        Assert.True(hasShadow);
    }

    [Theory]
    [InlineData(0, -16_777_216, 0, -1)]
    [InlineData(0, 16_777_176, 0, 60)]
    [InlineData(-16_777_216, 0, -1, 0)]
    [InlineData(16_777_176, 0, 60, 0)]
    public void ABackdropLayerFarFromTheCanvasDoesNotChangeIt(double x, double y, double translateX, double translateY)
    {
        // The transformation moves the rectangle out of the range of the coordinates
        using var image = new Image<Rgba32>(16, 4, new Rgba32(255, 255, 255));
        image.Draw(canvas => canvas.Transform(AffineTransform.CreateTranslation(translateX, translateY), moved => moved.BackdropLayer(new ColorMatrixFilter(ColorMatrix.CreateInvert()), new RectangleD(x, y, 40, 40), 1, static _ => { })), Ct);
        Assert.Equal(new Rgba32(255, 255, 255), image.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(255, 255, 255), image.Frames[0][15, 3]);

        // A rectangle that is larger than the range still contains the canvas
        image.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), scaled => scaled.BackdropLayer(new ColorMatrixFilter(ColorMatrix.CreateInvert()), new RectangleD(-16_777_216, -16_777_216, 33_554_432, 33_554_432), 1, static _ => { })), Ct);
        Assert.Equal(new Rgba32(0, 0, 0), image.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(0, 0, 0), image.Frames[0][15, 3]);
    }

    [Fact]
    public void ABackdropLayerStartsWithWhatIsBehindItFiltered()
    {
        // Red on the left half, blue on the right one; the backdrop is the rectangle from x = 4 to x = 12
        var red = new Rgba32(255, 0, 0);
        var blue = new Rgba32(0, 0, 255);
        using var image = CreateHalves();
        image.Draw(canvas => canvas.BackdropLayer(new BlurFilter(0.5), new RectangleD(4, 0, 8, 4), 1, static _ => { }), Ct);

        // Outside the rectangle, nothing changes; on its edges, the backdrop is mirrored (a blur of 0.5 reaches 2
        // pixels): still red, still blue, and opaque. In the middle, red and blue are mixed.
        Assert.Equal(red, image.Frames[0][3, 1]);
        Assert.Equal(blue, image.Frames[0][12, 1]);
        Assert.Equal(red, image.Frames[0][4, 1]);
        Assert.Equal(blue, image.Frames[0][11, 1]);
        Assert.True(image.Frames[0][7, 1].B > 0 && image.Frames[0][8, 1].R > 0);
        Assert.Equal(image.Frames[0][7, 0], image.Frames[0][7, 3]);

        // The callback draws on the filtered backdrop, and the layer has an opacity: inverted at half its opacity,
        // red over red is (255, 0, 0) and (0, 255, 255) mixed half way
        using var inverted = CreateHalves();
        inverted.Draw(canvas => canvas.BackdropLayer(new ColorMatrixFilter(ColorMatrix.CreateInvert()), new RectangleD(0, 0, 16, 4), 0.5, layer => layer.FillRectangle(White, new Rectangle(0, 0, 1, 1))), Ct);
        Assert.Equal(new Rgba32(128, 128, 128), inverted.Frames[0][1, 1]);
        Assert.Equal(new Rgba32(255, 128, 128), inverted.Frames[0][0, 0]);

        // A clip applies to the layer: only the pixels it lets through change; without filter, the layer starts with
        // the backdrop as it is
        using var clipped = CreateHalves();
        clipped.Draw(canvas => canvas.Clip(new Rectangle(0, 0, 2, 2), inner => inner.BackdropLayer(new ColorMatrixFilter(ColorMatrix.CreateInvert()), new RectangleD(0, 0, 16, 4), 1, static _ => { })), Ct);
        Assert.Equal(new Rgba32(0, 255, 255), clipped.Frames[0][1, 1]);
        Assert.Equal(red, clipped.Frames[0][2, 2]);
        clipped.Draw(canvas => canvas.BackdropLayer(null, new RectangleD(0, 0, 16, 4), 1, layer => layer.Fill(new SolidBrush(red) { CompositeMode = CompositeMode.DestinationOut })), Ct);
        Assert.Equal(new Rgba32(0, 255, 255), clipped.Frames[0][1, 1]);

        // Each frame starts with its own backdrop
        using var animation = new Image<Rgba32>(2, 1, red);
        animation.AppendFrame();
        animation.Frames[1].Draw(canvas => canvas.Fill(blue), Ct);
        animation.Draw(canvas => canvas.BackdropLayer(new ColorMatrixFilter(ColorMatrix.CreateInvert()), new RectangleD(0, 0, 2, 1), 1, static _ => { }), Ct);
        Assert.Equal(new Rgba32(0, 255, 255), animation.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(255, 255, 0), animation.Frames[1][0, 0]);

        image.Draw(
            canvas =>
            {
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.BackdropLayer(null, new RectangleD(0, 0, 1, 1), 1, null!));
                AssertThrows<ArgumentException>(canvas, static canvas => canvas.BackdropLayer(null, new RectangleD(double.NaN, 0, 1, 1), 1, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.BackdropLayer(null, new RectangleD(0, 0, 1, 1), 2, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<ArgumentOutOfRangeException>(canvas, static canvas => canvas.BackdropLayer(null, new RectangleD(0, 0, 1, 1), 1, static _ => Assert.Fail("The callback ran."), (CompositeMode)12));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.Filter((Filter)null!, static _ => Assert.Fail("The callback ran.")));
            },
            Ct);

        Image<Rgba32> CreateHalves()
        {
            var halves = new Image<Rgba32>(16, 4, red);
            halves.Draw(canvas => canvas.FillRectangle(blue, new Rectangle(8, 0, 8, 4)), Ct);
            return halves;
        }
    }

    [Fact]
    public void AFilterGraphComputesItsPrimitivesFromTheDrawingAndEachOther()
    {
        var red = new Rgba32(255, 0, 0);
        var blue = new Rgba32(0, 0, 255);

        // A flood fills its subregion only, and nothing is drawn outside the region of the filter
        var pixels = DrawFiltered(new FilterGraph(new FloodPrimitive(new Rgba32(255, 0, 0, 128)) { Subregion = new RectangleD(1, 1, 2, 2) }));
        Assert.Equal(new Rgba32(255, 0, 0, 128), pixels[1, 1]);
        Assert.Equal(new Rgba32(255, 0, 0, 128), pixels[2, 2]);
        Assert.Equal(default, pixels[3, 2]);
        pixels = DrawFiltered(new FilterGraph(new FloodPrimitive(blue), new MergePrimitive(FilterInput.FromResult(0), FilterInput.SourceGraphic)) { Region = new RectangleD(0, 0, 3, 3) });
        Assert.Equal(blue, pixels[0, 0]);
        Assert.Equal(new Rgba32(255, 255, 255), pixels[1, 1]);
        Assert.Equal(default, pixels[3, 3]);

        // An offset moves the drawing (the white pixel at (1, 1)); by half a pixel, half of it is on each side
        pixels = DrawFiltered(new FilterGraph(new OffsetPrimitive(new PointD(2, 1))));
        Assert.Equal(new Rgba32(255, 255, 255), pixels[3, 2]);
        Assert.Equal(default, pixels[1, 1]);
        pixels = DrawFiltered(new FilterGraph(new OffsetPrimitive(new PointD(0.5, 0))));
        Assert.Equal(new Rgba32(255, 255, 255, 128), pixels[1, 1]);
        Assert.Equal(new Rgba32(255, 255, 255, 128), pixels[2, 1]);

        // A tile repeats the subregion of its input: the pixels of the drawing from (0, 0) to (2, 2), with the white
        // pixel at (1, 1), every 2 pixels
        pixels = DrawFiltered(new FilterGraph(new OffsetPrimitive(default) { Subregion = new RectangleD(0, 0, 2, 2) }, new TilePrimitive { Subregion = new RectangleD(0, 0, 6, 6) }));
        Assert.Equal(new Rgba32(255, 255, 255), pixels[3, 3]);
        Assert.Equal(new Rgba32(255, 255, 255), pixels[5, 1]);
        Assert.Equal(default, pixels[4, 3]);

        // The alpha of the drawing, painted green
        pixels = DrawFiltered(new FilterGraph(new FloodPrimitive(new Rgba32(0, 255, 0)), new CompositePrimitive(FilterCompositeOperator.In, FilterInput.SourceAlpha)));
        Assert.Equal(new Rgba32(0, 255, 0), pixels[1, 1]);
        Assert.Equal(default, pixels[0, 1]);

        // The operators, with red on the pixels 0 and 1 and blue on the pixels 1 and 2
        Assert.Equal([red, red, blue], Composite(FilterCompositeOperator.Over));
        Assert.Equal([default, red, default], Composite(FilterCompositeOperator.In));
        Assert.Equal([red, default, default], Composite(FilterCompositeOperator.Out));
        Assert.Equal([default, red, blue], Composite(FilterCompositeOperator.Atop));
        Assert.Equal([red, default, blue], Composite(FilterCompositeOperator.Xor));
        Assert.Equal([red, new Rgba32(255, 0, 255), blue], Composite(FilterCompositeOperator.Lighter));

        // Arithmetic, half of each: in sRGB, (0.5, 0, 0.5) where both are; by default in linear light, where 0.5 is
        // encoded as 1.055 * 0.5^(1 / 2.4) - 0.055 = 0.7354 (188). Where only red is, 0.5 of red and of the alpha.
        // With -A B + 0.3, every component is 0.3 where one input is (white), and the alpha is -0.7 where both are:
        // zero, and a color is never more than its alpha.
        Assert.Equal([new Rgba32(255, 0, 0, 128), new Rgba32(128, 0, 128), new Rgba32(0, 0, 255, 128)], Composite(FilterCompositeOperator.Arithmetic, FilterColorSpace.Srgb, k2: 0.5, k3: 0.5));
        var encoded = (byte)Math.Floor((255 * ((1.055 * Math.Pow(0.5, 1 / 2.4)) - 0.055)) + 0.5);
        Assert.Equal(188, encoded);
        Assert.Equal(new Rgba32(encoded, 0, encoded), Composite(FilterCompositeOperator.Arithmetic, FilterColorSpace.LinearRgb, k2: 0.5, k3: 0.5)[1]);
        Assert.Equal([new Rgba32(255, 255, 255, 77), default, new Rgba32(255, 255, 255, 77)], Composite(FilterCompositeOperator.Arithmetic, FilterColorSpace.Srgb, k1: -1, k4: 0.3));

        // Blend modes: the first input is the source, the second one the backdrop; red at 128 / 255 over blue leaves
        // 127 / 255 of the blue
        Assert.Equal(new Rgba32(128, 128, 0), Blend(BlendMode.Multiply, new Rgba32(255, 128, 0), new Rgba32(128, 255, 255)));
        Assert.Equal(new Rgba32(255, 255, 255), Blend(BlendMode.Screen, new Rgba32(255, 128, 0), new Rgba32(128, 255, 255)));
        Assert.Equal(new Rgba32(128, 0, 127), Blend(BlendMode.Normal, new Rgba32(255, 0, 0, 128), new Rgba32(0, 0, 255)));

        Assert.Throws<ArgumentException>(() => new FilterGraph());
        Assert.Throws<ArgumentNullException>(() => new FilterGraph(new FloodPrimitive(red), null!));
        Assert.Throws<ArgumentException>(() => new FilterGraph(new OffsetPrimitive(default) { Input = FilterInput.FromResult(0) }));
        Assert.Throws<ArgumentException>(() => new FilterGraph(new FloodPrimitive(red)) { Region = new RectangleD(double.NaN, 0, 1, 1) });
        Assert.Throws<ArgumentOutOfRangeException>(() => FilterInput.FromResult(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FloodPrimitive(red) { ColorSpace = (FilterColorSpace)2 });
        Assert.Throws<ArgumentException>(() => new FloodPrimitive(red) { Subregion = new RectangleD(0, double.PositiveInfinity, 1, 1) });
        Assert.Throws<ArgumentException>(() => new OffsetPrimitive(new PointD(double.NaN, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CompositePrimitive((FilterCompositeOperator)7, FilterInput.SourceGraphic));
        Assert.Throws<ArgumentException>(() => new CompositePrimitive(FilterCompositeOperator.Arithmetic, FilterInput.SourceGraphic) { K1 = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlendPrimitive((BlendMode)99, FilterInput.SourceGraphic));
        Assert.Throws<ArgumentNullException>(() => new ColorMatrixPrimitive(null!));
        Assert.Equal(FilterInput.Previous, default);
        Assert.Equal((FilterInputKind.Result, 3), (FilterInput.FromResult(3).Kind, FilterInput.FromResult(3).ResultIndex));
        Assert.NotEqual(FilterInput.SourceGraphic, FilterInput.SourceAlpha);

        Rgba32[] Composite(FilterCompositeOperator @operator, FilterColorSpace space = FilterColorSpace.Srgb, double k1 = 0, double k2 = 0, double k3 = 0, double k4 = 0)
        {
            var result = DrawFiltered(new FilterGraph(
                new FloodPrimitive(red) { Subregion = new RectangleD(0, 0, 2, 1) },
                new FloodPrimitive(blue) { Subregion = new RectangleD(1, 0, 2, 1) },
                new CompositePrimitive(@operator, FilterInput.FromResult(1)) { Input = FilterInput.FromResult(0), ColorSpace = space, K1 = k1, K2 = k2, K3 = k3, K4 = k4 }));
            return [result[0, 0], result[1, 0], result[2, 0]];
        }

        Rgba32 Blend(BlendMode mode, Rgba32 source, Rgba32 backdrop)
            => DrawFiltered(new FilterGraph(new FloodPrimitive(source), new FloodPrimitive(backdrop), new BlendPrimitive(mode, FilterInput.FromResult(1)) { Input = FilterInput.FromResult(0), ColorSpace = FilterColorSpace.Srgb }))[0, 0];
    }

    [Fact]
    public void AFilterGraphChangesColorsInTheColorsOfEachPrimitive()
    {
        // Luminance to alpha: a gray of 128 in sRGB is 0.502 of luminance, but 0.2159 in linear light (55), the default
        var gray = new Rgba32(128, 128, 128);
        Assert.Equal(new Rgba32(0, 0, 0, 128), DrawFiltered(new FilterGraph(new ColorMatrixPrimitive(ColorMatrix.LuminanceToAlpha) { ColorSpace = FilterColorSpace.Srgb }), gray)[0, 0]);
        Assert.Equal(new Rgba32(0, 0, 0, 55), DrawFiltered(new FilterGraph(new ColorMatrixPrimitive(ColorMatrix.LuminanceToAlpha)), gray)[0, 0]);

        // A matrix that changes nothing in linear light gives the colors back
        foreach (var color in new[] { new Rgba32(0, 1, 2), new Rgba32(10, 128, 254), new Rgba32(200, 30, 90, 77) })
        {
            Assert.Equal(color, DrawFiltered(new FilterGraph(new ColorMatrixPrimitive(ColorMatrix.CreateBrightness(1.0000001))), color)[0, 0]);
        }

        // Transfer functions, in sRGB: a table [0, 1, 0.5] takes 0.2 to 0.4 and 1 to 0.5; a discrete one [0.2, 0.6, 1]
        // takes 0.2 to 0.2 and 128 / 255 to 0.6; 0.5 C + 0.25 takes 1 to 0.75; C^2 takes 128 / 255 to 0.252 (64)
        var transfer = new ComponentTransferPrimitive
        {
            Red = TransferFunction.CreateTable(0, 1, 0.5),
            Green = TransferFunction.CreateDiscrete(0.2, 0.6, 1),
            Blue = TransferFunction.CreateLinear(0.5, 0.25),
            ColorSpace = FilterColorSpace.Srgb,
        };
        Assert.Equal(new Rgba32(102, 51, 191), DrawFiltered(new FilterGraph(transfer), new Rgba32(51, 51, 255))[0, 0]);
        Assert.Equal(new Rgba32(128, 153, 191), DrawFiltered(new FilterGraph(transfer), new Rgba32(255, 128, 255))[0, 0]);
        Assert.Equal(new Rgba32(64, 0, 0, 128), DrawFiltered(new FilterGraph(new ComponentTransferPrimitive { Red = TransferFunction.CreateGamma(1, 2, 0), Alpha = TransferFunction.CreateDiscrete(0.5), ColorSpace = FilterColorSpace.Srgb }), new Rgba32(128, 0, 0))[0, 0]);
        Assert.Equal(new Rgba32(1, 2, 3), DrawFiltered(new FilterGraph(new ComponentTransferPrimitive { Red = TransferFunction.CreateTable(), Green = TransferFunction.Identity }), new Rgba32(1, 2, 3))[0, 0]);

        // The difference of the values of a table can overflow: the endpoints are exact, and the middle is the mean
        foreach (var (level, expected) in new[] { (0, 255), (255, 0) })
        {
            var table = new ComponentTransferPrimitive { Red = TransferFunction.CreateTable(1e308, -1e308), ColorSpace = FilterColorSpace.Srgb };
            Assert.Equal(new Rgba32((byte)expected, 0, 0), DrawFiltered(new FilterGraph(table), new Rgba32((byte)level, 0, 0))[0, 0]);
        }

        Assert.Equal(1, TransferFunction.CreateTable(1e308, -1e308).Evaluate(0.25));
        Assert.Equal(0, TransferFunction.CreateTable(1e308, -1e308).Evaluate(0.75));
        Assert.Equal(0, TransferFunction.CreateTable(1e308, -1e308).Evaluate(0.5));

        Assert.Throws<ArgumentException>(() => TransferFunction.CreateTable(0, double.NaN));
        Assert.Throws<ArgumentException>(() => TransferFunction.CreateGamma(1, double.PositiveInfinity, 0));
        Assert.Throws<ArgumentNullException>(() => new ComponentTransferPrimitive { Alpha = null! });
        Assert.Equal((TransferFunctionKind.Linear, 0.5, 0.25), (transfer.Blue.Kind, transfer.Blue.Slope, transfer.Blue.Intercept));
        Assert.Equal([0, 1, 0.5], transfer.Red.Values);

        // A subregion is in the coordinates of the drawing: scaled by 2, the pixel (1, 1) is 4 pixels
        using var image = new Image<Rgba32>(4, 4);
        image.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), scaled => scaled.Filter(new FilterGraph(new FloodPrimitive(gray) { Subregion = new RectangleD(1, 1, 1, 1) }), static _ => { })), Ct);
        Assert.Equal(gray, image.Frames[0][2, 3]);
        Assert.Equal(default, image.Frames[0][1, 1]);
    }

    [Fact]
    public void AFilterGraphBlursAndCastsShadowsWithinTheSubregionsOfItsInputs()
    {
        // The blur of BlurFilter: the white pixel keeps 0.159244^2 of its alpha (41), in sRGB as in linear light since
        // only white is mixed; with a deviation along x only, the rows above and below stay transparent
        var center = 1 / (1 + (2 * (Math.Exp(-0.5) + Math.Exp(-2) + Math.Exp(-4.5))));
        var pixels = DrawFiltered(new FilterGraph(new GaussianBlurPrimitive(1)));
        Assert.Equal(new Rgba32(255, 255, 255, 41), pixels[1, 1]);
        Assert.Equal(new Rgba32(255, 255, 255, (byte)Math.Floor((255 * center * center * Math.Exp(-0.5)) + 0.5)), pixels[2, 1]);
        pixels = DrawFiltered(new FilterGraph(new GaussianBlurPrimitive(1, 0)));
        Assert.Equal((byte)Math.Floor((255 * center) + 0.5), pixels[1, 1].A);
        Assert.Equal(0, pixels[1, 0].A);

        // The edges are those of the subregion of the input: a white canvas copied in its 3 by 3 pixels at the top left.
        // Transparent beyond them, its corner fades and it spreads beyond; duplicated, it is white everywhere.
        var white = new Rgba32(255, 255, 255);
        var corner = new OffsetPrimitive(default) { Subregion = new RectangleD(0, 0, 3, 3) };
        pixels = DrawFiltered(new FilterGraph(corner, new GaussianBlurPrimitive(1) { Subregion = new RectangleD(0, 0, 6, 6) }), white);
        Assert.InRange(pixels[2, 2].A, 1, 254);
        Assert.InRange(pixels[3, 1].A, 1, 254);
        Assert.Equal(0, pixels[5, 5].A);
        pixels = DrawFiltered(new FilterGraph(corner, new GaussianBlurPrimitive(1) { Subregion = new RectangleD(0, 0, 6, 6), EdgeMode = FilterEdgeMode.Duplicate }), white);
        Assert.Equal(white, pixels[2, 2]);
        Assert.Equal(white, pixels[5, 5]);

        // A drop shadow: the white pixel over its shadow 2 pixels to the right, a gray of 128, which linear light gives back
        pixels = DrawFiltered(new FilterGraph(new DropShadowPrimitive(new Rgba32(128, 128, 128), new PointD(2, 0), 0, 0)));
        Assert.Equal(white, pixels[1, 1]);
        Assert.Equal(new Rgba32(128, 128, 128), pixels[3, 1]);
        Assert.Equal(default, pixels[2, 1]);
        pixels = DrawFiltered(new FilterGraph(new DropShadowPrimitive(new Rgba32(0, 0, 0), new PointD(2, 0), 1, 0)));
        Assert.Equal(new Rgba32(0, 0, 0, (byte)Math.Floor((255 * center) + 0.5)), pixels[3, 1]);
        Assert.Equal(default, pixels[3, 2]);

        Assert.Throws<ArgumentOutOfRangeException>(() => new GaussianBlurPrimitive(-1));
        Assert.Throws<ArgumentException>(() => new GaussianBlurPrimitive(1, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GaussianBlurPrimitive(1) { EdgeMode = (FilterEdgeMode)4 });
        Assert.Throws<ArgumentException>(() => new DropShadowPrimitive(default, new PointD(double.NaN, 0), 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DropShadowPrimitive(default, default, 1, 10001));
    }

    [Fact]
    public void AConvolutionExtendsItsInputAtItsOwnSubregion()
    {
        // feconvolve-region-002 of the web-platform-tests, at a smaller size: a blue flood in the middle, convolved by
        // a box of 9 with a bias of 0.5 over a larger subregion, over light green. The input is transparent around the
        // flood, inside the subregion of the convolution: the bias alone colors it, (0.5, 0.5, 0.5, 0.5) in linear light,
        // white at half its opacity (the reference of the test is (211, 246, 204), with a tolerance of 38). On the flood,
        // blue plus 0.5 in linear light is (0.5, 0.5, 1): (188, 188, 255). Outside the region, nothing changes.
        var lightGreen = new Rgba32(144, 238, 144);
        using var image = new Image<Rgba32>(60, 60, lightGreen);
        var graph = new FilterGraph(
            new FloodPrimitive(new Rgba32(0, 0, 255)) { Subregion = new RectangleD(20, 20, 20, 20) },
            new ConvolveMatrixPrimitive(3, 3, [1, 1, 1, 1, 1, 1, 1, 1, 1]) { Bias = 0.5, Subregion = new RectangleD(10, 10, 40, 40) })
        {
            Region = new RectangleD(10, 10, 40, 40),
        };
        image.Draw(canvas => canvas.Filter(graph, layer => layer.FillRectangle(new Rgba32(0, 0, 0), new RectangleD(1, 1, 1, 1))), Ct);
        Assert.Equal(new Rgba32(200, 247, 200), image.Frames[0][12, 12]);
        Assert.Equal(new Rgba32(200, 247, 200), image.Frames[0][17, 30]);
        Assert.Equal(new Rgba32(188, 188, 255), image.Frames[0][30, 30]);
        Assert.Equal(lightGreen, image.Frames[0][5, 5]);
    }

    [Fact]
    public void AFilterGraphErodesDilatesConvolvesAndDisplaces()
    {
        var white = new Rgba32(255, 255, 255);

        // Dilated by 1, the white pixel is a square of 3; eroded by 1, a white canvas loses its border, beyond which
        // nothing is drawn; along x only, the rows stay as they are
        var pixels = DrawFiltered(new FilterGraph(new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 1, 1)));
        Assert.Equal(white, pixels[0, 0]);
        Assert.Equal(white, pixels[2, 2]);
        Assert.Equal(default, pixels[3, 1]);
        pixels = DrawFiltered(new FilterGraph(new MorphologyPrimitive(FilterMorphologyOperator.Erode, 1, 1)), white);
        Assert.Equal(default, pixels[0, 3]);
        Assert.Equal(default, pixels[5, 5]);
        Assert.Equal(white, pixels[1, 1]);
        Assert.Equal(white, pixels[4, 4]);
        pixels = DrawFiltered(new FilterGraph(new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 2, 0)));
        Assert.Equal(white, pixels[3, 1]);
        Assert.Equal(default, pixels[1, 2]);

        // A chain that reads the drawing is computed within its region only: dilated twice, the pixel is a square of 5
        // that the region cuts, and the drawing beyond the region is not read
        pixels = DrawFiltered(new FilterGraph(new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 1, 1), new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 1, 1)) { Region = new RectangleD(0, 0, 3, 4) });
        Assert.Equal(white, pixels[0, 0]);
        Assert.Equal(white, pixels[2, 3]);
        Assert.Equal(default, pixels[3, 1]);
        Assert.Equal(default, pixels[1, 4]);
        pixels = DrawFiltered(new FilterGraph(new MorphologyPrimitive(FilterMorphologyOperator.Erode, 1, 1)) { Region = new RectangleD(2, 2, 3, 3) }, white);
        Assert.Equal(white, pixels[3, 3]);
        Assert.Equal(default, pixels[2, 3]);
        Assert.Equal(default, pixels[1, 1]);

        // The matrix is turned by a half turn: a weight on the right of the target takes the pixel on the left
        pixels = DrawFiltered(new FilterGraph(new ConvolveMatrixPrimitive(3, 3, [0, 0, 0, 0, 0, 1, 0, 0, 0])));
        Assert.Equal(white, pixels[2, 1]);
        Assert.Equal(default, pixels[1, 1]);

        // A box of 9 on a white canvas: the edges duplicated by default, transparent beyond them 4 / 9 at a corner (113)
        pixels = DrawFiltered(new FilterGraph(new ConvolveMatrixPrimitive(3, 3, [1, 1, 1, 1, 1, 1, 1, 1, 1])), white);
        Assert.Equal(white, pixels[0, 0]);
        pixels = DrawFiltered(new FilterGraph(new ConvolveMatrixPrimitive(3, 3, [1, 1, 1, 1, 1, 1, 1, 1, 1]) { EdgeMode = FilterEdgeMode.Transparent }), white);
        Assert.Equal(new Rgba32(255, 255, 255, 113), pixels[0, 0]);
        Assert.Equal(white, pixels[1, 1]);

        // The bias is added to every component: 0.5 on a transparent pixel is white at half its alpha; with the alpha
        // preserved, half of a gray of 128 is 64, opaque
        pixels = DrawFiltered(new FilterGraph(new ConvolveMatrixPrimitive(1, 1, [1]) { Bias = 0.5 }));
        Assert.Equal(new Rgba32(255, 255, 255, 128), pixels[0, 0]);
        Assert.Equal(white, pixels[1, 1]);
        pixels = DrawFiltered(new FilterGraph(new ConvolveMatrixPrimitive(1, 1, [0.5]) { Divisor = 1, PreserveAlpha = true, ColorSpace = FilterColorSpace.Srgb }), new Rgba32(128, 128, 128));
        Assert.Equal(new Rgba32(64, 64, 64), pixels[3, 3]);

        // A map of red 1 and green 128 / 255, scaled by 2: each pixel takes the one 2 (1 - 1/2) = 1 to its right, and
        // 2 (0.502 - 1/2) = 0.008 below, the nearest being on its row. In linear light, the green is 0.2159, and the
        // pixel taken is 0.568 above: the one on the row above.
        var map = new FloodPrimitive(new Rgba32(255, 128, 0));
        pixels = DrawFiltered(new FilterGraph(map, new DisplacementMapPrimitive(2, FilterInput.FromResult(0)) { Input = FilterInput.SourceGraphic, XChannel = FilterChannel.Red, YChannel = FilterChannel.Green, ColorSpace = FilterColorSpace.Srgb }));
        Assert.Equal(white, pixels[0, 1]);
        Assert.Equal(default, pixels[1, 1]);
        pixels = DrawFiltered(new FilterGraph(map, new DisplacementMapPrimitive(2, FilterInput.FromResult(0)) { Input = FilterInput.SourceGraphic, XChannel = FilterChannel.Red, YChannel = FilterChannel.Green }));
        Assert.Equal(white, pixels[0, 2]);

        Assert.Throws<ArgumentOutOfRangeException>(() => new MorphologyPrimitive((FilterMorphologyOperator)2, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MorphologyPrimitive(FilterMorphologyOperator.Erode, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConvolveMatrixPrimitive(0, 1, []));
        Assert.Throws<ArgumentException>(() => new ConvolveMatrixPrimitive(2, 1, [1]));
        Assert.Throws<ArgumentException>(() => new ConvolveMatrixPrimitive(1, 1, [double.NaN]));
        Assert.Throws<ArgumentException>(() => new ConvolveMatrixPrimitive(1, 1, [1]) { Divisor = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConvolveMatrixPrimitive(3, 3, new double[9]) { TargetX = 3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DisplacementMapPrimitive(1, FilterInput.SourceGraphic) { XChannel = (FilterChannel)4 });
        Assert.Throws<ArgumentException>(() => new DisplacementMapPrimitive(double.NaN, FilterInput.SourceGraphic));
        Assert.Equal((1, 1, FilterEdgeMode.Duplicate), (new ConvolveMatrixPrimitive(3, 3, new double[9]).TargetX, new ConvolveMatrixPrimitive(3, 3, new double[9]).TargetY, new ConvolveMatrixPrimitive(3, 3, new double[9]).EdgeMode));
    }

    [Fact]
    public void AFilterGraphMakesTheNoiseOfTheReferenceCode()
    {
        // At the origin, every octave of the noise is zero: the fractal noise is one half, and the turbulence nothing
        var pixels = DrawFiltered(new FilterGraph(new TurbulencePrimitive(FilterTurbulenceType.FractalNoise, 0.1, 0.1, 2, 0) { ColorSpace = FilterColorSpace.Srgb }));
        Assert.Equal(new Rgba32(128, 128, 128, 128), pixels[0, 0]);
        pixels = DrawFiltered(new FilterGraph(new TurbulencePrimitive(FilterTurbulenceType.Turbulence, 0.1, 0.1, 2, 0) { ColorSpace = FilterColorSpace.Srgb }));
        Assert.Equal(default, pixels[0, 0]);

        // The values of a transcription of the reference code of "Filter Effects Module Level 1" in another language,
        // at the top left corner of a pixel, with seeds 0 (taken as 1) and 7, with tiles stitched on the canvas (a
        // frequency of 0.4 is 2 cycles on 6 pixels, 1/3)
        Assert.Equal(new Rgba32(157, 73, 135, 120), Noise(FilterTurbulenceType.FractalNoise, 0.1, 0.1, 2, 0, stitch: false)[3, 2]);
        Assert.Equal(new Rgba32(27, 54, 81, 89), Noise(FilterTurbulenceType.Turbulence, 0.25, 0.15, 3, 0, stitch: false)[5, 1]);
        Assert.Equal(new Rgba32(102, 103, 157, 102), Noise(FilterTurbulenceType.FractalNoise, 0.05, 0.2, 1, 7, stitch: false)[4, 4]);
        Assert.Equal(new Rgba32(77, 168, 155, 82), Noise(FilterTurbulenceType.FractalNoise, 0.4, 0.25, 2, 3, stitch: true)[5, 2]);
        Assert.Equal(new Rgba32(134, 105, 105, 169), Noise(FilterTurbulenceType.Turbulence, 0.4, 0.25, 2, 3, stitch: true)[1, 4]);

        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulencePrimitive((FilterTurbulenceType)2, 0, 0, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulencePrimitive(FilterTurbulenceType.Turbulence, -1, 0, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulencePrimitive(FilterTurbulenceType.Turbulence, 0, double.NaN, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulencePrimitive(FilterTurbulenceType.Turbulence, 0, 0, -1, 0));

        static FilteredPixels Noise(FilterTurbulenceType type, double frequencyX, double frequencyY, int octaves, int seed, bool stitch)
            => DrawFiltered(new FilterGraph(new TurbulencePrimitive(type, frequencyX, frequencyY, octaves, seed) { StitchTiles = stitch, ColorSpace = FilterColorSpace.Srgb }));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(13, 7)]
    public void AStitchedNoiseRepeatsWithoutASeam(int left, int top)
    {
        // The largest step between two neighbors inside the tile, and between its last column or row and its first one
        const int Size = 100;
        var (inside, seam) = Measure(stitch: true);
        Assert.InRange(seam, 0, inside);
        (inside, seam) = Measure(stitch: false);
        Assert.True(seam > 2 * inside, $"{seam} at the seam, {inside} inside");

        (int Inside, int Seam) Measure(bool stitch)
        {
            using var image = new Image<Rgba32>(left + Size, top + Size);
            var noise = new FilterGraph(new TurbulencePrimitive(FilterTurbulenceType.FractalNoise, 0.05, 0.05, 2, 3) { StitchTiles = stitch, Subregion = new RectangleD(left, top, Size, Size), ColorSpace = FilterColorSpace.Srgb });
            image.Draw(canvas => canvas.Filter(noise, static _ => { }), Ct);
            var largestInside = 0;
            var largestSeam = 0;
            for (var y = 0; y < Size; y++)
            {
                for (var x = 0; x < Size; x++)
                {
                    var alpha = image.Frames[0][left + x, top + y].A;
                    var right = Math.Abs(alpha - image.Frames[0][left + ((x + 1) % Size), top + y].A);
                    var below = Math.Abs(alpha - image.Frames[0][left + x, top + ((y + 1) % Size)].A);
                    if (x == Size - 1)
                    {
                        largestSeam = Math.Max(largestSeam, right);
                    }
                    else
                    {
                        largestInside = Math.Max(largestInside, right);
                    }

                    if (y == Size - 1)
                    {
                        largestSeam = Math.Max(largestSeam, below);
                    }
                    else
                    {
                        largestInside = Math.Max(largestInside, below);
                    }
                }
            }

            return (largestInside, largestSeam);
        }
    }

    [Fact]
    public void AFilterGraphLightsTheSurfaceOfTheAlpha()
    {
        var white = new Rgba32(255, 255, 255);
        var orange = new Rgba32(200, 100, 50);

        // A flat surface (an opaque canvas) lit from above is the color of the light, to its corners; from 45 degrees,
        // N.L = cos(45) (180)
        Assert.Equal(orange, Diffuse(new DistantLight(0, 90), orange, white)[0, 0]);
        Assert.Equal(orange, Diffuse(new DistantLight(0, 90), orange, white)[3, 3]);
        Assert.Equal(new Rgba32(180, 180, 180), Diffuse(new DistantLight(0, 45), white, white)[2, 2]);

        // The slope on the right of the white pixel: Nx = -1/4 (2 (0 - 1)) = 1/2, so N.L = 1 / sqrt(1.25) (228)
        Assert.Equal(new Rgba32(228, 228, 228), Diffuse(new DistantLight(0, 90), white, color: null)[2, 1]);

        // A point light 5 above (3, 3), the surface 1 high: straight above, all of it; 3 pixels away, 4 / 5 (204). A spot
        // toward the surface below it, in a cone of 10 degrees, does not reach (0, 3), where -L.S = 4 / 5; without a
        // cone, it reaches it with 4 / 5 of its light, at 4 / 5 (163)
        Assert.Equal(white, Diffuse(new PointLight(3, 3, 5), white, white)[3, 3]);
        Assert.Equal(new Rgba32(204, 204, 204), Diffuse(new PointLight(3, 3, 5), white, white)[0, 3]);
        var spot = new SpotLight(3, 3, 5, 3, 3, 0) { LimitingConeAngle = 10 };
        Assert.Equal(white, Diffuse(spot, white, white)[3, 3]);
        Assert.Equal(new Rgba32(0, 0, 0), Diffuse(spot, white, white)[0, 3]);
        Assert.Equal(new Rgba32(163, 163, 163), Diffuse(new SpotLight(3, 3, 5, 3, 3, 0), white, white)[0, 3]);

        // A specular light has the alpha of its largest component: (200, 100, 50) is (1, 0.5, 0.25) at 200. From 45
        // degrees, N.H = cos(22.5), squared 0.8536 (218).
        Assert.Equal(new Rgba32(255, 128, 64, 200), Specular(new DistantLight(0, 90), orange, exponent: 1)[2, 2]);
        Assert.Equal(new Rgba32(255, 255, 255, 218), Specular(new DistantLight(0, 45), white, exponent: 2)[2, 2]);

        Assert.Throws<ArgumentNullException>(() => new DiffuseLightingPrimitive(null!, white));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiffuseLightingPrimitive(new DistantLight(0, 0), white) { DiffuseConstant = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpecularLightingPrimitive(new DistantLight(0, 0), white) { SpecularExponent = 0.5 });
        Assert.Throws<ArgumentException>(() => new SpecularLightingPrimitive(new DistantLight(0, 0), white) { SurfaceScale = double.NaN });
        Assert.Throws<ArgumentException>(() => new DistantLight(double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PointLight(0, 0, 1e9));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotLight(0, 0, 0, 0, 0, 0) { SpecularExponent = 200 });

        static FilteredPixels Diffuse(FilterLightSource light, Rgba32 lightColor, Rgba32? color)
            => DrawFiltered(new FilterGraph(new DiffuseLightingPrimitive(light, lightColor) { ColorSpace = FilterColorSpace.Srgb }), color);

        static FilteredPixels Specular(FilterLightSource light, Rgba32 lightColor, double exponent)
            => DrawFiltered(new FilterGraph(new SpecularLightingPrimitive(light, lightColor) { SpecularExponent = exponent, ColorSpace = FilterColorSpace.Srgb }), new Rgba32(255, 255, 255));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALightingIsScaledWithTheDrawing(bool isSpecular)
    {
        // A surface drawn at twice its size is twice as high: the same pixels as a drawing whose lengths are doubled
        using var scaled = Draw(scale: 2, unit: 1);
        using var large = Draw(scale: 1, unit: 2);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
            {
                Assert.Equal(large.Frames[0][x, y], scaled.Frames[0][x, y]);
            }
        }

        Image<Rgba32> Draw(double scale, double unit)
        {
            var light = new PointLight(8 * unit, 6 * unit, 10 * unit);
            FilterPrimitive lighting = isSpecular
                ? new SpecularLightingPrimitive(light, new Rgba32(255, 200, 100)) { SurfaceScale = 5 * unit, SpecularExponent = 4 }
                : new DiffuseLightingPrimitive(light, new Rgba32(255, 200, 100)) { SurfaceScale = 5 * unit };
            var graph = new FilterGraph(new GaussianBlurPrimitive(2 * unit, 2 * unit), lighting) { Region = new RectangleD(0, 0, 24 * unit, 24 * unit) };
            var image = new Image<Rgba32>(48, 48);
            image.Draw(
                canvas => canvas.Transform(AffineTransform.CreateScale(scale, scale), drawing =>
                    drawing.Filter(graph, layer => layer.FillRectangle(new Rgba32(255, 255, 255), new RectangleD(6 * unit, 6 * unit, 12 * unit, 12 * unit)))),
                Ct);
            return image;
        }
    }

    [Fact]
    public void AFilterGraphDrawsWhatACallbackDraws()
    {
        // What the callback draws, in the subregion, and nothing of the drawing
        var red = new Rgba32(255, 0, 0);
        DrawingAction square = canvas => canvas.FillRectangle(red, new Rectangle(2, 2, 2, 2));
        var pixels = DrawFiltered(new FilterGraph(new ImagePrimitive(square)));
        Assert.Equal(red, pixels[2, 2]);
        Assert.Equal(red, pixels[3, 3]);
        Assert.Equal(default, pixels[1, 1]);
        pixels = DrawFiltered(new FilterGraph(new ImagePrimitive(square) { Subregion = new RectangleD(0, 0, 3, 3) }));
        Assert.Equal(red, pixels[2, 2]);
        Assert.Equal(default, pixels[3, 3]);

        // Under the drawing, then read in linear light: the same colors
        pixels = DrawFiltered(new FilterGraph(new ImagePrimitive(square), new MergePrimitive(FilterInput.FromResult(0), FilterInput.SourceGraphic), new ColorMatrixPrimitive(ColorMatrix.CreateBrightness(1.0000001))));
        Assert.Equal(red, pixels[3, 2]);
        Assert.Equal(new Rgba32(255, 255, 255), pixels[1, 1]);

        // Through the transformation of the canvas: scaled by 2, the square of 1 at (1, 1) is the square of 2 at (2, 2)
        using var image = new Image<Rgba32>(6, 6);
        image.Draw(canvas => canvas.Transform(AffineTransform.CreateScale(2, 2), scaled => scaled.Filter(new FilterGraph(new ImagePrimitive(inner => inner.FillRectangle(red, new Rectangle(1, 1, 1, 1)))), static _ => { })), Ct);
        Assert.Equal(red, image.Frames[0][2, 2]);
        Assert.Equal(red, image.Frames[0][3, 3]);
        Assert.Equal(default, image.Frames[0][4, 4]);

        Assert.Throws<ArgumentNullException>(() => new ImagePrimitive(null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    public void AGraphThatDoesNotReadTheDrawingComputesTheSubregionsOnly(int index)
    {
        // The surfaces of a graph that reads neither the drawing nor its alpha hold only the pixels its subregions cover.
        // After a primitive that reads the drawing in an empty subregion, and that nothing reads, the graph computes on
        // surfaces of the whole layer, and gives the same pixels, on layers of 8-bit and of 16-bit samples. The last two
        // graphs filter a backdrop, whose edges are mirrored.
        var isBackdrop = index >= 13;
        var expected = DrawGraph<Rgba32>(new FilterGraph([new OffsetPrimitive(default) { Input = FilterInput.SourceGraphic, Subregion = new RectangleD(0, 0, 0, 0) }, .. CreatePrimitives(index, 1)]), isBackdrop);
        var actual = DrawGraph<Rgba32>(new FilterGraph(CreatePrimitives(index, 0)), isBackdrop);
        Assert.Equal(expected, actual);
        Assert.True(Array.Exists(actual, pixel => pixel.A != 0 && pixel != new Rgba32(200, 40, 90)));

        var expectedWide = DrawGraph<Rgba64>(new FilterGraph([new OffsetPrimitive(default) { Input = FilterInput.SourceGraphic, Subregion = new RectangleD(0, 0, 0, 0) }, .. CreatePrimitives(index, 1)]), isBackdrop);
        var actualWide = DrawGraph<Rgba64>(new FilterGraph(CreatePrimitives(index, 0)), isBackdrop);
        Assert.Equal(expectedWide, actualWide);

        static FilterPrimitive[] CreatePrimitives(int index, int first)
        {
            var noise = new TurbulencePrimitive(FilterTurbulenceType.FractalNoise, 0.08, 0.1, 3, 5) { Subregion = new RectangleD(20, 12, 30, 24) };
            var around = new RectangleD(10, 6, 50, 36);
            var white = new Rgba32(255, 255, 255);
            return index switch
            {
                0 => [noise, new GaussianBlurPrimitive(3)],
                1 => [noise, new GaussianBlurPrimitive(3) { EdgeMode = FilterEdgeMode.Duplicate }],
                2 => [noise, new GaussianBlurPrimitive(3) { EdgeMode = FilterEdgeMode.Wrap, Subregion = around }],
                3 => [noise, new GaussianBlurPrimitive(2.5, 1) { EdgeMode = FilterEdgeMode.Mirror }],
                4 => [noise, new GaussianBlurPrimitive(1) { EdgeMode = FilterEdgeMode.Duplicate, Subregion = around }],
                5 => [new FloodPrimitive(white) { Subregion = new RectangleD(30, 20, 10, 8) }, new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 40, 3) { Subregion = new RectangleD(5, 5, 50, 40) }],
                6 => [noise, new MorphologyPrimitive(FilterMorphologyOperator.Erode, 2, 2)],
                7 => [noise, new DiffuseLightingPrimitive(new PointLight(30, 20, 10), white) { Subregion = around }],
                8 => [noise, new SpecularLightingPrimitive(new DistantLight(45, 30), white)],
                9 => [noise, new DropShadowPrimitive(new Rgba32(0, 0, 0), new PointD(3, 2), 2, 2) { Subregion = new RectangleD(8, 4, 50, 40) }],
                10 =>
                [
                    new FloodPrimitive(white) { Subregion = new RectangleD(12, 10, 10, 8) },
                    new FloodPrimitive(new Rgba32(0, 0, 255)) { Subregion = new RectangleD(40, 30, 12, 6) },
                    new CompositePrimitive(FilterCompositeOperator.Arithmetic, FilterInput.FromResult(first + 1)) { Input = FilterInput.FromResult(first), K2 = 0.5, K3 = 0.5, K4 = 0.1 },
                ],
                11 =>
                [
                    noise,
                    new ConvolveMatrixPrimitive(3, 3, [1, 2, 1, 0, 1, 0, 1, 2, 1]) { EdgeMode = FilterEdgeMode.Duplicate, Subregion = around },
                    new OffsetPrimitive(new PointD(2.5, 1.5)),
                    new DisplacementMapPrimitive(6, FilterInput.FromResult(first)),
                ],
                12 => [noise, new TilePrimitive { Subregion = new RectangleD(16, 8, 44, 36) }],
                13 => [noise, new GaussianBlurPrimitive(3)],
                _ => [noise, new DropShadowPrimitive(new Rgba32(0, 0, 0), new PointD(3, 2), 2, 2)],
            };
        }

        static TPixel[] DrawGraph<TPixel>(FilterGraph graph, bool isBackdrop)
            where TPixel : unmanaged
        {
            using var image = new Image<TPixel>(64, 48);
            var paint = new SolidBrush(new Rgba32(200, 40, 90));
            image.Draw(canvas =>
            {
                canvas.FillRectangle(paint, new RectangleD(6, 30, 40, 12));
                if (isBackdrop)
                {
                    canvas.BackdropLayer(graph, new RectangleD(4, 3, 52, 40), 1, static _ => { });
                }
                else
                {
                    canvas.Filter(graph, layer => layer.FillRectangle(paint, new RectangleD(2, 2, 30, 20)));
                }
            }, Ct);

            var pixels = new TPixel[image.Width * image.Height];
            for (var i = 0; i < pixels.Length; i++)
            {
                pixels[i] = image.Frames[0][i % image.Width, i / image.Width];
            }

            return pixels;
        }
    }

    /// <summary>Filters a white pixel at (1, 1) of a canvas of 6 by 6 pixels, or the whole canvas painted with a color.</summary>
    [Fact]
    public void TheWeightsOfAConvolutionCountTowardTheTotalPixels()
    {
        // A matrix of 255 by 255 weights on 64 by 64 pixels applies 266 million weights, more than the limit of a million;
        // one of 3 by 3, 36,864
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = 1_000_000 } };
        using var image = new Image<Rgba32>(64, 64, configuration);
        var large = new FilterGraph(new ConvolveMatrixPrimitive(255, 255, new double[255 * 255]) { Divisor = 1 });
        var exception = Assert.Throws<ImageResourceLimitException>(() => image.Draw(canvas => canvas.Filter(large, layer => layer.FillRectangle(new Rgba32(255, 255, 255), new Rectangle(0, 0, 64, 64))), Ct));
        Assert.Equal(ImageResourceLimitKind.TotalPixels, exception.Kind);
        var small = new FilterGraph(new ConvolveMatrixPrimitive(3, 3, [1, 1, 1, 1, 1, 1, 1, 1, 1]));
        image.Draw(canvas => canvas.Filter(small, layer => layer.FillRectangle(new Rgba32(255, 255, 255), new Rectangle(0, 0, 64, 64))), Ct);
        Assert.Equal(new Rgba32(255, 255, 255), image.Frames[0][32, 32]);
    }

    [Fact]
    public void AnEffectOfASmallDrawingIsTheOneOfTheWholeCanvas()
    {
        // An effect is computed around what is drawn only. Clearing the canvas of the layer first makes all of it drawn on:
        // the pixels are the same
        var cleared = new SolidBrush(new Rgba32(0, 0, 0)) { CompositeMode = CompositeMode.Clear };
        var red = new Rgba32(200, 40, 30, 220);
        var blue = new Rgba32(10, 20, 130, 128);
        DrawingAction square = canvas => canvas.FillRectangle(red, new RectangleD(20.5, 15.25, 9, 7));
        DrawingAction clearedSquare = canvas =>
        {
            canvas.Fill(cleared);
            square(canvas);
        };
        DrawingAction mask = canvas => canvas.FillEllipse(blue, new PointD(26, 20), 7, 4);
        var blur = new GaussianBlurPrimitive(2.5) { Input = FilterInput.SourceAlpha };
        FilterGraph[] graphs =
        [
            new(new OffsetPrimitive(new PointD(3.5, -2))),
            new(blur, new OffsetPrimitive(new PointD(2, 3)), new FloodPrimitive(blue), new CompositePrimitive(FilterCompositeOperator.In, FilterInput.FromResult(1)), new MergePrimitive(FilterInput.FromResult(3), FilterInput.SourceGraphic)),
            new(blur, new ColorMatrixPrimitive(new ColorMatrix([0, 0, 0, 0, 0.5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.4, 0]))),
            new(blur, new ComponentTransferPrimitive { Alpha = TransferFunction.CreateGamma(1, 0.1, 0) }),
            new(new TurbulencePrimitive(FilterTurbulenceType.FractalNoise, 0.1, 0.1, 2, 3), new DisplacementMapPrimitive(8, FilterInput.FromResult(0)) { Input = FilterInput.SourceGraphic }),
            new(new FloodPrimitive(blue), new CompositePrimitive(FilterCompositeOperator.Out, FilterInput.SourceAlpha)),
            new(new FloodPrimitive(blue), new GaussianBlurPrimitive(3), new CompositePrimitive(FilterCompositeOperator.Atop, FilterInput.SourceGraphic)),
            new(new MorphologyPrimitive(FilterMorphologyOperator.Dilate, 3, 2), new ConvolveMatrixPrimitive(3, 3, [1, 2, 1, 0, 1, 0, 1, 1, 1]) { EdgeMode = FilterEdgeMode.Transparent }),
            new(new ConvolveMatrixPrimitive(3, 3, [1, 2, 1, 0, 1, 0, 1, 1, 1]) { Bias = 0.2 }),
        ];
        Check(canvas => canvas.Mask(mask, square), canvas => canvas.Mask(mask, clearedSquare));
        Check(canvas => canvas.Mask(mask, square, MaskMode.Luminance), canvas => canvas.Mask(mask, clearedSquare, MaskMode.Luminance));
        Check(canvas => canvas.InnerShadow(blue, new PointD(2, -1.5), 2, square), canvas => canvas.InnerShadow(blue, new PointD(2, -1.5), 2, clearedSquare));
        foreach (var mode in Enum.GetValues<CompositeMode>())
        {
            Check(canvas => canvas.Layer(1, layer => Combine(layer, square, mode)), canvas => canvas.Layer(1, layer => Combine(layer, clearedSquare, mode)));
        }

        foreach (var graph in graphs)
        {
            Check(canvas => canvas.Filter(graph, square), canvas => canvas.Filter(graph, clearedSquare));
            Check(
                canvas => canvas.Transform(AffineTransform.CreateScale(0.5, 1.5), scaled => scaled.Filter(graph, square)),
                canvas => canvas.Transform(AffineTransform.CreateScale(0.5, 1.5), scaled => scaled.Filter(graph, clearedSquare)));
        }

        void Combine(DrawingCanvas layer, DrawingAction action, CompositeMode mode)
        {
            action(layer);
            layer.Layer(0.75, mask, mode);
        }

        static void Check(DrawingAction drawing, DrawingAction clearedDrawing)
        {
            foreach (var format in (PixelFormat[])[PixelFormat.Rgba32, PixelFormat.Rgba64])
            {
                using var expected = DrawingTestSupport.Create(format, 90, 60);
                using var actual = DrawingTestSupport.Create(format, 90, 60);
                expected.Draw(clearedDrawing, Ct);
                actual.Draw(drawing, Ct);
                Assert.Equal(DrawingTestSupport.ReadSamples(expected.Frames[0]), DrawingTestSupport.ReadSamples(actual.Frames[0]));
            }
        }
    }

    [Fact]
    public void AFilterGraphOfASmallDrawingDoesNotFilterTheWholeCanvas()
    {
        // The weights of a matrix are counted for the pixels that are filtered: 1000 by 1000 times 100 is more than the limit
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = 10_000_000 } };
        using var image = new Image<Rgba32>(1000, 1000, configuration);
        var kernel = new double[100];
        kernel.AsSpan().Fill(1);
        var graph = new FilterGraph(new ConvolveMatrixPrimitive(10, 10, kernel) { EdgeMode = FilterEdgeMode.Transparent });
        image.Draw(canvas => canvas.Filter(graph, layer => layer.FillRectangle(new Rgba32(255, 0, 0), new Rectangle(500, 500, 20, 20))), Ct);
        Assert.Equal(new Rgba32(255, 0, 0), image.Frames[0][510, 510]);
        Assert.Equal(default, image.Frames[0][300, 300]);
    }

    private static FilteredPixels DrawFiltered(Filter filter, Rgba32? color = null)
    {
        using var image = new Image<Rgba32>(6, 6);
        image.Draw(canvas => canvas.Filter(filter, layer => layer.FillRectangle(color ?? new Rgba32(255, 255, 255), color is null ? new Rectangle(1, 1, 1, 1) : new Rectangle(0, 0, 6, 6))), Ct);
        var pixels = new Rgba32[36];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = image.Frames[0][i % 6, i / 6];
        }

        return new FilteredPixels(pixels);
    }

    private sealed class FilteredPixels(Rgba32[] pixels)
    {
        public Rgba32 this[int x, int y] => pixels[x + (6 * y)];
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Paint colors of a profile
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void PaintsOfAProfileAreConvertedToTheColorSpaceOfTheImage()
    {
        var displayP3 = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        var red = new Rgba64(65535, 0, 0);

        // The red of sRGB, on an image whose profile is Display P3: (0.9175, 0.2003, 0.1386) of its samples, where
        // the red (65535, 0, 0) of the image is a color sRGB does not have
        using (var image = new Image<Rgba64>(2, 1))
        {
            image.Metadata.IccProfile = displayP3;
            image.Draw(
                canvas =>
                {
                    canvas.FillRectangle(red, new Rectangle(0, 0, 1, 1));
                    canvas.PaintProfile(IccProfile.Srgb, inner => inner.FillRectangle(red, new Rectangle(1, 0, 1, 1)));
                },
                Ct);
            Assert.Equal(red, image.Frames[0][0, 0]);
            var converted = image.Frames[0][1, 0];
            Assert.InRange(converted.R, (0.9175 * 65535) - 80, (0.9175 * 65535) + 80);
            Assert.InRange(converted.G, (0.2003 * 65535) - 80, (0.2003 * 65535) + 80);
            Assert.InRange(converted.B, (0.1386 * 65535) - 80, (0.1386 * 65535) + 80);
            Assert.Equal(65535, converted.A);

            // It is the conversion of an ICC transform between the two profiles
            ushort[] expected = [65535, 0, 0];
            IccColorTransform.Create(IccProfile.Srgb, displayP3).Convert(expected, expected);
            Assert.Equal(new Rgba64(expected[0], expected[1], expected[2]), converted);
        }

        // The same image described by a CICP color description instead (the primaries of Display P3, the function
        // of sRGB): the same color, from the chromaticities of the primaries instead of the colorants of a profile
        using (var described = new Image<Rgba64>(1, 1))
        {
            described.Metadata.Cicp = new CicpColorDescription(12, 13, 0, fullRange: true);
            described.Draw(canvas => canvas.PaintProfile(IccProfile.Srgb, inner => inner.Fill(red)), Ct);
            var converted = described.Frames[0][0, 0];
            Assert.InRange(converted.R, (0.9175 * 65535) - 80, (0.9175 * 65535) + 80);
            Assert.InRange(converted.G, (0.2003 * 65535) - 80, (0.2003 * 65535) + 80);
            Assert.InRange(converted.B, (0.1386 * 65535) - 80, (0.1386 * 65535) + 80);
        }

        // On the wider primaries of BT.2020 with the function of BT.709: the light (0.6274, 0.0691, 0.0164), encoded
        // as 1.099 l^0.45 - 0.099, or 4.5 l under 0.018
        using (var wide = new Image<Rgba64>(1, 1))
        {
            wide.Metadata.Cicp = new CicpColorDescription(9, 1, 0, fullRange: true);
            wide.Draw(canvas => canvas.PaintProfile(IccProfile.Srgb, inner => inner.Fill(red)), Ct);
            var converted = wide.Frames[0][0, 0];
            Assert.InRange(converted.R, (((1.099 * Math.Pow(0.6274, 0.45)) - 0.099) * 65535) - 100, (((1.099 * Math.Pow(0.6274, 0.45)) - 0.099) * 65535) + 100);
            Assert.InRange(converted.G, (((1.099 * Math.Pow(0.0691, 0.45)) - 0.099) * 65535) - 100, (((1.099 * Math.Pow(0.0691, 0.45)) - 0.099) * 65535) + 100);
            Assert.InRange(converted.B, (4.5 * 0.0164 * 65535) - 100, (4.5 * 0.0164 * 65535) + 100);
        }

        // On an sRGB image, the colors of sRGB are not changed, bit for bit; those of Display P3 that sRGB does not
        // have are clipped, component by component, and its grays are the same grays
        using (var plain = new Image<Rgba32>(4, 1))
        {
            plain.Draw(
                canvas =>
                {
                    canvas.PaintProfile(IccProfile.Srgb, inner => inner.FillRectangle(new Rgba32(200, 100, 40, 128), new Rectangle(0, 0, 1, 1)));
                    canvas.PaintProfile(displayP3, inner =>
                    {
                        inner.FillRectangle(new Rgba32(255, 0, 0), new Rectangle(1, 0, 1, 1));
                        inner.FillRectangle(new Rgba32(128, 128, 128), new Rectangle(2, 0, 1, 1));
                        inner.FillRectangle(new Rgba32(200, 100, 40), new Rectangle(3, 0, 1, 1));
                    });
                },
                Ct);
            Assert.Equal(new Rgba32(200, 100, 40, 128), plain.Frames[0][0, 0]);
            Assert.Equal(new Rgba32(255, 0, 0), plain.Frames[0][1, 0]);
            Assert.Equal(new Rgba32(128, 128, 128), plain.Frames[0][2, 0], new SampleComparer(1));

            // A color of Display P3 is more saturated than the same samples in sRGB: more red, less green and blue
            var orange = plain.Frames[0][3, 0];
            Assert.True(orange.R > 200 && orange.G < 100 && orange.B < 40);
        }

        // On a grayscale image, a color is the gray that has its luminance in the connection space of the profiles,
        // as a conversion to a gray profile gives it (0.2225 of the light of white for the red of sRGB once adapted
        // to D50, which the function of sRGB encodes as 0.5090), not the luma of its samples (0.2126 of white)
        using (var gray = new Image<Gray16>(2, 1))
        {
            gray.Draw(
                canvas =>
                {
                    canvas.FillRectangle(red, new Rectangle(0, 0, 1, 1));
                    canvas.PaintProfile(IccProfile.Srgb, inner => inner.FillRectangle(red, new Rectangle(1, 0, 1, 1)));
                },
                Ct);
            Assert.Equal(new Gray16(13933), gray.Frames[0][0, 0]);
            Assert.InRange(gray.Frames[0][1, 0].Value, (0.5090 * 65535) - 100, (0.5090 * 65535) + 100);
            ushort[] expected = [65535, 0, 0];
            var luminance = new ushort[1];
            IccColorTransform.Create(IccProfile.Srgb, IccProfile.SrgbGray).Convert(expected, luminance);
            Assert.Equal(new Gray16(luminance[0]), gray.Frames[0][1, 0]);
        }
    }

    [Fact]
    public void EveryColorThatIsGivenIsAColorOfTheProfileOfThePaints()
    {
        var displayP3 = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        var red = new Rgba64(65535, 0, 0);
        var blue = new Rgba64(0, 0, 65535);
        using var image = new Image<Rgba64>(8, 4);
        image.Metadata.IccProfile = displayP3;
        using var texture = new Image<Rgba64>(1, 1, red);
        Rgba64 convertedRed = default;
        Rgba64 convertedBlue = default;
        image.Draw(
            canvas =>
            {
                canvas.PaintProfile(IccProfile.Srgb, inner =>
                {
                    inner.FillRectangle(red, new Rectangle(0, 0, 1, 1));
                    inner.FillRectangle(blue, new Rectangle(1, 0, 1, 1));
                });
            },
            Ct);
        convertedRed = image.Frames[0][0, 0];
        convertedBlue = image.Frames[0][1, 0];
        Assert.NotEqual(red, convertedRed);
        Assert.NotEqual(blue, convertedBlue);

        GradientStop[] stops = [new(0, red), new(1, blue)];
        image.Draw(
            canvas =>
            {
                canvas.Clear(Colors.Transparent);
                canvas.PaintProfile(IccProfile.Srgb, inner =>
                {
                    // The stops of a gradient, in the three spaces their colors are mixed in: at a stop, the color
                    // of the stop
                    inner.FillRectangle(new LinearGradientBrush(new PointD(0.5, 0), new PointD(7.5, 0), stops), new Rectangle(0, 0, 8, 1));
                    inner.FillRectangle(new LinearGradientBrush(new PointD(0.5, 0), new PointD(7.5, 0), stops) { ColorSpace = GradientColorSpace.LinearSrgb }, new Rectangle(0, 1, 8, 1));
                    inner.FillRectangle(new LinearGradientBrush(new PointD(0.5, 0), new PointD(7.5, 0), stops) { ColorSpace = GradientColorSpace.Oklab }, new Rectangle(0, 2, 8, 1));

                    // A layer and the tile of a pattern hold samples of the image: their paints are converted once
                    inner.Layer(1, layer => layer.FillRectangle(red, new Rectangle(0, 3, 1, 1)));
                    inner.FillRectangle(new PatternBrush(new Rectangle(0, 0, 1, 1), tile => tile.Fill(red)), new Rectangle(1, 3, 1, 1));

                    // The color of a shadow, whose drawing is erased here
                    inner.Shadow(red, new PointD(1, 0), 0, shadowed => shadowed.FillRectangle(blue, new Rectangle(2, 3, 1, 1)));

                    // An image that is drawn, or that a brush paints, is samples already: not converted
                    inner.DrawImage(texture.Frames[0], new PointD(4, 3));
                    inner.FillRectangle(new ImageBrush(texture.Frames[0]) { WrapMode = ImageWrapMode.Repeat }, new Rectangle(5, 3, 1, 1));

                    // A scope inside another one: the profile of the image changes nothing
                    inner.PaintProfile(displayP3, same => same.FillRectangle(red, new Rectangle(6, 3, 1, 1)));
                });

                // After the callback, the colors are samples of the image again, also when the callback throws
                try
                {
                    canvas.PaintProfile(IccProfile.Srgb, 1, static (_, _) => throw new FormatException("stop"));
                }
                catch (FormatException)
                {
                }

                canvas.FillRectangle(red, new Rectangle(7, 3, 1, 1));
            },
            Ct);
        var frame = image.Frames[0];
        for (var row = 0; row < 3; row++)
        {
            Assert.Equal(convertedRed, frame[0, row]);
            Assert.Equal(convertedBlue, frame[7, row]);
        }

        // In the middle, the gradient that mixes light is lighter than the one that mixes the stored values
        Assert.True(frame[3, 1].R > frame[3, 0].R);
        Assert.NotEqual(frame[3, 1], frame[3, 2]);
        Assert.Equal(convertedRed, frame[0, 3]);
        Assert.Equal(convertedRed, frame[1, 3]);
        Assert.Equal(convertedBlue, frame[2, 3]);
        Assert.Equal(convertedRed, frame[3, 3]);
        Assert.Equal(red, frame[4, 3]);
        Assert.Equal(red, frame[5, 3]);
        Assert.Equal(red, frame[6, 3]);
        Assert.Equal(red, frame[7, 3]);

        // Clearing the canvas with a color of the profile, and 8-bit samples: the converted color, rounded
        using var narrow = new Image<Rgb24>(1, 1);
        narrow.Metadata.IccProfile = displayP3;
        narrow.Draw(static canvas => canvas.PaintProfile(IccProfile.Srgb, static inner => inner.Clear(new Rgba32(255, 0, 0))), Ct);
        Assert.Equal(new Rgb24((byte)((convertedRed.R + 128) / 257), (byte)((convertedRed.G + 128) / 257), (byte)((convertedRed.B + 128) / 257)), narrow.Frames[0][0, 0]);
    }

    [Fact]
    public void TheProfileOfThePaintsAndTheColorSpaceOfTheImageAreValidated()
    {
        using var image = new Image<Rgba32>(1, 1, new Rgba32(1, 2, 3));
        image.Draw(
            static canvas =>
            {
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.PaintProfile(null!, static _ => { }));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.PaintProfile(IccProfile.Srgb, null!));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.PaintProfile(null!, 1, static (_, _) => { }));
                AssertThrows<ArgumentNullException>(canvas, static canvas => canvas.PaintProfile(IccProfile.Srgb, 1, null!));

                // The colors of the paints are red, green and blue values
                AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.PaintProfile(IccProfile.SrgbGray, static _ => Assert.Fail("The callback ran.")));
                AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.PaintProfile(IccProfile.Cgats001CompatibleCmyk, 1, static (_, _) => Assert.Fail("The callback ran.")));

                // The options are those of a color conversion
                canvas.PaintProfile(IccProfile.Srgb, static inner => inner.Fill(new Rgba32(9, 8, 7)), new IccColorTransformOptions { Intent = IccRenderingIntent.RelativeColorimetric, BlackPointCompensation = false });
            },
            Ct);
        Assert.Equal(new Rgba32(9, 8, 7), image.Frames[0][0, 0]);

        // High dynamic range samples: the light of the white of a paint among them is not chosen implicitly
        foreach (var transfer in new byte[] { 16, 18 })
        {
            using var hdr = new Image<Rgba64>(1, 1);
            hdr.Metadata.Cicp = new CicpColorDescription(9, transfer, 0, fullRange: true);
            hdr.Draw(static canvas => AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.PaintProfile(IccProfile.Srgb, static _ => Assert.Fail("The callback ran."))), Ct);
            Assert.Equal(default, hdr.Frames[0][0, 0]);
        }

        // A profile that cannot label the pixels of the image, and one that cannot be a destination
        using var mislabeled = new Image<Rgba32>(1, 1);
        mislabeled.Metadata.IccProfile = IccProfile.SrgbGray;
        mislabeled.Draw(static canvas => AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.PaintProfile(IccProfile.Srgb, static _ => Assert.Fail("The callback ran."))), Ct);

        // A profile and the linear light label: the color space of the image is ambiguous
        using var ambiguous = new Image<Rgba32>(1, 1);
        ambiguous.Metadata.IccProfile = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
        ambiguous.Metadata.TransferFunction = ColorTransferFunction.Linear;
        ambiguous.Draw(static canvas => AssertThrows<UnsupportedImageFeatureException>(canvas, static canvas => canvas.PaintProfile(IccProfile.Srgb, static _ => Assert.Fail("The callback ran."))), Ct);

        // Samples labeled as linear sRGB: the red of sRGB at half its value is 0.2140 of the light of red
        using var linear = new Image<Rgba64>(1, 1);
        linear.Metadata.TransferFunction = ColorTransferFunction.Linear;
        linear.Draw(static canvas => canvas.PaintProfile(IccProfile.Srgb, static inner => inner.Fill(new Rgba64(32768, 0, 0))), Ct);
        Assert.InRange(linear.Frames[0][0, 0].R, (0.2140 * 65535) - 30, (0.2140 * 65535) + 30);
        Assert.Equal(0, linear.Frames[0][0, 0].G);
    }

    private delegate void CanvasAction(DrawingCanvas canvas);

    private static void AssertThrows<TException>(DrawingCanvas canvas, CanvasAction action)
        where TException : Exception
    {
        try
        {
            action(canvas);
        }
        catch (TException exception) when (exception.GetType() == typeof(TException) || typeof(TException) == typeof(ArgumentException))
        {
            return;
        }

        Assert.Fail($"{typeof(TException).Name} was not thrown.");
    }

    /// <summary>A two-frame 4x3 Rgba32 image with a poster and an EXIF thumbnail; every frame has different pixels.</summary>
    private static Image<Rgba32> NewAnimation() => NewAnimation(pool: null, ImageConfiguration.Default);

    private static Image<Rgba32> NewAnimation(SlabPool? pool, ImageConfiguration configuration)
    {
        var image = new Image<Rgba32>(configuration, new Size(4, 3), new AllocationScope(configuration.Limits, pool), layoutOptions: null);
        for (var i = 0; i < 2; i++)
        {
            var frame = i == 0 ? image.Frames[0] : image.AppendFrame();
            for (var y = 0; y < 3; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    frame[x, y] = new Rgba32((byte)(x * 60), (byte)(y * 100), (byte)(i * 200), (byte)(255 - (x * 40) - i));
                }
            }
        }

        image.SetPosterFrame(image.Frames[1]);
        image.PosterFrame![0, 0] = new Rgba32(5, 6, 7, 8);
        image.Metadata.ExifProfile = new ExifProfile(MetadataBlob.FromOwnedArray(new TiffBuilder(bigEndian: false)
            .Ifd0(TiffBuilder.Short(ExifTiff.ImageWidthTag, 4), TiffBuilder.Short(ExifTiff.ImageLengthTag, 3))
            .Thumbnail("THUMB"u8.ToArray())
            .Build()));
        return image;
    }

    private static int[][] CopyAll(Image<Rgba32> image)
        => [DrawingTestSupport.ReadSamples(image.Frames[0]), DrawingTestSupport.ReadSamples(image.Frames[1]), DrawingTestSupport.ReadSamples(image.PosterFrame!)];

    [Fact]
    public void TheColorsOfTheFiltersAreConvertedAsTheColorsOfThePaints()
    {
        var red = new Rgba32(255, 0, 0);
        var square = new Rectangle(4, 4, 8, 8);

        var expected = Draw(canvas => canvas.FillRectangle(red, square));
        Assert.Equal(new Rgba32(234, 51, 35), expected);
        Assert.Equal(expected, Draw(canvas => canvas.Shadow(red, new PointD(3, 0), 0, inner => inner.FillRectangle(Colors.Black, new Rectangle(1, 4, 7, 8)))));

        // The shadow of a filter, of a shape on the canvas, and of one far from it
        Assert.Equal(expected, Draw(canvas => canvas.Filter(new DropShadowFilter(red, new PointD(3, 0), 0) { ShadowOnly = true }, inner => inner.FillRectangle(Colors.Black, new Rectangle(1, 4, 7, 8)))));
        Assert.Equal(expected, Draw(canvas => canvas.Filter(new DropShadowFilter(red, new PointD(2000, 0), 0), inner => inner.FillRectangle(Colors.Black, new Rectangle(-1996, 4, 8, 8)))));
        Assert.Equal(expected, Draw(canvas => canvas.Filter(new DropShadowFilter(red, new PointD(2000, 0), 0) { ShadowOnly = true }, inner => inner.FillRectangle(Colors.Black, new Rectangle(-1996, 4, 8, 8)))));

        // The primitives of a graph: the colors they are given, and the ones their callback paints with
        Filter[] graphs =
        [
            new FilterGraph(new FloodPrimitive(red)),
            new FilterGraph(new DropShadowPrimitive(red, new PointD(3, 0), 0, 0) { ColorSpace = FilterColorSpace.Srgb }),
            new FilterGraph(new DropShadowPrimitive(red, new PointD(3, 0), 0, 0) { ColorSpace = FilterColorSpace.LinearRgb }),
            new FilterGraph(new DiffuseLightingPrimitive(new DistantLight(0, 90), red) { SurfaceScale = 0, ColorSpace = FilterColorSpace.Srgb }),
            new FilterGraph(new DiffuseLightingPrimitive(new DistantLight(0, 90), red) { SurfaceScale = 0, ColorSpace = FilterColorSpace.LinearRgb }),
            new FilterGraph(new ImagePrimitive(canvas => canvas.FillRectangle(red, new Rectangle(0, 0, 16, 16)))),
        ];
        foreach (var filter in graphs)
        {
            Assert.Equal(expected, Draw(canvas => canvas.Filter(filter, inner => inner.FillRectangle(Colors.Black, new Rectangle(1, 4, 7, 8)))), new SampleComparer(1));
        }

        static Rgba32 Draw(DrawingAction action)
        {
            using var image = new Image<Rgba32>(16, 16);
            image.Metadata.IccProfile = IccTestProfiles.Rgb(IccTestProfiles.DisplayP3Colorants, IccTestProfiles.SrgbCurve());
            image.Draw(canvas => canvas.PaintProfile(IccProfile.Srgb, action), Ct);
            return image.Frames[0][8, 8];
        }
    }

    [Fact]
    public void TheCallbackOfAnImagePrimitiveDrawsAsTheCanvasDoes()
    {
        // Hard edges, linear light, the tolerance of the curves: what the callbacks around the filter say. Its canvas is
        // still the image it draws on
        Assert.Equal(0, CountPartialPixels(static (canvas, draw) => canvas.Antialiasing(enabled: false, draw)));
        Assert.NotEqual(0, CountPartialPixels(static (canvas, draw) => draw(canvas)));

        AssertSame(static (canvas, draw) => canvas.Antialiasing(enabled: false, draw));
        AssertSame(static (canvas, draw) => canvas.Compositing(CompositingSpace.LinearSrgb, draw));
        AssertSame(static (canvas, draw) => canvas.Flattening(1.0 / 512, draw));
        AssertSame(static (canvas, draw) => draw(canvas));

        static void DrawContent(DrawingCanvas canvas)
        {
            Assert.Equal((32, 32), (canvas.Width, canvas.Height));
            canvas.FillRectangle(new Rgba32(255, 0, 0), new Rectangle(2, 2, 20, 28));
            canvas.FillCircle(new Rgba32(0, 255, 0, 128), new PointD(16.3, 15.2), 11.4);
        }

        static int CountPartialPixels(Action<DrawingCanvas, DrawingAction> render)
        {
            using var image = new Image<Rgba32>(32, 32);
            var filter = new FilterGraph(new ImagePrimitive(static canvas => canvas.FillCircle(new Rgba32(0, 255, 0), new PointD(16.3, 15.2), 11.4)));
            image.Draw(canvas => render(canvas, inner => inner.Filter(filter, static _ => { })), Ct);
            var count = 0;
            for (var i = 0; i < 32 * 32; i++)
            {
                count += image.Frames[0][i % 32, i / 32].A is not (0 or 255) ? 1 : 0;
            }

            return count;
        }

        static void AssertSame(Action<DrawingCanvas, DrawingAction> render)
        {
            using var layer = new Image<Rgba32>(32, 32);
            layer.Draw(canvas => render(canvas, static inner => inner.Layer(1, DrawContent)), Ct);
            using var filtered = new Image<Rgba32>(32, 32);
            var filter = new FilterGraph(new ImagePrimitive(DrawContent));
            filtered.Draw(canvas => render(canvas, inner => inner.Filter(filter, static _ => { })), Ct);
            Assert.Equal(DrawingTestSupport.ReadSamples(layer.Frames[0]), DrawingTestSupport.ReadSamples(filtered.Frames[0]));
        }
    }

    [Fact]
    public void AGroupHoldsOnlyThePixelsOfTheClipItStartsUnder()
    {
        // The shadow is cast in the clip by a rectangle outside of it: a layer keeps what is around the clip, and a
        // group does not. A clip that starts in the group does not limit what it holds
        Assert.NotEqual(0, Draw(static canvas => canvas.Clip(new RectangleD(20, 0, 20, 20), static clipped => clipped.Layer(1, DrawContent))));
        Assert.Equal(0, Draw(static canvas => canvas.Clip(new RectangleD(20, 0, 20, 20), static clipped => clipped.Group(new GroupOptions(), DrawContent))));
        Assert.NotEqual(0, Draw(static canvas => canvas.Group(new GroupOptions(), static grouped => grouped.Clip(new RectangleD(20, 0, 20, 20), DrawContent))));

        static void DrawContent(DrawingCanvas canvas)
            => canvas.Shadow(Colors.Black, new PointD(12, 0), 1, static inner => inner.FillRectangle(White, new Rectangle(10, 4, 6, 10)));

        static int Draw(DrawingAction action)
        {
            using var image = new Image<Rgba32>(60, 20);
            image.Draw(action, Ct);
            return image.Frames[0][24, 9].A;
        }
    }

    [Fact]
    public void TheListsOfTheFiltersCannotBeChanged()
    {
        AssertReadOnly(new ConvolveMatrixPrimitive(1, 1, [2]).Kernel);
        AssertReadOnly(new FilterChain(new FilterGraph(new FloodPrimitive(new Rgba32(255, 0, 0)))).Filters);
        AssertReadOnly(new FilterGraph(new FloodPrimitive(new Rgba32(255, 0, 0))).Primitives);
        AssertReadOnly(new MergePrimitive(FilterInput.SourceGraphic).Inputs);
        AssertReadOnly(TransferFunction.CreateTable(0, 1).Values);
        AssertReadOnly(new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]).Channels);

        static void AssertReadOnly<T>(IReadOnlyList<T> list)
        {
            Assert.IsNotAssignableTo<T[]>(list);
            Assert.Throws<NotSupportedException>(() => ((IList<T>)list)[0] = list[0]);
        }
    }

    [Fact]
    public void AColorMatrixWhoseTermsOverflowAndCancelGivesZero()
    {
        // The terms are added in double precision, and a sum that is not a number is 0: Chromium and Firefox also give
        // black for contrast(1e38), whose terms overflow in single precision
        using var image = new Image<Rgba32>(20, 1, new Rgba32(255, 255, 255));
        image.ApplyColorMatrix(ColorMatrix.CreateContrast(double.MaxValue), Ct);
        using var large = new Image<Rgba32>(20, 1, new Rgba32(255, 255, 255));
        large.ApplyColorMatrix(ColorMatrix.CreateContrast(1e300), Ct);
        for (var x = 0; x < 20; x++)
        {
            Assert.Equal(new Rgba32(0, 0, 0), image.Frames[0][x, 0]);
            Assert.Equal(new Rgba32(255, 255, 255), large.Frames[0][x, 0]);
        }
    }
}
