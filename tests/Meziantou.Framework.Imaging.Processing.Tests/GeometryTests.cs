using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Tests;

public sealed class GeometryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void RectangleBoundsAreExclusive()
    {
        var rectangle = new Rectangle(2, 3, 4, 5);
        Assert.Equal(6, rectangle.Right);
        Assert.Equal(8, rectangle.Bottom);
        Assert.True(rectangle.Contains(new Point(5, 7)));
        Assert.False(rectangle.Contains(new Point(6, 7)));
        Assert.False(rectangle.Contains(new Point(5, 8)));
    }

    [Fact]
    public void RectangleRejectsOverflowingBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rectangle(int.MaxValue, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rectangle(0, int.MaxValue - 1, 1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rectangle(0, 0, -1, 1));
        Assert.Equal(int.MaxValue, new Rectangle(int.MaxValue - 1, 0, 1, 1).Right);
    }

    [Fact]
    public void FromLtrbRejectsInvertedBounds()
    {
        Assert.Equal(new Rectangle(1, 2, 3, 4), Rectangle.FromLTRB(1, 2, 4, 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rectangle.FromLTRB(5, 0, 4, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rectangle.FromLTRB(int.MinValue, 0, int.MaxValue, 1));
    }

    [Fact]
    public void IntersectReturnsEmptyWhenDisjoint()
    {
        Assert.Equal(new Rectangle(2, 2, 2, 2), Rectangle.Intersect(new Rectangle(0, 0, 4, 4), new Rectangle(2, 2, 4, 4)));
        Assert.Equal(Rectangle.Empty, Rectangle.Intersect(new Rectangle(0, 0, 2, 2), new Rectangle(2, 0, 2, 2)));
        Assert.False(new Rectangle(0, 0, 2, 2).IntersectsWith(new Rectangle(2, 0, 2, 2)));
    }

    [Fact]
    public void SizeRejectsNegativeDimensions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Size(-1, 1));
        Assert.True(new Size(0, 5).IsEmpty);
        Assert.Equal(4_294_836_225L, new Size(65535, 65535).Area);
        Assert.Equal("3x4", new Size(3, 4).ToString());
    }

    [Fact]
    public void RectanglesMayStartAtNegativeCoordinates()
    {
        var rectangle = new Rectangle(-5, -2, 10, 4);
        Assert.Equal((5, 2), (rectangle.Right, rectangle.Bottom));
        Assert.Equal(new Rectangle(0, 0, 5, 2), Rectangle.Intersect(rectangle, new Rectangle(0, 0, 100, 100)));
        Assert.Equal(new Rectangle(int.MinValue, 0, int.MaxValue, 1), Rectangle.FromLTRB(int.MinValue, 0, -1, 1));
        Assert.Equal(-1, Rectangle.FromLTRB(int.MinValue, 0, -1, 1).Right);
    }

    [Fact]
    public void RectangleMembers()
    {
        var rectangle = new Rectangle(new Point(1, 2), new Size(3, 4));
        Assert.Equal((1, 2, 3, 4), (rectangle.Left, rectangle.Top, rectangle.Width, rectangle.Height));
        Assert.Equal(new Point(1, 2), rectangle.Location);
        Assert.Equal(new Size(3, 4), rectangle.Size);
        Assert.False(rectangle.IsEmpty);
        Assert.True(new Rectangle(1, 1, 0, 5).IsEmpty);
        Assert.True(Rectangle.Empty.IsEmpty);
        Assert.True(rectangle.Contains(new Rectangle(1, 2, 3, 4)));
        Assert.True(rectangle.Contains(new Rectangle(2, 3, 1, 1)));
        Assert.False(rectangle.Contains(new Rectangle(2, 3, 3, 1)));
        Assert.True(rectangle.IntersectsWith(new Rectangle(3, 5, 10, 10)));
        Assert.False(rectangle.IntersectsWith(new Rectangle(4, 2, 1, 1))); // touching the exclusive right bound
        Assert.False(rectangle.IntersectsWith(new Rectangle(2, 3, 0, 0))); // empty rectangles never intersect
        Assert.Equal("1,2 3x4", rectangle.ToString());
        Assert.True(rectangle == new Rectangle(1, 2, 3, 4));
        Assert.True(rectangle != new Rectangle(1, 2, 3, 5));
        Assert.Equal(rectangle.GetHashCode(), new Rectangle(1, 2, 3, 4).GetHashCode());
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rectangle(new Point(int.MaxValue, 0), new Size(1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rectangle(0, 0, 1, -1));
    }

    [Fact]
    public void PointAndSizeMembers()
    {
        var (x, y) = new Point(-3, 4);
        Assert.Equal((-3, 4), (x, y));
        Assert.Equal("(-3, 4)", new Point(-3, 4).ToString());
        Assert.Equal(Point.Empty, default);
        Assert.True(new Point(1, 2) == new Point(1, 2));
        Assert.True(new Point(1, 2) != new Point(2, 1));

        var (width, height) = new Size(5, 6);
        Assert.Equal((5, 6), (width, height));
        Assert.Equal(30, new Size(5, 6).Area);
        Assert.Equal((long)int.MaxValue * int.MaxValue, new Size(int.MaxValue, int.MaxValue).Area);
        Assert.True(Size.Empty.IsEmpty);
        Assert.True(new Size(5, 0).IsEmpty);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Size(1, -1));
        Assert.True(new Size(1, 2) != new Size(2, 1));
    }

    [Fact]
    public void PointDHoldsSubPixelPositions()
    {
        var point = new PointD(1.5, -2.25);
        Assert.Equal(1.5, point.X);
        Assert.Equal(-2.25, point.Y);
        var (x, y) = point;
        Assert.Equal((1.5, -2.25), (x, y));
        Assert.Equal(new PointD(1.5, -2.25), point);
        Assert.True(point == new PointD(1.5, -2.25));
        Assert.True(point != new PointD(1.5, 2.25));
        Assert.Equal(point.GetHashCode(), new PointD(1.5, -2.25).GetHashCode());
        Assert.Equal("(1.5, -2.25)", point.ToString());
        Assert.Equal(default, PointD.Empty);

        // A pixel coordinate is the top-left corner of that pixel
        PointD converted = new Point(3, 4);
        Assert.Equal(new PointD(3, 4), converted);
        Assert.Equal(new PointD(3, 4), PointD.FromPoint(new Point(3, 4)));

        // Equality is the equality of the coordinates as values: a point that is not a number equals itself
        Assert.Equal(new PointD(double.NaN, 0), new PointD(double.NaN, 0));
    }

    [Fact]
    public void RectangleDHoldsSubPixelBounds()
    {
        var rectangle = new RectangleD(0.5, 1.25, 2, 3.5);
        Assert.Equal((0.5, 1.25, 2d, 3.5), (rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height));
        Assert.Equal((0.5, 1.25, 2.5, 4.75), (rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom));
        Assert.False(rectangle.IsEmpty);
        Assert.True(new RectangleD(1, 1, 0, 5).IsEmpty);
        Assert.True(new RectangleD(1, 1, 5, 0).IsEmpty);
        Assert.Equal(default, RectangleD.Empty);
        Assert.Equal(rectangle, RectangleD.FromLTRB(0.5, 1.25, 2.5, 4.75));
        Assert.True(rectangle == RectangleD.FromLTRB(0.5, 1.25, 2.5, 4.75));
        Assert.True(rectangle != new RectangleD(0.5, 1.25, 2, 3));
        Assert.Equal(rectangle.GetHashCode(), new RectangleD(0.5, 1.25, 2, 3.5).GetHashCode());
        Assert.Equal("0.5,1.25 2x3.5", rectangle.ToString());

        // A rectangle of pixels is the area those pixels cover
        RectangleD converted = new Rectangle(1, 2, 3, 4);
        Assert.Equal(new RectangleD(1, 2, 3, 4), converted);
        Assert.Equal(new RectangleD(1, 2, 3, 4), RectangleD.FromRectangle(new Rectangle(1, 2, 3, 4)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new RectangleD(0, 0, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RectangleD(0, 0, 1, -0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RectangleD(0, 0, double.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RectangleD(0, 0, 1, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => RectangleD.FromLTRB(2, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RectangleD.FromLTRB(0, 2, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RectangleD.FromLTRB(0, 0, double.NaN, 1));
    }

    [Fact]
    public void PointDArithmeticWorksOnBothCoordinates()
    {
        var a = new PointD(1.5, -2);
        var b = new PointD(0.25, 4);
        Assert.Equal(new PointD(1.75, 2), a + b);
        Assert.Equal(new PointD(1.25, -6), a - b);
        Assert.Equal(new PointD(-1.5, 2), -a);
        Assert.Equal(new PointD(3, -4), a * 2);
        Assert.Equal(new PointD(3, -4), 2 * a);
        Assert.Equal(new PointD(0.75, -1), a / 2);
        Assert.Equal(a + b, PointD.Add(a, b));
        Assert.Equal(a - b, PointD.Subtract(a, b));
        Assert.Equal(-a, PointD.Negate(a));
        Assert.Equal(a * 2, PointD.Multiply(a, 2));
        Assert.Equal(a / 2, PointD.Divide(a, 2));
        Assert.Equal(new PointD(2.5, 1), a.Offset(1, 3));
    }

    [Fact]
    public void PointDDistanceIsTheLengthOfTheSegment()
    {
        Assert.Equal(5, new PointD(1, 1).DistanceTo(new PointD(4, 5)));
        Assert.Equal(5, new PointD(4, 5).DistanceTo(new PointD(1, 1)));
        Assert.Equal(0, new PointD(2.5, -1).DistanceTo(new PointD(2.5, -1)));
    }

    [Fact]
    public void RectangleDExposesItsLocationAndItsCenter()
    {
        var rectangle = new RectangleD(1, 2, 4, 3);
        Assert.Equal(new PointD(1, 2), rectangle.Location);
        Assert.Equal(new PointD(3, 3.5), rectangle.Center);
    }

    [Fact]
    public void RectangleDContainsItsLeftAndTopSidesOnly()
    {
        var rectangle = new RectangleD(1, 2, 4, 3);
        Assert.True(rectangle.Contains(new PointD(1, 2)));
        Assert.True(rectangle.Contains(new PointD(4.999, 4.999)));
        Assert.False(rectangle.Contains(new PointD(5, 3)));
        Assert.False(rectangle.Contains(new PointD(3, 5)));
        Assert.False(rectangle.Contains(new PointD(0.999, 3)));
        Assert.False(rectangle.Contains(new PointD(double.NaN, 3)));

        Assert.True(rectangle.Contains(rectangle));
        Assert.True(rectangle.Contains(new RectangleD(2, 3, 3, 2)));
        Assert.False(rectangle.Contains(new RectangleD(2, 3, 3.5, 2)));
    }

    [Fact]
    public void RectangleDIntersectAndUnion()
    {
        var a = new RectangleD(0, 0, 4, 4);
        var b = new RectangleD(2.5, 1, 4, 1.5);
        Assert.Equal(new RectangleD(2.5, 1, 1.5, 1.5), RectangleD.Intersect(a, b));
        Assert.Equal(new RectangleD(0, 0, 6.5, 4), RectangleD.Union(a, b));
        Assert.True(a.IntersectsWith(b));

        // Rectangles that only touch have no area in common
        var touching = new RectangleD(4, 0, 2, 2);
        Assert.Equal(RectangleD.Empty, RectangleD.Intersect(a, touching));
        Assert.False(a.IntersectsWith(touching));

        // A rectangle without area still counts for its position in a union
        Assert.Equal(new RectangleD(0, 0, 10, 4), RectangleD.Union(a, new RectangleD(6, 2, 4, 0)));
    }

    [Fact]
    public void RectangleDOffsetAndInflate()
    {
        var rectangle = new RectangleD(1, 2, 4, 3);
        Assert.Equal(new RectangleD(1.5, 0, 4, 3), rectangle.Offset(0.5, -2));
        Assert.Equal(new RectangleD(0, 1.5, 6, 4), rectangle.Inflate(1, 0.5));
        Assert.Equal(new RectangleD(0.5, 1.5, 5, 4), rectangle.Inflate(0.5));
        Assert.Equal(new RectangleD(2, 2.5, 2, 2), rectangle.Inflate(-1, -0.5));

        // A side does not move past the center
        Assert.Equal(new RectangleD(3, 3.5, 0, 0), rectangle.Inflate(-10));
        Assert.Equal(new RectangleD(3, 1, 0, 5), rectangle.Inflate(-2.5, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => rectangle.Inflate(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => rectangle.Inflate(double.NaN, 0));
    }

    [Fact]
    public void TheDefaultAffineTransformIsTheIdentity()
    {
        var identity = default(AffineTransform);
        Assert.True(identity.IsIdentity);
        Assert.Equal(AffineTransform.Identity, identity);
        Assert.Equal(new AffineTransform(1, 0, 0, 1, 0, 0), identity);
        Assert.Equal((1d, 0d, 0d, 1d, 0d, 0d), (identity.M11, identity.M12, identity.M21, identity.M22, identity.OffsetX, identity.OffsetY));
        Assert.Equal(1, identity.Determinant);
        Assert.Equal(new PointD(3, -4), identity.Transform(new PointD(3, -4)));
        Assert.Equal(identity.GetHashCode(), new AffineTransform(1, 0, 0, 1, 0, 0).GetHashCode());
        Assert.False(new AffineTransform(1, 0, 0, 1, 0, 0.5).IsIdentity);
        Assert.Equal("[1 0 0 1 0 0.5]", new AffineTransform(1, 0, 0, 1, 0, 0.5).ToString());
    }

    [Fact]
    public void AffineTransformsMapPointsAsDocumented()
    {
        // (x M11 + y M21 + OffsetX, x M12 + y M22 + OffsetY)
        var transform = new AffineTransform(2, 3, 5, 7, 11, 13);
        Assert.Equal(new PointD(63, 86), transform.Transform(new PointD(1, 10)));
        Assert.Equal(new PointD(52, 73), transform.TransformVector(new PointD(1, 10)));
        Assert.Equal(-1, transform.Determinant);

        Assert.Equal(new PointD(4, 6), AffineTransform.CreateTranslation(3, 4).Transform(new PointD(1, 2)));
        Assert.Equal(new PointD(2, 6), AffineTransform.CreateScale(2, 3).Transform(new PointD(1, 2)));

        // Around a center, the center does not move
        var scale = AffineTransform.CreateScale(2, 3, new PointD(10, 20));
        Assert.Equal(new PointD(10, 20), scale.Transform(new PointD(10, 20)));
        Assert.Equal(new PointD(12, 23), scale.Transform(new PointD(11, 21)));

        // A skew moves a point horizontally in proportion to its y, vertically in proportion to its x
        var skew = AffineTransform.CreateSkew(45, 0);
        Assert.Equal(12, skew.Transform(new PointD(2, 10)).X, 1e-14);
        Assert.Equal(10, skew.Transform(new PointD(2, 10)).Y);
        Assert.Equal(new PointD(2, 10), AffineTransform.CreateSkew(0, 0).Transform(new PointD(2, 10)));
        Assert.Equal(12, AffineTransform.CreateSkew(0, 45).Transform(new PointD(2, 10)).Y, 1e-14);
    }

    [Fact]
    public void RotationsByQuarterTurnsAreExactAndClockwise()
    {
        // Y grows downward: a quarter turn brings the x axis onto the y axis, which is clockwise on the image
        Assert.Equal(new AffineTransform(0, 1, -1, 0, 0, 0), AffineTransform.CreateRotation(90));
        Assert.Equal(new AffineTransform(-1, 0, 0, -1, 0, 0), AffineTransform.CreateRotation(180));
        Assert.Equal(new AffineTransform(0, -1, 1, 0, 0, 0), AffineTransform.CreateRotation(270));
        Assert.Equal(new AffineTransform(0, -1, 1, 0, 0, 0), AffineTransform.CreateRotation(-90));
        Assert.Equal(AffineTransform.Identity, AffineTransform.CreateRotation(360));
        Assert.Equal(AffineTransform.Identity, AffineTransform.CreateRotation(-720));
        Assert.Equal(new PointD(0, 1), AffineTransform.CreateRotation(90).Transform(new PointD(1, 0)));
        Assert.Equal(new PointD(3, 1), AffineTransform.CreateRotation(90, new PointD(2, 2)).Transform(new PointD(1, 1)));

        var eighth = AffineTransform.CreateRotation(45);
        Assert.Equal(Math.Sqrt(0.5), eighth.M11, 1e-15);
        Assert.Equal(Math.Sqrt(0.5), eighth.M12, 1e-15);
        Assert.Equal(-Math.Sqrt(0.5), eighth.M21, 1e-15);
        Assert.Equal(Math.Sqrt(0.5), eighth.M22, 1e-15);
        var third = AffineTransform.CreateRotation(30);
        Assert.Equal(Math.Sqrt(0.75), third.M11, 1e-15);
        Assert.Equal(0.5, third.M12, 1e-15);
    }

    [Fact]
    public void ComposedAffineTransformsApplyTheFirstOneFirst()
    {
        var translate = AffineTransform.CreateTranslation(10, 0);
        var scale = AffineTransform.CreateScale(2, 2);
        Assert.Equal(new PointD(22, 4), translate.Then(scale).Transform(new PointD(1, 2)));
        Assert.Equal(new PointD(12, 4), scale.Then(translate).Transform(new PointD(1, 2)));
        Assert.Equal(translate.Then(scale), translate * scale);
        Assert.Equal(translate.Then(scale), AffineTransform.Multiply(translate, scale));
        Assert.Equal(translate, translate.Then(AffineTransform.Identity));
        Assert.Equal(translate, AffineTransform.Identity.Then(translate));

        // Every value below is exact in binary
        var a = new AffineTransform(2, 3, 5, 7, 11, 13);
        var b = new AffineTransform(0.5, -1, 4, 0.25, -3, 8);
        var point = new PointD(1.5, -2.25);
        Assert.Equal(new PointD(5.375, 5.6875), b.Transform(a.Transform(point)));
        Assert.Equal(new PointD(5.375, 5.6875), a.Then(b).Transform(point));
    }

    [Fact]
    public void AnAffineTransformThatFlattensThePlaneHasNoInverse()
    {
        var transform = new AffineTransform(2, 0, 0, 4, 6, -8);
        Assert.True(transform.TryInvert(out var inverse));
        Assert.Equal(new AffineTransform(0.5, 0, 0, 0.25, -3, 2), inverse);
        Assert.True(transform.Then(inverse).IsIdentity);

        Assert.True(AffineTransform.CreateRotation(90, new PointD(3, 4)).TryInvert(out var back));
        Assert.Equal(AffineTransform.CreateRotation(-90, new PointD(3, 4)), back);

        Assert.False(new AffineTransform(1, 2, 2, 4, 5, 6).TryInvert(out var none));
        Assert.Equal(AffineTransform.Identity, none);
        Assert.False(AffineTransform.CreateScale(0, 1).TryInvert(out _));
        Assert.Equal(0, AffineTransform.CreateScale(0, 1).Determinant);
    }

    [Theory]
    [InlineData(ResamplingFilter.Bilinear)]
    [InlineData(ResamplingFilter.Bicubic)]
    [InlineData(ResamplingFilter.Lanczos3)]
    public void AffineTransformsGiveThePixelsOfTheScalarFilter(ResamplingFilter filter)
    {
        // Among them, those whose points are on rows, on columns or on both of pixel centers, where a kernel reads a pixel less
        AffineTransform[] transforms =
        [
            AffineTransform.CreateRotation(3),
            AffineTransform.CreateRotation(45),
            AffineTransform.CreateRotation(-170.5),
            new(1, 0, 0.25, 1, 0, 0),
            new(1, 0.4, 0, 1, 0, 0),
            AffineTransform.CreateTranslation(3, -2),
            AffineTransform.CreateTranslation(0.5, 2),
            AffineTransform.CreateTranslation(1e-15, 1 - 1e-15),
            AffineTransform.CreateScale(1.7, 1.2),
            AffineTransform.CreateScale(0.6, 1.2),
        ];
        foreach (var (width, height) in new[] { (1, 1), (2, 5), (4, 4), (5, 3), (31, 23) })
        {
            foreach (var isOpaque in new[] { false, true })
            {
                var pixels = new Rgba32[width * height];
                for (var i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = new Rgba32((byte)(i * 37), (byte)(i * 91), (byte)(i * 151), isOpaque ? byte.MaxValue : (byte)(i * 53));
                }

                using var image = Image.ImportPixelData<Rgba32>(pixels, width, height);
                using var rgb = Image.ImportPixelData<Rgb24>(Array.ConvertAll(pixels, pixel => new Rgb24(pixel.R, pixel.G, pixel.B)), width, height);
                using var gray = Image.ImportPixelData<Gray8>(Array.ConvertAll(pixels, pixel => new Gray8(pixel.G)), width, height);
                foreach (var transform in transforms)
                {
                    foreach (var canvasMode in new[] { TransformCanvasMode.Keep, TransformCanvasMode.Expand })
                    {
                        var options = new TransformOptions { Filter = filter, CanvasMode = canvasMode };
                        Assert.Equal(Transform(image, transform, options, forceScalar: true), Transform(image, transform, options, forceScalar: false));

                        // The formats without alpha need an opaque background
                        options = new TransformOptions { Filter = filter, CanvasMode = canvasMode, BackgroundColor = new Rgba64(40000, 40000, 40000, ushort.MaxValue) };
                        Assert.Equal(Transform(rgb, transform, options, forceScalar: true), Transform(rgb, transform, options, forceScalar: false));
                        Assert.Equal(Transform(gray, transform, options, forceScalar: true), Transform(gray, transform, options, forceScalar: false));
                    }
                }
            }
        }

        static byte[] Transform<TPixel>(Image<TPixel> image, AffineTransform transform, TransformOptions options, bool forceScalar)
            where TPixel : unmanaged
        {
            Resampler.TestForceScalar = forceScalar;
            try
            {
                using var result = image.Clone();
                result.Transform(transform, options, Ct);
                var bytes = new byte[result.Width * result.Height * System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>()];
                result.Frames[0].CopyPixelBytesTo(bytes);
                return bytes;
            }
            finally
            {
                Resampler.TestForceScalar = false;
            }
        }
    }

    [Fact]
    public void AffineTransformCoefficientsMustBeFinite()
    {
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Throws<ArgumentException>(() => new AffineTransform(invalid, 0, 0, 1, 0, 0));
            Assert.Throws<ArgumentException>(() => new AffineTransform(1, 0, 0, 1, 0, invalid));
            Assert.Throws<ArgumentException>(() => AffineTransform.CreateTranslation(invalid, 0));
            Assert.Throws<ArgumentException>(() => AffineTransform.CreateScale(1, invalid));
            Assert.Throws<ArgumentException>(() => AffineTransform.CreateRotation(invalid));
            Assert.Throws<ArgumentException>(() => AffineTransform.CreateRotation(10, new PointD(invalid, 0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => AffineTransform.CreateSkew(invalid, 0));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => AffineTransform.CreateSkew(90, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AffineTransform.CreateSkew(0, -90));
        Assert.Throws<ArgumentException>(() => AffineTransform.CreateScale(1e200, 1).Then(AffineTransform.CreateScale(1e200, 1)));
    }

    [Fact]
    public void ComposingAffineTransformsThatOverflowNamesTheSecondTransform()
    {
        var scale = AffineTransform.CreateScale(1e200, 1);
        var translation = AffineTransform.CreateTranslation(double.MaxValue, 0);
        foreach (var (first, second) in new[] { (scale, scale), (translation, translation) })
        {
            var exception = Assert.Throws<ArgumentException>("next", () => first.Then(second));
            Assert.StartsWith("A coefficient of the combined transformation is not a finite number.", exception.Message);
            Assert.Throws<ArgumentException>("second", () => AffineTransform.Multiply(first, second));
            Assert.Throws<ArgumentException>("right", () => _ = first * second);
        }

        var large = AffineTransform.CreateScale(Math.ScaleB(1, 500), 1);
        Assert.Equal(AffineTransform.CreateScale(Math.ScaleB(1, 1000), 1), large.Then(large));
        Assert.Equal(AffineTransform.CreateScale(Math.ScaleB(1, 1000), 1), large * large);
        Assert.Equal(AffineTransform.Identity, translation.Then(AffineTransform.CreateTranslation(-double.MaxValue, 0)));
    }

    [Fact]
    public void TheDefaultProjectiveTransformIsTheIdentity()
    {
        var identity = default(ProjectiveTransform);
        Assert.True(identity.IsIdentity);
        Assert.True(identity.IsAffine);
        Assert.Equal(ProjectiveTransform.Identity, identity);
        Assert.Equal(new ProjectiveTransform(1, 0, 0, 0, 1, 0, 0, 0, 1), identity);
        Assert.Equal(identity.GetHashCode(), new ProjectiveTransform(1, 0, 0, 0, 1, 0, 0, 0, 1).GetHashCode());
        Assert.Equal(1, identity.Determinant);
        Assert.Equal("[1 0 0 0 1 0 0 0 1]", identity.ToString());
        Assert.True(identity.TryTransform(new PointD(3, -4), out var point));
        Assert.Equal(new PointD(3, -4), point);
    }

    [Fact]
    public void ProjectiveTransformsMapPointsAsDocumented()
    {
        // ((x M11 + y M21 + M31) / W, (x M12 + y M22 + M32) / W), W = x M13 + y M23 + M33
        var transform = new ProjectiveTransform(2, 3, 0.25, 5, 7, 0.5, 11, 13, 1);
        Assert.False(transform.IsAffine);
        Assert.True(transform.TryTransform(new PointD(2, 1), out var point));
        Assert.Equal(new PointD(20.0 / 2, 26.0 / 2), point);

        // Where W is not positive, there is no image
        Assert.False(transform.TryTransform(new PointD(-4, 0), out var none));
        Assert.Equal(default, none);
        Assert.False(transform.TryTransform(new PointD(-8, 0), out _));

        // An affine transformation converts exactly, and maps points as it does
        var affine = new AffineTransform(2, 3, 5, 7, 11, 13);
        ProjectiveTransform converted = affine;
        Assert.Equal(new ProjectiveTransform(2, 3, 0, 5, 7, 0, 11, 13, 1), converted);
        Assert.True(converted.IsAffine);
        Assert.True(converted.TryTransform(new PointD(1, 10), out var mapped));
        Assert.Equal(affine.Transform(new PointD(1, 10)), mapped);
        Assert.Equal(affine.Determinant, converted.Determinant);
        Assert.False(new ProjectiveTransform(1, 0, 0, 0, 1, 0, 0, 0, -1).IsAffine);
    }

    [Fact]
    public void ComposedProjectiveTransformsApplyTheFirstOneFirst()
    {
        // Every value below is exact in binary
        var a = new ProjectiveTransform(2, 0, 0.125, 0, 2, 0.25, 1, -1, 1);
        var b = new ProjectiveTransform(1, 0.5, 0, -0.5, 1, 0.0625, 3, 4, 2);
        var point = new PointD(1, 2);
        Assert.True(a.TryTransform(point, out var first));
        Assert.True(b.TryTransform(first, out var expected));
        Assert.True(a.Then(b).TryTransform(point, out var actual));
        Assert.Equal(expected.X, actual.X, 1e-14);
        Assert.Equal(expected.Y, actual.Y, 1e-14);
        Assert.Equal(a.Then(b), a * b);
        Assert.Equal(a.Then(b), ProjectiveTransform.Multiply(a, b));
        Assert.Equal(a, a.Then(ProjectiveTransform.Identity));

        // An inverse brings every point back, with a positive W
        Assert.True(a.TryInvert(out var inverse));
        Assert.True(inverse.TryTransform(first, out var back));
        Assert.Equal(point.X, back.X, 1e-14);
        Assert.Equal(point.Y, back.Y, 1e-14);
        var identity = a.Then(inverse);
        Assert.Equal(1, identity.M11 / identity.M33, 1e-14);
        Assert.Equal(0, identity.M13 / identity.M33, 1e-14);
        Assert.False(new ProjectiveTransform(1, 2, 3, 2, 4, 6, 5, 6, 7).TryInvert(out var none));
        Assert.Equal(ProjectiveTransform.Identity, none);
        Assert.Equal(0, new ProjectiveTransform(1, 2, 3, 2, 4, 6, 5, 6, 7).Determinant);
    }

    [Fact]
    public void AQuadrilateralIsTheImageOfARectangle()
    {
        var transform = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(10, 20, 40, 30), new PointD(2, 2), new PointD(12, 3), new PointD(10, 9), new PointD(3, 7));
        AssertMaps(new PointD(10, 20), new PointD(2, 2));
        AssertMaps(new PointD(50, 20), new PointD(12, 3));
        AssertMaps(new PointD(50, 50), new PointD(10, 9));
        AssertMaps(new PointD(10, 50), new PointD(3, 7));

        // A straight line stays straight: the middle of a side of the rectangle is on the side of the quadrilateral
        Assert.True(transform.TryTransform(new PointD(30, 20), out var middle));
        Assert.Equal(0, ((middle.X - 2) * (3 - 2)) - ((middle.Y - 2) * (12 - 2)), 1e-12);

        // The corners must be those of a convex quadrilateral, in order
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 1, 1), new PointD(0, 0), new PointD(10, 10), new PointD(10, 0), new PointD(0, 10)));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 1, 1), new PointD(0, 0), new PointD(1, 1), new PointD(2, 2), new PointD(3, 3)));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 0, 1), new PointD(0, 0), new PointD(1, 0), new PointD(1, 1), new PointD(0, 1)));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 1, 1), new PointD(double.NaN, 0), new PointD(1, 0), new PointD(1, 1), new PointD(0, 1)));

        void AssertMaps(PointD source, PointD expected)
        {
            Assert.True(transform.TryTransform(source, out var actual));
            Assert.Equal(expected.X, actual.X, 1e-12);
            Assert.Equal(expected.Y, actual.Y, 1e-12);
        }
    }

    [Fact]
    public void ProjectiveTransformCoefficientsMustBeFinite()
    {
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Throws<ArgumentException>(() => new ProjectiveTransform(invalid, 0, 0, 0, 1, 0, 0, 0, 1));
            Assert.Throws<ArgumentException>(() => new ProjectiveTransform(1, 0, 0, 0, 1, 0, 0, 0, invalid));
            Assert.Throws<ArgumentException>(() => new Transform3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, invalid, 0, 0, 0, 1));
            Assert.Throws<ArgumentException>(() => Transform3D.CreateRotationY(invalid));
            Assert.Throws<ArgumentException>(() => Transform3D.CreateRotation(invalid, 0, 1, 10));
            Assert.Throws<ArgumentOutOfRangeException>(() => Transform3D.CreatePerspective(invalid));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => Transform3D.CreatePerspective(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Transform3D.CreatePerspective(-1));
        Assert.Throws<ArgumentException>(() => new ProjectiveTransform(1e200, 0, 0, 0, 1, 0, 0, 0, 1).Then(new ProjectiveTransform(1e200, 0, 0, 0, 1, 0, 0, 0, 1)));
        Assert.Throws<ArgumentException>(() => Transform3D.CreateScale(1e200, 1, 1).Then(Transform3D.CreateScale(1e200, 1, 1)));
    }

    [Fact]
    public void ComposingPerspectiveTransformsThatOverflowNamesTheSecondTransform()
    {
        var plane = new ProjectiveTransform(1e200, 0, 0, 0, 1, 0, 0, 0, 1);
        var exception = Assert.Throws<ArgumentException>("next", () => plane.Then(plane));
        Assert.StartsWith("A coefficient of the combined transformation is not a finite number.", exception.Message);
        Assert.Throws<ArgumentException>("second", () => ProjectiveTransform.Multiply(plane, plane));
        Assert.Throws<ArgumentException>("right", () => _ = plane * plane);

        var space = Transform3D.CreateScale(1e200, 1, 1);
        Assert.Throws<ArgumentException>("next", () => space.Then(space));
        Assert.Throws<ArgumentException>("second", () => Transform3D.Multiply(space, space));
        Assert.Throws<ArgumentException>("right", () => _ = space * space);

        var largePlane = new ProjectiveTransform(Math.ScaleB(1, 500), 0, 0, 0, 1, 0, 0, 0, 1);
        Assert.Equal(new ProjectiveTransform(Math.ScaleB(1, 1000), 0, 0, 0, 1, 0, 0, 0, 1), largePlane * largePlane);
        var largeSpace = Transform3D.CreateScale(Math.ScaleB(1, 500), 1, 1);
        Assert.Equal(Transform3D.CreateScale(Math.ScaleB(1, 1000), 1, 1), largeSpace * largeSpace);
    }

    [Fact]
    public void TransformsOfSpaceAreThoseOfCss()
    {
        var identity = default(Transform3D);
        Assert.True(identity.IsIdentity);
        Assert.Equal(Transform3D.Identity, identity);
        Assert.Equal(new Transform3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1), identity);
        Assert.Equal(identity.GetHashCode(), new Transform3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1).GetHashCode());
        Assert.Equal(ProjectiveTransform.Identity, identity.ToProjectiveTransform());
        Assert.Equal("[1 0 0 0 0 1 0 0 0 0 1 0 0 0 0 1]", identity.ToString());

        // Quarter turns are exact: rotateX brings y toward the viewer (z), rotateY brings x away from it, rotateZ is the
        // rotation of the plane
        Assert.Equal(new Transform3D(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1), Transform3D.CreateRotationX(90));
        Assert.Equal(new Transform3D(0, 0, -1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1), Transform3D.CreateRotationY(90));
        Assert.Equal((Transform3D)AffineTransform.CreateRotation(90), Transform3D.CreateRotationZ(90));
        AssertClose(Transform3D.CreateRotationY(30), Transform3D.CreateRotation(0, 2, 0, 30));
        AssertClose(Transform3D.CreateRotationX(-40), Transform3D.CreateRotation(-3, 0, 0, 40));
        AssertClose(Transform3D.CreateRotationZ(75), Transform3D.CreateRotation(0, 0, 1, 75));
        Assert.Equal(Transform3D.Identity, Transform3D.CreateRotation(0, 0, 0, 30));

        // A perspective divides by 1 - z / d: what comes closer is larger
        var perspective = Transform3D.CreatePerspective(100);
        Assert.Equal(new Transform3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -0.01, 0, 0, 0, 1), perspective);
        Assert.Equal(new Transform3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 3, 4, 5, 1), Transform3D.CreateTranslation(3, 4, 5));
        Assert.Equal(new Transform3D(2, 0, 0, 0, 0, 3, 0, 0, 0, 0, 4, 0, 0, 0, 0, 1), Transform3D.CreateScale(2, 3, 4));

        // A rotation around the y axis, then the perspective: on the plane z = 0, W = 1 + x sin(a) / d, so the side
        // that turns away from the viewer is smaller. The plane alone (rotation, then perspective, both flattened)
        // would lose that
        var turned = Transform3D.CreateRotationY(90).Then(perspective);
        Assert.Equal(new ProjectiveTransform(0, 0, 0.01, 0, 1, 0, 0, 0, 1), turned.ToProjectiveTransform());
        Assert.Equal(new ProjectiveTransform(0, 0, 0, 0, 1, 0, 0, 0, 1), Transform3D.CreateRotationY(90).ToProjectiveTransform().Then(perspective.ToProjectiveTransform()));
        Assert.Equal(turned, Transform3D.CreateRotationY(90) * perspective);
        Assert.Equal(turned, Transform3D.Multiply(Transform3D.CreateRotationY(90), perspective));

        // The transformations of the plane convert as the transformations of space they are
        var affine = new AffineTransform(2, 3, 5, 7, 11, 13);
        Assert.Equal((ProjectiveTransform)affine, ((Transform3D)affine).ToProjectiveTransform());
        var projective = new ProjectiveTransform(2, 3, 0.25, 5, 7, 0.5, 11, 13, 1);
        Assert.Equal(projective, ((Transform3D)projective).ToProjectiveTransform());
        Assert.Equal(projective.Then(projective), ((Transform3D)projective).Then(projective).ToProjectiveTransform());

        static void AssertClose(Transform3D expected, Transform3D actual)
        {
            Assert.Equal(expected.M11, actual.M11, 1e-15);
            Assert.Equal(expected.M12, actual.M12, 1e-15);
            Assert.Equal(expected.M13, actual.M13, 1e-15);
            Assert.Equal(expected.M21, actual.M21, 1e-15);
            Assert.Equal(expected.M22, actual.M22, 1e-15);
            Assert.Equal(expected.M23, actual.M23, 1e-15);
            Assert.Equal(expected.M31, actual.M31, 1e-15);
            Assert.Equal(expected.M32, actual.M32, 1e-15);
            Assert.Equal(expected.M33, actual.M33, 1e-15);
            Assert.Equal(expected.M44, actual.M44, 1e-15);
        }
    }

    [Fact]
    public void TransformBoundsContainsTheTransformedCorners()
    {
        var rectangle = new RectangleD(1, 2, 4, 2);
        Assert.Equal(rectangle, AffineTransform.Identity.TransformBounds(rectangle));
        Assert.Equal(new RectangleD(11, 22, 4, 2), AffineTransform.CreateTranslation(10, 20).TransformBounds(rectangle));
        Assert.Equal(new RectangleD(2, 6, 8, 6), AffineTransform.CreateScale(2, 3).TransformBounds(rectangle));

        // A flip swaps the sides: the bounds are the same rectangle on the other side of the axes
        Assert.Equal(new RectangleD(-5, -4, 4, 2), AffineTransform.CreateScale(-1, -1).TransformBounds(rectangle));

        // A quarter turn clockwise takes (x, y) to (-y, x): the rectangle is as tall as it was wide
        Assert.Equal(RectangleD.FromLTRB(-4, 1, -2, 5), AffineTransform.CreateRotation(90).TransformBounds(rectangle));

        // An eighth of a turn makes a square of side 2 a diamond, whose bounds are its diagonal wide and tall
        var square = AffineTransform.CreateRotation(45).TransformBounds(new RectangleD(-1, -1, 2, 2));
        Assert.Equal(-Math.Sqrt(2), square.Left, 1e-12);
        Assert.Equal(-Math.Sqrt(2), square.Top, 1e-12);
        Assert.Equal(2 * Math.Sqrt(2), square.Width, 1e-12);
        Assert.Equal(2 * Math.Sqrt(2), square.Height, 1e-12);

        // A skew that takes (x, y) to (x + y, y) moves the bottom side further right than the top one
        Assert.Equal(RectangleD.FromLTRB(3, 2, 9, 4), new AffineTransform(1, 0, 1, 1, 0, 0).TransformBounds(rectangle));

        // A rectangle without area is a segment or a point
        Assert.Equal(new RectangleD(13, 24, 0, 0), AffineTransform.CreateTranslation(10, 20).TransformBounds(new RectangleD(3, 4, 0, 0)));
        Assert.Equal(RectangleD.FromLTRB(-4, 1, -4, 5), AffineTransform.CreateRotation(90).TransformBounds(new RectangleD(1, 4, 4, 0)));
    }

    #region CorrectPerspective_Document
    [Fact]
    public void CorrectPerspective_Document()
    {
        // A 32x24 page with a checkerboard of 4-pixel squares
        using var page = new Image<Rgb24>(32, 24);
        for (var y = 0; y < 24; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                page.Frames[0][x, y] = (x / 4) % 2 == (y / 4) % 2 ? new Rgb24(250, 250, 240) : new Rgb24(20, 30, 90);
            }
        }

        // Photographed at an angle on a gray desk: the corners of the page land on a quadrilateral of a 64x48 photo
        var topLeft = new PointD(8, 6);
        var topRight = new PointD(56, 10);
        var bottomRight = new PointD(52, 42);
        var bottomLeft = new PointD(12, 40);
        using var photo = page.Clone();
        photo.Transform(
            ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 32, 24), topLeft, topRight, bottomRight, bottomLeft),
            new TransformOptions { CanvasMode = TransformCanvasMode.Explicit, CanvasSize = new Size(64, 48), BackgroundColor = new Rgba64(30000, 30000, 30000, 65535) });

        // Seen from the front again: the quadrilateral becomes the whole image
        photo.CorrectPerspective(topLeft, topRight, bottomRight, bottomLeft, new Size(32, 24), new TransformOptions { BackgroundColor = new Rgba64(30000, 30000, 30000, 65535) });

        Assert.Equal(new Size(32, 24), photo.Size);

        // The middle of every square has its color back, within the blur of the two resamplings
        var largest = 0;
        for (var y = 0; y < 24; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                if (x % 4 is 1 or 2 && y % 4 is 1 or 2)
                {
                    largest = Math.Max(largest, Math.Abs(page.Frames[0][x, y].B - photo.Frames[0][x, y].B));
                }
            }
        }

        Assert.InRange(largest, 0, 16);
    }
    #endregion

    [Theory]
    [InlineData(ResamplingFilter.NearestNeighbor)]
    [InlineData(ResamplingFilter.Bicubic)]
    public void CorrectPerspective_OfAnUprightRectangle_IsACrop(ResamplingFilter filter)
    {
        using var image = new Image<Rgba32>(12, 10);
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 12; x++)
            {
                image.Frames[0][x, y] = new Rgba32((byte)(x * 20), (byte)(y * 25), (byte)((x * y) % 256), (byte)(255 - x));
            }
        }

        using var expected = image.Clone();
        expected.Crop(new Rectangle(2, 3, 8, 5));

        // The default size is the size of the quadrilateral
        image.CorrectPerspective(new PointD(2, 3), new PointD(10, 3), new PointD(10, 8), new PointD(2, 8), options: new TransformOptions { Filter = filter }, cancellationToken: TestContext.Current.CancellationToken);
        TestImages.AssertSamePixels(expected, image);
    }

    [Fact]
    public void CorrectPerspective_DefaultSize_AndInvalidArguments()
    {
        // The longer of the top and bottom edges (10 and 12) by the longer of the left and right edges (5 and 6)
        using var image = new Image<Rgba32>(20, 20);
        image.CorrectPerspective(new PointD(2, 2), new PointD(12, 2), new PointD(14, 8), new PointD(2, 7));
        Assert.Equal(new Size(12, 6), image.Size);

        Assert.Throws<ArgumentNullException>("image", () => ((Image)null!).CorrectPerspective(default, default, default, default));
        Assert.Throws<ArgumentException>("size", () => image.CorrectPerspective(new PointD(0, 0), new PointD(5, 0), new PointD(5, 5), new PointD(0, 5), new Size(0, 3)));
        Assert.Throws<ArgumentException>("topLeft", () => image.CorrectPerspective(new PointD(0, 0), new PointD(5, 5), new PointD(5, 0), new PointD(0, 5)));
        Assert.Throws<ArgumentException>("topLeft", () => image.CorrectPerspective(new PointD(double.NaN, 0), new PointD(5, 0), new PointD(5, 5), new PointD(0, 5)));
        Assert.Equal(new Size(12, 6), image.Size);

        // A background color without alpha needs to be opaque
        using var opaque = new Image<Rgb24>(10, 10);
        Assert.Throws<UnsupportedImageFeatureException>(() => opaque.CorrectPerspective(new PointD(-2, 0), new PointD(5, 0), new PointD(5, 5), new PointD(0, 5)));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Homography estimation: the correspondences are made with a known homography (CreateFromQuadrilateral), so the
    // expected result is that homography; deskew: documents drawn with known lines of text, rotated by known angles
    // -----------------------------------------------------------------------------------------------------------------

    #region EstimateHomography_FromCorrespondences
    [Fact]
    public void EstimateHomography_FromCorrespondences()
    {
        // The corners of a page found in a photo, and where they go: an upright 210x297 page
        PointD[] photo = [new(31, 18), new(240, 42), new(225, 330), new(12, 300)];
        PointD[] page = [new(0, 0), new(210, 0), new(210, 297), new(0, 297)];

        var homography = ProjectiveTransform.EstimateHomography(photo, page);

        // Four correspondences give the exact homography: each corner lands on its destination
        for (var i = 0; i < 4; i++)
        {
            Assert.True(homography.TryTransform(photo[i], out var point));
            Assert.InRange(point.DistanceTo(page[i]), 0, 1e-9);
        }

        // Warping the photo onto a 210x297 canvas with it gives the four-point perspective correction
        using var image = new Image<Rgb24>(256, 340);
        for (var y = 0; y < 340; y++)
        {
            for (var x = 0; x < 256; x++)
            {
                image.Frames[0][x, y] = new Rgb24((byte)x, (byte)(y / 2), 100);
            }
        }

        var background = new Rgba64(65535, 65535, 65535, 65535);
        using var corrected = image.Clone();
        corrected.CorrectPerspective(photo[0], photo[1], photo[2], photo[3], new Size(210, 297), new TransformOptions { BackgroundColor = background });
        image.Transform(homography, new TransformOptions { CanvasMode = TransformCanvasMode.Explicit, CanvasSize = new Size(210, 297), BackgroundColor = background });

        Assert.Equal(new Size(210, 297), image.Size);
        for (var y = 0; y < 297; y++)
        {
            for (var x = 0; x < 210; x++)
            {
                Assert.InRange(Math.Abs(image.Frames[0][x, y].R - corrected.Frames[0][x, y].R), 0, 1);
                Assert.InRange(Math.Abs(image.Frames[0][x, y].G - corrected.Frames[0][x, y].G), 0, 1);
            }
        }
    }
    #endregion

    #region EstimateHomographyRobust_IgnoreTheOutliers
    [Fact]
    public void EstimateHomographyRobust_IgnoreTheOutliers()
    {
        // 20 corners matched between two photos of a poster, and 5 wrong matches
        var truth = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 100, 100), new PointD(10, 12), new PointD(118, 5), new PointD(125, 110), new PointD(4, 98));
        var source = new List<PointD>();
        var destination = new List<PointD>();
        for (var i = 0; i < 20; i++)
        {
            var point = new PointD(5 + (i * 37 % 90), 3 + (i * 53 % 94));
            Assert.True(truth.TryTransform(point, out var image));
            source.Add(point);
            destination.Add(image);
        }

        for (var i = 0; i < 5; i++)
        {
            source.Add(new PointD(20 + (i * 15), 50));
            destination.Add(new PointD(200 - (i * 31), 10 + (i * 40)));
        }

        // RANSAC keeps the homography the 20 good matches agree on
        var estimate = ProjectiveTransform.EstimateHomographyRobust([.. source], [.. destination]);

        Assert.Equal(20, estimate.InlierCount);
        Assert.All(Enumerable.Range(0, 25), i => Assert.Equal(i < 20, estimate.Inliers[i]));
        Assert.InRange(estimate.RootMeanSquareError, 0, 1e-6);
    }
    #endregion

    [Fact]
    public void EstimateHomographyFitsManyCorrespondencesByLeastSquares()
    {
        var truth = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 640, 480), new PointD(-30, 20), new PointD(700, -15), new PointD(610, 520), new PointD(40, 470));
        var source = new PointD[30];
        var destination = new PointD[30];
        for (var i = 0; i < 30; i++)
        {
            source[i] = new PointD(i * 113 % 640, i * 71 % 480);
            Assert.True(truth.TryTransform(source[i], out destination[i]));
        }

        var estimate = ProjectiveTransform.EstimateHomography(source, destination);
        foreach (var point in (PointD[])[new(0, 0), new(320, 240), new(639, 479), new(100, 400)])
        {
            Assert.True(truth.TryTransform(point, out var expected));
            Assert.True(estimate.TryTransform(point, out var actual));
            Assert.InRange(actual.DistanceTo(expected), 0, 1e-6);
        }

        // W is 1 at the centroid of the source points
        var centroid = new PointD(source.Average(point => point.X), source.Average(point => point.Y));
        Assert.InRange((estimate.M13 * centroid.X) + (estimate.M23 * centroid.Y) + estimate.M33, 1 - 1e-12, 1 + 1e-12);

        // The same points give the same homography, and the robust estimate of points without outliers is the same fit
        Assert.Equal(estimate, ProjectiveTransform.EstimateHomography(source, destination));
        var robust = ProjectiveTransform.EstimateHomographyRobust(source, destination, new HomographyRansacOptions { Iterations = 50, Seed = 7, Threshold = 0.5 });
        Assert.Equal(30, robust.InlierCount);
        Assert.Equal(robust.Transform, ProjectiveTransform.EstimateHomographyRobust(source, destination, new HomographyRansacOptions { Iterations = 50, Seed = 7, Threshold = 0.5 }).Transform);
    }

    [Fact]
    public void EstimateHomographyFindsTheHomographyOfPointsCloseTogether()
    {
        // No three of the four points are on a line, but two or three of them are half a pixel apart, and one of them can be
        // near the horizon: the normal equations AᵀA square the condition number of the problem, and lose the homography
        (PointD[] Corners, PointD[] Points)[] cases =
        [
            ([new(-1, -1), new(99, 1), new(100, 100), new(0, 100)], [new(50, 50), new(50, 113.5), new(50.5, 50.5), new(50.5, 50)]),
            ([new(0, 0), new(6, 0), new(100, 100), new(0, 116)], [new(49.5, 50), new(52, -6.5), new(42, 105.5), new(50, 50)]),
        ];

        foreach (var (corners, source) in cases)
        {
            var truth = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 100, 100), corners[0], corners[1], corners[2], corners[3]);
            var destination = new PointD[source.Length];
            for (var i = 0; i < source.Length; i++)
            {
                Assert.True(truth.TryTransform(source[i], out destination[i]));
            }

            var estimate = ProjectiveTransform.EstimateHomography(source, destination);
            for (var i = 0; i < source.Length; i++)
            {
                Assert.True(estimate.TryTransform(source[i], out var actual));
                Assert.InRange(actual.DistanceTo(destination[i]), 0, 1e-6 * (1 + Math.Abs(destination[i].X) + Math.Abs(destination[i].Y)));
            }

            Assert.Equal(4, ProjectiveTransform.EstimateHomographyRobust(source, destination, new HomographyRansacOptions { Iterations = 1, Threshold = 1e-3 }).InlierCount);
        }
    }

    [Fact]
    public void EstimateHomographyRejectsDegenerateCorrespondences()
    {
        PointD[] square = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        PointD[] line = [new(0, 0), new(1, 1), new(2, 2), new(3, 3)];
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomography(square, line));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomography(line, square));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomography(square.AsSpan(0, 3), square.AsSpan(0, 3)));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomography(square, square.AsSpan(0, 3)));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomography([.. square[..3], new PointD(double.NaN, 0)], square));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomography(square, [.. square[..3], new PointD(0, double.PositiveInfinity)]));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomography([new(1, 1), new(1, 1), new(1, 1), new(1, 1)], square));
        Assert.Throws<ArgumentException>(() => ProjectiveTransform.EstimateHomographyRobust(line, square));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HomographyRansacOptions { Threshold = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new HomographyRansacOptions { Threshold = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new HomographyRansacOptions { Iterations = 0 });

        // The identity, and a translation, are found exactly
        Assert.True(ProjectiveTransform.EstimateHomography(square, square).TryTransform(new PointD(0.25, 0.75), out var same));
        Assert.InRange(same.DistanceTo(new PointD(0.25, 0.75)), 0, 1e-12);
    }

    #region Deskew_StraightenAScan
    [Fact]
    public void Deskew_StraightenAScan()
    {
        // A page of 8 lines of text (words of dark pixels), scanned 3 degrees clockwise
        using var scan = new Image<Gray8>(240, 180, new Gray8(250));
        for (var line = 0; line < 8; line++)
        {
            for (var y = 20 + (line * 18); y < 26 + (line * 18); y++)
            {
                for (var x = 20; x < 220; x++)
                {
                    if (x % 23 < 18)
                    {
                        scan.Frames[0][x, y] = new Gray8(30);
                    }
                }
            }
        }

        scan.Rotate(3, new TransformOptions { CanvasMode = TransformCanvasMode.Keep, BackgroundColor = new Rgba64(64250, 64250, 64250, 65535) });

        // The skew is found, then corrected: the lines of text are horizontal again
        Assert.InRange(scan.Frames[0].EstimateSkew(), 2.9, 3.1);
        var corrected = scan.Deskew();
        Assert.InRange(corrected, 2.9, 3.1);
        Assert.InRange(scan.Frames[0].EstimateSkew(), -0.1, 0.1);
        Assert.Equal(new Size(240, 180), scan.Size);
    }
    #endregion

    [Theory]
    [InlineData(-7.5, false)]
    [InlineData(1.25, false)]
    [InlineData(-2, true)]
    [InlineData(12, true)]
    public void EstimateSkewFindsTheAngleOfTheLines(double angle, bool lightOnDark)
    {
        var paper = lightOnDark ? new Rgba32(20, 30, 40, 255) : new Rgba32(255, 250, 240, 255);
        var ink = lightOnDark ? new Rgba32(240, 240, 240, 255) : new Rgba32(10, 10, 60, 255);
        using var page = new Image<Rgba32>(300, 220, paper);
        for (var line = 0; line < 10; line++)
        {
            for (var y = 25 + (line * 17); y < 30 + (line * 17); y++)
            {
                for (var x = 40; x < 260; x++)
                {
                    if ((x + (line * 7)) % 19 < 14)
                    {
                        page.Frames[0][x, y] = ink;
                    }
                }
            }
        }

        page.Rotate(angle, new TransformOptions { CanvasMode = TransformCanvasMode.Keep, BackgroundColor = new Rgba64((ushort)(paper.R * 257), (ushort)(paper.G * 257), (ushort)(paper.B * 257), 65535) });
        var options = new SkewEstimationOptions { MaxAngle = 15, Precision = 0.05 };
        Assert.InRange(page.Frames[0].EstimateSkew(options, Ct), angle - 0.15, angle + 0.15);
        Assert.Equal(page.Frames[0].EstimateSkew(options, Ct), page.Frames[0].EstimateSkew(options, Ct));
    }

    [Fact]
    public void EstimateSkewOfAFrameWithoutContrastIsZero()
    {
        using var blank = new Image<Rgb24>(40, 30, new Rgb24(250, 250, 250));
        Assert.Equal(0, blank.Frames[0].EstimateSkew(cancellationToken: Ct));
        Assert.Equal(0, blank.Deskew(cancellationToken: Ct));

        // A transparent frame is paper
        using var transparent = new Image<Rgba32>(20, 20);
        Assert.Equal(0, transparent.Frames[0].EstimateSkew(cancellationToken: Ct));

        Assert.Throws<ArgumentOutOfRangeException>(() => new SkewEstimationOptions { MaxAngle = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SkewEstimationOptions { MaxAngle = 46 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SkewEstimationOptions { Precision = 0.001 });
        Assert.Throws<ArgumentNullException>(() => ((ImageFrame)null!).EstimateSkew());
        Assert.Throws<ArgumentNullException>(() => ((Image)null!).Deskew());
        Assert.Throws<OperationCanceledException>(() => blank.Frames[0].EstimateSkew(cancellationToken: new CancellationToken(canceled: true)));
        using var cmyk = new Image<Cmyk32>(2, 2);
        Assert.Throws<UnsupportedImageFeatureException>(() => cmyk.Frames[0].EstimateSkew());
    }

    [Theory]
    [InlineData(1e-300)]
    [InlineData(1e-200)]
    [InlineData(1e-100)]
    [InlineData(1e100)]
    [InlineData(1e200)]
    [InlineData(1e300)]
    public void TheScaleOfTheCoefficientsDoesNotChangeAProjectiveTransform(double scale)
    {
        var transform = new ProjectiveTransform(1, 0.25, 0.001, -0.5, 1, 0.002, 3, -2, 1);
        var scaled = new ProjectiveTransform(1 * scale, 0.25 * scale, 0.001 * scale, -0.5 * scale, 1 * scale, 0.002 * scale, 3 * scale, -2 * scale, 1 * scale);
        Assert.False(scaled.IsFlat);
        Assert.True(transform.TryInvert(out var inverse));
        Assert.True(scaled.TryInvert(out var scaledInverse));
        foreach (var point in new PointD[] { new(0, 0), new(1, 1), new(20, 7), new(-5, 3) })
        {
            Assert.True(transform.TryTransform(point, out var expected));
            Assert.True(scaled.TryTransform(point, out var actual));
            Assert.Equal(expected.X, actual.X, 1e-9);
            Assert.Equal(expected.Y, actual.Y, 1e-9);
            Assert.True(inverse.TryTransform(expected, out var back));
            Assert.True(scaledInverse.TryTransform(expected, out var scaledBack));
            Assert.Equal(point.X, back.X, 1e-9);
            Assert.Equal(point.X, scaledBack.X, 1e-9);
            Assert.Equal(point.Y, scaledBack.Y, 1e-9);
        }

        using var image = new Image<Rgba32>(4, 4, new Rgba32(10, 20, 30, 255));
        image.Transform(scaled, new TransformOptions { CanvasMode = TransformCanvasMode.Keep }, TestContext.Current.CancellationToken);
        Assert.Equal(new Size(4, 4), image.Size);

        // A plane that is really flattened stays so
        var flat = new ProjectiveTransform(1 * scale, 2 * scale, 0, 2 * scale, 4 * scale, 0, 0, 0, scale);
        Assert.True(flat.IsFlat);
        Assert.False(flat.TryInvert(out _));
        Assert.True(new ProjectiveTransform(0, 0, 0, 0, scale, 0, 0, 0, scale).IsFlat);
        Assert.False(new ProjectiveTransform(0, 0, 0, 0, scale, 0, 0, 0, scale).TryInvert(out _));
    }

    [Fact]
    public void TheInverseOfATransformOutsideTheRangeOfItsCoefficientsIsTheSameTransformation()
    {
        // The coefficients of the exact inverse (2e320) overflow
        var small = new ProjectiveTransform(5e-321, 0, 0, 0, 5e-321, 0, 0, 0, 5e-321);
        Assert.True(small.TryInvert(out var inverse));
        Assert.True(inverse.TryTransform(new PointD(3, 4), out var point));
        Assert.Equal(3, point.X, 1e-9);
        Assert.Equal(4, point.Y, 1e-9);

        // Rows of different scales, whose determinant underflows
        Assert.True(new ProjectiveTransform(1e-200, 0, 0, 0, 1e-200, 0, 0, 0, 1).TryInvert(out inverse));
        Assert.Equal(1e200, inverse.M11, 1e188);
        Assert.Equal(1e200, inverse.M22, 1e188);
        Assert.Equal(1, inverse.M33);
    }

    [Theory]
    [InlineData(1e200)]
    [InlineData(1e-200)]
    [InlineData(double.MaxValue)]
    [InlineData(double.Epsilon)]
    public void TheLengthOfTheAxisDoesNotChangeARotation(double length)
    {
        foreach (var (x, y, z) in new[] { (1, 0, 0), (0, 1, 0), (0, 0, -1), (1, 1, 1), (1, -1, 0) })
        {
            var expected = Transform3D.CreateRotation(x, y, z, 90);
            var actual = Transform3D.CreateRotation(x * length, y * length, z * length, 90);
            Assert.Equal(expected.M11, actual.M11, 1e-12);
            Assert.Equal(expected.M12, actual.M12, 1e-12);
            Assert.Equal(expected.M13, actual.M13, 1e-12);
            Assert.Equal(expected.M22, actual.M22, 1e-12);
            Assert.Equal(expected.M23, actual.M23, 1e-12);
            Assert.Equal(expected.M33, actual.M33, 1e-12);
        }

        Assert.Equal(Transform3D.Identity, Transform3D.CreateRotation(0, 0, 0, 90));
    }

    [Fact]
    public void ARobustEstimateDoesNotAllocateAnIndexPerCorrespondence()
    {
        const int Count = 100_000;
        var source = new PointD[Count];
        var destination = new PointD[Count];
        for (var i = 0; i < Count; i++)
        {
            source[i] = new PointD(i % 317, i / 317);
            destination[i] = new PointD((i % 317) + 5, (i / 317) - 3);
        }

        _ = ProjectiveTransform.EstimateHomographyRobust(source.AsSpan(0, 1000), destination.AsSpan(0, 1000));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var estimate = ProjectiveTransform.EstimateHomographyRobust(source, destination);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(Count, estimate.InlierCount);
        Assert.True(allocated < Count * 12, $"{allocated} bytes were allocated.");
        Assert.IsNotAssignableTo<bool[]>(estimate.Inliers);
        Assert.Throws<NotSupportedException>(() => ((IList<bool>)estimate.Inliers)[0] = false);
    }

    [Theory]
    [InlineData(1e200)]
    [InlineData(1e-200)]
    [InlineData(1e308)]
    [InlineData(1e-310)]
    [InlineData(1)]
    public void TheDistanceOfPointsOfAnyMagnitudeIsInRange(double value)
    {
        var expected = value * Math.Sqrt(2);
        Assert.Equal(1, new PointD(0, 0).DistanceTo(new PointD(value, -value)) / expected, 1e-12);
        Assert.Equal(value, new PointD(0, 0).DistanceTo(new PointD(0, value)));
        Assert.Equal(0, new PointD(value, value).DistanceTo(new PointD(value, value)));
    }

    [Fact]
    public void TheDistanceToAPointThatIsNotFinite()
    {
        Assert.Equal(5, new PointD(0, 0).DistanceTo(new PointD(3, 4)));
        Assert.Equal(double.PositiveInfinity, new PointD(0, 0).DistanceTo(new PointD(double.NegativeInfinity, 1)));
        Assert.Equal(double.NaN, new PointD(0, 0).DistanceTo(new PointD(double.NaN, 1)));
    }

    // The remainders are exact (IEEE 754): 1e15, 1e18 and 1e22 degrees are 280 degrees after their full turns
    [Theory]
    [InlineData(1e15, 280)]
    [InlineData(-1e15, -280)]
    [InlineData(1e18, 280)]
    [InlineData(-1e18, -280)]
    [InlineData(1e22, 280)]
    [InlineData(9e17, 0)]
    public void LargeAnglesLoseTheirFullTurns(double degrees, double expected)
    {
        Assert.Equal(AffineTransform.CreateRotation(expected), AffineTransform.CreateRotation(degrees));
        Assert.Equal(AffineTransform.CreateRotation(expected, new PointD(1, 2)), AffineTransform.CreateRotation(degrees, new PointD(1, 2)));
        Assert.Equal(Transform3D.CreateRotationX(expected), Transform3D.CreateRotationX(degrees));
        Assert.Equal(Transform3D.CreateRotationY(expected), Transform3D.CreateRotationY(degrees));
        Assert.Equal(Transform3D.CreateRotationZ(expected), Transform3D.CreateRotationZ(degrees));
        Assert.Equal(Transform3D.CreateRotation(1, 2, 3, expected), Transform3D.CreateRotation(1, 2, 3, degrees));

        var pixel = new Rgba32(200, 40, 90);
        using var actual = new Image<Rgba32>(1, 1, pixel);
        using var reference = new Image<Rgba32>(1, 1, pixel);
        actual.ApplyColorMatrix(ColorMatrix.CreateHueRotation(degrees), Ct);
        reference.ApplyColorMatrix(ColorMatrix.CreateHueRotation(expected), Ct);
        Assert.Equal(reference.Frames[0][0, 0], actual.Frames[0][0, 0]);
    }

    [Theory]
    [InlineData(1e200, 1e200)]
    [InlineData(1e-200, 1e-200)]
    [InlineData(1e200, 1e-100)]
    [InlineData(-1e160, 1e170)]
    [InlineData(1e-160, -1e-170)]
    public void ScalingsOfAnyMagnitudeAreInverted(double x, double y)
    {
        Assert.True(AffineTransform.CreateScale(x, y).TryInvert(out var inverse));
        Assert.Equal(1, inverse.M11 * x, 1e-14);
        Assert.Equal(1, inverse.M22 * y, 1e-14);
        Assert.Equal((0, 0, 0, 0), (inverse.M12, inverse.M21, inverse.OffsetX, inverse.OffsetY));

        var transform = new AffineTransform(3 * x, y, -x, 2 * y, x, -y);
        Assert.True(transform.TryInvert(out inverse));
        var point = inverse.Transform(transform.Transform(new PointD(2, -3)));
        Assert.Equal(2, point.X, 1e-12);
        Assert.Equal(-3, point.Y, 1e-12);
    }

    [Fact]
    public void FlatTransformationsOfAnyMagnitudeHaveNoInverse()
    {
        foreach (var scale in new[] { 1, 1e200, 1e-200, 1e-320 })
        {
            Assert.False(new AffineTransform(scale, 2 * scale, 2 * scale, 4 * scale, 0, 0).TryInvert(out var inverse));
            Assert.Equal(AffineTransform.Identity, inverse);
            Assert.False(AffineTransform.CreateScale(scale, 0).TryInvert(out _));
            Assert.False(AffineTransform.CreateScale(0, scale).TryInvert(out _));
        }

        // The inverse is out of range
        Assert.False(AffineTransform.CreateScale(5e-324, 1).TryInvert(out _));
    }

    [Fact]
    public void TheScaleOfAProjectiveTransformationDoesNotChangeItsPoints()
    {
        // X = (2x + y + 10) / (x / 1024 + 1), Y = (3y - 4) / (x / 1024 + 1), multiplied by powers of two
        foreach (var point in new[] { new PointD(2, 1), new PointD(0, 0), new PointD(-512, 100), new PointD(4096, -3) })
        {
            var divisor = (point.X / 1024) + 1;
            var expected = new PointD(((2 * point.X) + point.Y + 10) / divisor, ((3 * point.Y) - 4) / divisor);
            foreach (var exponent in new[] { 0, 1020, 1000, 500, -500, -1000, -1030 })
            {
                double S(double value) => Math.ScaleB(value, exponent);
                var transform = new ProjectiveTransform(S(2), 0, S(1.0 / 1024), S(1), S(3), 0, S(10), S(-4), S(1));
                Assert.True(transform.TryTransform(point, out var result));
                Assert.Equal(1, (1 + result.X) / (1 + expected.X), 1e-12);
                Assert.Equal(1, (1 + result.Y) / (1 + expected.Y), 1e-12);
                Assert.False(transform.TryTransform(new PointD(-1024, 5), out result));
                Assert.Equal(default, result);
                Assert.False(transform.TryTransform(new PointD(-2048, 5), out _));
            }
        }

        Assert.True(new ProjectiveTransform(1e308, 0, 0, 0, 1e308, 0, 0, 0, 1e308).TryTransform(new PointD(2, 1), out var scaled));
        Assert.Equal(new PointD(2, 1), scaled);
        Assert.False(ProjectiveTransform.Identity.TryTransform(new PointD(double.NaN, 1), out _));
        Assert.False(ProjectiveTransform.Identity.TryTransform(new PointD(double.PositiveInfinity, 1), out _));
    }
}
