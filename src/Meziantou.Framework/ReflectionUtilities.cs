using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

#if PUBLIC_REFLECTION_UTILITIES
public
#else
internal
#endif
static class ReflectionUtilities
{
    public static bool IsNullableOfT(this Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return Nullable.GetUnderlyingType(type) != null;
    }

    public static bool IsFlagsEnum<T>()
    {
        return IsFlagsEnum(typeof(T));
    }

    public static bool IsFlagsEnum(this Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (!type.IsEnum)
            return false;

        return type.IsDefined(typeof(FlagsAttribute), inherit: true);
    }

    [RequiresUnreferencedCode("Use reflection to find static methods")]
    public static MethodInfo? GetImplicitConversion(object? value, Type targetType)
    {
        if (value is null)
            return null;

        ArgumentNullException.ThrowIfNull(targetType);

        // The operator can be declared by the source type, by the target type, or by a base class of the source type
        var valueType = value.GetType();
        var implicitOperator = FindImplicitOperator(valueType, valueType, targetType)
            ?? FindImplicitOperator(targetType, valueType, targetType);

        for (var baseType = valueType.BaseType; implicitOperator is null && baseType is not null; baseType = baseType.BaseType)
        {
            implicitOperator = FindImplicitOperator(baseType, valueType, targetType);
        }

        return implicitOperator;

        static MethodInfo? FindImplicitOperator(Type declaringType, Type sourceType, Type targetType)
        {
            foreach (var method in declaringType.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (IsImplicitOperator(method, sourceType, targetType))
                    return method;
            }

            return null;
        }

        static bool IsImplicitOperator(MethodInfo mi, Type sourceType, Type targetType)
        {
            if (!string.Equals(mi.Name, "op_Implicit", StringComparison.Ordinal))
                return false;

            if (!targetType.IsAssignableFrom(mi.ReturnType))
                return false;

            var p = mi.GetParameters();
            if (p.Length != 1)
                return false;

            if (!p[0].ParameterType.IsAssignableFrom(sourceType))
                return false;

            return true;
        }
    }

    /// <summary>Retrieves the source file path and the first sequence point for the specified method using portable PDB information if available.</summary>
    /// <remarks>This method requires that the target assembly has an accessible portable PDBs (embedded or next to the dll). If the method
    /// or its assembly does not meet this requirement, an exception is thrown. The returned sequence point typically
    /// corresponds to the first executable line of the method in the source file. For an async method or an iterator, it is the first line of its body,
    /// even though the compiler moves this body to a state machine.</remarks>
    /// <param name="methodInfo">The reflection metadata for the method whose source location is to be determined.</param>
    /// <returns>A tuple containing the source file path and the first sequence point for the method, or null if the assembly location is unavailable.</returns>
    [UnconditionalSuppressMessage("SingleFile", "IL3000:Avoid accessing Assembly file path when publishing as a single file", Justification = "An empty location, as returned for an assembly embedded in a single-file or NativeAOT application, is handled by returning null")]
    public static (string FilePath, SequencePoint SequencePoint)? GetMethodLocation(this MethodInfo methodInfo)
    {
        ArgumentNullException.ThrowIfNull(methodInfo);

        var location = methodInfo.DeclaringType?.Assembly.Location;
        if (string.IsNullOrEmpty(location))
            return null;

        using var fs = File.OpenRead(location);
        return GetMethodLocation(methodInfo, location, fs);
    }

    /// <summary>Retrieves the source file path and the first sequence point for the specified method using portable PDB information if available.</summary>
    /// <remarks>This method requires that the target assembly has an accessible portable PDBs (embedded or next to the dll). If the method
    /// or its assembly does not meet this requirement, an exception is thrown. The returned sequence point typically
    /// corresponds to the first executable line of the method in the source file. For an async method or an iterator, it is the first line of its body,
    /// even though the compiler moves this body to a state machine.</remarks>
    /// <param name="methodInfo">The reflection metadata for the method whose source location is to be determined.</param>
    /// <returns>A tuple containing the source file path and the first sequence point for the method, or null if the assembly location is unavailable.</returns>
    [UnconditionalSuppressMessage("SingleFile", "IL3000:Avoid accessing Assembly file path when publishing as a single file", Justification = "An empty location, as returned for an assembly embedded in a single-file or NativeAOT application, is handled by returning null")]
    public static async Task<(string FilePath, SequencePoint SequencePoint)?> GetMethodLocationAsync(this MethodInfo methodInfo)
    {
        ArgumentNullException.ThrowIfNull(methodInfo);

        var location = methodInfo.DeclaringType?.Assembly.Location;
        if (string.IsNullOrEmpty(location))
            return null;

        await using var fs = File.OpenRead(location);
        return GetMethodLocation(methodInfo, location, fs);
    }

    private static (string FilePath, SequencePoint SequencePoint)? GetMethodLocation(MethodInfo methodInfo, string location, FileStream fs)
    {
        using var reader = new PEReader(fs);

        // Get the embedded PDB reader if available
        var pdbReaderProvider = reader.ReadDebugDirectory()
            .Where(entry => entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
            .Select(entry => reader.ReadEmbeddedPortablePdbDebugDirectoryData(entry))
            .FirstOrDefault();
        try
        {
            if (pdbReaderProvider is null)
            {
                // Try to open the associated PDB file
                if (!reader.TryOpenAssociatedPortablePdb(location, File.OpenRead, out pdbReaderProvider, out _))
                {
                    pdbReaderProvider?.Dispose();
                    return null;
                }

                if (pdbReaderProvider is null)
                    return null;
            }

            var pdbReader = pdbReaderProvider.GetMetadataReader();
            var methodHandle = GetMethodWithCode(methodInfo, reader);
            var methodDebugInfo = pdbReader.GetMethodDebugInformation(methodHandle);
            if (!methodDebugInfo.SequencePointsBlob.IsNil)
            {
                foreach (var sequencePoint in methodDebugInfo.GetSequencePoints())
                {
                    // A hidden sequence point is not a location: its line is 0xFEEFEE. The compiler starts a method with one
                    // for the code it generates, such as the creation of a closure.
                    if (sequencePoint.IsHidden || sequencePoint.Document.IsNil)
                        continue;

                    var document = pdbReader.GetDocument(sequencePoint.Document);
                    var filePath = pdbReader.GetString(document.Name);
                    return (filePath, sequencePoint);
                }
            }

            return null;
        }
        finally
        {
            pdbReaderProvider?.Dispose();
        }
    }

    // The code of an async method or of an iterator is in the MoveNext method of the type generated by the compiler
    private static MethodDefinitionHandle GetMethodWithCode(MethodInfo methodInfo, PEReader reader)
    {
        if (methodInfo.GetCustomAttribute<StateMachineAttribute>(inherit: false) is { StateMachineType: { } stateMachineType })
        {
            var metadataReader = reader.GetMetadataReader();
            var stateMachine = metadataReader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(stateMachineType.MetadataToken));
            foreach (var handle in stateMachine.GetMethods())
            {
                if (metadataReader.StringComparer.Equals(metadataReader.GetMethodDefinition(handle).Name, "MoveNext"))
                    return handle;
            }
        }

        return MetadataTokens.MethodDefinitionHandle(methodInfo.MetadataToken);
    }
}
