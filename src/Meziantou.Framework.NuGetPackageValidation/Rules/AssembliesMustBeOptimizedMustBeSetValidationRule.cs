using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Meziantou.Framework.NuGetPackageValidation.Rules;

internal sealed class AssembliesMustBeOptimizedMustBeSetValidationRule : NuGetPackageValidationRule
{
    private const string DebuggableAttributeFullName = "System.Diagnostics.DebuggableAttribute";

    private const int DisableOptimizations = (int)DebuggableAttribute.DebuggingModes.DisableOptimizations;

    public override async Task ExecuteAsync(NuGetPackageValidationContext context)
    {
        foreach (var file in await context.Package.GetFilesAsync(context.CancellationToken).ConfigureAwait(false))
        {
            var extension = Path.GetExtension(file);
            if (string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = await ReadPackageFileAsync(context.Package, file, context.CancellationToken).ConfigureAwait(false);
                ValidateAssembly(context, stream, file);
            }
        }
    }

    private static void ValidateAssembly(NuGetPackageValidationContext context, Stream stream, string file)
    {
        try
        {
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
                return; // Maybe not a .NET assembly

            var metadata = peReader.GetMetadataReader();
            foreach (var attributeHandle in metadata.CustomAttributes)
            {
                if (DisablesOptimizations(metadata, attributeHandle))
                {
                    context.ReportError(ErrorCodes.AssemblyIsNotOptimized, "Assembly is not optimized", fileName: file,
                        helpText: "Build the package using the Release configuration: 'dotnet pack --configuration Release'. Alternatively you can add '<Optimize>true</Optimize>' in the csproj (https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-options/code-generation?WT.mc_id=DT-MVP-5003978#optimize)");
                }
            }
        }
        catch (Exception ex) when (IsInvalidImageException(ex))
        {
            // Maybe not a .NET assembly
        }
    }

    /// <summary>Indicates whether an attribute is a <see cref="DebuggableAttribute"/> that disables the optimizations of the JIT.</summary>
    private static bool DisablesOptimizations(MetadataReader reader, CustomAttributeHandle handle)
    {
        try
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!TryGetAttributeTypeFullName(reader, attribute.Constructor, out var fullName) || fullName != DebuggableAttributeFullName)
                return false;

            var value = reader.GetBlobReader(attribute.Value);
            if (value.ReadUInt16() != 1) // The prolog of the value of an attribute
                return false;

            switch (GetParameterCount(reader, attribute.Constructor))
            {
                // DebuggableAttribute(DebuggingModes modes)
                // The other flags do not tell whether the assembly is optimized, and their values depend on the compiler
                case 1:
                    return (value.ReadInt32() & DisableOptimizations) != 0;

                // DebuggableAttribute(bool isJITTrackingEnabled, bool isJITOptimizerDisabled)
                case 2:
                    _ = value.ReadBoolean();
                    return value.ReadBoolean();

                default:
                    return false;
            }
        }
        catch (Exception ex) when (IsInvalidImageException(ex))
        {
            // Skip this attribute instead of abandoning the remaining ones
            return false;
        }
    }

    private static int GetParameterCount(MetadataReader reader, EntityHandle constructor)
    {
        var signature = constructor.Kind is HandleKind.MemberReference
            ? reader.GetMemberReference((MemberReferenceHandle)constructor).Signature
            : reader.GetMethodDefinition((MethodDefinitionHandle)constructor).Signature;

        var signatureReader = reader.GetBlobReader(signature);
        _ = signatureReader.ReadSignatureHeader();
        return signatureReader.ReadCompressedInteger();
    }

    /// <summary>Resolves the full name of the type an attribute instantiates. The constructor is a <see cref="MemberReferenceHandle"/>
    /// when the attribute type comes from another assembly, and a <see cref="MethodDefinitionHandle"/> when it is declared in the
    /// assembly being inspected.</summary>
    private static bool TryGetAttributeTypeFullName(MetadataReader reader, EntityHandle constructor, [NotNullWhen(true)] out string? fullName)
    {
        var declaringType = constructor.Kind switch
        {
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
            HandleKind.MethodDefinition => (EntityHandle)reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
            _ => default,
        };

        switch (declaringType.Kind)
        {
            case HandleKind.TypeReference:
                var typeReference = reader.GetTypeReference((TypeReferenceHandle)declaringType);
                fullName = GetFullName(reader, typeReference.Namespace, typeReference.Name);
                return true;

            case HandleKind.TypeDefinition:
                var typeDefinition = reader.GetTypeDefinition((TypeDefinitionHandle)declaringType);
                fullName = GetFullName(reader, typeDefinition.Namespace, typeDefinition.Name);
                return true;

            default:
                // Generic attributes (TypeSpecification) and any handle kind added later
                fullName = null;
                return false;
        }

        static string GetFullName(MetadataReader reader, StringHandle namespaceHandle, StringHandle nameHandle)
        {
            var name = reader.GetString(nameHandle);
            if (namespaceHandle.IsNil)
                return name;

            return reader.GetString(namespaceHandle) + "." + name;
        }
    }
}
