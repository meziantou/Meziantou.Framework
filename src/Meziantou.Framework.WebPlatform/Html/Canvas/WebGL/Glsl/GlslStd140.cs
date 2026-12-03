using System.Globalization;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>A leaf of a uniform block member (a basic type or an array of one), with its std140 layout.</summary>
internal sealed record GlslBlockLeaf(string Name, GlslType Type, int ArrayLength, int Offset, int ArrayStride, int MatrixStride, bool IsRowMajor);

/// <summary>The std140 layout of the uniform blocks (OpenGL ES 3.00, section 2.12.6.4).</summary>
internal static class GlslStd140
{
    private static int RoundUp(int value, int alignment) => alignment <= 0 ? value : (value + alignment - 1) / alignment * alignment;

    /// <summary>Gets the base alignment and the size of a type.</summary>
    public static (int Alignment, int Size) GetLayout(GlslType type, bool rowMajor)
    {
        if (type.IsArray)
        {
            var stride = GetArrayStride(type.ElementType!, rowMajor);
            return (RoundUp(GetLayout(type.ElementType!, rowMajor).Alignment, 16), stride * Math.Max(type.ArrayLength, 0));
        }

        if (type.Struct is not null)
        {
            _ = GetFieldOffsets(type.Struct, rowMajor, out var end, out var alignment);
            return (alignment, RoundUp(end, alignment));
        }

        if (type.IsMatrix)
        {
            var vectors = rowMajor ? type.Rows : type.Columns;
            return (16, vectors * 16);
        }

        return type.Rows switch
        {
            1 => (4, 4),
            2 => (8, 8),
            3 => (16, 12),
            _ => (16, 16),
        };
    }

    public static int GetArrayStride(GlslType elementType, bool rowMajor)
    {
        var (alignment, size) = GetLayout(elementType, rowMajor);
        return RoundUp(size, RoundUp(alignment, 16));
    }

    public static int[] GetFieldOffsets(GlslStructDefinition structure, bool rowMajor, out int end, out int alignment)
    {
        var offsets = new int[structure.Fields.Count];
        var offset = 0;
        var maxAlignment = 0;
        for (var i = 0; i < structure.Fields.Count; i++)
        {
            var (fieldAlignment, fieldSize) = GetLayout(structure.Fields[i].Type, rowMajor);
            offset = RoundUp(offset, fieldAlignment);
            offsets[i] = offset;
            offset += fieldSize;
            maxAlignment = Math.Max(maxAlignment, fieldAlignment);
        }

        end = offset;
        alignment = RoundUp(maxAlignment, 16);
        return offsets;
    }

    /// <summary>Gets the offsets of the members of a block and the size of the block (rounded up to 16).</summary>
    public static int[] GetMemberOffsets(GlslInterfaceBlock block, out int dataSize)
    {
        var offsets = new int[block.Members.Count];
        var offset = 0;
        for (var i = 0; i < block.Members.Count; i++)
        {
            var member = block.Members[i];
            var (alignment, size) = GetLayout(member.Type, member.IsRowMajor);
            offset = RoundUp(offset, alignment);
            offsets[i] = offset;
            offset += size;
        }

        dataSize = RoundUp(offset, 16);
        return offsets;
    }

    /// <summary>Adds the leaves of a member: the GL names, the types and the std140 offsets and strides.</summary>
    public static void AddLeaves(string name, GlslType type, int offset, bool rowMajor, List<GlslBlockLeaf> leaves)
    {
        if (type.IsArray)
        {
            var element = type.ElementType!;
            var stride = GetArrayStride(element, rowMajor);
            if (element.Struct is not null)
            {
                for (var i = 0; i < type.ArrayLength; i++)
                    AddLeaves(name + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", element, offset + (i * stride), rowMajor, leaves);

                return;
            }

            leaves.Add(new GlslBlockLeaf(name, element, type.ArrayLength, offset, stride, element.IsMatrix ? 16 : 0, element.IsMatrix && rowMajor));
            return;
        }

        if (type.Struct is not null)
        {
            var offsets = GetFieldOffsets(type.Struct, rowMajor, out _, out _);
            for (var i = 0; i < type.Struct.Fields.Count; i++)
                AddLeaves(name + "." + type.Struct.Fields[i].Name, type.Struct.Fields[i].Type, offset + offsets[i], rowMajor, leaves);

            return;
        }

        leaves.Add(new GlslBlockLeaf(name, type, 0, offset, 0, type.IsMatrix ? 16 : 0, type.IsMatrix && rowMajor));
    }

    /// <summary>Adds the byte offsets of the slots of a value, in the order of the slots in the memory of the interpreter.</summary>
    public static void AddSlots(GlslType type, int offset, bool rowMajor, List<(int Offset, bool IsBool)> slots)
    {
        if (type.IsArray)
        {
            var stride = GetArrayStride(type.ElementType!, rowMajor);
            for (var i = 0; i < type.ArrayLength; i++)
                AddSlots(type.ElementType!, offset + (i * stride), rowMajor, slots);

            return;
        }

        if (type.Struct is not null)
        {
            var offsets = GetFieldOffsets(type.Struct, rowMajor, out _, out _);
            for (var i = 0; i < type.Struct.Fields.Count; i++)
                AddSlots(type.Struct.Fields[i].Type, offset + offsets[i], rowMajor, slots);

            return;
        }

        if (type.IsMatrix)
        {
            for (var column = 0; column < type.Columns; column++)
            {
                for (var row = 0; row < type.Rows; row++)
                    slots.Add((rowMajor ? offset + (row * 16) + (column * 4) : offset + (column * 16) + (row * 4), false));
            }

            return;
        }

        for (var i = 0; i < type.Rows; i++)
            slots.Add((offset + (i * 4), type.BaseType == GlslBaseType.Bool));
    }
}

/// <summary>The packing of the varyings and of the uniforms in vectors (GLSL ES 1.00, Appendix A.7), to check the limits.</summary>
internal static class GlslPacking
{
    /// <summary>Adds the (rows, columns) of the leaves of a type.</summary>
    public static void AddVariable(GlslType type, List<(int Rows, int Columns)> variables)
    {
        if (type.Struct is not null)
        {
            var count = Math.Max(type.ArrayLength, 1);
            for (var i = 0; i < count && i < 4096; i++)
            {
                foreach (var field in type.Struct.Fields)
                    AddVariable(field.Type, variables);
            }

            return;
        }

        var element = type.IsArray ? type.ElementType! : type;
        if (element.BaseType == GlslBaseType.Sampler)
            return;

        var length = Math.Max(type.ArrayLength, 1);
        var rows = element.IsMatrix ? element.Columns : 1;
        var columns = element.Rows;
        variables.Add(((int)Math.Min((long)rows * length, int.MaxValue), columns));
    }

    /// <summary>Gets whether the variables fit in a grid of vectors.</summary>
    public static bool Fits(List<(int Rows, int Columns)> variables, int maxVectors)
    {
        if (maxVectors <= 0)
            return variables.Count == 0;

        // The limits of the implementations are far below this cap, which keeps the grid small
        maxVectors = Math.Min(maxVectors, 1 << 16);
        if (variables.Exists(v => v.Rows > maxVectors))
            return false;

        var grid = new bool[maxVectors * 4];
        foreach (var (rows, columns) in variables.OrderByDescending(v => v.Columns).ThenByDescending(v => v.Rows))
        {
            var placed = false;
            int[] startColumns = columns switch
            {
                4 => [0],
                3 => [0, 1],
                2 => [0, 2, 1],
                _ => [3, 2, 1, 0],
            };

            foreach (var startColumn in startColumns)
            {
                for (var top = 0; top + rows <= maxVectors && !placed; top++)
                {
                    if (IsFree(grid, top, rows, startColumn, columns))
                    {
                        for (var r = top; r < top + rows; r++)
                        {
                            for (var c = startColumn; c < startColumn + columns; c++)
                                grid[(r * 4) + c] = true;
                        }

                        placed = true;
                    }
                }

                if (placed)
                    break;
            }

            if (!placed)
                return false;
        }

        return true;
    }

    private static bool IsFree(bool[] grid, int top, int rows, int startColumn, int columns)
    {
        for (var r = top; r < top + rows; r++)
        {
            for (var c = startColumn; c < startColumn + columns; c++)
            {
                if (grid[(r * 4) + c])
                    return false;
            }
        }

        return true;
    }
}
