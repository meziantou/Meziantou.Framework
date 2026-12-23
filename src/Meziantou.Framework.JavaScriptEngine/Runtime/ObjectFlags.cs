namespace Meziantou.Framework.JavaScriptEngine;

[Flags]
internal enum ObjectFlags
{
    None = 0,

    /// <summary>[[Extensible]]</summary>
    Extensible = 1 << 0,

    /// <summary>The [[SetPrototypeOf]] of an immutable prototype exotic object (https://tc39.es/ecma262/#sec-immutable-prototype-exotic-objects).</summary>
    ImmutablePrototype = 1 << 1,

    /// <summary>[[IsHTMLDDA]] (https://tc39.es/ecma262/#sec-IsHTMLDDA-internal-slot): typeof is "undefined", ToBoolean is false, == null.</summary>
    IsHtmlDda = 1 << 2,

    /// <summary>The object has a [[Call]] internal method.</summary>
    Callable = 1 << 3,

    /// <summary>The object has a [[Construct]] internal method.</summary>
    Constructor = 1 << 4,

    /// <summary>Some own properties whose key is an array index are in the property table (not in the dense elements).</summary>
    IndexedProperties = 1 << 5,

    /// <summary>The object overrides [[GetOwnProperty]], [[Get]], [[Set]], [[HasProperty]] or [[DefineOwnProperty]]: the fast paths do not apply.</summary>
    Exotic = 1 << 6,

    /// <summary>The object is a class constructor (calling it throws a TypeError).</summary>
    ClassConstructor = 1 << 7,

    /// <summary>An inline cache remembers the position of an own property of the object: a removal or a reconfiguration of a property (which may move the others) invalidates the inline caches.</summary>
    InlineCacheHolder = 1 << 8,

    /// <summary>An inline cache depends on the absence of a property in the object (it is in the prototype chain of a lookup): any change of its properties or of its prototype invalidates the inline caches.</summary>
    InlineCachePrototype = 1 << 9,

    /// <summary>HostEnsureCanAddPrivateElement(O) throws a TypeError for the object (e.g. a WindowProxy or a Location object of a browser).</summary>
    RejectsPrivateElements = 1 << 10,

    /// <summary>
    /// With <see cref="Exotic"/>: the internal methods are only exotic for the keys that are array indices (a host object
    /// whose other properties are ordinary, e.g. a legacy platform object without named properties).
    /// </summary>
    OrdinaryNonIndexProperties = 1 << 11,

    /// <summary>The object only calls another function (a bound function, or a built-in with a <see cref="CallForwarding"/>): the interpreter can call this function itself.</summary>
    ForwardsCalls = 1 << 12,
}
