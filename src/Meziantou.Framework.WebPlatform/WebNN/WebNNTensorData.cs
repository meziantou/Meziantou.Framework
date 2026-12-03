using System.Buffers.Binary;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>
/// The values of a tensor while a graph is computed on the CPU: the floating-point types are stored as <see cref="double"/>
/// values rounded to the precision of their type, and the integer types as <see cref="Int128"/> values in the range of their
/// type, so the 64-bit integers are exact.
/// </summary>
internal sealed class WebNNTensorData
{
    private WebNNTensorData(MLOperandDataType dataType, int[] shape, double[]? floats, Int128[]? integers)
    {
        DataType = dataType;
        Shape = shape;
        Floats = floats;
        Integers = integers;
    }

    public MLOperandDataType DataType { get; }

    public int[] Shape { get; }

    /// <summary>The values of a floating-point tensor, or null.</summary>
    public double[]? Floats { get; }

    /// <summary>The values of an integer tensor, or null.</summary>
    public Int128[]? Integers { get; }

    public bool IsFloat => Floats is not null;

    public int Length => Floats?.Length ?? Integers!.Length;

    public static WebNNTensorData Create(MLOperandDataType dataType, int[] shape)
    {
        var length = WebNNShapes.GetElementCount(shape);
        return IsFloatType(dataType) ? new(dataType, shape, new double[length], null) : new(dataType, shape, null, new Int128[length]);
    }

    public static WebNNTensorData FromFloats(MLOperandDataType dataType, int[] shape, double[] values)
    {
        var result = new WebNNTensorData(dataType, shape, values, null);
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = RoundFloat(dataType, values[i]);
        }

        return result;
    }

    public static WebNNTensorData FromIntegers(MLOperandDataType dataType, int[] shape, Int128[] values)
    {
        var result = new WebNNTensorData(dataType, shape, null, values);
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = WrapInteger(dataType, values[i]);
        }

        return result;
    }

    public static bool IsFloatType(MLOperandDataType dataType) => dataType is MLOperandDataType.Float32 or MLOperandDataType.Float16;

    public static bool IsSignedType(MLOperandDataType dataType) => dataType is MLOperandDataType.Float32 or MLOperandDataType.Float16 or MLOperandDataType.Int32 or MLOperandDataType.Int64 or MLOperandDataType.Int8;

    /// <summary>Returns the size in bytes of an element of a data type.</summary>
    public static int GetElementSize(MLOperandDataType dataType) => dataType switch
    {
        MLOperandDataType.Float32 or MLOperandDataType.Int32 or MLOperandDataType.Uint32 => 4,
        MLOperandDataType.Float16 or MLOperandDataType.Bfloat16 => 2,
        MLOperandDataType.Int64 or MLOperandDataType.Uint64 => 8,
        _ => 1,
    };

    /// <summary>Rounds a value to the precision of a floating-point type.</summary>
    public static double RoundFloat(MLOperandDataType dataType, double value) => dataType switch
    {
        MLOperandDataType.Float16 => (double)(Half)value,
        _ => (float)value,
    };

    /// <summary>Wraps an integer to the range of an integer type (two's complement).</summary>
    public static Int128 WrapInteger(MLOperandDataType dataType, Int128 value) => dataType switch
    {
        MLOperandDataType.Int8 => (sbyte)value,
        MLOperandDataType.Uint8 => (byte)value,
        MLOperandDataType.Int32 => (int)value,
        MLOperandDataType.Uint32 => (uint)value,
        MLOperandDataType.Int64 => (long)value,
        MLOperandDataType.Uint64 => (ulong)value,
        _ => value,
    };

    /// <summary>Returns the value of an element as a <see cref="double"/>.</summary>
    public double GetDouble(int index) => Floats is { } floats ? floats[index] : (double)Integers![index];

    /// <summary>Returns the value of an element as an integer (the floating-point values are truncated toward zero).</summary>
    public Int128 GetInteger(int index) => Integers is { } integers ? integers[index] : ToInteger(Floats![index]);

    /// <summary>Converts a floating-point value to an integer: truncated toward zero, NaN is 0, and the infinities saturate.</summary>
    public static Int128 ToInteger(double value)
    {
        if (double.IsNaN(value))
            return 0;

        if (value >= 1.7e38)
            return Int128.MaxValue;

        if (value <= -1.7e38)
            return Int128.MinValue;

        return (Int128)Math.Truncate(value);
    }

    /// <summary>Copies an element of another tensor of the same data type.</summary>
    public void CopyElement(int index, WebNNTensorData source, int sourceIndex)
    {
        if (Floats is { } floats)
        {
            floats[index] = source.Floats![sourceIndex];
        }
        else
        {
            Integers![index] = source.Integers![sourceIndex];
        }
    }

    /// <summary>Returns a tensor with the same values and another shape.</summary>
    public WebNNTensorData WithShape(int[] shape) => new(DataType, shape, Floats, Integers);

    /// <summary>Reads the values of a tensor from its bytes (little endian).</summary>
    public static WebNNTensorData FromBytes(MLOperandDataType dataType, int[] shape, ReadOnlySpan<byte> bytes)
    {
        var result = Create(dataType, shape);
        var size = GetElementSize(dataType);
        for (var i = 0; i < result.Length; i++)
        {
            var element = bytes.Slice(i * size, size);
            switch (dataType)
            {
                case MLOperandDataType.Float32:
                    result.Floats![i] = BinaryPrimitives.ReadSingleLittleEndian(element);
                    break;
                case MLOperandDataType.Float16:
                    result.Floats![i] = (double)BinaryPrimitives.ReadHalfLittleEndian(element);
                    break;
                case MLOperandDataType.Int32:
                    result.Integers![i] = BinaryPrimitives.ReadInt32LittleEndian(element);
                    break;
                case MLOperandDataType.Uint32:
                    result.Integers![i] = BinaryPrimitives.ReadUInt32LittleEndian(element);
                    break;
                case MLOperandDataType.Int64:
                    result.Integers![i] = BinaryPrimitives.ReadInt64LittleEndian(element);
                    break;
                case MLOperandDataType.Uint64:
                    result.Integers![i] = BinaryPrimitives.ReadUInt64LittleEndian(element);
                    break;
                case MLOperandDataType.Int8:
                    result.Integers![i] = (sbyte)element[0];
                    break;
                default:
                    result.Integers![i] = element[0];
                    break;
            }
        }

        return result;
    }

    /// <summary>Writes the values of the tensor as bytes (little endian).</summary>
    public void WriteBytes(Span<byte> bytes)
    {
        var size = GetElementSize(DataType);
        for (var i = 0; i < Length; i++)
        {
            var element = bytes.Slice(i * size, size);
            switch (DataType)
            {
                case MLOperandDataType.Float32:
                    BinaryPrimitives.WriteSingleLittleEndian(element, (float)Floats![i]);
                    break;
                case MLOperandDataType.Float16:
                    BinaryPrimitives.WriteHalfLittleEndian(element, (Half)Floats![i]);
                    break;
                case MLOperandDataType.Int32:
                    BinaryPrimitives.WriteInt32LittleEndian(element, (int)Integers![i]);
                    break;
                case MLOperandDataType.Uint32:
                    BinaryPrimitives.WriteUInt32LittleEndian(element, (uint)Integers![i]);
                    break;
                case MLOperandDataType.Int64:
                    BinaryPrimitives.WriteInt64LittleEndian(element, (long)Integers![i]);
                    break;
                case MLOperandDataType.Uint64:
                    BinaryPrimitives.WriteUInt64LittleEndian(element, (ulong)Integers![i]);
                    break;
                default:
                    element[0] = (byte)Integers![i];
                    break;
            }
        }
    }

    /// <summary>Converts a number (a <see cref="double"/> or a <see cref="BigInteger"/>) to the scalar value of a data type.</summary>
    public static WebNNTensorData FromNumber(MLOperandDataType dataType, object value)
    {
        var result = Create(dataType, []);
        if (result.Floats is { } floats)
        {
            floats[0] = RoundFloat(dataType, value is BigInteger big ? (double)big : (double)value);
        }
        else
        {
            result.Integers![0] = WrapInteger(dataType, value is BigInteger big ? (Int128)(big & ((BigInteger.One << 64) - 1)) : ToInteger((double)value));
        }

        return result;
    }
}
