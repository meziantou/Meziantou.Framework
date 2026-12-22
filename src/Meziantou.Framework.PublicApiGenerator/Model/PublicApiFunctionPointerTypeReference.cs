using System.Collections.Immutable;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>A reference to a function pointer type (e.g. <c>delegate*&lt;int, void&gt;</c>).</summary>
public sealed class PublicApiFunctionPointerTypeReference : PublicApiTypeReference
{
    internal PublicApiFunctionPointerTypeReference(
        PublicApiCallingConvention callingConvention,
        PublicApiTypeReference returnType,
        PublicApiRefKind returnRefKind,
        ImmutableArray<PublicApiFunctionPointerParameter> parameters,
        ImmutableArray<string> callingConventionModifiers)
        : base(PublicApiNullableAnnotation.NotAnnotated)
    {
        CallingConvention = callingConvention;
        ReturnType = returnType;
        ReturnRefKind = returnRefKind;
        Parameters = parameters;
        CallingConventionModifiers = callingConventionModifiers;
    }

    public override PublicApiTypeReferenceKind Kind => PublicApiTypeReferenceKind.FunctionPointerType;

    /// <summary>
    /// Gets the calling convention encoded in the signature. It is <see cref="PublicApiCallingConvention.Unmanaged"/> when the calling conventions are encoded as custom modifiers
    /// (see <see cref="CallingConventionModifiers"/>), or when the platform selects it.
    /// </summary>
    public PublicApiCallingConvention CallingConvention { get; }

    /// <summary>
    /// Gets the names of the calling conventions encoded as custom modifiers, as written in C# (e.g. <c>Stdcall</c> and <c>SuppressGCTransition</c> for
    /// <c>delegate* unmanaged[Stdcall, SuppressGCTransition]&lt;void&gt;</c>).
    /// </summary>
    public ImmutableArray<string> CallingConventionModifiers { get; }

    public PublicApiTypeReference ReturnType { get; }

    public PublicApiRefKind ReturnRefKind { get; }

    public ImmutableArray<PublicApiFunctionPointerParameter> Parameters { get; }
}
