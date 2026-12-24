using System.Reflection;

namespace Meziantou.Framework.CodeDom.Tests;

public class VisitorTests
{
    [Fact]
    public void DefaultVisitor_AcceptAnyCodeObject()
    {
        foreach (var type in GetCodeObjectTypes())
        {
            // Should not throw
            VisitType(type);
        }
    }

    [Fact]
    public void Visitor_VisitsEachChildOnce()
    {
        foreach (var type in GetCodeObjectTypes())
        {
            var instance = Create(type);
            var children = new List<object>();
            Fill(instance, children);

            var visitor = new RecordingVisitor();
            visitor.Visit(instance);

            foreach (var child in children)
            {
                Assert.Equal(1, visitor.Visited.Count(visited => ReferenceEquals(visited, child)), $"{type.Name}: {child.GetType().Name}");
            }
        }
    }

    private static List<Type> GetCodeObjectTypes()
    {
        var types = typeof(CodeObject).Assembly.GetTypes()
            .Where(t => t.IsPublic && !t.IsAbstract && !t.ContainsGenericParameters && typeof(CodeObject).IsAssignableFrom(t) && t != typeof(CommentCollection) && t != typeof(XmlCommentCollection))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
        Assert.HasCountGreaterThan(60, types);
        return types;
    }

    private static CodeObject Create(Type type) => (CodeObject)Activator.CreateInstance(type)!;

    // Sets each property and adds an item to each collection
    private static void Fill(CodeObject instance, List<object> children)
    {
        AddItems(instance);
        foreach (var property in instance.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.Name is nameof(CodeObject.Parent) or nameof(ConstructorDeclaration.ParentType))
                continue;

            if (typeof(CodeObject).IsAssignableFrom(property.PropertyType) || property.PropertyType == typeof(TypeReference))
            {
                if (property.SetMethod is { IsPublic: true })
                {
                    var value = CreateValue(property.PropertyType);
                    property.SetValue(instance, value);
                    children.Add(value);
                    if (value is CodeObject codeObject)
                    {
                        AddItems(codeObject);
                    }
                }
                else
                {
                    AddItems((CodeObject)property.GetValue(instance)!);
                }
            }
            else if (property.PropertyType == typeof(IList<TypeReference>))
            {
                AddTypeReference((IList<TypeReference>)property.GetValue(instance)!);
            }
        }

        object CreateValue(Type type)
        {
            if (type == typeof(TypeReference))
            {
                var result = new TypeReference("A");
                AddTypeReference(result.Parameters);
                return result;
            }

            // An object without children
            if (type.IsAssignableFrom(typeof(SnippetExpression)))
                return new SnippetExpression();

            if (type.IsAssignableFrom(typeof(SnippetStatement)))
                return new SnippetStatement();

            if (type.IsAbstract)
            {
                type = typeof(CodeObject).Assembly.GetTypes().Where(t => !t.IsAbstract && type.IsAssignableFrom(t)).OrderBy(t => t.Name, StringComparer.Ordinal).First();
            }

            return Create(type);
        }

        void AddTypeReference(IList<TypeReference> list)
        {
            var item = new TypeReference("B");
            list.Add(item);
            children.Add(item);
        }

        void AddItems(CodeObject codeObject)
        {
            var itemType = codeObject.GetType().GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IList<>))
                .Select(i => i.GetGenericArguments()[0])
                .SingleOrDefault();
            if (itemType is null)
                return;

            var item = CreateValue(itemType);
            typeof(ICollection<>).MakeGenericType(itemType).GetMethod("Add")!.Invoke(codeObject, [item]);
            children.Add(item);
        }
    }

    [Fact]
    public void Visitor_VisitsTheTargetOfAMember()
    {
        var visitor = new RecordingVisitor();
        visitor.Visit(new VariableReferenceExpression("a").Member("B", "C").InvokeMethod(new VariableReferenceExpression("x")));
        Assert.Equal(["a", "x"], visitor.Visited.OfType<VariableReferenceExpression>().Select(variable => variable.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Visitor_CallsTheMethodsOfTheBaseKinds()
    {
        var unit = new CompilationUnit();
        var ns = unit.AddNamespace("N");
        var parameter = new TypeParameter("T")
        {
            Constraints =
            {
                new ClassTypeParameterConstraint(),
                new ValueTypeTypeParameterConstraint(),
                new UnmanagedTypeParameterConstraint(),
                new ConstructorParameterConstraint(),
                new BaseTypeParameterConstraint(typeof(Uri)),
            },
        };
        ns.AddType(new ClassDeclaration("A") { Parameters = { parameter } });

        var visitor = new RecordingVisitor();
        visitor.Visit(unit);
        Assert.Equal([ns], visitor.Namespaces);
        Assert.Equal(parameter.Constraints, visitor.Constraints);
    }

    private static void VisitType(Type type)
    {
        var instance = Create(type);
        var generator = new Visitor();
        generator.Visit(instance);
    }

    private sealed class RecordingVisitor : Visitor
    {
        public List<object> Visited { get; } = [];
        public List<NamespaceDeclaration> Namespaces { get; } = [];
        public List<TypeParameterConstraint> Constraints { get; } = [];

        public override void Visit(CodeObject? codeObject)
        {
            if (codeObject is not null)
            {
                Visited.Add(codeObject);
            }

            base.Visit(codeObject);
        }

        public override void VisitTypeReference(TypeReference typeReference)
        {
            Visited.Add(typeReference);
            base.VisitTypeReference(typeReference);
        }

        public override void VisitNamespace(NamespaceDeclaration namespaceDeclaration)
        {
            Namespaces.Add(namespaceDeclaration);
            base.VisitNamespace(namespaceDeclaration);
        }

        public override void VisitTypeParameterConstraint(TypeParameterConstraint typeParameterConstraint)
        {
            Constraints.Add(typeParameterConstraint);
            base.VisitTypeParameterConstraint(typeParameterConstraint);
        }
    }
}
