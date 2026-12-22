using System.Collections.Immutable;

namespace Meziantou.Framework.PublicApiGenerator;

internal static class CSharpSyntaxFacts
{
    private const string CompilerGeneratedRefStructObsoleteMessage = "Types with embedded references are not supported in this version of your compiler.";
    private const string CompilerGeneratedRequiredMembersObsoleteMessage = "Constructors of types with required members are not supported in this version of your compiler.";

    private const string FixedBufferAttributeFullName = "System.Runtime.CompilerServices.FixedBufferAttribute";

    // Attributes that only matter to the compiler or to the runtime, or that are represented by the C# syntax
    private static readonly HashSet<string> IrrelevantAttributes = new(StringComparer.Ordinal)
    {
        "System.CodeDom.Compiler.GeneratedCodeAttribute",
        "System.ComponentModel.EditorBrowsableAttribute",
        "System.Runtime.CompilerServices.AsyncStateMachineAttribute",
        "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute",
        "System.Runtime.CompilerServices.CompilerGeneratedAttribute",
        "System.Runtime.CompilerServices.CompilationRelaxationsAttribute",
        "System.Runtime.CompilerServices.ExtensionAttribute",
        "System.Runtime.CompilerServices.ExtensionMarkerAttribute",
        "System.Runtime.CompilerServices.RuntimeCompatibilityAttribute",
        "System.Runtime.CompilerServices.IteratorStateMachineAttribute",
        "System.Runtime.CompilerServices.IsReadOnlyAttribute",
        "System.Runtime.CompilerServices.IsByRefLikeAttribute",
        "System.Runtime.CompilerServices.CompilerFeatureRequiredAttribute",
        "System.Runtime.CompilerServices.NullableAttribute",
        "System.Runtime.CompilerServices.NullableContextAttribute",
        "System.Runtime.CompilerServices.IsUnmanagedAttribute",
        PublicApiMetadataReader.PreserveBaseOverridesAttributeFullName,
        "System.Reflection.DefaultMemberAttribute",
        "System.Diagnostics.DebuggableAttribute",
        "System.Diagnostics.DebuggerNonUserCodeAttribute",
        "System.Diagnostics.DebuggerStepThroughAttribute",
        "System.Runtime.InteropServices.DefaultParameterValueAttribute",
        "System.Runtime.InteropServices.OptionalAttribute",
        "System.Runtime.InteropServices.InAttribute",
        "System.Runtime.InteropServices.OutAttribute",
        "System.Runtime.CompilerServices.RequiresLocationAttribute",
        "System.ParamArrayAttribute",
        "System.Runtime.CompilerServices.ParamCollectionAttribute",
        "System.Runtime.CompilerServices.ScopedRefAttribute",
        "System.Runtime.CompilerServices.ClosedAttribute",
        "System.Runtime.CompilerServices.IsClosedTypeAttribute",
        PublicApiMetadataReader.MemorySafetyRulesAttributeFullName,
        PublicApiMetadataReader.RequiresUnsafeAttributeFullName,
        "System.Reflection.AssemblyCompanyAttribute",
        "System.Reflection.AssemblyConfigurationAttribute",
        "System.Reflection.AssemblyCopyrightAttribute",
        "System.Reflection.AssemblyDescriptionAttribute",
        "System.Reflection.AssemblyFileVersionAttribute",
        "System.Reflection.AssemblyInformationalVersionAttribute",
        "System.Reflection.AssemblyProductAttribute",
        "System.Reflection.AssemblyTitleAttribute",
        "System.Reflection.AssemblyTrademarkAttribute",
        "System.Runtime.CompilerServices.RequiredMemberAttribute",

        // A P/Invoke is written as any other method: the attribute read by the interop source generator is an implementation detail,
        // and so is the attribute that the generator adds to skip the initialization of the locals
        "System.Runtime.InteropServices.LibraryImportAttribute",
        "System.Runtime.CompilerServices.SkipLocalsInitAttribute",
    };

    // Attributes that are represented with the C# syntax: tuple element names, dynamic, nint, decimal default values and fixed-size buffers.
    // The compiler rejects most of them when they are written explicitly.
    private static readonly HashSet<string> SyntaxAttributes = new(StringComparer.Ordinal)
    {
        "System.Runtime.CompilerServices.TupleElementNamesAttribute",
        "System.Runtime.CompilerServices.DynamicAttribute",
        "System.Runtime.CompilerServices.NativeIntegerAttribute",
        "System.Runtime.CompilerServices.DecimalConstantAttribute",
        FixedBufferAttributeFullName,
    };

    // Attributes that are not written by default, but that PublicApiOptions.IncludeAllAttributes writes
    public static readonly HashSet<string> AdditionalAttributes = new(StringComparer.Ordinal)
    {
        "System.ComponentModel.EditorBrowsableAttribute",
    };

    // Assembly attributes that PublicApiOptions.IncludeAllAttributes does not write: the target frameworks are written in the header of the files.
    // The SDK generates them, as the other attributes of IrrelevantAttributes (company, product, versions...), so they would be duplicated when compiling the files.
    public static readonly HashSet<string> ExcludedAssemblyAttributes = new(StringComparer.Ordinal)
    {
        "System.Runtime.Versioning.TargetFrameworkAttribute",
        "System.Runtime.Versioning.TargetPlatformAttribute",
    };

    public const string RequiresPreviewFeaturesAttributeFullName = "System.Runtime.Versioning.RequiresPreviewFeaturesAttribute";

    // Whether PublicApiOptions.IncludeAllAttributes writes an attribute that is not written by default: the ones of AdditionalAttributes,
    // and the ones of the other namespaces than System. Nested and generic attribute types are not supported. An attribute declared in the
    // assembly is written only when the API files declare what its usage needs (isUsableOutsideAssembly): a public type, a public constructor,
    // and public fields and setters for the named arguments. The visibility of the types of other assemblies is not checked.
    public static bool IsAdditionalAttribute(string attributeFullName, bool isNestedOrGeneric, bool isDeclaredInAssembly, Func<bool> isUsableOutsideAssembly)
    {
        if (AdditionalAttributes.Contains(attributeFullName))
            return true;

        if (isNestedOrGeneric || attributeFullName.StartsWith("System.", StringComparison.Ordinal))
            return false;

        return !isDeclaredInAssembly || isUsableOutsideAssembly();
    }

    public static bool IsDisplayedAttribute(PublicApiAttribute attribute)
    {
        var attributeType = attribute.AttributeType;
        if (attributeType.ContainingType is not null || !attributeType.TypeArguments.IsEmpty)
            return false;

        var fullName = attributeType.FullName;
        if (!fullName.StartsWith("System.", StringComparison.Ordinal))
            return false;

        if (IrrelevantAttributes.Contains(fullName))
            return false;

        if (SyntaxAttributes.Contains(fullName))
            return false;

        return !IsCompilerGeneratedObsoleteAttribute(attribute, CompilerGeneratedRefStructObsoleteMessage) &&
               !IsCompilerGeneratedObsoleteAttribute(attribute, CompilerGeneratedRequiredMembersObsoleteMessage);
    }

    private static bool IsCompilerGeneratedObsoleteAttribute(PublicApiAttribute attribute, string compilerMessage)
    {
        if (!attribute.AttributeType.IsSystemType("ObsoleteAttribute"))
            return false;

        var arguments = attribute.ConstructorArguments;
        return arguments.Length >= 2 &&
               arguments[0].Value is string message &&
               string.Equals(message, compilerMessage, StringComparison.Ordinal) &&
               arguments[1].Value is true;
    }

    /// <param name="methodName">The name of a method in metadata.</param>
    /// <param name="isChecked">Whether the method is a checked operator (e.g. <c>op_CheckedAddition</c>).</param>
    public static string? GetOperatorToken(string methodName, out bool isChecked)
    {
        const string CheckedPrefix = "op_Checked";
        if (methodName.StartsWith(CheckedPrefix, StringComparison.Ordinal))
        {
            isChecked = true;
            return GetOperatorToken("op_" + methodName[CheckedPrefix.Length..]);
        }

        isChecked = false;
        return GetOperatorToken(methodName);
    }

    private static string? GetOperatorToken(string methodName)
    {
        return methodName switch
        {
            "op_UnaryPlus" => "+",
            "op_UnaryNegation" => "-",
            "op_LogicalNot" => "!",
            "op_OnesComplement" => "~",
            "op_Increment" => "++",
            "op_Decrement" => "--",
            "op_True" => "true",
            "op_False" => "false",
            "op_Implicit" => "implicit",
            "op_Explicit" => "explicit",
            "op_Addition" => "+",
            "op_Subtraction" => "-",
            "op_Multiply" => "*",
            "op_Multiplication" => "*",
            "op_Division" => "/",
            "op_Modulus" => "%",
            "op_BitwiseAnd" => "&",
            "op_BitwiseOr" => "|",
            "op_ExclusiveOr" => "^",
            "op_LeftShift" => "<<",
            "op_RightShift" => ">>",
            "op_UnsignedRightShift" => ">>>",
            "op_Equality" => "==",
            "op_Inequality" => "!=",
            "op_LessThan" => "<",
            "op_GreaterThan" => ">",
            "op_LessThanOrEqual" => "<=",
            "op_GreaterThanOrEqual" => ">=",
            "op_AdditionAssignment" => "+=",
            "op_SubtractionAssignment" => "-=",
            "op_MultiplyAssignment" => "*=",
            "op_MultiplicationAssignment" => "*=",
            "op_DivisionAssignment" => "/=",
            "op_ModulusAssignment" => "%=",
            "op_BitwiseAndAssignment" => "&=",
            "op_BitwiseOrAssignment" => "|=",
            "op_ExclusiveOrAssignment" => "^=",
            "op_LeftShiftAssignment" => "<<=",
            "op_RightShiftAssignment" => ">>=",
            "op_UnsignedRightShiftAssignment" => ">>>=",
            "op_IncrementAssignment" => "++",
            "op_DecrementAssignment" => "--",
            _ => null,
        };
    }

    /// <summary>Gets the escaped name of an attribute type, without its suffix. The compiler adds the suffix to an identifier only when it is not escaped with <c>@</c>.</summary>
    public static string GetAttributeName(string typeName)
    {
        const string Suffix = "Attribute";
        if (typeName.EndsWith(Suffix, StringComparison.Ordinal))
        {
            var name = typeName[..^Suffix.Length];
            if (CSharpIdentifierHelper.IsValidIdentifier(name) && CSharpIdentifierHelper.EscapeTypeName(name) == name)
                return name;
        }

        return CSharpIdentifierHelper.GetValidTypeName(typeName);
    }

    /// <summary>Gets the element type and the length of a fixed-size buffer. The compiler generates the type of its field.</summary>
    public static bool TryGetFixedBuffer(PublicApiField field, [NotNullWhen(true)] out PublicApiTypeReference? elementType, out int length)
    {
        foreach (var attribute in field.Attributes)
        {
            if (string.Equals(attribute.AttributeType.FullName, FixedBufferAttributeFullName, StringComparison.Ordinal) &&
                attribute.ConstructorArguments is [{ Value: PublicApiTypeReference typeArgument }, { Value: int lengthArgument }])
            {
                elementType = typeArgument;
                length = lengthArgument;
                return true;
            }
        }

        elementType = null;
        length = 0;
        return false;
    }

    /// <summary>Gets the names written between brackets after <c>unmanaged</c>. It is empty when the platform selects the calling convention.</summary>
    public static ImmutableArray<string> GetCallingConventionNames(PublicApiFunctionPointerTypeReference type)
    {
        return type.CallingConvention switch
        {
            PublicApiCallingConvention.CDecl => ["Cdecl"],
            PublicApiCallingConvention.StdCall => ["Stdcall"],
            PublicApiCallingConvention.ThisCall => ["Thiscall"],
            PublicApiCallingConvention.FastCall => ["Fastcall"],
            PublicApiCallingConvention.Unmanaged => type.CallingConventionModifiers,
            _ => [],
        };
    }

    public static string GetAccessibilityText(PublicApiAccessibility accessibility)
    {
        return accessibility switch
        {
            PublicApiAccessibility.Public => "public",
            PublicApiAccessibility.Protected => "protected",
            PublicApiAccessibility.ProtectedInternal => "protected internal",
            PublicApiAccessibility.Internal => "internal",
            PublicApiAccessibility.PrivateProtected => "private protected",
            _ => "private",
        };
    }

    public static string? GetKeywordTypeName(PublicApiNamedTypeReference type)
    {
        if (type.ContainingType is not null || !type.TypeArguments.IsEmpty || type.Namespace is not "System")
            return null;

        return type.MetadataName switch
        {
            "Void" => "void",
            "Boolean" => "bool",
            "Char" => "char",
            "SByte" => "sbyte",
            "Byte" => "byte",
            "Int16" => "short",
            "UInt16" => "ushort",
            "Int32" => "int",
            "UInt32" => "uint",
            "Int64" => "long",
            "UInt64" => "ulong",
            "Single" => "float",
            "Double" => "double",
            "Decimal" => "decimal",
            "String" => "string",
            "Object" => "object",
            "IntPtr" => "nint",
            "UIntPtr" => "nuint",
            _ => null,
        };
    }

    // Returns the elements of a tuple, including the ones stored in the nested tuple of the last type argument of a tuple of more than 7 elements
    public static bool TryGetTupleElements(PublicApiNamedTypeReference type, [MaybeNullWhen(false)] out List<(PublicApiTypeReference Type, string? Name)> elements)
    {
        if (!type.IsTupleType)
        {
            elements = null;
            return false;
        }

        elements = [];
        var current = type;
        while (true)
        {
            if (!current.IsTupleType)
                return false;

            var arity = current.TypeArguments.Length;
            if (arity < 8)
            {
                for (var i = 0; i < arity; i++)
                {
                    elements.Add((current.TypeArguments[i], i < current.TupleElementNames.Length ? current.TupleElementNames[i] : null));
                }

                // A tuple has at least two elements
                return elements.Count >= 2;
            }

            for (var i = 0; i < 7; i++)
            {
                elements.Add((current.TypeArguments[i], i < current.TupleElementNames.Length ? current.TupleElementNames[i] : null));
            }

            if (current.TypeArguments[7] is not PublicApiNamedTypeReference rest)
                return false;

            current = rest;
        }
    }

    public static bool ContainsPointer(PublicApiTypeReference type)
    {
        return type switch
        {
            PublicApiPointerTypeReference or PublicApiFunctionPointerTypeReference => true,
            PublicApiArrayTypeReference array => ContainsPointer(array.ElementType),
            PublicApiNamedTypeReference named => named.GetAllTypeArguments().Any(ContainsPointer),
            _ => false,
        };
    }
}
