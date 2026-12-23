namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// Generates the JavaScript binding of a class: a source generator adds a static <c>JsClass</c> property to the class,
/// which <see cref="JsRealm.GetClass(JsClass)"/> turns into a JavaScript class. The class and its containing types must be
/// <see langword="partial"/>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>The public constructor is the constructor of the JavaScript class (see <see cref="JsConstructorAttribute"/> when there are several); an abstract class, or a class without public constructor, cannot be created by the scripts.</description></item>
/// <item><description>The public instance methods, properties and fields are the methods and accessors of the prototype; the static ones are properties of the constructor.</description></item>
/// <item><description>A static class is a plain object whose properties are its static members, as <c>Math</c>.</description></item>
/// <item><description>The public members of the base classes that are not exported are members of the class, except the ones of the classes of .NET (see <see cref="BaseClassMembers"/>).</description></item>
/// <item><description>The names are converted to camelCase: use <see cref="JsNameAttribute"/> to choose another name, and <see cref="JsIgnoreAttribute"/> to hide a member.</description></item>
/// </list>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class JsExportAttribute : Attribute
{
    /// <summary>Gets or sets the name of the JavaScript class. The default is the name of the .NET class.</summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the base classes whose public members are exposed as members of the class. It applies to the base classes
    /// that are not marked with <see cref="JsExportAttribute"/>, up to the first one that is.
    /// </summary>
    public JsBaseClassMembers BaseClassMembers { get; set; }
}

/// <summary>The non-exported base classes whose public members are exposed by a class marked with <see cref="JsExportAttribute"/>.</summary>
/// <remarks>
/// A member of a base class in another assembly that cannot be exposed (its type is not supported, or it has overloads) is
/// left out of the JavaScript class. An override with <see cref="JsNameAttribute"/> is always exposed.
/// </remarks>
public enum JsBaseClassMembers
{
    /// <summary>
    /// The members of all the base classes, except the ones of .NET: the classes of the other assemblies whose namespace is
    /// <c>System</c> or <c>Microsoft</c>, or starts with one of them. The scripts do not see the stack trace of an exception.
    /// </summary>
    Default = 0,

    /// <summary>Only the members of the class itself.</summary>
    None = 1,

    /// <summary>The members of all the base classes, including the ones of .NET.</summary>
    All = 2,
}

/// <summary>Sets the JavaScript name of a member of a class marked with <see cref="JsExportAttribute"/>, instead of its camelCase name.</summary>
/// <remarks>
/// On an override, the attribute names the member of the base class, unless an exported base class exposes the member under
/// another name: the source generator then reports an error, and the attribute must be on the member of the base class.
/// </remarks>
/// <param name="name">The JavaScript name of the member.</param>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
public sealed class JsNameAttribute(string name) : Attribute
{
    /// <summary>Gets the JavaScript name of the member.</summary>
    public string Name { get; } = name;
}

/// <summary>Hides a public member of a class marked with <see cref="JsExportAttribute"/>, or an accessor of a property, from the scripts.</summary>
/// <remarks>
/// On an override, the attribute hides the member of the base class, unless an exported base class exposes the member on its
/// own prototype: the source generator then reports an error, and the attribute must be on the member of the base class.
/// </remarks>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
public sealed class JsIgnoreAttribute : Attribute
{
}

/// <summary>
/// Selects the constructor of the JavaScript class of a class marked with <see cref="JsExportAttribute"/>, when it has several
/// public constructors or when the constructor is not public: the scripts can call a constructor marked with this attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
public sealed class JsConstructorAttribute : Attribute
{
}
