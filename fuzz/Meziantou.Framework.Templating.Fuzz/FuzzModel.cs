#pragma warning disable IDE1006 // Naming Styles: the types named like keywords must be escaped in the generated code
namespace Meziantou.Framework.Templating.Fuzz;

/// <summary>Types whose names are hard to write in C#: nested in generic types, with and without generic arguments of their own, and keywords.</summary>
public static class FuzzModel<T>
{
    public sealed class Nested;

    public sealed class @class;

    public static class Inner<T1, T2>
    {
        public sealed class Leaf;

        public sealed class @event<T3>;
    }
}
