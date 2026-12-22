namespace Meziantou.Framework.PublicApiGenerator;

// A parameter of the constructor of a base type, which can be declared in another assembly
internal readonly record struct PublicApiConstructorParameter(PublicApiRefKind RefKind, PublicApiTypeReference Type)
{
    // A value passed to a ref or an out parameter must be a variable, so "default(T)" cannot be used
    public bool RequiresVariable => RefKind is PublicApiRefKind.Ref or PublicApiRefKind.Out;
}
