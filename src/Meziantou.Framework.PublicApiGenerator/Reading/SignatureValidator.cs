using System.Reflection.Metadata;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>
/// Checks the size of a signature before it is decoded. The decoder is recursive and allocates the number of items written in the signature,
/// so the signature of an invalid assembly could overflow the stack, or exhaust the memory.
/// </summary>
internal sealed class SignatureValidator(MetadataReader reader)
{
    private const int MaxDepth = 256;
    private const int MaxTypeCount = 100_000;
    private const int MaxArrayRank = 32;

    private readonly HashSet<BlobHandle> _validSignatures = [];
    private readonly HashSet<BlobHandle> _validTypeSpecifications = [];
    private int _typeCount;

    /// <summary>Checks the signature of a field, a property or a method.</summary>
    /// <exception cref="BadImageFormatException">The signature is not valid.</exception>
    public void ValidateMember(BlobHandle signature)
    {
        if (_validSignatures.Contains(signature))
            return;

        _typeCount = 0;
        var blobReader = reader.GetBlobReader(signature);
        VisitMember(ref blobReader, depth: 0);
        _validSignatures.Add(signature);
    }

    /// <exception cref="BadImageFormatException">The signature is not valid.</exception>
    public void ValidateTypeSpecification(TypeSpecificationHandle handle)
    {
        var signature = reader.GetTypeSpecification(handle).Signature;
        if (_validTypeSpecifications.Contains(signature))
            return;

        _typeCount = 0;
        VisitTypeSpecification(handle, depth: 0);
        _validTypeSpecifications.Add(signature);
    }

    private void VisitMember(ref BlobReader blobReader, int depth)
    {
        var header = blobReader.ReadSignatureHeader();
        if (header.Kind is SignatureKind.Field)
        {
            VisitType(ref blobReader, depth);
            return;
        }

        if (header.Kind is not (SignatureKind.Method or SignatureKind.Property))
            throw CreateException();

        if (header.IsGeneric)
        {
            blobReader.ReadCompressedInteger();
        }

        var parameterCount = ReadCount(ref blobReader);
        VisitType(ref blobReader, depth);
        for (var i = 0; i < parameterCount; i++)
        {
            // The sentinel that separates the parameters of a varargs call
            if (blobReader.RemainingBytes > 0 && PeekByte(blobReader) == (byte)SignatureTypeCode.Sentinel)
            {
                blobReader.ReadByte();
            }

            VisitType(ref blobReader, depth);
        }
    }

    private void VisitTypeSpecification(TypeSpecificationHandle handle, int depth)
    {
        var blobReader = reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature);
        VisitType(ref blobReader, depth);
    }

    private void VisitType(ref BlobReader blobReader, int depth)
    {
        if (depth > MaxDepth || ++_typeCount > MaxTypeCount)
            throw CreateException();

        var typeCode = blobReader.ReadCompressedInteger();
        switch (typeCode)
        {
            case (int)SignatureTypeCode.Void:
            case (int)SignatureTypeCode.Boolean:
            case (int)SignatureTypeCode.Char:
            case (int)SignatureTypeCode.SByte:
            case (int)SignatureTypeCode.Byte:
            case (int)SignatureTypeCode.Int16:
            case (int)SignatureTypeCode.UInt16:
            case (int)SignatureTypeCode.Int32:
            case (int)SignatureTypeCode.UInt32:
            case (int)SignatureTypeCode.Int64:
            case (int)SignatureTypeCode.UInt64:
            case (int)SignatureTypeCode.Single:
            case (int)SignatureTypeCode.Double:
            case (int)SignatureTypeCode.String:
            case (int)SignatureTypeCode.TypedReference:
            case (int)SignatureTypeCode.IntPtr:
            case (int)SignatureTypeCode.UIntPtr:
            case (int)SignatureTypeCode.Object:
                break;

            case (int)SignatureTypeCode.Pointer:
            case (int)SignatureTypeCode.ByReference:
            case (int)SignatureTypeCode.SZArray:
            case (int)SignatureTypeCode.Pinned:
                VisitType(ref blobReader, depth + 1);
                break;

            case (int)SignatureTypeCode.RequiredModifier:
            case (int)SignatureTypeCode.OptionalModifier:
                VisitTypeHandle(ref blobReader, depth);
                VisitType(ref blobReader, depth + 1);
                break;

            case (int)SignatureTypeKind.Class:
            case (int)SignatureTypeKind.ValueType:
                VisitTypeHandle(ref blobReader, depth);
                break;

            case (int)SignatureTypeCode.GenericTypeParameter:
            case (int)SignatureTypeCode.GenericMethodParameter:
                blobReader.ReadCompressedInteger();
                break;

            case (int)SignatureTypeCode.Array:
                {
                    VisitType(ref blobReader, depth + 1);
                    if (blobReader.ReadCompressedInteger() is 0 or > MaxArrayRank)
                        throw CreateException();

                    var sizeCount = ReadCount(ref blobReader);
                    for (var i = 0; i < sizeCount; i++)
                    {
                        blobReader.ReadCompressedInteger();
                    }

                    var lowerBoundCount = ReadCount(ref blobReader);
                    for (var i = 0; i < lowerBoundCount; i++)
                    {
                        blobReader.ReadCompressedSignedInteger();
                    }

                    break;
                }

            case (int)SignatureTypeCode.GenericTypeInstance:
                {
                    if (blobReader.ReadCompressedInteger() is not ((int)SignatureTypeKind.Class or (int)SignatureTypeKind.ValueType))
                        throw CreateException();

                    VisitTypeHandle(ref blobReader, depth);
                    var typeArgumentCount = ReadCount(ref blobReader);
                    if (typeArgumentCount == 0)
                        throw CreateException();

                    for (var i = 0; i < typeArgumentCount; i++)
                    {
                        VisitType(ref blobReader, depth + 1);
                    }

                    break;
                }

            case (int)SignatureTypeCode.FunctionPointer:
                VisitMember(ref blobReader, depth + 1);
                break;

            default:
                throw CreateException();
        }
    }

    private void VisitTypeHandle(ref BlobReader blobReader, int depth)
    {
        var handle = blobReader.ReadTypeHandle();
        if (handle.IsNil)
            throw CreateException();

        // A type specification can refer to itself
        if (handle.Kind == HandleKind.TypeSpecification)
        {
            VisitTypeSpecification((TypeSpecificationHandle)handle, depth + 1);
        }
    }

    // Each item needs at least one byte
    private static int ReadCount(ref BlobReader blobReader)
    {
        var count = blobReader.ReadCompressedInteger();
        if (count > blobReader.RemainingBytes)
            throw CreateException();

        return count;
    }

    // The reader is copied, so the position of the reader of the caller does not change
    private static byte PeekByte(BlobReader blobReader) => blobReader.ReadByte();

    private static BadImageFormatException CreateException() => new("The metadata contains an invalid signature.");
}
