using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

/// <summary>The DOMMatrix string constructor and setMatrixValue() (https://drafts.fxtf.org/geometry/#parse-a-string-into-an-abstract-matrix).</summary>
public sealed class DomMatrixTests
{
    [Theory]
    [InlineData("", "matrix(1, 0, 0, 1, 0, 0)", true)]
    [InlineData(" NONE /**/", "matrix(1, 0, 0, 1, 0, 0)", true)]
    [InlineData("scale(2) translateX(5px) translateY(5px)", "matrix(2, 0, 0, 2, 10, 10)", true)]
    [InlineData("translate(1in, calc(2 * 2.5px))", "matrix(1, 0, 0, 1, 96, 5)", true)]
    [InlineData("scale(50%, 2) rotate(0)", "matrix(0.5, 0, 0, 2, 0, 0)", true)]
    [InlineData("translateZ(0)", "matrix3d(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)", false)]
    [InlineData("perspective(10px)", "matrix3d(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -0.1, 0, 0, 0, 1)", false)]
    public void Constructor_ParsesTheTransformList(string transformList, string expected, bool is2D)
    {
        var matrix = new DomMatrix(transformList);
        Assert.Equal(expected, matrix.ToString());
        Assert.Equal(is2D, matrix.Is2D);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("translateX(5em)")]
    [InlineData("translateX(5%)")]
    [InlineData("scale(2 2)")]
    [InlineData("scale(2), translateX(5px)")]
    [InlineData("rotate(5)")]
    [InlineData("inherit")]
    public void Constructor_InvalidTransformList_ThrowsASyntaxError(string transformList)
    {
        var exception = Assert.Throws<DomException>(() => new DomMatrixReadOnly(transformList));
        Assert.Equal("SyntaxError", exception.Name);
    }

    [Fact]
    public void SetMatrixValue_InvalidValue_LeavesTheMatrixUnchanged()
    {
        var matrix = new DomMatrix("translate(1px, 2px)");
        Assert.Throws<DomException>(() => matrix.SetMatrixValue("translate(1em)"));
        Assert.Equal("matrix(1, 0, 0, 1, 1, 2)", matrix.ToString());

        matrix.SetMatrixValue("rotateX(0deg)");
        Assert.False(matrix.Is2D);
    }

    [Theory]
    [InlineData(0, 0, 1e160, 0, 0, 1)]
    [InlineData(0, 0, 1e-170, 0, 0, 1)]
    [InlineData(0, 0, double.Epsilon, 0, 0, 1)]
    [InlineData(-1e200, 0, 0, -1, 0, 0)]
    [InlineData(double.MaxValue, double.MaxValue, 0, 1, 1, 0)]
    [InlineData(3e-170, 4e-170, 0, 3, 4, 0)]
    public void RotateAxisAngleSelf_DoesNotDependOnTheLengthOfTheAxis(double x, double y, double z, double expectedX, double expectedY, double expectedZ)
    {
        var expected = new DomMatrix().RotateAxisAngleSelf(expectedX, expectedY, expectedZ, 90).ToFloat64Array();
        var actual = new DomMatrix().RotateAxisAngleSelf(x, y, z, 90).ToFloat64Array();
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], 1e-15);
        }
    }

    [Fact]
    public void RotateAxisAngleSelf_WithoutAxis_IsTheIdentity() => Assert.True(new DomMatrix().RotateAxisAngleSelf(0, 0, 0, 90).IsIdentity);

    [Theory]
    [InlineData(1e160, 1e-160)]
    [InlineData(1e-170, 1e170)]
    [InlineData(1e300, 1e-300)]
    public void InvertSelf_ExtremeScale(double scale, double expected)
    {
        var matrix = new DomMatrix([scale, 0, 0, scale, 0, 0]).InvertSelf();
        Assert.True(matrix.Is2D);
        Assert.Equal(1, matrix.A / expected, 1e-15);
        Assert.Equal(1, matrix.D / expected, 1e-15);
        Assert.Equal([0, 0, 0, 0], new[] { matrix.B, matrix.C, matrix.E, matrix.F });
        Assert.Equal(1, matrix.M33);
        Assert.Equal(1, matrix.M44);
    }

    // The determinants are 1 and 1e200: only some of the products of components overflow or underflow
    [Theory]
    [InlineData(1e-200, 1e200, 1e-200, 1e200)]
    [InlineData(1e200, 1e200, 1e-200, 1)]
    public void InvertSelf_ExtremeComponents(double m11, double m22, double m33, double m44)
    {
        var matrix = new DomMatrix([m11, 0, 0, 0, 0, m22, 0, 0, 0, 0, m33, 0, 0, 0, 0, m44]);
        var inverse = new DomMatrix(matrix.ToFloat64Array()).InvertSelf();
        Assert.Equal(1, inverse.M11 * m11, 1e-15);
        Assert.Equal(1, inverse.M22 * m22, 1e-15);
        Assert.Equal(1, inverse.M33 * m33, 1e-15);
        Assert.Equal(1, inverse.M44 * m44, 1e-15);
        Assert.Equal(new DomMatrix().ToFloat64Array(), inverse.MultiplySelf(matrix.ToJson()).ToFloat64Array().Select(value => Math.Round(value, 12, MidpointRounding.ToEven)));
    }

    [Theory]
    [InlineData(1, 2, 2, 4)]
    [InlineData(1e200, 1e200, 1e200, 1e200)]
    [InlineData(1e160, 0, 0, 0)]
    [InlineData(1, 0, 0, double.PositiveInfinity)]
    [InlineData(1, 0, 0, double.NaN)]
    [InlineData(1, 0, 0, double.Epsilon)]
    public void InvertSelf_NotInvertible_IsNaN(double a, double b, double c, double d)
    {
        var matrix = new DomMatrix([a, b, c, d, 0, 0]).InvertSelf();
        Assert.False(matrix.Is2D);
        Assert.All(matrix.ToFloat64Array(), value => Assert.True(double.IsNaN(value)));
    }

    // Two columns are equal: the determinant is not 0 because of the rounding, and the components of the inverse overflow
    [Fact]
    public void InvertSelf_SingularMatrixWithARoundedDeterminant_IsNaN()
    {
        const double A = 6.676571071237358E-67;
        const double B = -6.108112916776317E+66;
        const double C = -8.677465438998547E+61;
        const double D = 3.1861838222649046E-57;
        var matrix = new DomMatrix([A, A, A, B, B, B, C, D, D, D, D, D, D, D, D, D]).InvertSelf();
        Assert.All(matrix.ToFloat64Array(), value => Assert.True(double.IsNaN(value)));
    }
}
