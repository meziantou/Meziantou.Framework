namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The automatic conversions of the abstract types (https://gpuweb.github.io/gpuweb/wgsl/#conversion-rank).</summary>
internal static class WgslConversions
{
    /// <summary>The conversion rank of a feasible automatic conversion, or <see cref="int.MaxValue"/> when the conversion is not feasible.</summary>
    public static int Rank(WgslType source, WgslType target)
    {
        if (source.Equals(target))
            return 0;

        switch (source, target)
        {
            case (WgslScalarType from, WgslScalarType to):
                return ScalarRank(from, to);
            case (WgslVectorType from, WgslVectorType to) when from.Size == to.Size:
                return ScalarRank(from.Element, to.Element);
            case (WgslMatrixType from, WgslMatrixType to) when from.Columns == to.Columns && from.Rows == to.Rows:
                return from.Element.Kind == WgslScalarKind.AbstractFloat ? ScalarRank(from.Element, to.Element) : int.MaxValue;
            case (WgslArrayType from, WgslArrayType to) when from.Count is not null && from.Count == to.Count && from.IsAbstract:
                return Rank(from.Element, to.Element);
            case (WgslStructType { IsBuiltin: true } from, WgslStructType { IsBuiltin: true } to) when from.IsAbstract && from.Members.Count == to.Members.Count:
            {
                // The results of frexp and modf: the abstract structure converts to the concrete one
                var rank = 0;
                for (var i = 0; i < from.Members.Count; i++)
                {
                    var memberRank = Rank(from.Members[i].Type, to.Members[i].Type);
                    if (memberRank == int.MaxValue || from.Members[i].Name != to.Members[i].Name)
                        return int.MaxValue;

                    rank = Math.Max(rank, memberRank);
                }

                return rank;
            }

            default:
                return int.MaxValue;
        }
    }

    private static int ScalarRank(WgslScalarType source, WgslScalarType target)
    {
        if (source == target)
            return 0;

        return (source.Kind, target.Kind) switch
        {
            (WgslScalarKind.AbstractFloat, WgslScalarKind.F32) => 1,
            (WgslScalarKind.AbstractFloat, WgslScalarKind.F16) => 2,
            (WgslScalarKind.AbstractInt, WgslScalarKind.I32) => 3,
            (WgslScalarKind.AbstractInt, WgslScalarKind.U32) => 4,
            (WgslScalarKind.AbstractInt, WgslScalarKind.AbstractFloat) => 5,
            (WgslScalarKind.AbstractInt, WgslScalarKind.F32) => 6,
            (WgslScalarKind.AbstractInt, WgslScalarKind.F16) => 7,
            _ => int.MaxValue,
        };
    }

    /// <summary>The concrete type of a type (https://gpuweb.github.io/gpuweb/wgsl/#concretization): abstract-int becomes i32, abstract-float f32.</summary>
    public static WgslType Concretize(WgslType type) => type switch
    {
        WgslScalarType { Kind: WgslScalarKind.AbstractInt } => WgslScalarType.I32,
        WgslScalarType { Kind: WgslScalarKind.AbstractFloat } => WgslScalarType.F32,
        WgslVectorType vector when vector.IsAbstract => new WgslVectorType(vector.Size, (WgslScalarType)Concretize(vector.Element)),
        WgslMatrixType matrix when matrix.IsAbstract => new WgslMatrixType(matrix.Columns, matrix.Rows, WgslScalarType.F32),
        WgslArrayType array when array.IsAbstract => new WgslArrayType(Concretize(array.Element), array.Count),
        WgslStructType { IsBuiltin: true } structure when structure.IsAbstract => WgslBuiltins.ConcretizeResultStruct(structure),
        _ => type,
    };

    /// <summary>The type of the same shape with another element type (a scalar, a vector or a matrix).</summary>
    public static WgslType WithElement(WgslType type, WgslScalarType element) => type switch
    {
        WgslScalarType => element,
        WgslVectorType vector => new WgslVectorType(vector.Size, element),
        WgslMatrixType matrix => new WgslMatrixType(matrix.Columns, matrix.Rows, element),
        WgslArrayType array => new WgslArrayType(WithElement(array.Element, element), array.Count),
        _ => type,
    };

    /// <summary>The type to which two types convert with the lowest rank, or null.</summary>
    public static WgslType? CommonType(WgslType left, WgslType right)
    {
        if (left.Equals(right))
            return left;

        if (left is WgslScalarType leftScalar && right is WgslScalarType rightScalar)
            return CommonScalar(leftScalar, rightScalar);

        if (Rank(left, right) != int.MaxValue)
            return right;

        if (Rank(right, left) != int.MaxValue)
            return left;

        // Two abstract types of the same shape: abstract-int and abstract-float elements give abstract-float
        if (left.ScalarType is { } leftElement && right.ScalarType is { } rightElement && CommonScalar(leftElement, rightElement) is { } element)
        {
            var leftWith = WithElement(left, element);
            if (leftWith.Equals(WithElement(right, element)))
                return leftWith;
        }

        if (left is WgslArrayType leftArray && right is WgslArrayType rightArray && leftArray.Count == rightArray.Count && CommonType(leftArray.Element, rightArray.Element) is { } common)
            return new WgslArrayType(common, leftArray.Count);

        return null;
    }

    private static WgslScalarType? CommonScalar(WgslScalarType left, WgslScalarType right)
    {
        if (left == right)
            return left;

        if (ScalarRank(left, right) != int.MaxValue)
            return right;

        if (ScalarRank(right, left) != int.MaxValue)
            return left;

        return null;
    }
}
