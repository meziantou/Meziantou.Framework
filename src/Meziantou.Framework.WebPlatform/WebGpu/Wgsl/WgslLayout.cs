namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The memory layout of the host-shareable types (https://gpuweb.github.io/gpuweb/wgsl/#memory-layouts).</summary>
internal static class WgslLayout
{
    public static int AlignOf(WgslType type) => type switch
    {
        WgslScalarType scalar => scalar.ByteSize,
        WgslAtomicType atomic => atomic.IsVector ? 8 : 4,
        WgslVectorType vector => vector.Element.ByteSize * (vector.Size == 2 ? 2 : 4),
        WgslMatrixType matrix => AlignOf(matrix.ColumnType),
        WgslArrayType array => AlignOf(array.Element),
        WgslStructType structure => structure.Align,
        _ => 4,
    };

    public static int SizeOf(WgslType type) => type switch
    {
        WgslScalarType scalar => scalar.ByteSize,
        WgslAtomicType atomic => atomic.IsVector ? 8 : 4,
        WgslVectorType vector => vector.Element.ByteSize * vector.Size,
        WgslMatrixType matrix => matrix.Columns * RoundUp(AlignOf(matrix.ColumnType), SizeOf(matrix.ColumnType)),
        WgslArrayType array => (int)Math.Min((long)(array.Count ?? 1) * StrideOf(array), int.MaxValue),
        WgslStructType structure => structure.Size,
        WgslBufferType buffer => buffer.Size ?? 0,
        _ => 0,
    };

    /// <summary>The offset of the runtime-sized array of a structure that ends with one, or 0 (https://gpuweb.github.io/gpuweb/wgsl/#arrayoffset).</summary>
    public static int ArrayOffsetOf(WgslType type) => type is WgslStructType { Members: [.., { Type: WgslArrayType { IsRuntimeSized: true } } last] } ? last.Offset : 0;

    /// <summary>The runtime-sized array of a type: the type, or the last member of a structure, or null.</summary>
    public static WgslArrayType? RuntimeSizedArrayOf(WgslType type) => type switch
    {
        WgslArrayType { IsRuntimeSized: true } array => array,
        WgslStructType { Members: [.., { Type: WgslArrayType { IsRuntimeSized: true } array }] } => array,
        _ => null,
    };

    /// <summary>The minimum size of a type: its size, or the size of one element of its runtime-sized array (https://gpuweb.github.io/gpuweb/wgsl/#mintypesize).</summary>
    public static long MinTypeSizeOf(WgslType type) => RuntimeSizedArrayOf(type) is { } array ? (long)ArrayOffsetOf(type) + StrideOf(array) : SizeOf(type);

    /// <summary>The distance between the elements of an array.</summary>
    public static int StrideOf(WgslArrayType array) => RoundUp(AlignOf(array.Element), SizeOf(array.Element));

    public static int RoundUp(int alignment, int value) => (int)Math.Min(((long)value + alignment - 1) / alignment * alignment, int.MaxValue);

    /// <summary>Computes the offsets of the members of a structure, honoring <c>@align</c> and <c>@size</c>.</summary>
    public static void ComputeStructLayout(WgslStructType type, WgslChecker? checker, WgslDiagnostics? diagnostics)
    {
        long offset = 0;
        var structAlign = 1;
        foreach (var member in type.Members)
        {
            var align = AlignOf(member.Type);
            var size = SizeOf(member.Type);
            if (member.Declaration is { } declaration && checker is not null && diagnostics is not null)
            {
                foreach (var attribute in declaration.Attributes)
                {
                    switch (attribute.Name)
                    {
                        case "align":
                        {
                            var value = checker.GetPositiveIntegerArgument(attribute);
                            if ((value & (value - 1)) != 0)
                            {
                                diagnostics.Fail(attribute.Offset, attribute.Length, "the argument of '@align' must be a power of 2");
                            }
                            else if (value % AlignOf(member.Type) != 0)
                            {
                                diagnostics.Fail(attribute.Offset, attribute.Length, $"the argument of '@align' must be a multiple of the alignment of the type ({AlignOf(member.Type)})");
                            }

                            align = value;
                            break;
                        }

                        case "size":
                        {
                            if (!member.Type.HasCreationFixedFootprint)
                            {
                                diagnostics.Fail(attribute.Offset, attribute.Length, "'@size' cannot be applied to a runtime-sized array");
                            }

                            var value = checker.GetPositiveIntegerArgument(attribute);
                            if (value < size)
                            {
                                diagnostics.Fail(attribute.Offset, attribute.Length, $"the argument of '@size' must be at least {size}");
                            }

                            size = value;
                            break;
                        }
                    }
                }
            }

            offset = ((offset + align - 1) / align) * align;
            member.Offset = (int)Math.Min(offset, int.MaxValue);
            member.Align = align;
            member.Size = size;
            offset += size;
            structAlign = Math.Max(structAlign, align);
        }

        type.Align = structAlign;
        var structSize = ((offset + structAlign - 1) / structAlign) * structAlign;
        // The sizes are 32-bit unsigned integers. A size beyond int.MaxValue is clamped: such a structure exceeds the limits of
        // every address space and of the buffer bindings, which report it when it is used
        if (structSize > uint.MaxValue && diagnostics is not null && type.Declaration is { } structDeclaration)
        {
            diagnostics.Fail(structDeclaration.NameOffset, structDeclaration.Name.Length, $"the structure '{type.Name}' is too large");
        }

        type.Size = (int)Math.Min(structSize, int.MaxValue);
    }

    /// <summary>Checks the layout constraints of the storage address space: the members are aligned on their type.</summary>
    public static void CheckStorageLayout(WgslType type, WgslNode span, WgslDiagnostics diagnostics) => CheckLayout(type, span, diagnostics, uniform: false, relaxed: true);

    /// <summary>
    /// Checks the layout constraints of the uniform address space: the arrays and the structures are aligned on 16 bytes, unless
    /// the uniform_buffer_standard_layout language feature relaxes them.
    /// </summary>
    public static void CheckUniformLayout(WgslType type, WgslNode span, WgslDiagnostics diagnostics, bool relaxed) => CheckLayout(type, span, diagnostics, uniform: true, relaxed);

    private static int RequiredAlignOf(WgslType type, bool uniform16) => uniform16 && type is WgslArrayType or WgslStructType ? RoundUp(16, AlignOf(type)) : AlignOf(type);

    private static void CheckLayout(WgslType type, WgslNode span, WgslDiagnostics diagnostics, bool uniform, bool relaxed)
    {
        var uniform16 = uniform && !relaxed;
        switch (type)
        {
            case WgslArrayType array:
                if (uniform16 && StrideOf(array) % 16 != 0)
                {
                    diagnostics.Fail(span.Offset, span.Length, $"the stride of {array.Name} ({StrideOf(array)}) must be a multiple of 16 in the uniform address space");
                }

                CheckLayout(array.Element, span, diagnostics, uniform, relaxed);
                break;

            // The errors stop the compilation: a structure whose check ended is valid
            case WgslStructType structure when !(uniform16 ? structure.HasValidUniformLayout : structure.HasValidStorageLayout):
                for (var i = 0; i < structure.Members.Count; i++)
                {
                    var member = structure.Members[i];
                    var memberSpan = member.Declaration ?? span;
                    var required = RequiredAlignOf(member.Type, uniform16);
                    if (member.Offset % required != 0)
                    {
                        diagnostics.Fail(memberSpan.Offset, memberSpan.Length, $"the offset of the member '{member.Name}' ({member.Offset}) must be a multiple of {required}");
                    }

                    if (uniform16 && member.Type is WgslStructType memberStruct && i + 1 < structure.Members.Count)
                    {
                        var next = structure.Members[i + 1];
                        if (next.Offset - member.Offset < RoundUp(16, memberStruct.Size))
                        {
                            var nextSpan = next.Declaration ?? span;
                            diagnostics.Fail(nextSpan.Offset, nextSpan.Length, $"the member '{next.Name}' must be at least {RoundUp(16, memberStruct.Size)} bytes after the start of the structure member '{member.Name}' in the uniform address space");
                        }
                    }

                    CheckLayout(member.Type, memberSpan, diagnostics, uniform, relaxed);
                }

                if (uniform16)
                {
                    structure.HasValidUniformLayout = true;
                }
                else
                {
                    structure.HasValidStorageLayout = true;
                }

                break;
        }
    }
}
