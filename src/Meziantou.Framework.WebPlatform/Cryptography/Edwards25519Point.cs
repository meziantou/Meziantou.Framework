using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Cryptography;

/// <summary>
/// A point of the twisted Edwards curve edwards25519, -x^2 + y^2 = 1 + d*x^2*y^2 (RFC 8032 section 5.1), in extended
/// homogeneous coordinates (X:Y:Z:T) with x = X/Z, y = Y/Z and x*y = T/Z (RFC 8032 section 5.1.4).
/// </summary>
/// <remarks>
/// The addition and doubling formulas are the complete formulas of "Twisted Edwards Curves Revisited" (Hisil, Wong,
/// Carter, Dawson), also given by RFC 8032 section 5.1.4: they are valid for every pair of points, including the
/// doubling and the identity.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly struct Edwards25519Point
{
    public const int EncodedSize = 32;

    // d = -121665 / 121666 (RFC 8032 section 5.1)
    private static readonly Field25519 D = Field25519.Multiply(Field25519.Negate(Field25519.FromUInt64(121665)), Field25519.Invert(Field25519.FromUInt64(121666)));

    private readonly Field25519 _x;
    private readonly Field25519 _y;
    private readonly Field25519 _z;
    private readonly Field25519 _t;

    private Edwards25519Point(Field25519 x, Field25519 y, Field25519 z, Field25519 t)
    {
        _x = x;
        _y = y;
        _z = z;
        _t = t;
    }

    /// <summary>The neutral element (0, 1).</summary>
    public static Edwards25519Point Identity => new(Field25519.Zero, Field25519.One, Field25519.One, Field25519.Zero);

    /// <summary>The base point B, (x, 4/5) with a positive x (RFC 8032 section 5.1).</summary>
    public static Edwards25519Point BasePoint { get; } = CreateBasePoint();

    /// <summary>
    /// Decodes a point (RFC 8032 section 5.1.3). The decoding fails when the y-coordinate is not canonical (at least p),
    /// when x^2 has no square root, and when x is 0 while its encoded sign bit is 1.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> encoded, out Edwards25519Point point)
    {
        point = default;
        if (encoded.Length != EncodedSize)
        {
            return false;
        }

        var sign = encoded[31] >> 7;

        // FromBytes ignores the most significant bit (x_0); the y-coordinate must be less than p
        var y = Field25519.FromBytes(encoded);
        Span<byte> canonical = stackalloc byte[EncodedSize];
        y.ToBytes(canonical);
        canonical[31] |= (byte)(sign << 7);
        if (!canonical.SequenceEqual(encoded))
        {
            return false;
        }

        // x^2 = (y^2 - 1) / (d y^2 + 1) = u / v; the candidate root is x = u v^3 (u v^7)^((p-5)/8)
        var y2 = Field25519.Square(y);
        var u = Field25519.Subtract(y2, Field25519.One);
        var v = Field25519.Add(Field25519.Multiply(D, y2), Field25519.One);
        var v3 = Field25519.Multiply(Field25519.Square(v), v);
        var v7 = Field25519.Multiply(Field25519.Square(v3), v);
        var x = Field25519.Multiply(Field25519.Multiply(u, v3), Field25519.PowP58(Field25519.Multiply(u, v7)));
        var vx2 = Field25519.Multiply(v, Field25519.Square(x));
        if (!Field25519.AreEqual(vx2, u))
        {
            if (!Field25519.AreEqual(vx2, Field25519.Negate(u)))
            {
                return false;
            }

            x = Field25519.Multiply(x, Field25519.SquareRootOfMinusOne);
        }

        if (x.IsZero() && sign == 1)
        {
            return false;
        }

        if ((x.IsOdd() ? 1 : 0) != sign)
        {
            x = Field25519.Negate(x);
        }

        point = new(x, y, Field25519.One, Field25519.Multiply(x, y));
        return true;
    }

    /// <summary>Encodes the point: the y-coordinate, and the least significant bit of x in the last bit (RFC 8032 section 5.1.2).</summary>
    public byte[] Encode()
    {
        var inverse = Field25519.Invert(_z);
        var x = Field25519.Multiply(_x, inverse);
        var y = Field25519.Multiply(_y, inverse);
        var result = new byte[EncodedSize];
        y.ToBytes(result);
        if (x.IsOdd())
        {
            result[31] |= 0x80;
        }

        return result;
    }

    public static Edwards25519Point Add(in Edwards25519Point p, in Edwards25519Point q)
    {
        // add-2008-hwcd with a = -1
        var a = Field25519.Multiply(p._x, q._x);
        var b = Field25519.Multiply(p._y, q._y);
        var c = Field25519.Multiply(Field25519.Multiply(p._t, D), q._t);
        var d = Field25519.Multiply(p._z, q._z);
        var e = Field25519.Subtract(Field25519.Subtract(Field25519.Multiply(Field25519.Add(p._x, p._y), Field25519.Add(q._x, q._y)), a), b);
        var f = Field25519.Subtract(d, c);
        var g = Field25519.Add(d, c);
        var h = Field25519.Add(b, a);
        return new(Field25519.Multiply(e, f), Field25519.Multiply(g, h), Field25519.Multiply(f, g), Field25519.Multiply(e, h));
    }

    // p + q, q being affine: madd-2008-hwcd-3
    private static Edwards25519Point Add(in Edwards25519Point p, in AffinePoint q)
    {
        var a = Field25519.Multiply(Field25519.Subtract(p._y, p._x), q.YMinusX);
        var b = Field25519.Multiply(Field25519.Add(p._y, p._x), q.YPlusX);
        var c = Field25519.Multiply(p._t, q.XY2D);
        var d = Field25519.Add(p._z, p._z);
        var e = Field25519.Subtract(b, a);
        var f = Field25519.Subtract(d, c);
        var g = Field25519.Add(d, c);
        var h = Field25519.Add(b, a);
        return new(Field25519.Multiply(e, f), Field25519.Multiply(g, h), Field25519.Multiply(f, g), Field25519.Multiply(e, h));
    }

    public static Edwards25519Point Double(in Edwards25519Point p) => Double(p, computeT: true);

    // T is not an input of the doublings: a doubling followed by another one does not need it
    private static Edwards25519Point Double(in Edwards25519Point p, bool computeT)
    {
        // dbl-2008-hwcd with a = -1
        var a = Field25519.Square(p._x);
        var b = Field25519.Square(p._y);
        var z2 = Field25519.Square(p._z);
        var c = Field25519.Add(z2, z2);
        var e = Field25519.Subtract(Field25519.Subtract(Field25519.Square(Field25519.Add(p._x, p._y)), a), b);
        var g = Field25519.Subtract(b, a);
        var f = Field25519.Subtract(g, c);
        var h = Field25519.Negate(Field25519.Add(a, b));
        return new(Field25519.Multiply(e, f), Field25519.Multiply(g, h), Field25519.Multiply(f, g), computeT ? Field25519.Multiply(e, h) : default);
    }

    /// <summary>
    /// Computes [k]B for the base point B, k being a little-endian scalar of 32 bytes whose most significant bit is 0, with a
    /// table of the multiples of B. The same operations are performed for every scalar, and every entry of a row of the table is
    /// read for each digit: neither the branches nor the addresses depend on the scalar.
    /// </summary>
    public static Edwards25519Point MultiplyBase(ReadOnlySpan<byte> scalar)
    {
        if (scalar.Length != EncodedSize)
        {
            throw new ArgumentException($"The scalar must be {EncodedSize} bytes long.", nameof(scalar));
        }

        // k = sum(digits[i] * 16^i): the rows of the table are the multiples of [256^i]B, for the even digits, and the sum of the
        // odd ones is multiplied by 16
        Span<sbyte> digits = stackalloc sbyte[2 * EncodedSize];
        EdwardsScalar.ToSignedRadix16(scalar, digits);
        var table = BasePointTable.Entries;
        var result = Identity;
        for (var i = 1; i < digits.Length; i += 2)
        {
            result = Add(result, AffinePoint.Select(table.AsSpan(i / 2 * BasePointTable.RowLength, BasePointTable.RowLength), digits[i]));
        }

        result = Double(Double(Double(Double(result, computeT: false), computeT: false), computeT: false), computeT: true);
        for (var i = 0; i < digits.Length; i += 2)
        {
            result = Add(result, AffinePoint.Select(table.AsSpan(i / 2 * BasePointTable.RowLength, BasePointTable.RowLength), digits[i]));
        }

        digits.Clear();
        return result;
    }

    /// <summary>
    /// Computes [k]P for a public scalar k and a public point P (the verification of a signature): the time depends on them.
    /// k is little-endian and its most significant bit is 0.
    /// </summary>
    public static Edwards25519Point MultiplyVariableTime(in Edwards25519Point p, ReadOnlySpan<byte> scalar)
    {
        Span<sbyte> digits = stackalloc sbyte[8 * EncodedSize];
        digits = digits[..(8 * scalar.Length)];
        EdwardsScalar.ToSlidingWindowVariableTime(scalar, digits);

        // [1]P, [3]P... [15]P
        Span<Edwards25519Point> multiples = stackalloc Edwards25519Point[8];
        multiples[0] = p;
        var twoP = Double(p);
        for (var i = 1; i < multiples.Length; i++)
        {
            multiples[i] = Add(multiples[i - 1], twoP);
        }

        var index = digits.Length - 1;
        while (index >= 0 && digits[index] == 0)
        {
            index--;
        }

        var result = Identity;
        for (; index >= 0; index--)
        {
            var digit = digits[index];
            result = Double(result, computeT: digit != 0 || index == 0);
            if (digit > 0)
            {
                result = Add(result, multiples[digit / 2]);
            }
            else if (digit < 0)
            {
                result = Add(result, Negate(multiples[-digit / 2]));
            }
        }

        return result;
    }

    public static Edwards25519Point Negate(in Edwards25519Point p) => new(Field25519.Negate(p._x), p._y, p._z, Field25519.Negate(p._t));

    /// <summary>Returns whether the point is the identity (X = 0 and Y = Z).</summary>
    public bool IsIdentity() => _x.IsZero() && Field25519.AreEqual(_y, _z);

    /// <summary>Returns whether the order of the point divides the cofactor 8, that is whether [8]P is the identity.</summary>
    public bool HasSmallOrder() => Double(Double(Double(this))).IsIdentity();

    /// <summary>Returns whether two points are equal, comparing X1*Z2 to X2*Z1 and Y1*Z2 to Y2*Z1.</summary>
    public static bool AreEqual(in Edwards25519Point p, in Edwards25519Point q)
    {
        return Field25519.AreEqual(Field25519.Multiply(p._x, q._z), Field25519.Multiply(q._x, p._z))
            && Field25519.AreEqual(Field25519.Multiply(p._y, q._z), Field25519.Multiply(q._y, p._z));
    }

    private static Edwards25519Point CreateBasePoint()
    {
        // The encoding of B: y = 4/5 = 0x6666...6658, and the sign bit of x is 0
        Span<byte> encoded = stackalloc byte[EncodedSize];
        encoded.Fill(0x66);
        encoded[0] = 0x58;
        if (!TryDecode(encoded, out var point))
        {
            throw new InvalidOperationException("The base point of edwards25519 cannot be decoded.");
        }

        return point;
    }

    /// <summary>A point in affine coordinates, in the form that the addition uses: y + x, y - x and 2dxy.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct AffinePoint(Field25519 yPlusX, Field25519 yMinusX, Field25519 xy2d)
    {
        public readonly Field25519 YPlusX = yPlusX;
        public readonly Field25519 YMinusX = yMinusX;
        public readonly Field25519 XY2D = xy2d;

        public static AffinePoint Create(in Field25519 x, in Field25519 y)
        {
            var dxy = Field25519.Multiply(Field25519.Multiply(x, y), D);
            return new(Field25519.Add(y, x), Field25519.Subtract(y, x), Field25519.Add(dxy, dxy));
        }

        /// <summary>[digit]P, for a digit between -8 and 8 and a row that contains [1]P to [8]P: every entry is read, and nothing branches on the digit.</summary>
        public static AffinePoint Select(ReadOnlySpan<AffinePoint> row, int digit)
        {
            var sign = digit >> 31;
            var absoluteValue = (digit ^ sign) - sign;
            var yPlusX = Field25519.One;
            var yMinusX = Field25519.One;
            var xy2d = Field25519.Zero;
            for (var i = 0; i < row.Length; i++)
            {
                var mask = EdwardsScalar.EqualMask(absoluteValue, i + 1);
                ref readonly var entry = ref row[i];
                yPlusX = Field25519.Select(yPlusX, entry.YPlusX, mask);
                yMinusX = Field25519.Select(yMinusX, entry.YMinusX, mask);
                xy2d = Field25519.Select(xy2d, entry.XY2D, mask);
            }

            // -(x, y) = (-x, y)
            var signMask = (ulong)(long)sign;
            return new(
                Field25519.Select(yPlusX, yMinusX, signMask),
                Field25519.Select(yMinusX, yPlusX, signMask),
                Field25519.Select(xy2d, Field25519.Negate(xy2d), signMask));
        }
    }

    // Created when the base point is multiplied for the first time
    private static class BasePointTable
    {
        public const int RowLength = 8;

        /// <summary>The row i contains [1]P to [8]P with P = [256^i]B.</summary>
        public static readonly AffinePoint[] Entries = Create();

        private static AffinePoint[] Create()
        {
            var points = new Edwards25519Point[EncodedSize * RowLength];
            var row = BasePoint;
            for (var i = 0; i < points.Length; i += RowLength)
            {
                points[i] = row;
                for (var j = 1; j < RowLength; j++)
                {
                    points[i + j] = Add(points[i + j - 1], row);
                }

                // [256]P = [2^5]([8]P)
                row = points[i + RowLength - 1];
                for (var j = 0; j < 5; j++)
                {
                    row = Double(row);
                }
            }

            // The inverses of all the Z with one inversion: products[i] is the product of the Z of the points before i
            var products = new Field25519[points.Length];
            var product = Field25519.One;
            for (var i = 0; i < points.Length; i++)
            {
                products[i] = product;
                product = Field25519.Multiply(product, points[i]._z);
            }

            var entries = new AffinePoint[points.Length];
            var inverse = Field25519.Invert(product);
            for (var i = points.Length - 1; i >= 0; i--)
            {
                var zInverse = Field25519.Multiply(inverse, products[i]);
                inverse = Field25519.Multiply(inverse, points[i]._z);
                entries[i] = AffinePoint.Create(Field25519.Multiply(points[i]._x, zInverse), Field25519.Multiply(points[i]._y, zInverse));
            }

            return entries;
        }
    }
}
