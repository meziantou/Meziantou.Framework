namespace Meziantou.Framework.CodeDom;

/// <summary>A visitor that formats code with default formatting rules: it sorts the members of the types.</summary>
/// <remarks>
/// The members are sorted by kind (constants, other fields, events, constructors, properties, methods, operators), then by accessibility,
/// name and signature. The fields that are not constants keep their relative order: C# runs their initializers in this order, and it is
/// the layout of a struct. The properties of a record are sorted too, so its generated <see cref="object.ToString"/> method prints them in the new order.
/// </remarks>
public class DefaultFormatterVisitor : Visitor
{
    public static DefaultFormatterVisitor Instance { get; } = new DefaultFormatterVisitor();

    public override void VisitClassDeclaration(ClassDeclaration classDeclaration)
    {
        classDeclaration.Members.Sort(MemberComparer.Instance);
        base.VisitClassDeclaration(classDeclaration);
    }

    public override void VisitStructDeclaration(StructDeclaration structDeclaration)
    {
        structDeclaration.Members.Sort(MemberComparer.Instance);
        base.VisitStructDeclaration(structDeclaration);
    }

    public override void VisitRecordDeclaration(RecordDeclaration recordDeclaration)
    {
        recordDeclaration.Members.Sort(MemberComparer.Instance);
        base.VisitRecordDeclaration(recordDeclaration);
    }

    public override void VisitRecordStructDeclaration(RecordStructDeclaration recordDeclaration)
    {
        recordDeclaration.Members.Sort(MemberComparer.Instance);
        base.VisitRecordStructDeclaration(recordDeclaration);
    }

    public override void VisitInterfaceDeclaration(InterfaceDeclaration interfaceDeclaration)
    {
        interfaceDeclaration.Members.Sort(MemberComparer.Instance);
        base.VisitInterfaceDeclaration(interfaceDeclaration);
    }

    private sealed class MemberComparer : IComparer<MemberDeclaration?>
    {
        public static MemberComparer Instance { get; } = new MemberComparer();

        public int Compare(MemberDeclaration? x, MemberDeclaration? y)
        {
            if (ReferenceEquals(x, y))
                return 0;

            if (x is null)
                return -1;

            if (y is null)
                return 1;

            var kind = GetKindSortOrder(x);
            var result = kind.CompareTo(GetKindSortOrder(y));

            // The sort is stable, so the fields keep their relative order
            if (result != 0 || kind == FieldSortOrder)
                return result;

            result = GetVisibilitySortOrder(x).CompareTo(GetVisibilitySortOrder(y));
            if (result != 0)
                return result;

            result = StringComparer.Ordinal.Compare(x.Name, y.Name);
            if (result != 0)
                return result;

            return CompareSignature(x, y);
        }

        private const int FieldSortOrder = 1;

        private static int GetKindSortOrder(MemberDeclaration member)
        {
            return member switch
            {
                FieldDeclaration field when field.Modifiers.HasFlag(Modifiers.Const) => 0,
                FieldDeclaration => FieldSortOrder,
                EventFieldDeclaration => 2,
                ConstructorDeclaration => 3,
                PropertyDeclaration => 4,
                MethodDeclaration => 5,
                OperatorDeclaration => 6,
                _ => 7,
            };
        }

        private static int GetVisibilitySortOrder(MemberDeclaration member)
        {
            var modifiers = GetModifiers(member);
            if (modifiers.HasFlag(Modifiers.Public))
                return 0;

            if (modifiers.HasFlag(Modifiers.Internal))
                return 1;

            if (modifiers.HasFlag(Modifiers.Protected))
                return 2;

            if (modifiers.HasFlag(Modifiers.Private))
                return 3;

            return 4;
        }

        /// <summary>Compares two members of the same kind that have the same name, such as two overloads or two explicit implementations.</summary>
        private static int CompareSignature(MemberDeclaration x, MemberDeclaration y)
        {
            var result = CompareTypes(GetPrivateImplementationType(x), GetPrivateImplementationType(y));
            if (result != 0)
                return result;

            var argumentsX = GetArguments(x);
            var argumentsY = GetArguments(y);
            result = argumentsX.Count.CompareTo(argumentsY.Count);
            if (result != 0)
                return result;

            result = GetTypeParameterCount(x).CompareTo(GetTypeParameterCount(y));
            if (result != 0)
                return result;

            for (var i = 0; i < argumentsX.Count; i++)
            {
                result = CompareTypes(argumentsX[i].Type, argumentsY[i].Type);
                if (result != 0)
                    return result;

                result = argumentsX[i].Direction.CompareTo(argumentsY[i].Direction);
                if (result != 0)
                    return result;
            }

            // The conversion operators can differ only by their return type
            result = CompareTypes(GetReturnType(x), GetReturnType(y));
            if (result != 0)
                return result;

            // The static constructor and the constructor without arguments
            result = GetModifiers(x).CompareTo(GetModifiers(y));
            if (result != 0)
                return result;

            // The declaration and the implementation of a partial method
            return HasBody(x).CompareTo(HasBody(y));
        }

        private static int CompareTypes(TypeReference? x, TypeReference? y) => StringComparer.Ordinal.Compare(x?.ClrFullTypeName, y?.ClrFullTypeName);

        private static Modifiers GetModifiers(MemberDeclaration member) => member is IModifiers modifiers ? modifiers.Modifiers : Modifiers.None;

        private static int GetTypeParameterCount(MemberDeclaration member) => member is IParametrableType parametrableType ? parametrableType.Parameters.Count : 0;

        private static MethodArgumentCollection GetArguments(MemberDeclaration member)
        {
            return member switch
            {
                ConstructorDeclaration constructor => constructor.Arguments,
                MethodDeclaration method => method.Arguments,
                OperatorDeclaration op => op.Arguments,
                _ => [],
            };
        }

        private static TypeReference? GetPrivateImplementationType(MemberDeclaration member)
        {
            return member switch
            {
                EventFieldDeclaration ev => ev.PrivateImplementationType,
                PropertyDeclaration property => property.PrivateImplementationType,
                MethodDeclaration method => method.PrivateImplementationType,
                _ => null,
            };
        }

        private static TypeReference? GetReturnType(MemberDeclaration member)
        {
            return member switch
            {
                MethodDeclaration method => method.ReturnType,
                OperatorDeclaration op => op.ReturnType,
                _ => null,
            };
        }

        private static bool HasBody(MemberDeclaration member)
        {
            return member switch
            {
                MethodDeclaration method => method.Statements is not null,
                PropertyDeclaration property => property.Getter?.Statements is not null || property.Setter?.Statements is not null,
                _ => false,
            };
        }
    }
}
