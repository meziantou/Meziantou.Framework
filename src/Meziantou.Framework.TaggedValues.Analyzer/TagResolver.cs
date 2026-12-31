using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.TaggedValues.Analyzer;

/// <summary>
/// Computes the tags of symbols and expressions for one compilation.
/// </summary>
internal sealed class TagResolver
{
    private const int MaxDepth = 100;

    /// <summary>
    /// Set when a computation reached <see cref="MaxDepth"/>, so its result depends on the depth it started from.
    /// The computations of a resolver are synchronous, so the flag of the current thread describes the current computation.
    /// </summary>
    [ThreadStatic]
    private static bool s_truncated;

    private readonly Compilation _compilation;
    private readonly AnalyzerConfigOptionsProvider _optionsProvider;
    private readonly ConcurrentDictionary<ISymbol, TagInfo> _declaredTags = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<ISymbol, TagInfo> _localTags = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<ISymbol, TagInfo> _localCommentTags = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<SyntaxTree, int[]> _valueTagKeywordPositions = new();
    private readonly ConditionalWeakTable<IOperation, OperationTagCache> _operationTags = new();
    private readonly ConcurrentDictionary<SyntaxTree, bool> _conventionsEnabled = new();
    private readonly ConcurrentDictionary<SyntaxTree, bool> _strictModeEnabled = new();
    private readonly Lazy<ExternalTags> _externalTags;
    private readonly Func<ISymbol, TagInfo> _computeDeclaredTags;

    public TagResolver(Compilation compilation, AnalyzerConfigOptionsProvider optionsProvider)
    {
        _compilation = compilation;
        _optionsProvider = optionsProvider;
        _externalTags = new(LoadExternalTags);
        _computeDeclaredTags = ComputeDeclaredTags;
        KnownTypes = new KnownTypes(compilation);
    }

    public KnownTypes KnownTypes { get; }

    public static bool IsValueTagAttribute(INamedTypeSymbol? type)
    {
        return type is { Name: "ValueTagAttribute", ContainingType: null, ContainingNamespace: { Name: "TaggedValues", ContainingNamespace: { Name: "Framework", ContainingNamespace: { Name: "Meziantou", ContainingNamespace.IsGlobalNamespace: true } } } };
    }

    public static bool HasValueTagAttributeType(Compilation compilation)
    {
        return !compilation.GetTypesByMetadataName("Meziantou.Framework.TaggedValues.ValueTagAttribute").IsEmpty;
    }

    public bool AreConventionsEnabled(SyntaxTree tree)
    {
        return IsOptionEnabled(_conventionsEnabled, tree, ValueTagDiagnostics.InferTagsFromNamesOption);
    }

    public bool IsStrictModeEnabled(SyntaxTree tree)
    {
        return IsOptionEnabled(_strictModeEnabled, tree, ValueTagDiagnostics.StrictOption);
    }

    private bool IsOptionEnabled(ConcurrentDictionary<SyntaxTree, bool> cache, SyntaxTree tree, string optionName)
    {
        if (cache.TryGetValue(tree, out var enabled))
            return enabled;

        enabled = _optionsProvider.GetOptions(tree).TryGetValue(optionName, out var value) && bool.TryParse(value, out var parsed) && parsed;
        cache.TryAdd(tree, enabled);
        return enabled;
    }

    /// <summary>
    /// Reads a <c>[ValueTag]</c> attribute applied to a member. Returns <see cref="TagInfo.None"/> for the assembly form.
    /// </summary>
    public static TagInfo ReadMemberAttribute(AttributeData attribute)
    {
        if (!IsValueTagAttribute(attribute.AttributeClass) || attribute.ConstructorArguments.Length is not 1)
            return TagInfo.None;

        return ReadAttribute(attribute, attribute.ConstructorArguments[0]);
    }

    public static TagInfo GetExplicitTags(ImmutableArray<AttributeData> attributes)
    {
        var result = TagInfo.None;
        foreach (var attribute in attributes)
        {
            result = TagInfo.Union(result, ReadMemberAttribute(attribute));
        }

        return result;
    }

    /// <summary>
    /// Returns the tags written on the symbol itself: the attributes of a field, a property or a parameter, or the return value attributes of a method.
    /// </summary>
    public static TagInfo GetOwnExplicitTags(ISymbol symbol)
    {
        return symbol switch
        {
            IMethodSymbol method => GetExplicitTags(method.GetReturnTypeAttributes()),
            IFieldSymbol or IPropertySymbol or IParameterSymbol => GetExplicitTags(symbol.GetAttributes()),
            _ => TagInfo.None,
        };
    }

    /// <summary>
    /// Returns the tags of a field, a property, a parameter, or the return value of a method, ignoring where it is accessed from.
    /// </summary>
    public TagInfo GetDeclaredTags(ISymbol symbol)
    {
        // The factory is created once: a lambda that calls instance methods would allocate a delegate on every call
        return _declaredTags.GetOrAdd(symbol.OriginalDefinition, _computeDeclaredTags);
    }

    private TagInfo ComputeDeclaredTags(ISymbol symbol)
    {
        // The implicit 'value' parameter of a setter has the tags of its property
        if (symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.PropertySet, AssociatedSymbol: IPropertySymbol property } setter } parameter &&
            parameter.Ordinal == setter.Parameters.Length - 1)
        {
            return GetDeclaredTags(property);
        }

        // So does the backing field of a property, which the property reads and writes with the 'field' keyword
        if (GetTaggedSymbol(symbol) is IPropertySymbol backedProperty && !ReferenceEquals(backedProperty, symbol))
            return GetDeclaredTags(backedProperty);

        var tags = GetExplicitAndInheritedTags(symbol);
        if (!tags.IsEmpty)
            return tags;

        if (symbol is IPropertySymbol recordProperty)
        {
            tags = GetRecordPrimaryConstructorParameterTags(recordProperty);
            if (!tags.IsEmpty)
                return tags;
        }

        return GetConventionTagsWithOverriddenMembers(symbol);
    }

    /// <summary>
    /// Returns the declaration that carries the tags of a symbol: the property of a backing field, which the <c>field</c> keyword references, or the symbol itself.
    /// </summary>
    public static ISymbol GetTaggedSymbol(ISymbol symbol)
    {
        return symbol is IFieldSymbol { IsImplicitlyDeclared: true, AssociatedSymbol: IPropertySymbol property } ? property : symbol;
    }

    /// <summary>
    /// Returns the receiver parameter of the extension block that declares <paramref name="member"/>, e.g. <c>orderId</c> for the members of
    /// <c>extension(Guid orderId) { }</c>, or <see langword="null"/> when the member is not declared in an extension block.
    /// </summary>
    public static IParameterSymbol? GetExtensionParameter(ISymbol member)
    {
        return member.OriginalDefinition.ContainingType?.ExtensionParameter;
    }

    /// <summary>
    /// Returns the conventional tag of a symbol, and for an <c>Id</c>, the conventional tags of the members it overrides or implements:
    /// <c>Id</c> overriding <c>Entity.Id</c> is an <c>OrderId</c> and an <c>EntityId</c>, as an inherited <c>Id</c> is.
    /// </summary>
    private TagInfo GetConventionTagsWithOverriddenMembers(ISymbol symbol)
    {
        var tags = GetConventionTags(symbol);
        if (tags.IsEmpty || !IsConventionIdName(symbol))
            return tags;

        foreach (var baseSymbol in GetOverriddenOrImplementedSymbols(symbol))
        {
            tags = TagInfo.Union(tags, GetConventionTagsWithOverriddenMembers(baseSymbol.OriginalDefinition));
        }

        return tags;
    }

    /// <summary>
    /// Returns whether the symbol is declared in the source of the compilation being analyzed, as opposed to a referenced assembly or project.
    /// </summary>
    public bool IsDeclaredInCompilation(ISymbol symbol)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (_compilation.ContainsSyntaxTree(reference.SyntaxTree))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the first location of the symbol in the source of the compilation being analyzed. A diagnostic cannot reference
    /// the source of a referenced project, which the IDE exposes as a compilation reference.
    /// </summary>
    public Location? GetLocationInCompilation(ISymbol symbol)
    {
        foreach (var location in symbol.Locations)
        {
            if (location.IsInSource && location.SourceTree is not null && _compilation.ContainsSyntaxTree(location.SourceTree))
                return location;
        }

        return null;
    }

    /// <summary>
    /// Returns the tags of a field or a property accessed through a receiver of type <paramref name="receiverType"/>,
    /// or the declared tags of any other symbol.
    /// </summary>
    public TagInfo GetMemberTags(ISymbol member, ITypeSymbol? receiverType)
    {
        if (member is not (IFieldSymbol or IPropertySymbol))
            return GetDeclaredOrReceiverInterfaceTags(member, receiverType);

        var external = GetExternalTags(member, receiverType);
        if (!external.IsEmpty)
            return external;

        var declared = GetDeclaredOrReceiverInterfaceTags(member, receiverType);
        if (declared.IsEmpty || declared.IsExplicit || !IsConventionIdName(member))
            return declared;

        // An inherited 'Id' is also an id of every type between the receiver and the declaring type, or the type that an extension block extends
        var result = declared;
        var declaringType = (GetExtensionParameter(member)?.Type ?? member.ContainingType)?.OriginalDefinition;
        for (var type = receiverType as INamedTypeSymbol; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, declaringType))
                break;

            // The base types that do not implement the extended interface do not have the member
            if (declaringType is { TypeKind: TypeKind.Interface } && !type.AllInterfaces.Any(@interface => SymbolEqualityComparer.Default.Equals(@interface.OriginalDefinition, declaringType)))
                break;

            if (IsConventionType(type))
            {
                result = TagInfo.Union(result, TagInfo.Create([GetConventionTypeName(type) + "Id"], isExplicit: false));
            }
        }

        return result;
    }

    /// <summary>
    /// Returns the type of the receiver of a member. The receiver of a member of an extension block is converted to the type that the block extends,
    /// while the receiver of an inherited member keeps its type.
    /// </summary>
    private static ITypeSymbol? GetReceiverType(ISymbol member, IOperation? receiver)
    {
        return GetExtensionParameter(member) is null ? receiver?.Type : receiver?.UnwrapImplicitConversions().Type;
    }

    /// <summary>
    /// Returns the declared tags of a member, or when it has none, the tags of the interface members it implements for the receiver,
    /// e.g. <c>ILoader.Load</c> for <c>Base.Load</c> called on <c>class Derived : Base, ILoader</c>.
    /// </summary>
    private TagInfo GetDeclaredOrReceiverInterfaceTags(ISymbol member, ITypeSymbol? receiverType)
    {
        var tags = GetDeclaredTags(member);
        if (!tags.IsEmpty)
            return tags;

        foreach (var interfaceMember in GetInterfaceMembersImplementedThroughReceiver(member, receiverType))
        {
            tags = TagInfo.Union(tags, GetDeclaredTags(interfaceMember));
        }

        return tags;
    }

    /// <summary>
    /// Returns the declared tags of a parameter, or when it has none, the tags of the parameter of the interface members its method implements for the receiver.
    /// </summary>
    private TagInfo GetDeclaredOrReceiverInterfaceTags(IParameterSymbol parameter, ITypeSymbol? receiverType)
    {
        var tags = GetDeclaredTags(parameter);
        if (!tags.IsEmpty || parameter.ContainingSymbol is not { } containingMember)
            return tags;

        foreach (var interfaceMember in GetInterfaceMembersImplementedThroughReceiver(containingMember, receiverType))
        {
            var interfaceParameters = interfaceMember switch
            {
                IMethodSymbol method => method.Parameters,
                IPropertySymbol property => property.Parameters,
                _ => [],
            };

            if (parameter.Ordinal < interfaceParameters.Length)
            {
                tags = TagInfo.Union(tags, GetDeclaredTags(interfaceParameters[parameter.Ordinal]));
            }
        }

        return tags;
    }

    /// <summary>
    /// Returns whether the naming convention reads the symbol as an <c>Id</c>, such as <c>Id</c>, <c>_id</c>, or <c>id</c>.
    /// </summary>
    public static bool IsConventionIdName(ISymbol symbol)
    {
        return string.Equals(GetConventionName(symbol), "Id", StringComparison.OrdinalIgnoreCase);
    }

    public static string? GetConventionName(ISymbol symbol)
    {
        switch (symbol)
        {
            case IFieldSymbol field:
                // s_orderId, t_orderId, m_orderId, and _orderId all read as orderId
                var name = field.Name.Length > 2 && field.Name[0] is 's' or 't' or 'm' && field.Name[1] is '_' ? field.Name.Substring(2) : field.Name;
                name = name.TrimStart('_');
                return name.Length is 0 ? null : name;

            // The name of an explicit implementation contains the name of the interface, e.g. IEntity.Id
            case IPropertySymbol { IsIndexer: false } property:
                return property.ExplicitInterfaceImplementations is [var implementedProperty, ..] ? implementedProperty.Name : property.Name;

            case IParameterSymbol parameter:
                return parameter.Name.Length is 0 ? null : parameter.Name;

            default:
                return null;
        }
    }

    /// <summary>
    /// Returns the tag the naming convention infers for the symbol, when conventions are enabled where it is declared.
    /// </summary>
    public TagInfo GetConventionTags(ISymbol symbol)
    {
        if (symbol.IsImplicitlyDeclared && !IsRecordPrimaryConstructorProperty(symbol))
            return TagInfo.None;

        // The options of a referenced project are not known, so only the declarations of the compilation follow the convention,
        // whether the project is referenced as an assembly or as a compilation. DeclaringSyntaxReferences creates an array on each call.
        if (symbol.DeclaringSyntaxReferences is not [var reference, ..] || !_compilation.ContainsSyntaxTree(reference.SyntaxTree) || !AreConventionsEnabled(reference.SyntaxTree))
            return TagInfo.None;

        var (type, containingType) = symbol switch
        {
            IFieldSymbol field => (field.Type, field.ContainingType),
            IPropertySymbol property => (property.Type, property.ContainingType),
            IParameterSymbol parameter => (parameter.Type, parameter.ContainingType),
            _ => default,
        };

        if (type is null || containingType is null || containingType.IsAnonymousType || KnownTypes.IsCollectionType(type))
            return TagInfo.None;

        // The name of an enum member or of a constant says what the constant names: Column.OrderId is a column, not the id of an order
        if (symbol is IFieldSymbol { IsConst: true })
            return TagInfo.None;

        var name = GetConventionName(symbol);
        if (name is null)
            return TagInfo.None;

        if (string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase))
        {
            // Foo(Bar id) is a BarId, while Id on Sample is a SampleId
            if (symbol is IParameterSymbol)
                return GetIdParameterConventionTags(type);

            // An extension block has no name: Id in extension(Order order) { } is an OrderId
            if (GetExtensionParameter(symbol) is { } extensionParameter)
                return GetIdParameterConventionTags(extensionParameter.Type);

            return TagInfo.Create([GetConventionTypeName(containingType) + "Id"], isExplicit: false);
        }

        if (name.Length > 2 && name.EndsWith("Id", StringComparison.Ordinal))
            return TagInfo.Create([name], isExplicit: false);

        return TagInfo.None;
    }

    private TagInfo GetIdParameterConventionTags(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType)
        {
            type = nullableType.TypeArguments[0];
        }

        // A primitive such as Guid id, or another type of the framework such as Int128 id or DateTimeOffset id, does not say what it identifies
        if (type is not INamedTypeSymbol { SpecialType: SpecialType.None, TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface, IsAnonymousType: false } namedType || KnownTypes.IsGuid(namedType) || IsInSystemNamespace(namedType))
            return TagInfo.None;

        // UserId id is a UserId, not a UserIdId
        var name = GetConventionTypeName(namedType);
        var tag = name.Length > 2 && name.EndsWith("Id", StringComparison.Ordinal) ? name : name + "Id";
        return TagInfo.Create([tag], isExplicit: false);
    }

    /// <summary>
    /// Returns the name of a type as the naming convention reads it: the name of an interface does not keep its <c>I</c> prefix, so <c>Id</c> on
    /// <c>IEntity</c> is an <c>EntityId</c>.
    /// </summary>
    private static string GetConventionTypeName(INamedTypeSymbol type)
    {
        var name = type.Name;
        if (type.TypeKind is TypeKind.Interface && name.Length > 1 && name[0] is 'I' && char.IsUpper(name[1]))
            return name.Substring(1);

        return name;
    }

    public static bool IsInSystemNamespace(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace;
        while (ns is { ContainingNamespace.IsGlobalNamespace: false })
        {
            ns = ns.ContainingNamespace;
        }

        return ns is { IsGlobalNamespace: false, Name: "System" };
    }

    private bool IsConventionType(INamedTypeSymbol type)
    {
        return type.DeclaringSyntaxReferences is [var reference, ..] && _compilation.ContainsSyntaxTree(reference.SyntaxTree) && AreConventionsEnabled(reference.SyntaxTree);
    }

    /// <summary>
    /// Returns whether the symbol is a property generated from a parameter of the primary constructor of a record, e.g. <c>Id</c> in <c>record Order(Guid Id)</c>.
    /// </summary>
    public static bool IsRecordPrimaryConstructorProperty(ISymbol symbol)
    {
        return symbol is IPropertySymbol { ContainingType.IsRecord: true } property &&
            property.DeclaringSyntaxReferences is [var reference, ..] &&
            reference.GetSyntax() is ParameterSyntax;
    }

    /// <summary>
    /// Returns the value of an argument of an attribute, or <see langword="null"/> for an array, whose <see cref="TypedConstant.Value"/> throws.
    /// When the attribute does not compile, the arguments can be in the order of the source instead of the order of the parameters, so any
    /// of them can be an array.
    /// </summary>
    private static object? GetScalarValue(TypedConstant argument)
    {
        return argument.Kind is TypedConstantKind.Array ? null : argument.Value;
    }

    private static TagInfo ReadAttribute(AttributeData attribute, TypedConstant tagsArgument)
    {
        var tags = new List<string>();
        if (tagsArgument.Kind is TypedConstantKind.Array && !tagsArgument.IsNull)
        {
            foreach (var value in tagsArgument.Values)
            {
                if (GetScalarValue(value) is string tag)
                {
                    tags.Add(tag);
                }
            }
        }

        string? key = null;
        string? tagValue = null;
        foreach (var namedArgument in attribute.NamedArguments)
        {
            switch (namedArgument.Key)
            {
                case "Key":
                    key = GetScalarValue(namedArgument.Value) as string;
                    break;
                case "Value":
                    tagValue = GetScalarValue(namedArgument.Value) as string;
                    break;
            }
        }

        return TagInfo.Create(tags, key is null ? [] : [key], tagValue is null ? [] : [tagValue], isExplicit: true);
    }

    public static TagInfo GetExplicitAndInheritedTags(ISymbol symbol)
    {
        var tags = GetOwnExplicitTags(symbol);
        if (!tags.IsEmpty)
            return tags;

        foreach (var baseSymbol in GetOverriddenOrImplementedSymbols(symbol))
        {
            tags = TagInfo.Union(tags, GetExplicitAndInheritedTags(baseSymbol));
        }

        return tags;
    }

    /// <summary>
    /// Returns the members a field, property, method or parameter overrides or implements.
    /// </summary>
    public static ISymbol[] GetOverriddenOrImplementedSymbols(ISymbol symbol)
    {
        switch (symbol)
        {
            case IPropertySymbol property:
                return GetOverriddenAndImplementedMembers(property, property.OverriddenProperty, property.ExplicitInterfaceImplementations);

            case IMethodSymbol method:
                return GetOverriddenAndImplementedMembers(method, method.OverriddenMethod, method.ExplicitInterfaceImplementations);

            case IParameterSymbol { ContainingSymbol: IMethodSymbol containingMethod } parameter:
                return GetBaseParameters<IMethodSymbol>(GetOverriddenOrImplementedSymbols(containingMethod), parameter.Ordinal);

            // The parameter of an indexer
            case IParameterSymbol { ContainingSymbol: IPropertySymbol containingProperty } parameter:
                return GetBaseParameters<IPropertySymbol>(GetOverriddenOrImplementedSymbols(containingProperty), parameter.Ordinal);

            default:
                return [];
        }
    }

    /// <summary>
    /// Returns the parameter at <paramref name="ordinal"/> of each base member of type <typeparamref name="TMember"/> that has one.
    /// </summary>
    private static ISymbol[] GetBaseParameters<TMember>(ISymbol[] baseMembers, int ordinal)
        where TMember : ISymbol
    {
        if (baseMembers.Length is 0)
            return [];

        List<ISymbol>? result = null;
        foreach (var baseMember in baseMembers)
        {
            if (baseMember is not TMember)
                continue;

            var parameters = baseMember switch
            {
                IMethodSymbol method => method.Parameters,
                IPropertySymbol property => property.Parameters,
                _ => [],
            };

            if (ordinal < parameters.Length)
            {
                result ??= [];
                result.Add(parameters[ordinal]);
            }
        }

        return result?.ToArray() ?? [];
    }

    /// <summary>
    /// Returns the member <paramref name="symbol"/> overrides, and the interface members it implements, including static abstract members
    /// and the interface members of the base types that an override implements.
    /// </summary>
    private static ISymbol[] GetOverriddenAndImplementedMembers<TSymbol>(TSymbol symbol, TSymbol? overriddenMember, ImmutableArray<TSymbol> explicitImplementations)
        where TSymbol : class, ISymbol
    {
        if (!explicitImplementations.IsEmpty)
            return explicitImplementations.Cast<ISymbol>().ToArray();

        List<ISymbol>? result = null;
        if (overriddenMember is not null)
        {
            result = [overriddenMember];
        }

        var containingType = symbol.ContainingType;
        if (containingType is not null)
        {
            foreach (var @interface in containingType.AllInterfaces)
            {
                foreach (var member in @interface.GetMembers(symbol.Name))
                {
                    if (member is TSymbol && member.IsStatic == symbol.IsStatic && SymbolEqualityComparer.Default.Equals(containingType.FindImplementationForInterfaceMember(member), symbol))
                    {
                        result ??= [];
                        result.Add(member);
                    }
                }
            }
        }

        return result?.ToArray() ?? [];
    }

    /// <summary>
    /// Returns the members of the interfaces of <paramref name="receiverType"/> that <paramref name="member"/> implements although its declaring type
    /// does not implement them, e.g. <c>Base.Load</c> for <c>ILoader.Load</c> in <c>class Derived : Base, ILoader</c>.
    /// </summary>
    public static IEnumerable<ISymbol> GetInterfaceMembersImplementedThroughReceiver(ISymbol member, ITypeSymbol? receiverType)
    {
        // Most members are accessed through their declaring type: return before allocating the iterator
        if (receiverType is not INamedTypeSymbol namedReceiverType || member.ContainingType is null || member.IsStatic ||
            SymbolEqualityComparer.Default.Equals(namedReceiverType.OriginalDefinition, member.ContainingType.OriginalDefinition))
        {
            return [];
        }

        return GetInterfaceMembersImplementedThroughReceiver(member, namedReceiverType);
    }

    private static IEnumerable<ISymbol> GetInterfaceMembersImplementedThroughReceiver(ISymbol member, INamedTypeSymbol namedReceiverType)
    {
        foreach (var @interface in namedReceiverType.AllInterfaces)
        {
            if (member.ContainingType.AllInterfaces.Contains(@interface, SymbolEqualityComparer.Default))
                continue;

            foreach (var interfaceMember in @interface.GetMembers(member.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(namedReceiverType.FindImplementationForInterfaceMember(interfaceMember)?.OriginalDefinition, member.OriginalDefinition))
                    yield return interfaceMember;
            }
        }
    }

    public static TagInfo GetRecordPrimaryConstructorParameterTags(IPropertySymbol property)
    {
        if (!property.ContainingType.IsRecord)
            return TagInfo.None;

        // In source, the property and its parameter share their declaration, so only the primary constructor matches.
        // In metadata, the primary constructor cannot be told apart from the other constructors, so the parameters are matched by name.
        var propertySyntax = property.DeclaringSyntaxReferences.FirstOrDefault();
        foreach (var constructor in property.ContainingType.InstanceConstructors)
        {
            foreach (var parameter in constructor.Parameters)
            {
                // The parameter that declares a property has its name, so the name is compared first: the declarations of a parameter create an array on each call
                var isPrimaryConstructorParameter = parameter.Name == property.Name && (propertySyntax is null
                    ? SymbolEqualityComparer.Default.Equals(parameter.Type, property.Type)
                    : IsDeclaredBy(parameter, propertySyntax));

                if (isPrimaryConstructorParameter)
                {
                    var tags = GetExplicitTags(parameter.GetAttributes());
                    if (!tags.IsEmpty)
                        return tags;
                }
            }
        }

        return TagInfo.None;

        static bool IsDeclaredBy(IParameterSymbol parameter, SyntaxReference declaration)
        {
            foreach (var reference in parameter.DeclaringSyntaxReferences)
            {
                if (reference.SyntaxTree == declaration.SyntaxTree && reference.Span == declaration.Span)
                    return true;
            }

            return false;
        }
    }

    private ExternalTags LoadExternalTags()
    {
        var result = new ExternalTags();
        AddAssembly(_compilation.Assembly);
        foreach (var assembly in _compilation.SourceModule.ReferencedAssemblySymbols)
        {
            AddAssembly(assembly);
        }

        return result;

        void AddAssembly(IAssemblySymbol assembly)
        {
            foreach (var attribute in assembly.GetAttributes())
            {
                if (TryReadExternalAttribute(attribute, out var type, out var memberName, out var tags) && !tags.IsEmpty)
                {
                    // typeof(Box<int>) only tags Box<int>, while typeof(Box<>) tags every Box<T>
                    var key = (type is INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } ? type : type.OriginalDefinition, memberName);
                    result.Tags[key] = result.Tags.TryGetValue(key, out var existing) ? TagInfo.Union(existing, tags) : tags;
                    result.MemberNames.Add(memberName);
                }
            }
        }
    }

    public static bool TryReadExternalAttribute(AttributeData attribute, [NotNullWhen(true)] out ITypeSymbol? type, [NotNullWhen(true)] out string? memberName, out TagInfo tags)
    {
        type = null;
        memberName = null;
        tags = TagInfo.None;
        if (!IsValueTagAttribute(attribute.AttributeClass) || attribute.ConstructorArguments.Length is not 3)
            return false;

        if (GetScalarValue(attribute.ConstructorArguments[0]) is not ITypeSymbol typeValue || GetScalarValue(attribute.ConstructorArguments[1]) is not string memberNameValue)
            return false;

        type = typeValue;
        memberName = memberNameValue;
        tags = ReadAttribute(attribute, attribute.ConstructorArguments[2]);
        return true;
    }

    private TagInfo GetExternalTags(ISymbol member, ITypeSymbol? receiverType)
    {
        // Most members are not tagged, so check the name before walking the type hierarchy
        var externalTags = _externalTags.Value;
        if (!externalTags.MemberNames.Contains(member.Name))
            return TagInfo.None;

        var result = TagInfo.None;
        var startType = receiverType as INamedTypeSymbol ?? member.ContainingType;
        for (var type = startType; type is not null; type = type.BaseType)
        {
            result = TagInfo.Union(result, GetExternalTags(externalTags, type, member, startType));
        }

        if (startType is not null)
        {
            foreach (var @interface in startType.AllInterfaces)
            {
                result = TagInfo.Union(result, GetExternalTags(externalTags, @interface, member, startType));
            }
        }

        return result;

        static TagInfo GetExternalTags(ExternalTags externalTags, INamedTypeSymbol type, ISymbol member, INamedTypeSymbol? startType)
        {
            var result = externalTags.Tags.TryGetValue((type.OriginalDefinition, member.Name), out var tags) ? tags : TagInfo.None;
            if (type.IsGenericType && !SymbolEqualityComparer.Default.Equals(type, type.OriginalDefinition) && externalTags.Tags.TryGetValue((type, member.Name), out var constructedTags))
            {
                result = TagInfo.Union(result, constructedTags);
            }

            // The attribute names a member of 'type', which is not the accessed member when the accessed member hides it, or is hidden by it
            if (!result.IsEmpty && !IsSameOrRelatedMember(member, FindExternalMember(type, member.Name), startType))
                return TagInfo.None;

            return result;
        }
    }

    /// <summary>
    /// Returns the field or property that <c>[assembly: ValueTag(typeof(Type), "Member", ...)]</c> names: the member of the type,
    /// or the inherited member when the type does not declare it.
    /// </summary>
    private static ISymbol? FindExternalMember(INamedTypeSymbol type, string memberName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var member = FindFieldOrProperty(current, memberName);
            if (member is not null)
                return member;
        }

        if (type.TypeKind is TypeKind.Interface)
        {
            foreach (var @interface in type.AllInterfaces)
            {
                var member = FindFieldOrProperty(@interface, memberName);
                if (member is not null)
                    return member;
            }
        }

        return null;

        static ISymbol? FindFieldOrProperty(INamedTypeSymbol type, string memberName)
        {
            foreach (var member in type.GetMembers(memberName))
            {
                if (member is IFieldSymbol or IPropertySymbol { IsIndexer: false })
                    return member;
            }

            return null;
        }
    }

    /// <summary>
    /// Returns whether the accessed member is the annotated member, overrides it, is overridden by it, or implements it.
    /// </summary>
    private static bool IsSameOrRelatedMember(ISymbol accessedMember, ISymbol? annotatedMember, INamedTypeSymbol? receiverType)
    {
        if (annotatedMember is null)
            return false;

        if (IsInOverrideChain(accessedMember, annotatedMember) || IsInOverrideChain(annotatedMember, accessedMember))
            return true;

        // An interface member is implemented by the member the receiver uses, which can be declared in a base type
        if (annotatedMember.ContainingType is { TypeKind: TypeKind.Interface } && receiverType is not null)
        {
            var implementation = receiverType.FindImplementationForInterfaceMember(annotatedMember);
            if (implementation is not null && (IsInOverrideChain(implementation, accessedMember) || IsInOverrideChain(accessedMember, implementation)))
                return true;

            return accessedMember.ContainingType is not null && SymbolEqualityComparer.Default.Equals(accessedMember.ContainingType.FindImplementationForInterfaceMember(annotatedMember)?.OriginalDefinition, accessedMember.OriginalDefinition);
        }

        return false;

        static bool IsInOverrideChain(ISymbol member, ISymbol baseMember)
        {
            for (ISymbol? current = member; current is not null; current = (current as IPropertySymbol)?.OverriddenProperty)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseMember.OriginalDefinition))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Returns whether an <c>[assembly: ValueTag]</c> attribute tags the member.
    /// </summary>
    public bool HasExternalTags(ISymbol member)
    {
        return member is IFieldSymbol or IPropertySymbol && !GetExternalTags(member, receiverType: null).IsEmpty;
    }

    /// <summary>
    /// Returns the tags of a local variable: its <c>/* ValueTag=... */</c> comment, or the tags inferred from its initializer.
    /// </summary>
    public TagInfo GetLocalTags(ILocalSymbol local, SemanticModel? semanticModel, int depth = 0)
    {
        if (_localTags.TryGetValue(local, out var cached))
            return cached;

        var tags = GetLocalCommentTags(local);
        if (tags.IsEmpty)
        {
            if (semanticModel is null)
                return tags;

            if (depth >= MaxDepth)
            {
                s_truncated = true;
                return tags;
            }

            // A truncated inference depends on the depth it started from, so it is not cached
            var wasTruncated = s_truncated;
            s_truncated = false;
            tags = InferLocalTags(local, semanticModel, depth);
            var truncated = s_truncated;
            s_truncated = wasTruncated || truncated;
            if (truncated)
                return tags;
        }

        _localTags.TryAdd(local, tags);
        return tags;
    }

    public TagInfo GetLocalCommentTags(ILocalSymbol local)
    {
        if (_localCommentTags.TryGetValue(local, out var cached))
            return cached;

        // Reading the comments of a declaration walks its tokens, while most declarations have no value tag comment
        var references = local.DeclaringSyntaxReferences;
        var hasComment = false;
        foreach (var reference in references)
        {
            var declaration = reference.GetSyntax();
            hasComment |= ContainsValueTagKeyword(reference.SyntaxTree, declaration.FirstAncestorOrSelf<StatementSyntax>() ?? declaration.SyntaxTree.GetRoot(), includePreviousToken: true);
        }

        var tags = hasComment ? ReadLocalCommentTags(local, references) : TagInfo.None;
        _localCommentTags.TryAdd(local, tags);
        return tags;
    }

    /// <summary>
    /// Returns the positions of the <c>ValueTag</c> keyword in the text of the tree, in ascending order. A value tag comment contains the keyword.
    /// </summary>
    public int[] GetValueTagKeywordPositions(SyntaxTree tree)
    {
        if (_valueTagKeywordPositions.TryGetValue(tree, out var positions))
            return positions;

        positions = ValueTagComment.FindKeyword(tree.GetText());
        _valueTagKeywordPositions.TryAdd(tree, positions);
        return positions;
    }

    /// <summary>
    /// Returns whether the full span of <paramref name="node"/>, which includes its comments, contains the <c>ValueTag</c> keyword.
    /// </summary>
    /// <remarks>
    /// The comments that can tag a local are in the statement that declares it: before its first token, between its tokens, or after the name of the variable.
    /// A comment before the statement, on the same line as the previous token, is in the trailing trivia of this token: <paramref name="includePreviousToken"/> includes it.
    /// </remarks>
    private bool ContainsValueTagKeyword(SyntaxTree tree, SyntaxNode node, bool includePreviousToken = false)
    {
        var positions = GetValueTagKeywordPositions(tree);
        if (positions.Length is 0)
            return false;

        var span = node.FullSpan;
        if (includePreviousToken && node.GetFirstToken().GetPreviousToken() is { RawKind: not 0 } previousToken)
        {
            span = TextSpan.FromBounds(previousToken.Span.End, span.End);
        }

        var index = Array.BinarySearch(positions, span.Start);
        if (index < 0)
        {
            index = ~index;
        }

        return index < positions.Length && positions[index] < span.End;
    }

    private TagInfo ReadLocalCommentTags(ILocalSymbol local, ImmutableArray<SyntaxReference> references)
    {
        foreach (var reference in references)
        {
            foreach (var trivia in GetLocalCommentTrivia(reference.GetSyntax()))
            {
                if (ValueTagComment.Parse(trivia.ToString(), out var tags) is ValueTagCommentKind.Valid)
                    return tags;
            }
        }

        // Comments in the type arguments of the declared type, e.g. Dictionary</* ValueTag=OrderId */ Guid, Guid> map
        foreach (var reference in references)
        {
            var typeSyntax = GetLocalDeclarationType(reference.GetSyntax());
            if (typeSyntax is not null)
            {
                var tags = TypeArgumentComments.GetTags(typeSyntax, local.Type, KnownTypes);
                if (!tags.IsEmpty)
                    return tags;
            }
        }

        return TagInfo.None;
    }

    private static TypeSyntax? GetLocalDeclarationType(SyntaxNode declaration)
    {
        return declaration switch
        {
            VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variableDeclaration } => variableDeclaration.Type,
            ForEachStatementSyntax forEach => forEach.Type,
            SingleVariableDesignationSyntax { Parent: DeclarationExpressionSyntax declarationExpression } => declarationExpression.Type,
            SingleVariableDesignationSyntax { Parent: DeclarationPatternSyntax declarationPattern } => declarationPattern.Type,
            _ => null,
        };
    }

    /// <summary>
    /// Returns the comments that can tag the local declared by <paramref name="declaration"/>, the most specific first.
    /// </summary>
    /// <remarks>
    /// <c>/* ... */</c> comments are accepted anywhere between the start of the declaration and the name of the variable, and before the declaration
    /// on the same line, where the comment belongs to the previous token, e.g. <c>{ /* ValueTag=OrderId */ Guid id = ...; }</c>.
    /// <c>// ...</c> comments are only accepted on the lines before a statement that declares variables.
    /// </remarks>
    public static IEnumerable<SyntaxTrivia> GetLocalCommentTrivia(SyntaxNode declaration)
    {
        switch (declaration)
        {
            case VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: (LocalDeclarationStatementSyntax or ForStatementSyntax or UsingStatementSyntax or FixedStatementSyntax) and { } statement } variableDeclaration } declarator:
                var typeArgumentTrivia = TypeArgumentComments.GetAllTrivia(variableDeclaration.Type);

                // Guid a, /* ValueTag=OrderId */ b: the comment is attached to the comma before the name
                var declaratorIndex = variableDeclaration.Variables.IndexOf(declarator);
                var separatorTrivia = declaratorIndex > 0 ? variableDeclaration.Variables.GetSeparator(declaratorIndex - 1).TrailingTrivia.Where(trivia => trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)) : [];
                return GetTokenTrivia(declarator.Identifier)
                    .Concat(separatorTrivia)
                    .Concat(GetPreviousTokenTrivia(statement.GetFirstToken()))
                    .Concat(statement.DescendantTokens().TakeWhile(token => token.SpanStart < variableDeclaration.Variables[0].SpanStart).SelectMany(GetTokenTrivia).Where(trivia => !typeArgumentTrivia.Contains(trivia)))
                    .Concat(GetLineComments(statement.GetFirstToken()));

            case ForEachStatementSyntax forEach:
                var forEachTypeArgumentTrivia = TypeArgumentComments.GetAllTrivia(forEach.Type);
                return GetTokenTrivia(forEach.Identifier)
                    .Concat(forEach.Type.DescendantTokens().SelectMany(GetTokenTrivia).Where(trivia => !forEachTypeArgumentTrivia.Contains(trivia)))
                    .Concat(forEach.OpenParenToken.TrailingTrivia.Where(trivia => trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)))
                    .Concat(GetLineComments(forEach.GetFirstToken()));

            case SingleVariableDesignationSyntax designation:
                var result = GetTokenTrivia(designation.Identifier);
                var type = designation.Parent switch
                {
                    DeclarationExpressionSyntax declarationExpression => declarationExpression.Type,
                    DeclarationPatternSyntax declarationPattern => declarationPattern.Type,
                    _ => null,
                };

                if (type is null)
                    return result;

                var designationTypeArgumentTrivia = TypeArgumentComments.GetAllTrivia(type);
                return result.Concat(type.DescendantTokens().SelectMany(GetTokenTrivia).Where(trivia => !designationTypeArgumentTrivia.Contains(trivia)));

            default:
                return [];
        }

        static IEnumerable<SyntaxTrivia> GetTokenTrivia(SyntaxToken token)
        {
            return token.LeadingTrivia.Concat(token.TrailingTrivia).Where(trivia => trivia.IsKind(SyntaxKind.MultiLineCommentTrivia));
        }

        static IEnumerable<SyntaxTrivia> GetPreviousTokenTrivia(SyntaxToken firstToken)
        {
            // The trailing trivia of a token ends with its line, so a line break means that the statement is on another line
            var trailingTrivia = firstToken.GetPreviousToken().TrailingTrivia;
            return trailingTrivia.Any(SyntaxKind.EndOfLineTrivia) ? [] : trailingTrivia.Where(trivia => trivia.IsKind(SyntaxKind.MultiLineCommentTrivia));
        }

        static IEnumerable<SyntaxTrivia> GetLineComments(SyntaxToken firstToken)
        {
            // The closest comment first
            return firstToken.LeadingTrivia.Reverse().Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia));
        }
    }

    private TagInfo InferLocalTags(ILocalSymbol local, SemanticModel semanticModel, int depth)
    {
        foreach (var reference in local.DeclaringSyntaxReferences)
        {
            if (reference.SyntaxTree != semanticModel.SyntaxTree)
                continue;

            var syntax = reference.GetSyntax();
            if (IsDeclaredAsObject(local, syntax))
                return TagInfo.None;

            switch (syntax)
            {
                case VariableDeclaratorSyntax declarator when semanticModel.GetOperation(declarator) is IVariableDeclaratorOperation declaratorOperation:
                    return GetTag(SkipLocalCopies(declaratorOperation.GetVariableInitializer()?.Value, semanticModel), depth + 1);

                // The tags of a string describe the string, not its characters
                case ForEachStatementSyntax forEach when semanticModel.GetOperation(forEach) is IForEachLoopOperation forEachOperation:
                    return IsString(forEachOperation.Collection) ? TagInfo.None : GetTag(forEachOperation.Collection, depth + 1);

                case SingleVariableDesignationSyntax { Parent: DeclarationExpressionSyntax declarationExpression } when semanticModel.GetOperation(declarationExpression) is { Parent: IArgumentOperation argument }:
                    return GetExpectedArgumentTags(argument, depth + 1);

                case SingleVariableDesignationSyntax designation:
                    return InferDesignationTags(local, designation, semanticModel, depth);
            }
        }

        return TagInfo.None;
    }

    /// <summary>
    /// Returns whether the type of a local is written as <see langword="object"/> or <see langword="dynamic"/>, such as <c>object value = orderId</c>.
    /// Such a local holds values of different kinds, so only a comment tags it, while <c>var</c> keeps the tags of a value that is already an object.
    /// </summary>
    private static bool IsDeclaredAsObject(ILocalSymbol local, SyntaxNode declaration)
    {
        return IsObjectOrDynamic(local.Type) && GetLocalDeclarationType(declaration) is { IsVar: false };
    }

    /// <summary>
    /// Returns whether a value reads a local declared as <see langword="object"/> or <see langword="dynamic"/>, or a copy of such a local, e.g. <c>var copy = value</c>.
    /// </summary>
    public static bool IsLocalDeclaredAsObject(IOperation value)
    {
        while (value.UnwrapImplicitConversions() is ILocalReferenceOperation { Local: { DeclaringSyntaxReferences: [var reference, ..] } local, SemanticModel: { } semanticModel } && IsObjectOrDynamic(local.Type))
        {
            var declaration = reference.GetSyntax();
            if (IsDeclaredAsObject(local, declaration))
                return true;

            if (reference.SyntaxTree != semanticModel.SyntaxTree || declaration is not VariableDeclaratorSyntax ||
                semanticModel.GetOperation(declaration) is not IVariableDeclaratorOperation declarator || declarator.GetVariableInitializer()?.Value is not { } initializer)
            {
                return false;
            }

            value = initializer;
        }

        return false;
    }

    /// <summary>
    /// Follows a chain of copies such as <c>var a1 = a0; var a2 = a1;</c> to the first initializer that is not an untagged local, without consuming depth.
    /// Otherwise, whether a long chain reaches its origin before <see cref="MaxDepth"/> would depend on which locals were analyzed first.
    /// </summary>
    private IOperation? SkipLocalCopies(IOperation? value, SemanticModel semanticModel)
    {
        HashSet<ILocalSymbol>? visited = null;
        while (true)
        {
            var current = value;
            while (current is IConversionOperation { IsImplicit: true, Conversion.IsUserDefined: false } conversion)
            {
                current = conversion.Operand;
            }

            if (current is not ILocalReferenceOperation { Local: var local } ||
                _localTags.ContainsKey(local) ||
                !GetLocalCommentTags(local).IsEmpty ||
                local.DeclaringSyntaxReferences.Length is not 1 ||
                local.DeclaringSyntaxReferences[0].SyntaxTree != semanticModel.SyntaxTree ||
                local.DeclaringSyntaxReferences[0].GetSyntax() is not VariableDeclaratorSyntax declarator ||
                IsDeclaredAsObject(local, declarator) ||
                semanticModel.GetOperation(declarator) is not IVariableDeclaratorOperation declaratorOperation ||
                declaratorOperation.GetVariableInitializer()?.Value is not { } initializer)
            {
                return value;
            }

            visited ??= new(SymbolEqualityComparer.Default);
            if (!visited.Add(local))
                return value;

            value = initializer;
        }
    }

    /// <summary>
    /// Returns the tags of a variable declared by a pattern, e.g. <c>value is { } id</c> or <c>order is { Id: var id }</c>,
    /// or by a deconstruction, e.g. <c>var (orderId, projectId) = ...</c> or <c>foreach (var (key, value) in map)</c>.
    /// </summary>
    private TagInfo InferDesignationTags(ILocalSymbol local, SingleVariableDesignationSyntax designation, SemanticModel semanticModel, int depth)
    {
        for (var node = designation.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case PatternSyntax patternSyntax:
                    if (semanticModel.GetOperation(patternSyntax) is not IPatternOperation patternOperation)
                        return TagInfo.None;

                    foreach (var pattern in patternOperation.DescendantsAndSelf().OfType<IPatternOperation>())
                    {
                        if (SymbolEqualityComparer.Default.Equals(GetDeclaredSymbol(pattern), local))
                        {
                            var input = GetPatternInput(pattern, depth + 1);
                            return input.Tags ?? GetTag(input.Value, depth + 1);
                        }
                    }

                    return TagInfo.None;

                case AssignmentExpressionSyntax assignment when semanticModel.GetOperation(assignment) is IDeconstructionAssignmentOperation deconstruction:
                    return GetDeconstructedVariableTags(deconstruction.Target, local, deconstruction.Value, tags: null, deconstruction.Value.Type, depth);

                case ForEachVariableStatementSyntax forEach when semanticModel.GetOperation(forEach) is IForEachLoopOperation { LoopControlVariable: { } loopControlVariable } loop:
                    return GetDeconstructedVariableTags(loopControlVariable, local, value: null, GetTag(loop.Collection, depth + 1), semanticModel.GetForEachStatementInfo(forEach).ElementType, depth);

                case StatementSyntax or AnonymousFunctionExpressionSyntax:
                    return TagInfo.None;
            }
        }

        return TagInfo.None;

        static ISymbol? GetDeclaredSymbol(IPatternOperation pattern)
        {
            return pattern switch
            {
                IDeclarationPatternOperation declarationPattern => declarationPattern.DeclaredSymbol,
                IRecursivePatternOperation recursivePattern => recursivePattern.DeclaredSymbol,
                IListPatternOperation listPattern => listPattern.DeclaredSymbol,
                _ => null,
            };
        }
    }

    /// <summary>
    /// Returns the tags of <paramref name="local"/> in the target of a deconstruction, e.g. <c>b</c> in <c>var (a, (b, c)) = value</c>.
    /// </summary>
    private TagInfo GetDeconstructedVariableTags(IOperation target, ILocalSymbol local, IOperation? value, TagInfo? tags, ITypeSymbol? type, int depth)
    {
        var reference = target.DescendantsAndSelf().OfType<ILocalReferenceOperation>().FirstOrDefault(reference => SymbolEqualityComparer.Default.Equals(reference.Local, local));
        if (reference is null)
            return TagInfo.None;

        var element = GetDeconstructedElement(target, reference, value, tags, type, depth);
        return element.Tags ?? GetTag(element.Value, depth + 1);
    }

    /// <summary>
    /// Returns the value deconstructed into <paramref name="targetElement"/>, an element of the target of a deconstruction, e.g. <c>b</c> in <c>(a, (b, c)) = value</c>.
    /// </summary>
    /// <param name="target">The target of the deconstruction.</param>
    /// <param name="targetElement">An element of <paramref name="target"/>.</param>
    /// <param name="value">The deconstructed value, when it is an operation.</param>
    /// <param name="tags">The tags of the deconstructed value, or <see langword="null"/> to read them from <paramref name="value"/>.</param>
    /// <param name="type">The type of the deconstructed value.</param>
    /// <returns>The deconstructed value, and its tags when they cannot be read from the value.</returns>
    public (IOperation? Value, TagInfo? Tags) GetDeconstructedElement(IOperation target, IOperation targetElement, IOperation? value, TagInfo? tags, ITypeSymbol? type)
    {
        return GetDeconstructedElement(target, targetElement, value, tags, type, depth: 0);
    }

    private (IOperation? Value, TagInfo? Tags) GetDeconstructedElement(IOperation target, IOperation targetElement, IOperation? value, TagInfo? tags, ITypeSymbol? type, int depth)
    {
        var path = new List<(int Index, int Arity)>();
        for (var current = targetElement; current != target && current.Parent is { } parent; current = parent)
        {
            if (parent is ITupleOperation tuple)
            {
                path.Add((tuple.Elements.IndexOf(current), tuple.Elements.Length));
            }
        }

        // The elements of a tuple that is not a literal, e.g. var (a, b) = pair, are created elsewhere: return their tags rather than the operations
        var isElsewhere = false;
        for (var i = path.Count - 1; i >= 0; i--)
        {
            if (tags is null && value is not null && value.UnwrapImplicitConversions() is not ITupleOperation && GetTupleElement(value, path[i].Index, depth + 1) is { } element)
            {
                (value, type, isElsewhere) = (element, element.Type, true);
                continue;
            }

            (value, tags, type) = GetDeconstructedElement(value, tags, type, path[i].Index, path[i].Arity, deconstructMethod: null, depth + 1);
        }

        return isElsewhere && tags is null ? (null, GetTag(value, depth + 1)) : (value, tags);
    }

    /// <summary>
    /// Returns the element at <paramref name="index"/> of a deconstructed value: an element of a tuple literal, the key or the value of a <c>KeyValuePair</c>,
    /// or an <see langword="out"/> parameter of a <c>Deconstruct</c> method, including the one of a record.
    /// </summary>
    /// <param name="value">The deconstructed value, when it is an operation.</param>
    /// <param name="tags">The tags of the deconstructed value, or <see langword="null"/> to read them from <paramref name="value"/>.</param>
    /// <param name="type">The type of the deconstructed value.</param>
    /// <param name="index">The index of the element.</param>
    /// <param name="arity">The number of elements the value is deconstructed into.</param>
    /// <param name="deconstructMethod">The <c>Deconstruct</c> method, or <see langword="null"/> to look it up on <paramref name="type"/>.</param>
    /// <param name="depth">The current depth.</param>
    private (IOperation? Value, TagInfo? Tags, ITypeSymbol? Type) GetDeconstructedElement(IOperation? value, TagInfo? tags, ITypeSymbol? type, int index, int arity, IMethodSymbol? deconstructMethod, int depth)
    {
        if (tags is null && value?.UnwrapImplicitConversions() is ITupleOperation tuple)
            return index >= 0 && index < tuple.Elements.Length ? (tuple.Elements[index], null, tuple.Elements[index].Type) : (null, TagInfo.None, null);

        if (type is INamedTypeSymbol namedType && KnownTypes.IsKeyValuePair(namedType) && index is 0 or 1)
        {
            var keyValueTags = tags ?? GetTag(value, depth + 1);
            return (null, index is 0 ? keyValueTags.GetKey() : keyValueTags.GetValue(), namedType.TypeArguments[index]);
        }

        deconstructMethod ??= FindDeconstructMethod(type, arity);
        if (deconstructMethod is not null)
        {
            var offset = deconstructMethod.IsExtensionMethod && deconstructMethod.ReducedFrom is null ? 1 : 0;
            if (index >= 0 && index + offset < deconstructMethod.Parameters.Length)
            {
                var parameter = deconstructMethod.Parameters[index + offset];
                return (null, GetDeconstructParameterTags(deconstructMethod, parameter, type), parameter.Type);
            }
        }

        return (null, TagInfo.None, null);
    }

    private static IMethodSymbol? FindDeconstructMethod(ITypeSymbol? type, int arity)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers("Deconstruct"))
            {
                if (member is IMethodSymbol { IsStatic: false } method && method.Parameters.Length == arity && method.Parameters.All(parameter => parameter.RefKind is RefKind.Out))
                    return method;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the tags of an <see langword="out"/> parameter of a <c>Deconstruct</c> method. The parameters of the method generated for a record have the tags of its properties.
    /// </summary>
    private TagInfo GetDeconstructParameterTags(IMethodSymbol deconstructMethod, IParameterSymbol parameter, ITypeSymbol? type)
    {
        var tags = GetDeclaredTags(parameter);
        if (!tags.IsEmpty || !deconstructMethod.IsImplicitlyDeclared || deconstructMethod.ContainingType is not { IsRecord: true } record)
            return tags;

        var property = record.GetMembers(parameter.Name).OfType<IPropertySymbol>().FirstOrDefault();
        return property is null ? TagInfo.None : GetMemberTags(property, type);
    }

    /// <summary>
    /// Returns the tags of an element of a tuple, e.g. <c>pair.Item1</c>, from the tuple literal it was created with, e.g. <c>var pair = (order.Id, order.ProjectId)</c>.
    /// </summary>
    private TagInfo GetTupleElementTags(IFieldReferenceOperation fieldReference, int depth)
    {
        var index = GetTupleElementIndex(fieldReference.Field);
        if (index < 0 || fieldReference.Instance is null)
            return TagInfo.None;

        var element = GetTupleElement(fieldReference.Instance, index, depth + 1);
        return element is null ? TagInfo.None : GetTag(element, depth + 1);
    }

    private static int GetTupleElementIndex(IFieldSymbol field)
    {
        var index = field.ContainingType.TupleElements.IndexOf(field.CorrespondingTupleField ?? field, SymbolEqualityComparer.Default);
        if (index < 0)
        {
            index = field.ContainingType.TupleElements.Select(element => element.CorrespondingTupleField).ToList().FindIndex(element => SymbolEqualityComparer.Default.Equals(element, field.CorrespondingTupleField));
        }

        return index;
    }

    /// <summary>
    /// Returns the operation that creates the element at <paramref name="index"/> of a tuple: an element of a tuple literal, of the tuple literal a local is
    /// initialized with, e.g. <c>orderId</c> for <c>pair</c> in <c>var pair = (orderId, projectId)</c>, or of a nested tuple, e.g. <c>outer.Item1</c>.
    /// The element is not necessarily part of <paramref name="tuple"/>, so diagnostics must not be reported on it unless <paramref name="tuple"/> is a tuple literal.
    /// </summary>
    /// <returns>The operation, or <see langword="null"/> when the element cannot be found.</returns>
    public IOperation? GetTupleElement(IOperation tuple, int index)
    {
        return GetTupleElement(tuple, index, depth: 0);
    }

    private IOperation? GetTupleElement(IOperation tuple, int index, int depth)
    {
        if (depth > MaxDepth)
        {
            s_truncated = true;
            return null;
        }

        switch (tuple.UnwrapImplicitConversions())
        {
            case ITupleOperation literal:
                return index >= 0 && index < literal.Elements.Length ? literal.Elements[index] : null;

            case ILocalReferenceOperation localReference when localReference.SemanticModel is { } semanticModel:
                var source = SkipLocalCopies(localReference, semanticModel)?.UnwrapImplicitConversions();
                if (source is ILocalReferenceOperation { Local: var local } && local.DeclaringSyntaxReferences is [var reference] &&
                    reference.SyntaxTree == semanticModel.SyntaxTree && semanticModel.GetOperation(reference.GetSyntax()) is IVariableDeclaratorOperation declarator)
                {
                    source = declarator.GetVariableInitializer()?.Value;
                }

                return source is null or ILocalReferenceOperation ? null : GetTupleElement(source, index, depth + 1);

            case IFieldReferenceOperation { Field.ContainingType.IsTupleType: true, Instance: { } instance } fieldReference:
                var outer = GetTupleElement(instance, GetTupleElementIndex(fieldReference.Field), depth + 1);
                return outer is null ? null : GetTupleElement(outer, index, depth + 1);

            default:
                return null;
        }
    }

    /// <summary>
    /// Returns the value a pattern matches: the operand of <c>is</c> or <c>switch</c>, a property of a property pattern, an element of a list pattern,
    /// or an element of a positional pattern.
    /// </summary>
    /// <returns>The matched value, and its tags when they cannot be read from the value.</returns>
    public (IOperation? Value, TagInfo? Tags) GetPatternInput(IPatternOperation pattern)
    {
        return GetPatternInput(pattern, depth: 0);
    }

    private (IOperation? Value, TagInfo? Tags) GetPatternInput(IPatternOperation pattern, int depth)
    {
        if (depth > MaxDepth)
        {
            s_truncated = true;
            return (null, TagInfo.None);
        }

        // not x, x and y, and the slice of a list pattern match the same value. Each alternative of a long 'or' pattern is one level deeper,
        // so these patterns do not consume depth.
        while (pattern.Parent is INegatedPatternOperation or IBinaryPatternOperation or ISlicePatternOperation)
        {
            pattern = (IPatternOperation)pattern.Parent;
        }

        switch (pattern.Parent)
        {
            case IIsPatternOperation isPattern:
                return (isPattern.Value, null);

            case ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation switchExpression }:
                return (switchExpression.Value, null);

            case IPatternCaseClauseOperation { Parent: ISwitchCaseOperation { Parent: ISwitchOperation switchStatement } }:
                return (switchStatement.Value, null);


            // The tags of a collection describe its elements, so an element and a slice have the tags of the collection.
            // The tags of a string describe the string, not its characters.
            case IListPatternOperation listPattern:
                return listPattern.InputType.SpecialType is SpecialType.System_String ? (null, TagInfo.None) : GetPatternInput(listPattern, depth + 1);

            // The member reads the pattern input, see the PatternInput instance reference in GetTag
            case IPropertySubpatternOperation propertySubpattern:
                return (propertySubpattern.Member, null);

            case IRecursivePatternOperation recursivePattern:
                var index = recursivePattern.DeconstructionSubpatterns.IndexOf(pattern);
                if (index < 0)
                    return (null, TagInfo.None);

                var input = GetPatternInput(recursivePattern, depth + 1);
                var element = GetDeconstructedElement(input.Value, input.Tags, recursivePattern.MatchedType, index, recursivePattern.DeconstructionSubpatterns.Length, recursivePattern.DeconstructSymbol as IMethodSymbol, depth + 1);
                return (element.Value, element.Tags);

            default:
                return (null, TagInfo.None);
        }
    }

    public TagInfo GetTag(IOperation? operation)
    {
        return GetTag(operation, depth: 0);
    }

    /// <remarks>
    /// The tags of an operation are cached, as the tags of a call chain such as <c>ids.Select(x =&gt; x).Select(x =&gt; x)</c> read the tags
    /// of the receiver more than once. A computation that reaches <see cref="MaxDepth"/> is cached with the depth it had left, and reused only
    /// by computations that have no more depth left.
    /// </remarks>
    private TagInfo GetTag(IOperation? operation, int depth)
    {
        if (operation is null)
            return TagInfo.None;

        if (depth > MaxDepth)
        {
            s_truncated = true;
            return TagInfo.None;
        }

        var budget = MaxDepth - depth;
        var cache = _operationTags.GetValue(operation, _ => new OperationTagCache());
        if (cache.Result is { } cached && cached.Budget >= budget)
        {
            s_truncated |= cached.Budget is not int.MaxValue;
            return cached.Tags;
        }

        var wasTruncated = s_truncated;
        s_truncated = false;
        var tags = ComputeOperationTag(operation, depth);
        var truncated = s_truncated;
        s_truncated = wasTruncated || truncated;
        cache.Result = new OperationTagResult(tags, truncated ? budget : int.MaxValue);
        return tags;
    }

    private TagInfo ComputeOperationTag(IOperation operation, int depth)
    {
        switch (operation)
        {
            case IConversionOperation conversion:
                // A user-defined conversion creates a new value, tagged by the return value of the operator
                if (conversion.Conversion.IsUserDefined)
                    return conversion.Conversion.MethodSymbol is { } conversionMethod ? GetDeclaredTags(conversionMethod) : TagInfo.None;

                // (Guid)(object)value is the explicit way to drop the tag
                if (!conversion.IsImplicit && (IsObjectOrDynamic(conversion.Type) || IsObjectOrDynamic(conversion.Operand.Type)))
                    return TagInfo.None;

                return GetTag(conversion.Operand, depth + 1);

            case IAwaitOperation awaitOperation:
                return GetTag(awaitOperation.Operation, depth + 1);

            case ISimpleAssignmentOperation assignment:
                return GetTag(assignment.Value, depth + 1);

            // A user-defined operator creates a new value, tagged by the return value of the operator
            case IBinaryOperation binary when !IsBuiltInNumericOperator(binary.OperatorMethod, binary.Type):
                return binary.OperatorMethod is null ? TagInfo.None : GetDeclaredTags(binary.OperatorMethod);

            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Add or BinaryOperatorKind.Subtract } additive:
                return Combine([additive.LeftOperand, additive.RightOperand], depth);

            // price * 2 is still a price, but meters / seconds is neither
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide } multiplicative:
                var leftTags = GetTag(multiplicative.LeftOperand, depth + 1);
                var rightTags = GetTag(multiplicative.RightOperand, depth + 1);
                return leftTags.IsEmpty ? rightTags : rightTags.IsEmpty ? leftTags : TagInfo.None;

            case IUnaryOperation unary when !IsBuiltInNumericOperator(unary.OperatorMethod, unary.Type):
                return unary.OperatorMethod is null ? TagInfo.None : GetDeclaredTags(unary.OperatorMethod);

            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Plus or UnaryOperatorKind.Minus } unary:
                return GetTag(unary.Operand, depth + 1);

            case IIncrementOrDecrementOperation increment when !IsBuiltInNumericOperator(increment.OperatorMethod, increment.Type):
                return increment.OperatorMethod is null ? TagInfo.None : GetDeclaredTags(increment.OperatorMethod);

            case IIncrementOrDecrementOperation increment:
                return GetTag(increment.Target, depth + 1);

            // The value of orderId += 1 is the new value of orderId
            case ICompoundAssignmentOperation compoundAssignment:
                return GetTag(compoundAssignment.Target, depth + 1);

            case IFieldReferenceOperation fieldReference:
                var fieldTags = GetMemberTags(fieldReference.Field, fieldReference.Instance?.Type);
                if (fieldTags.IsEmpty && fieldReference.Field.ContainingType.IsTupleType)
                    return GetTupleElementTags(fieldReference, depth);

                return fieldTags;

            case IPropertyReferenceOperation propertyReference:
                var propertyTags = GetAnonymousTypePropertyTags(propertyReference, depth);
                if (!propertyTags.IsEmpty)
                    return propertyTags;

                propertyTags = GetMemberTags(propertyReference.Property, GetReceiverType(propertyReference.Property, propertyReference.Instance));
                if (!propertyTags.IsEmpty)
                    return propertyTags;

                return GetBoundTag(propertyReference.Property.OriginalDefinition.Type, propertyReference.Property, propertyReference.Instance, propertyReference.Arguments, depth);

            // list[^1] and span[1..] call an indexer or a Slice method that does not know Index and Range
            case IImplicitIndexerReferenceOperation { IndexerSymbol: IPropertySymbol indexer } implicitIndexer:
                var indexerTags = GetMemberTags(indexer, implicitIndexer.Instance.Type);
                return indexerTags.IsEmpty ? GetBoundTag(indexer.OriginalDefinition.Type, indexer, implicitIndexer.Instance, [], depth) : indexerTags;

            case IImplicitIndexerReferenceOperation { IndexerSymbol: IMethodSymbol sliceMethod } implicitIndexer:
                var sliceTags = GetDeclaredOrReceiverInterfaceTags(sliceMethod, implicitIndexer.Instance.Type);
                return sliceTags.IsEmpty ? GetBoundTag(sliceMethod.OriginalDefinition.ReturnType, sliceMethod, implicitIndexer.Instance, [], depth) : sliceTags;

            case IParameterReferenceOperation parameterReference:
                var parameterTags = GetDeclaredTags(parameterReference.Parameter);
                if (!parameterTags.IsEmpty)
                    return parameterTags;

                return GetLambdaParameterTags(parameterReference, depth);

            case ILocalReferenceOperation localReference:
                return GetLocalTags(localReference.Local, localReference.SemanticModel, depth);

            case IInvocationOperation invocation:
                var returnTags = GetDeclaredOrReceiverInterfaceTags(invocation.TargetMethod, invocation.Instance?.Type);
                if (!returnTags.IsEmpty)
                    return returnTags;

                return GetBoundTag(invocation.TargetMethod.OriginalDefinition.ReturnType, invocation.TargetMethod, invocation.Instance, invocation.Arguments, depth);

            case IObjectCreationOperation { Constructor: not null } objectCreation:
                var creationTags = GetObjectCreationTypeArgumentTags(objectCreation);
                if (!creationTags.IsEmpty)
                    return creationTags;

                creationTags = GetBoundTag(objectCreation.Constructor.OriginalDefinition.ContainingType, objectCreation.Constructor, instance: null, objectCreation.Arguments, depth);
                if (!creationTags.IsEmpty)
                    return creationTags;

                return GetCollectionInitializerTags(objectCreation, depth);

            // The value matched by a property pattern, e.g. order in order is { Id: var id }
            case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.PatternInput } patternInput:
                for (var parent = patternInput.Parent; parent is not null; parent = parent.Parent)
                {
                    if (parent is IRecursivePatternOperation recursivePattern)
                    {
                        var input = GetPatternInput(recursivePattern, depth + 1);
                        return input.Tags ?? GetTag(input.Value, depth + 1);
                    }
                }

                return TagInfo.None;

            // The receiver of the Add calls of a collection initializer, and of the assignments of an object initializer
            case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } implicitReceiver:
                for (var parent = implicitReceiver.Parent; parent is not null; parent = parent.Parent)
                {
                    switch (parent)
                    {
                        // new Order { Lines = { line } } adds to Lines
                        case IMemberInitializerOperation memberInitializer when implicitReceiver.Parent != memberInitializer.InitializedMember:
                            return GetTag(memberInitializer.InitializedMember, depth + 1);

                        case IObjectCreationOperation creation:
                            return GetObjectCreationTypeArgumentTags(creation);
                    }
                }

                return TagInfo.None;

            case IArrayElementReferenceOperation arrayElementReference:
                return GetTag(arrayElementReference.ArrayReference, depth + 1);

            case IConditionalOperation { WhenFalse: not null } conditional when conditional.Syntax is ConditionalExpressionSyntax:
                return Combine([conditional.WhenTrue, conditional.WhenFalse], depth);

            case ICoalesceOperation coalesce:
                return Combine([coalesce.Value, coalesce.WhenNull], depth);

            case ICoalesceAssignmentOperation coalesceAssignment:
                return Combine([coalesceAssignment.Target, coalesceAssignment.Value], depth);

            case ISwitchExpressionOperation switchExpression:
                return Combine(switchExpression.Arms.Select(arm => arm.Value), depth);

            case IArrayCreationOperation { Initializer: not null } arrayCreation:
                return GetTag(arrayCreation.Initializer, depth + 1);

            case IArrayInitializerOperation or ICollectionExpressionOperation when HasHeterogeneousElements(operation):
                return TagInfo.None;

            case IArrayInitializerOperation arrayInitializer:
                return Combine(arrayInitializer.ElementValues, depth);

            case ICollectionExpressionOperation collectionExpression:
                return Combine(collectionExpression.Elements, depth);

            case ISpreadOperation spread:
                return GetTag(spread.Operand, depth + 1);

            case IConditionalAccessOperation conditionalAccess:
                return GetTag(conditionalAccess.WhenNotNull, depth + 1);

            case IConditionalAccessInstanceOperation conditionalAccessInstance:
                IOperation child = conditionalAccessInstance;
                for (var parent = child.Parent; parent is not null; parent = parent.Parent)
                {
                    if (parent is IConditionalAccessOperation access && access.WhenNotNull == child)
                        return GetTag(access.Operation, depth + 1);

                    child = parent;
                }

                return TagInfo.None;

            default:
                return TagInfo.None;
        }
    }

    /// <summary>
    /// Returns the tags of the combined values, or <see cref="TagInfo.None"/> when two of them are incompatible.
    /// </summary>
    private TagInfo Combine(IEnumerable<IOperation> operations, int depth)
    {
        var tags = new List<TagInfo>();
        foreach (var operation in operations)
        {
            var tag = GetTag(operation, depth + 1);
            if (tag.IsEmpty)
                continue;

            // Most combined values share the same tags, so only the distinct ones are compared
            if (tags.Exists(existing => existing.IsExplicit == tag.IsExplicit && existing.TagsEqual(tag)))
                continue;

            foreach (var existing in tags)
            {
                if (!TagInfo.AreCompatible(existing, tag))
                    return TagInfo.None;
            }

            tags.Add(tag);
        }

        return tags.Aggregate(TagInfo.None, TagInfo.Union);
    }

    /// <summary>
    /// Returns the first pair of combined values whose tags are incompatible.
    /// </summary>
    public bool TryFindIncompatibleValues(IEnumerable<IOperation> operations, [NotNullWhen(true)] out IOperation? first, out TagInfo firstTags, [NotNullWhen(true)] out IOperation? second, out TagInfo secondTags)
    {
        var tagged = new List<(IOperation Operation, TagInfo Tags)>();
        foreach (var operation in operations)
        {
            var tag = GetTag(operation);
            if (tag.IsEmpty)
                continue;

            // Most combined values share the same tags, so only the distinct ones are compared
            if (tagged.Exists(existing => existing.Tags.TagsEqual(tag)))
                continue;

            foreach (var existing in tagged)
            {
                if (!TagInfo.AreCompatible(existing.Tags, tag))
                {
                    first = existing.Operation;
                    firstTags = existing.Tags;
                    second = operation;
                    secondTags = tag;
                    return true;
                }
            }

            tagged.Add((operation, tag));
        }

        first = null;
        firstTags = TagInfo.None;
        second = null;
        secondTags = TagInfo.None;
        return false;
    }

    /// <summary>
    /// Returns the tags of a collection created with a collection initializer, from the tags of the elements it adds, e.g. <c>new List&lt;Guid&gt; { orderId }</c>,
    /// or of the keys and the values of a dictionary, e.g. <c>new Dictionary&lt;Guid, Guid&gt; { [orderId] = projectId }</c>.
    /// </summary>
    private TagInfo GetCollectionInitializerTags(IObjectCreationOperation objectCreation, int depth)
    {
        if (objectCreation.Initializer is null || objectCreation.Type is null || !KnownTypes.IsCollectionType(objectCreation.Type))
            return TagInfo.None;

        var elements = new List<IOperation>();
        var keys = new List<IOperation>();
        var values = new List<IOperation>();
        GetCollectionInitializerElements(objectCreation.Initializer, elements, keys, values);
        if (keys.Count is 0)
            return CombineElements(elements);

        if (elements.Count is 0 && KnownTypes.IsKeyValueShaped(objectCreation.Type))
            return TagInfo.KeyValue(CombineElements(keys), CombineElements(values));

        return TagInfo.None;

        TagInfo CombineElements(List<IOperation> addedValues) => HasHeterogeneousElements(addedValues) ? TagInfo.None : Combine(addedValues, depth);
    }

    /// <summary>
    /// Returns whether the elements of an array initializer or of a collection expression are typed <see langword="object"/> or <see langword="dynamic"/>,
    /// such as the elements of an <c>object[]</c>, which hold values of different kinds by design.
    /// </summary>
    public bool HasHeterogeneousElements(IOperation collection)
    {
        return collection switch
        {
            IArrayInitializerOperation arrayInitializer => HasHeterogeneousElements(arrayInitializer.ElementValues),

            // The values of a spread keep their own type, so the type of the elements is read from the collection
            ICollectionExpressionOperation { Type: IArrayTypeSymbol arrayType } => IsObjectOrDynamic(arrayType.ElementType),
            ICollectionExpressionOperation { Type: INamedTypeSymbol collectionType } when KnownTypes.TryGetWrappedType(collectionType, out var elementType) => IsObjectOrDynamic(elementType),
            ICollectionExpressionOperation collectionExpression => HasHeterogeneousElements(collectionExpression.Elements),
            _ => false,
        };
    }

    /// <summary>
    /// Returns whether the values added to a collection are converted to <see langword="object"/> or <see langword="dynamic"/>.
    /// </summary>
    public static bool HasHeterogeneousElements(IEnumerable<IOperation> values)
    {
        return IsObjectOrDynamic(values.FirstOrDefault() switch
        {
            ISpreadOperation spread => spread.ElementType,
            { } value => value.Type,
            null => null,
        });
    }

    /// <summary>
    /// Collects the values a collection initializer adds: the argument of <c>Add(value)</c>, and the keys and the values of <c>Add(key, value)</c> and of <c>[key] = value</c>.
    /// </summary>
    public static void GetCollectionInitializerElements(IObjectOrCollectionInitializerOperation initializer, List<IOperation> elements, List<IOperation> keys, List<IOperation> values)
    {
        foreach (var operation in initializer.Initializers)
        {
            switch (operation)
            {
                case IInvocationOperation invocation:
                    // The receiver is the first argument of an extension Add method
                    var arguments = invocation.Arguments.Where(argument => argument.Value is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver }).ToArray();
                    if (arguments.Length is 1)
                    {
                        elements.Add(arguments[0].Value);
                    }
                    else if (arguments.Length is 2)
                    {
                        keys.Add(arguments[0].Value);
                        values.Add(arguments[1].Value);
                    }

                    break;

                case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property.IsIndexer: true, Arguments.Length: 1 } indexer } assignment:
                    keys.Add(indexer.Arguments[0].Value);
                    values.Add(assignment.Value);
                    break;
            }
        }
    }

    /// <summary>
    /// Returns the tags declared for the collection a collection initializer adds to: the comments in the type arguments of the <c>new</c> expression,
    /// or the tags of the member a nested initializer adds to, e.g. <c>Lines</c> in <c>new Order { Lines = { line } }</c>.
    /// </summary>
    public TagInfo GetCollectionInitializerTargetTags(IObjectOrCollectionInitializerOperation initializer)
    {
        return initializer.Parent switch
        {
            IObjectCreationOperation objectCreation => GetObjectCreationTypeArgumentTags(objectCreation),
            IMemberInitializerOperation memberInitializer => GetTag(memberInitializer.InitializedMember),
            _ => TagInfo.None,
        };
    }

    private TagInfo GetObjectCreationTypeArgumentTags(IObjectCreationOperation objectCreation)
    {
        // The comments of the type arguments are in the full span of the type
        return objectCreation.Syntax is ObjectCreationExpressionSyntax objectCreationSyntax && ContainsValueTagKeyword(objectCreationSyntax.SyntaxTree, objectCreationSyntax.Type)
            ? TypeArgumentComments.GetTags(objectCreationSyntax.Type, objectCreation.Type, KnownTypes)
            : TagInfo.None;
    }

    private TagInfo GetAnonymousTypePropertyTags(IPropertyReferenceOperation propertyReference, int depth)
    {
        var property = propertyReference.Property;
        if (!property.ContainingType.IsAnonymousType || propertyReference.SemanticModel is not { } semanticModel)
            return TagInfo.None;

        if (IsRangeVariable(propertyReference))
            return GetRangeVariableTags(propertyReference, semanticModel, depth);

        // Anonymous types are shared by every creation with the same shape, so every initializer in this file must agree
        var initializers = new List<IOperation>();
        foreach (var reference in property.DeclaringSyntaxReferences)
        {
            if (reference.SyntaxTree != semanticModel.SyntaxTree)
                continue;

            if (reference.GetSyntax() is AnonymousObjectMemberDeclaratorSyntax declarator && semanticModel.GetOperation(declarator.Expression) is { } initializer)
            {
                initializers.Add(initializer);
            }
        }

        return Combine(initializers, depth);
    }

    /// <summary>
    /// Returns whether an operation reads a range variable of a query that has several of them, e.g. after <c>let</c>. The compiler stores
    /// these variables in the properties of an anonymous type, which are not declared in the source.
    /// </summary>
    public static bool IsRangeVariable(IPropertyReferenceOperation propertyReference)
    {
        return propertyReference is { Property: { ContainingType.IsAnonymousType: true, DeclaringSyntaxReferences.IsEmpty: true }, Syntax: IdentifierNameSyntax identifier } &&
            identifier.Identifier.ValueText == propertyReference.Property.Name;
    }

    /// <summary>
    /// Returns the tags of a range variable: the tags of its value for <c>let</c>, and of the elements of its collection for <c>from</c> and <c>join</c>.
    /// </summary>
    private TagInfo GetRangeVariableTags(IPropertyReferenceOperation propertyReference, SemanticModel semanticModel, int depth)
    {
        if (semanticModel.GetSymbolInfo(propertyReference.Syntax).Symbol is not IRangeVariableSymbol { DeclaringSyntaxReferences: [var reference, ..] } || reference.SyntaxTree != semanticModel.SyntaxTree)
            return TagInfo.None;

        // from Guid id in ids calls ids.Cast<Guid>(), which drops the tag
        var (expression, isElement) = reference.GetSyntax() switch
        {
            LetClauseSyntax letClause => (letClause.Expression, false),
            FromClauseSyntax { Type: null } fromClause => (fromClause.Expression, true),
            JoinClauseSyntax { Type: null } joinClause => (joinClause.InExpression, true),
            JoinIntoClauseSyntax { Parent: JoinClauseSyntax { Type: null } joinClause } => (joinClause.InExpression, true),

            // select value into variable, and group value by key into variable, whose tag describes the elements of the group
            QueryContinuationSyntax { Parent: QueryBodySyntax { SelectOrGroup: SelectClauseSyntax selectClause } } => (selectClause.Expression, false),
            QueryContinuationSyntax { Parent: QueryBodySyntax { SelectOrGroup: GroupClauseSyntax groupClause } } => (groupClause.GroupExpression, false),
            _ => ((ExpressionSyntax?)null, false),
        };

        // The tags of a string describe the string, not its characters
        return expression is null || semanticModel.GetOperation(expression) is not { } value || (isElement && IsString(value)) ? TagInfo.None : GetTag(value, depth + 1);
    }

    private TagInfo GetLambdaParameterTags(IParameterReferenceOperation parameterReference, int depth)
    {
        var parameter = parameterReference.Parameter;
        if (parameter.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } lambdaSymbol)
            return TagInfo.None;

        for (var operation = parameterReference.Parent; operation is not null; operation = operation.Parent)
        {
            if (operation is IAnonymousFunctionOperation anonymousFunction && SymbolEqualityComparer.Default.Equals(anonymousFunction.Symbol, lambdaSymbol))
                return GetAnonymousFunctionParameterTags(anonymousFunction, parameter.Ordinal, depth);
        }

        return TagInfo.None;
    }

    private TagInfo GetAnonymousFunctionParameterTags(IAnonymousFunctionOperation anonymousFunction, int ordinal, int depth)
    {
        var current = anonymousFunction.Parent;
        while (current is IDelegateCreationOperation or IConversionOperation)
        {
            current = current.Parent;
        }

        if (current is not IArgumentOperation { Parameter: not null } argument || !TryGetArgumentOwner(argument, out var member, out var instance, out var arguments))
            return TagInfo.None;

        var delegateType = KnownTypes.GetDelegateType(argument.Parameter.OriginalDefinition.Type);
        if (delegateType?.DelegateInvokeMethod is not { } invokeMethod || ordinal >= invokeMethod.Parameters.Length)
            return TagInfo.None;

        var parameterType = invokeMethod.Parameters[ordinal].Type;
        if (!ContainsTypeParameter(parameterType))
            return TagInfo.None;

        var typeParameters = BindTypeParameters(member, instance, arguments, arguments.IndexOf(argument), depth);
        return ComputeTag(parameterType, typeParameters);
    }

    private TagInfo GetAnonymousFunctionReturnTags(IAnonymousFunctionOperation anonymousFunction, int depth)
    {
        var explicitTags = GetOwnExplicitTags(anonymousFunction.Symbol);
        if (!explicitTags.IsEmpty)
            return explicitTags;

        var returnedValues = new List<IOperation>();
        CollectReturnedValues(anonymousFunction.Body, returnedValues);

        // Match<object>(() => orderId, () => projectId) returns values of different kinds
        return returnedValues.Exists(IsConvertedToObject) ? TagInfo.None : Combine(returnedValues, depth);
    }

    /// <summary>
    /// Collects the values of the <c>return</c> and <c>yield return</c> statements of a body, ignoring nested lambdas and local functions, in the order of the source.
    /// </summary>
    /// <remarks>
    /// A binary expression is as deep as its number of operands, e.g. a long string concatenation, so the operations are walked without recursion.
    /// </remarks>
    public static void CollectReturnedValues(IOperation operation, List<IOperation> returnedValues)
    {
        var operations = new Stack<IOperation>();
        operations.Push(operation);
        while (operations.Count > 0)
        {
            var current = operations.Pop();
            if (current is IReturnOperation { ReturnedValue: { } returnedValue })
            {
                // An expression only contains the return statements of nested lambdas
                returnedValues.Add(returnedValue);
                continue;
            }

            foreach (var child in current.ChildOperations.Reverse())
            {
                if (child is not (IAnonymousFunctionOperation or ILocalFunctionOperation))
                {
                    operations.Push(child);
                }
            }
        }
    }

    /// <summary>
    /// Returns the tags expected for an argument: the tags of its parameter, or the tags bound to the generic type of the parameter
    /// by the receiver and the previous arguments.
    /// </summary>
    public TagInfo GetExpectedArgumentTags(IArgumentOperation argument)
    {
        return GetExpectedArgumentTags(argument, depth: 0);
    }

    private TagInfo GetExpectedArgumentTags(IArgumentOperation argument, int depth)
    {
        if (argument.Parameter is null || !TryGetArgumentOwner(argument, out var member, out var instance, out var arguments))
            return argument.Parameter is null ? TagInfo.None : GetDeclaredTags(argument.Parameter);

        var tags = GetDeclaredOrReceiverInterfaceTags(argument.Parameter, instance?.Type);
        if (!tags.IsEmpty)
            return tags;

        var parameterType = argument.Parameter.OriginalDefinition.Type;
        if (!ContainsTypeParameter(parameterType))
            return TagInfo.None;

        var typeParameters = BindTypeParameters(member, instance, arguments, arguments.IndexOf(argument), depth);
        return ComputeTag(parameterType, typeParameters);
    }

    /// <summary>
    /// Returns the tags expected for the values returned by a delegate argument: the tags bound to the generic return type of the delegate by the receiver
    /// and the previous arguments, e.g. <c>TKey</c> for the second key selector of <c>Join</c>.
    /// </summary>
    public TagInfo GetExpectedDelegateReturnTags(IArgumentOperation argument)
    {
        if (argument.Parameter is null ||
            KnownTypes.GetDelegateType(argument.Parameter.OriginalDefinition.Type)?.DelegateInvokeMethod is not { } invokeMethod ||
            !ContainsTypeParameter(invokeMethod.ReturnType) ||
            !TryGetArgumentOwner(argument, out var member, out var instance, out var arguments))
        {
            return TagInfo.None;
        }

        var typeParameters = BindTypeParameters(member, instance, arguments, arguments.IndexOf(argument), depth: 0);
        return ComputeTag(invokeMethod.ReturnType, typeParameters);
    }

    /// <summary>
    /// Returns the lambda or the method group passed as an argument, without the conversions to the type of the parameter.
    /// </summary>
    public static IOperation UnwrapDelegate(IOperation value)
    {
        while (value is IConversionOperation { IsImplicit: true } or IDelegateCreationOperation)
        {
            value = value is IConversionOperation conversion ? conversion.Operand : ((IDelegateCreationOperation)value).Target;
        }

        return value;
    }

    public static bool TryGetArgumentOwner(IArgumentOperation argument, [NotNullWhen(true)] out ISymbol? member, out IOperation? instance, out ImmutableArray<IArgumentOperation> arguments)
    {
        switch (argument.Parent)
        {
            case IInvocationOperation invocation:
                (member, instance, arguments) = (invocation.TargetMethod, invocation.Instance, invocation.Arguments);
                return true;

            case IObjectCreationOperation { Constructor: not null } objectCreation:
                (member, instance, arguments) = (objectCreation.Constructor, null, objectCreation.Arguments);
                return true;

            case IPropertyReferenceOperation propertyReference:
                (member, instance, arguments) = (propertyReference.Property, propertyReference.Instance, propertyReference.Arguments);
                return true;

            default:
                member = null;
                instance = null;
                arguments = [];
                return false;
        }
    }

    private TagInfo GetBoundTag(ITypeSymbol resultType, ISymbol member, IOperation? instance, ImmutableArray<IArgumentOperation> arguments, int depth)
    {
        if (!ContainsTypeParameter(resultType))
            return TagInfo.None;

        var typeParameters = BindTypeParameters(member, instance, arguments, arguments.Length, depth);
        return ComputeTag(resultType, typeParameters);
    }

    /// <summary>
    /// Binds the type parameters of <paramref name="member"/> and of its containing types to the tags of the receiver and of the first
    /// <paramref name="argumentCount"/> arguments. The first binding of a type parameter wins.
    /// </summary>
    private Dictionary<ITypeParameterSymbol, TagInfo>? BindTypeParameters(ISymbol member, IOperation? instance, ImmutableArray<IArgumentOperation> arguments, int argumentCount, int depth)
    {
        if (depth > MaxDepth)
        {
            s_truncated = true;
            return null;
        }

        Dictionary<ITypeParameterSymbol, TagInfo>? typeParameters = null;
        var definition = member.OriginalDefinition;
        if (instance is not null && !member.IsStatic && definition.ContainingType is { } containingType && ContainsTypeParameter(containingType))
        {
            if (containingType.ExtensionParameter is not { } extensionParameter)
            {
                Bind(containingType, GetTag(instance, depth + 1), ref typeParameters);
            }
            else if (extensionParameter.Type is ITypeParameterSymbol || !IsString(instance))
            {
                // The type parameters of an extension block are bound by its receiver, like the ones of a method by its 'this' parameter
                Bind(extensionParameter.Type, GetTag(instance, depth + 1), ref typeParameters);
            }
        }

        // new List</* ValueTag=OrderId */ Guid>(values) expects values tagged OrderId
        if (arguments.Length > 0 && arguments[0].Parent is IObjectCreationOperation objectCreation && definition.ContainingType is { } createdType)
        {
            Bind(createdType, GetObjectCreationTypeArgumentTags(objectCreation), ref typeParameters);
        }

        for (var i = 0; i < argumentCount && i < arguments.Length; i++)
        {
            var argument = arguments[i];
            var parameter = argument.Parameter?.OriginalDefinition;
            if (parameter is null || !ContainsTypeParameter(parameter.Type))
                continue;

            var value = UnwrapDelegate(argument.Value);
            switch (value)
            {
                case IAnonymousFunctionOperation anonymousFunction:
                    // The returned values only matter when they bind a type parameter, e.g. Select(x => x.Id) but not Where(x => x.IsValid)
                    if (KnownTypes.GetDelegateType(parameter.Type)?.DelegateInvokeMethod is { } invokeMethod && ContainsTypeParameter(invokeMethod.ReturnType))
                    {
                        Bind(invokeMethod.ReturnType, GetAnonymousFunctionReturnTags(anonymousFunction, depth + 1), ref typeParameters);
                    }

                    break;

                case IMethodReferenceOperation methodReference:
                    if (KnownTypes.GetDelegateType(parameter.Type)?.DelegateInvokeMethod is { } methodReferenceInvokeMethod)
                    {
                        Bind(methodReferenceInvokeMethod.ReturnType, GetDeclaredTags(methodReference.Method), ref typeParameters);
                    }

                    break;

                // The tags of a string describe the string, not the characters of the IEnumerable<char> parameter
                case { } when parameter.Type is not ITypeParameterSymbol && IsString(value):
                    break;

                // objects.Append(orderId) is still a collection of values of different kinds
                case { } when parameter.Type is ITypeParameterSymbol && IsConvertedToObject(argument.Value):
                    break;

                default:
                    Bind(parameter.Type, GetTag(argument.Value, depth + 1), ref typeParameters);
                    break;
            }
        }

        return typeParameters;
    }

    private void Bind(ITypeSymbol type, TagInfo tags, ref Dictionary<ITypeParameterSymbol, TagInfo>? typeParameters)
    {
        if (tags.IsEmpty)
            return;

        switch (type)
        {
            case ITypeParameterSymbol typeParameter:
                typeParameters ??= new(SymbolEqualityComparer.Default);
                if (!typeParameters.ContainsKey(typeParameter))
                {
                    typeParameters.Add(typeParameter, tags);
                }

                break;

            case IArrayTypeSymbol arrayType:
                Bind(arrayType.ElementType, tags, ref typeParameters);
                break;

            case INamedTypeSymbol namedType when KnownTypes.IsKeyValuePair(namedType):
                Bind(namedType.TypeArguments[0], tags.GetKey(), ref typeParameters);
                Bind(namedType.TypeArguments[1], tags.GetValue(), ref typeParameters);
                break;

            case INamedTypeSymbol namedType when KnownTypes.TryGetWrappedType(namedType, out var wrappedType):
                Bind(wrappedType, tags, ref typeParameters);
                break;
        }
    }

    private TagInfo ComputeTag(ITypeSymbol type, Dictionary<ITypeParameterSymbol, TagInfo>? typeParameters)
    {
        if (typeParameters is null)
            return TagInfo.None;

        switch (type)
        {
            case ITypeParameterSymbol typeParameter:
                return typeParameters.TryGetValue(typeParameter, out var tags) ? tags : TagInfo.None;

            case IArrayTypeSymbol arrayType:
                return ComputeTag(arrayType.ElementType, typeParameters);

            case INamedTypeSymbol namedType when KnownTypes.IsKeyValuePair(namedType):
                return TagInfo.KeyValue(ComputeTag(namedType.TypeArguments[0], typeParameters), ComputeTag(namedType.TypeArguments[1], typeParameters));

            case INamedTypeSymbol namedType when KnownTypes.TryGetWrappedType(namedType, out var wrappedType):
                return ComputeTag(wrappedType, typeParameters);

            default:
                return TagInfo.None;
        }
    }

    public static bool ContainsTypeParameter(ITypeSymbol? type)
    {
        switch (type)
        {
            case ITypeParameterSymbol:
                return true;

            case IArrayTypeSymbol arrayType:
                return ContainsTypeParameter(arrayType.ElementType);

            case INamedTypeSymbol namedType:
                foreach (var typeArgument in namedType.TypeArguments)
                {
                    if (ContainsTypeParameter(typeArgument))
                        return true;
                }

                return ContainsTypeParameter(namedType.ContainingType);

            default:
                return false;
        }
    }

    /// <summary>
    /// Returns whether an operator is a built-in arithmetic operator on numbers, which keeps the tag of its operands.
    /// Other operators, such as <c>DateTime - DateTime</c>, create a value of another kind.
    /// </summary>
    public static bool IsBuiltInNumericOperator(IMethodSymbol? operatorMethod, ITypeSymbol? resultType)
    {
        if (resultType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType)
        {
            resultType = nullableType.TypeArguments[0];
        }

        if (resultType?.SpecialType is not (SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal or SpecialType.System_IntPtr or SpecialType.System_UIntPtr))
        {
            // Int128, UInt128, Half, and BigInteger are numbers of the framework whose operators are methods
            return resultType is INamedTypeSymbol namedType && operatorMethod is not null &&
                SymbolEqualityComparer.Default.Equals(operatorMethod.ContainingType, namedType) &&
                IsFrameworkNumberType(namedType);
        }

        // decimal operators are exposed as methods of System.Decimal
        return operatorMethod is null || operatorMethod.ContainingType.SpecialType == resultType.SpecialType;
    }

    private static bool IsFrameworkNumberType(INamedTypeSymbol type)
    {
        if (type.ContainingNamespace is not { Name: "System" or "Numerics" } ns || ns.ContainingNamespace is not { } parent ||
            !(ns.Name is "System" ? parent.IsGlobalNamespace : parent is { Name: "System", ContainingNamespace.IsGlobalNamespace: true }))
        {
            return false;
        }

        foreach (var @interface in type.AllInterfaces)
        {
            if (@interface is { MetadataName: "INumberBase`1", ContainingNamespace: { Name: "Numerics", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } })
                return true;
        }

        return false;
    }

    private static bool IsString(IOperation operation)
    {
        return operation.UnwrapImplicitConversions().Type?.SpecialType is SpecialType.System_String;
    }

    /// <summary>
    /// Returns whether a value of another type is implicitly converted to <see langword="object"/> or <see langword="dynamic"/>.
    /// </summary>
    private static bool IsConvertedToObject(IOperation value)
    {
        return IsObjectOrDynamic(value.Type) && value.UnwrapImplicitConversions().Type is { } type && !IsObjectOrDynamic(type);
    }

    private static bool IsObjectOrDynamic(ITypeSymbol? type)
    {
        return type is { SpecialType: SpecialType.System_Object } or { TypeKind: TypeKind.Dynamic };
    }

    /// <summary>
    /// The tags declared by <c>[assembly: ValueTag(typeof(Type), "Member", "Tag")]</c> attributes.
    /// </summary>
    private sealed class ExternalTags
    {
        public Dictionary<(ITypeSymbol Type, string MemberName), TagInfo> Tags { get; } = new(ExternalTagKeyComparer.Instance);

        public HashSet<string> MemberNames { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The tags of an operation, and whether they are complete.
    /// </summary>
    /// <param name="Tags">The tags of the operation.</param>
    /// <param name="Budget">The depth that was left when the tags were computed, or <see cref="int.MaxValue"/> when the computation did not reach <see cref="MaxDepth"/>.</param>
    private sealed record OperationTagResult(TagInfo Tags, int Budget);

    private sealed class OperationTagCache
    {
        // Replaced as a whole, so a concurrent reader sees either result. A stale read only computes the tags again.
        public OperationTagResult? Result { get; set; }
    }

    private sealed class ExternalTagKeyComparer : IEqualityComparer<(ITypeSymbol Type, string MemberName)>
    {
        public static readonly ExternalTagKeyComparer Instance = new();

        public bool Equals((ITypeSymbol Type, string MemberName) x, (ITypeSymbol Type, string MemberName) y)
        {
            return SymbolEqualityComparer.Default.Equals(x.Type, y.Type) && string.Equals(x.MemberName, y.MemberName, StringComparison.Ordinal);
        }

        public int GetHashCode((ITypeSymbol Type, string MemberName) obj)
        {
            return (SymbolEqualityComparer.Default.GetHashCode(obj.Type) * 397) ^ StringComparer.Ordinal.GetHashCode(obj.MemberName);
        }
    }
}
