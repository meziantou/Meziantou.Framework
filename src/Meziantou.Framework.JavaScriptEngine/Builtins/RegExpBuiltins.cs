using System.Globalization;
using System.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>RegExp (https://tc39.es/ecma262/#sec-regexp-regular-expression-objects), with the legacy RegExp features of Annex B.</summary>
internal static class RegExpBuiltins
{
    private static readonly PropertyKey LastIndexKey = JsRegExpObject.LastIndexKey;

    // The capture slots of the matches whose slots are read right after the match, before any code of the script runs
    // (test, search, match with the global flag, split): one array per thread instead of one per match
    [ThreadStatic]
    private static int[]? s_scratchCaptures;
    private static readonly PropertyKey ExecKey = new("exec");
    private static readonly PropertyKey FlagsKey = new("flags");
    private static readonly PropertyKey SourceKey = new("source");
    private static readonly PropertyKey IndexKey = new("index");
    private static readonly PropertyKey InputKey = new("input");
    private static readonly PropertyKey GroupsKey = new("groups");
    private static readonly PropertyKey IndicesKey = new("indices");
    private static readonly PropertyKey ConstructorKey = new("constructor");
    private static readonly PropertyKey ZeroKey = new(0u);

    /// <summary>
    /// The accessors of %RegExp.prototype% that ToString(Get(R, "flags")) runs for a RegExp instance: "flags", then the
    /// flags that its getter reads, in its order (which is the order of the bits of <see cref="RegExpFlags"/>).
    /// </summary>
    internal static readonly PropertyKey[] FlagAccessorKeys = ["flags", "hasIndices", "global", "ignoreCase", "multiline", "dotAll", "unicode", "unicodeSets", "sticky"];

    // The values of get RegExp.prototype.flags, by value of the 8 flags (created on first use)
    private static readonly string?[] FlagsStrings = new string?[256];

    private static readonly BuiltinMethodTable PrototypeMethods =
    [
        new(WellKnownSymbols.Match, 1, SymbolMatch),
        new(WellKnownSymbols.MatchAll, 1, SymbolMatchAll),
    ];

    private static readonly BuiltinMethodTable PrototypeMethods2 =
    [
        new(WellKnownSymbols.Replace, 2, SymbolReplace),
        new(WellKnownSymbols.Search, 1, SymbolSearch),
    ];

    private static readonly BuiltinMethodTable PrototypeMethods3 =
    [
        new("test", 1, Test),
        new("toString", 0, ToString),
    ];

    public static (JsFunction Constructor, JsObject Prototype, JsFunction Exec, JsObject IteratorPrototype, AccessorPair[] FlagAccessors) Initialize(Intrinsics intrinsics)
    {
        var realm = intrinsics.Realm;
        var prototype = new JsObject(intrinsics.ObjectPrototype);
        var constructor = realm.CreateBuiltinFunction("RegExp", 2, Construct, isConstructor: true);

        // length, name, prototype, escape and Symbol.species
        constructor.UsePropertyTable(5 + LegacyAccessors.Length);
        constructor.DefineBuiltIn("prototype", prototype, PropertyFlags.None);
        prototype.DefineBuiltIn(ConstructorKey, constructor);

        realm.DefineMethod(constructor, "escape", 1, Escape);
        realm.DefineAccessor(constructor, WellKnownSymbols.Species, GetSpecies, setter: null);
        DefineLegacyAccessors(realm, constructor);

        var exec = realm.DefineEagerMethod(prototype, "exec", 1, Exec);
        var dotAll = realm.DefineAccessor(prototype, "dotAll", (f, t, _, _) => HasFlag(f, t, 's'), setter: null);
        var flags = realm.DefineAccessor(prototype, "flags", GetFlags, setter: null);
        var global = realm.DefineAccessor(prototype, "global", (f, t, _, _) => HasFlag(f, t, 'g'), setter: null);
        var hasIndices = realm.DefineAccessor(prototype, "hasIndices", (f, t, _, _) => HasFlag(f, t, 'd'), setter: null);
        var ignoreCase = realm.DefineAccessor(prototype, "ignoreCase", (f, t, _, _) => HasFlag(f, t, 'i'), setter: null);
        realm.DefineMethods(prototype, PrototypeMethods);
        var multiline = realm.DefineAccessor(prototype, "multiline", (f, t, _, _) => HasFlag(f, t, 'm'), setter: null);
        realm.DefineMethods(prototype, PrototypeMethods2);
        realm.DefineAccessor(prototype, "source", GetSource, setter: null);
        realm.DefineMethod(prototype, WellKnownSymbols.Split, 2, SymbolSplit);
        var sticky = realm.DefineAccessor(prototype, "sticky", (f, t, _, _) => HasFlag(f, t, 'y'), setter: null);
        realm.DefineMethods(prototype, PrototypeMethods3);
        var unicode = realm.DefineAccessor(prototype, "unicode", (f, t, _, _) => HasFlag(f, t, 'u'), setter: null);
        var unicodeSets = realm.DefineAccessor(prototype, "unicodeSets", (f, t, _, _) => HasFlag(f, t, 'v'), setter: null);
        realm.DefineMethod(prototype, "compile", 2, Compile);

        var iteratorPrototype = new JsObject(intrinsics.IteratorPrototype);
        realm.DefineMethod(iteratorPrototype, "next", 0, IteratorNext);
        iteratorPrototype.DefineBuiltIn(WellKnownSymbols.ToStringTag, "RegExp String Iterator", PropertyFlags.Configurable);


        // In the order of FlagAccessorKeys
        AccessorPair[] flagAccessors = [flags, hasIndices, global, ignoreCase, multiline, dotAll, unicode, unicodeSets, sticky];
        return (constructor, prototype, exec, iteratorPrototype, flagAccessors);
    }

    /// <summary>
    /// ToString(Get(R, "flags")). The flags of a RegExp instance are read from the object when the getters would return
    /// them without running other code (see <see cref="TryGetIntactFlags"/>).
    /// </summary>
    private static string GetFlagsString(JsObject regexp)
    {
        if (TryGetIntactFlags(regexp, out var flags))
            return FlagsStrings[(int)flags] ??= ToFlagsString(flags);

        return JsOperations.ToString(regexp.Get(FlagsKey));
    }

    /// <summary>
    /// Gets the flags of a RegExp instance whose "flags" property is read by the built-in getters: it has no own property
    /// but lastIndex, its prototype is %RegExp.prototype% of its realm, and the accessors of the flags of this prototype are
    /// the built-in ones (<see cref="Intrinsics.IsRegExpFlagsIntact"/>).
    /// </summary>
    private static bool TryGetIntactFlags(JsObject regexp, out RegExpFlags flags)
    {
        if (regexp is JsRegExpObject { Matcher: not null } candidate && candidate.GetOwnPropertyCount() == 1)
        {
            var intrinsics = candidate.Realm.Intrinsics;
            if (ReferenceEquals(candidate.PrototypeSlot, intrinsics.RegExpPrototype) && intrinsics.IsRegExpFlagsIntact())
            {
                flags = candidate.RecordFlags;
                return true;
            }
        }

        flags = default;
        return false;
    }

    /// <summary>Formats the flags as get RegExp.prototype.flags does: "dgimsuvy" order.</summary>
    private static string ToFlagsString(RegExpFlags flags)
    {
        Span<char> result = stackalloc char[8];
        var length = 0;
        foreach (var flag in "dgimsuvy")
        {
            if ((flags & RegExpFlagsExtensions.FromChar(flag)) != 0)
            {
                result[length++] = flag;
            }
        }

        return new string(result[..length]);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Creation (https://tc39.es/ecma262/#sec-abstract-operations-for-regexp-creation)
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>RegExpCreate(P, F) in a realm for a regular expression literal (each evaluation creates an object).</summary>
    public static JsRegExpObject RegExpCreate(JsRealm realm, Compiler.RegExpLiteralSite site)
    {
        JsRegExpObject obj;
        var program = site.Program;
        if (program is null)
        {
            obj = new JsRegExpObject(realm.Intrinsics.RegExpPrototype, realm, legacyFeaturesEnabled: true);
            ThrowCompletion.ThrowIfError(Initialize(obj, site.Pattern, site.Flags));
            site.Program = obj.Matcher;
            return obj;
        }

        // The pattern was compiled by a previous evaluation. The lastIndex of the new object is writable: Set(obj, "lastIndex", 0) only stores the value.
        obj = new JsRegExpObject(realm.Intrinsics.RegExpPrototype, realm, legacyFeaturesEnabled: true, lastIndex: 0);
        obj.Initialize(site.Pattern, site.Flags, site.ParsedFlags, program);
        return obj;
    }

    /// <summary>RegExpCreate(P, F) in the current realm.</summary>
    public static JsRegExpObject RegExpCreate(JsValue pattern, JsValue flags)
    {
        var realm = CurrentRealm;
        var obj = new JsRegExpObject(realm.Intrinsics.RegExpPrototype, realm, legacyFeaturesEnabled: true);
        ThrowCompletion.ThrowIfError(Initialize(obj, pattern, flags));
        return obj;
    }

    private static JsRealm CurrentRealm => JsEngine.Current!.CurrentRealm!;

    /// <summary>RegExpAlloc(newTarget)</summary>
    private static JsRegExpObject Alloc(JsObject newTarget)
    {
        var prototype = ObjectOperations.GetPrototypeFromConstructor(newTarget, i => i.RegExpPrototype);
        var realm = CurrentRealm;
        return new JsRegExpObject(prototype, realm, ReferenceEquals(newTarget, realm.Intrinsics.RegExp));
    }

    /// <summary>RegExpInitialize(obj, pattern, flags): the object, or the <see cref="ThrowCompletion"/> of the SyntaxError.</summary>
    private static JsValue Initialize(JsRegExpObject obj, JsValue pattern, JsValue flags)
    {
        var patternText = pattern.IsUndefined ? "" : JsOperations.ToString(pattern);
        var flagsText = flags.IsUndefined ? "" : JsOperations.ToString(flags);
        return Initialize(obj, patternText, flagsText);
    }

    private static JsValue Initialize(JsRegExpObject obj, string pattern, string flags)
    {
        if (!RegExpFlagsExtensions.TryParse(flags, out var parsedFlags))
            return ThrowHelper.ReturnSyntaxError($"Invalid regular expression flags '{TruncateForMessage(flags)}'");

        var program = RegExpProgramCache.Shared.GetOrCompile(pattern, parsedFlags, out var error);
        if (program is null)
            return ThrowHelper.ReturnSyntaxError($"Invalid regular expression: /{TruncateForMessage(pattern)}/{flags}: {error}");

        obj.Initialize(pattern, flags, parsedFlags, program);
        obj.Set(LastIndexKey, 0, throwOnFailure: true);
        return obj;
    }

    /// <summary>
    /// Gets a pattern or flags to include in an error message: the start of a long one, as a message with a string of the
    /// maximum length could not be created.
    /// </summary>
    internal static string TruncateForMessage(string value)
    {
        const int MaxLength = 1000;
        return value.Length <= MaxLength ? value : string.Concat(value.AsSpan(0, MaxLength), "...");
    }

    /// <summary>IsRegExp(argument)</summary>
    public static bool IsRegExp(JsValue argument)
    {
        if (argument.Cell is not JsObject obj)
            return false;

        var matcher = obj.Get(new PropertyKey(WellKnownSymbols.Match));
        if (!matcher.IsUndefined)
            return JsOperations.ToBoolean(matcher);

        return obj is JsRegExpObject;
    }

    /// <summary>RegExp(pattern, flags)</summary>
    private static JsValue Construct(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var pattern = arguments.Length > 0 ? arguments[0] : default;
        var flags = arguments.Length > 1 ? arguments[1] : default;
        var patternIsRegExp = IsRegExp(pattern);
        if (newTarget is null)
        {
            newTarget = function;
            if (patternIsRegExp && flags.IsUndefined)
            {
                var patternConstructor = pattern.AsObject().Get(ConstructorKey);
                if (patternConstructor.Cell == newTarget)
                    return pattern;
            }
        }

        JsValue source;
        if (pattern.Cell is JsRegExpObject regexp)
        {
            source = regexp.OriginalSource;
            if (flags.IsUndefined)
            {
                flags = regexp.OriginalFlags;
            }
        }
        else if (patternIsRegExp)
        {
            var obj = pattern.AsObject();
            source = obj.Get(SourceKey);
            if (flags.IsUndefined)
            {
                flags = obj.Get(FlagsKey);
            }
        }
        else
        {
            source = pattern;
        }

        var result = Alloc(newTarget);
        return Initialize(result, source, flags);
    }

    /// <summary>get RegExp[%Symbol.species%]</summary>
    private static JsValue GetSpecies(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget) => thisValue;

    /// <summary>RegExp.escape(string)</summary>
    private static JsValue Escape(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var value = arguments.Length > 0 ? arguments[0] : default;
        if (!value.IsString)
            return ThrowHelper.ReturnTypeError("RegExp.escape requires a string");

        // The result can be 6 times longer than the string: it grows with the checks of the limits and of the length
        var text = value.AsString();
        var builder = new StringBuilder(Math.Min(text.Length, MaxInitialCapacity) * 2);
        var nextCheck = 0;
        for (var i = 0; i < text.Length; i++)
        {
            CheckBuilder(builder, i, ref nextCheck);
            int codePoint = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                codePoint = char.ConvertToUtf32(text[i], text[i + 1]);
            }

            if (builder.Length == 0 && (char.IsAsciiDigit(text[i]) || char.IsAsciiLetter(text[i])))
            {
                // A leading digit or letter is escaped, so that the result can follow \0, \1 or \c
                builder.Append("\\x").Append(codePoint.ToString("x2", CultureInfo.InvariantCulture));
            }
            else
            {
                EncodeForRegExpEscape(builder, codePoint);
            }

            if (codePoint > 0xFFFF)
            {
                i++;
            }
        }

        StringOperations.CheckLength(builder.Length);
        return builder.ToString();
    }

    // The initial capacity of the builders whose final length is unknown
    private const int MaxInitialCapacity = 1024;

    /// <summary>
    /// Checks the length of a string built one character of the input at a time, and the limits of the running script,
    /// every few hundreds of characters.
    /// </summary>
    /// <param name="builder">The string.</param>
    /// <param name="index">The index of the character of the input.</param>
    /// <param name="nextCheck">The index of the next check, 0 at the start.</param>
    private static void CheckBuilder(StringBuilder builder, int index, ref int nextCheck)
    {
        const int Interval = 512;
        if (index >= nextCheck)
        {
            nextCheck = index + Interval;
            StringOperations.CheckLength(builder.Length);
            JsEngine.CountCurrentWork(Interval);
        }
    }

    /// <summary>EncodeForRegExpEscape(codePoint)</summary>
    private static void EncodeForRegExpEscape(StringBuilder builder, int codePoint)
    {
        if (codePoint is '^' or '$' or '\\' or '.' or '*' or '+' or '?' or '(' or ')' or '[' or ']' or '{' or '}' or '|' or '/')
        {
            builder.Append('\\').Append((char)codePoint);
            return;
        }

        var controlEscape = codePoint switch
        {
            '\t' => 't',
            '\n' => 'n',
            '\v' => 'v',
            '\f' => 'f',
            '\r' => 'r',
            _ => '\0',
        };

        if (controlEscape != '\0')
        {
            builder.Append('\\').Append(controlEscape);
            return;
        }

        if (",-=<>#&!%:;@~'`\"".Contains((char)codePoint, StringComparison.Ordinal) && codePoint < 0x80
            || IsWhiteSpaceOrLineTerminator(codePoint)
            || codePoint is >= 0xD800 and <= 0xDFFF)
        {
            if (codePoint <= 0xFF)
            {
                builder.Append("\\x").Append(codePoint.ToString("x2", CultureInfo.InvariantCulture));
                return;
            }

            if (codePoint > 0xFFFF)
            {
                var value = char.ConvertFromUtf32(codePoint);
                builder.Append("\\u").Append(((int)value[0]).ToString("x4", CultureInfo.InvariantCulture));
                builder.Append("\\u").Append(((int)value[1]).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                builder.Append("\\u").Append(codePoint.ToString("x4", CultureInfo.InvariantCulture));
            }

            return;
        }

        if (codePoint > 0xFFFF)
        {
            builder.Append(char.ConvertFromUtf32(codePoint));
        }
        else
        {
            builder.Append((char)codePoint);
        }
    }

    private static bool IsWhiteSpaceOrLineTerminator(int codePoint)
    {
        return codePoint is '\t' or '\v' or '\f' or '\uFEFF' or '\n' or '\r' or '\u2028' or '\u2029'
            || (codePoint <= 0xFFFF && UnicodeProperties.GetGeneralCategory(codePoint) == UnicodeCategory.SpaceSeparator);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Matching (https://tc39.es/ecma262/#sec-regexp-abstract-operations)
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>RegExp.prototype.exec(string)</summary>
    private static JsValue Exec(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsRegExpObject { Matcher: not null } regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype.exec requires that 'this' be a RegExp object");

        return BuiltinExec(function.Realm, regexp, JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default));
    }

    /// <summary>RegExpBuiltinExec(R, S)</summary>
    /// <param name="realm">The realm of the exec function.</param>
    /// <param name="regexp">R</param>
    /// <param name="input">S</param>
    private static JsValue BuiltinExec(JsRealm realm, JsRegExpObject regexp, JsString input)
    {
        var captures = BuiltinExecCore(realm, regexp, input);
        if (captures is null)
            return JsValue.Null;

        // No code of the script ran since the match: the matcher is the one that produced the captures
        return CreateMatchResult(realm, regexp, input, captures);
    }

    /// <summary>RegExpBuiltinExec(R, S) without creating the result array: the capture slots, or null.</summary>
    /// <param name="currentRealm">The current realm: the realm of the exec function.</param>
    /// <param name="regexp">R</param>
    /// <param name="input">S</param>
    /// <param name="scratch">
    /// Whether the slots can be written to the array of the thread (<see cref="GetScratchCaptures"/>): the caller reads
    /// them before the next match, and does not keep them.
    /// </param>
    private static int[]? BuiltinExecCore(JsRealm currentRealm, JsRegExpObject regexp, JsString input, bool scratch = false)
    {
        var length = input.Length;
        var lastIndex = JsOperations.ToLength(regexp.Get(LastIndexKey));
        var flags = regexp.RecordFlags;
        var global = (flags & RegExpFlags.Global) != 0;
        var sticky = (flags & RegExpFlags.Sticky) != 0;
        if (!global && !sticky)
        {
            lastIndex = 0;
        }

        int[]? captures = null;
        if (lastIndex <= length)
        {
            var matcher = regexp.Matcher!;
            captures = matcher.Exec(input, (int)lastIndex, sticky, JsEngine.Current, scratch ? GetScratchCaptures(matcher) : null);
        }

        if (captures is null)
        {
            if (global || sticky)
            {
                regexp.Set(LastIndexKey, 0, throwOnFailure: true);
            }

            return null;
        }

        if (global || sticky)
        {
            regexp.Set(LastIndexKey, captures[1], throwOnFailure: true);
        }

        UpdateLegacyStaticProperties(currentRealm, regexp, input, captures);
        return captures;
    }

    private static int[] GetScratchCaptures(RegExpProgram program)
    {
        var captures = s_scratchCaptures;
        if (captures is null || captures.Length != program.SlotCount)
        {
            captures = new int[program.SlotCount];
            if (captures.Length <= RegExpRunner.MaxCachedSlotCount)
            {
                s_scratchCaptures = captures;
            }
        }

        return captures;
    }

    /// <summary>The legacy static properties of %RegExp% follow the successful matches of the regular expressions of its realm.</summary>
    private static void UpdateLegacyStaticProperties(JsRealm currentRealm, JsRegExpObject regexp, JsString input, int[] captures)
    {
        if (ReferenceEquals(currentRealm, regexp.Realm))
        {
            if (regexp.LegacyFeaturesEnabled)
            {
                currentRealm.Intrinsics.RegExpLegacyStatics.Update(input, captures);
            }
            else
            {
                currentRealm.Intrinsics.RegExpLegacyStatics.Invalidate();
            }
        }
    }

    /// <summary>The Array RegExpBuiltinExec returns: the captures, index, input, groups and indices.</summary>
    /// <param name="realm">The realm of the exec function.</param>
    /// <param name="regexp">R</param>
    /// <param name="input">S</param>
    /// <param name="captures">The capture slots of the match.</param>
    private static JsArray CreateMatchResult(JsRealm realm, JsRegExpObject regexp, JsString input, int[] captures)
    {
        var program = regexp.Matcher!;
        var groupCount = captures.Length / 2;
        var array = new JsArray(realm.Intrinsics.ArrayPrototype);
        var groupProperties = program.GroupProperties;
        var groupValues = program.HasNamedGroups ? new JsValue[program.GroupPropertyKeys.Length] : null;
        for (var i = 0; i < groupCount; i++)
        {
            var value = GetCapture(input, captures, i);
            array.Push(value);

            // A name of several groups gets the value of the group that participates in the match, if any
            if (groupValues is not null && groupProperties[i] is var property and >= 0 && !value.IsUndefined)
            {
                groupValues[property] = value;
            }
        }

        // The properties of A in the order of RegExpBuiltinExec (index, input, groups, indices), all created by
        // CreateDataProperty on a new array: the array gets the shape of these properties at once
        var hasIndices = (regexp.RecordFlags & RegExpFlags.HasIndices) != 0;
        var engine = realm.Engine;
        var shape = hasIndices ? engine.RegExpMatchWithIndicesShape : engine.RegExpMatchShape;
        var slots = new JsValue[shape.GetSlotsLength(0)];
        slots[0] = captures[0];
        slots[1] = JsValue.FromJsString(input);
        slots[2] = groupValues is null ? JsValue.Undefined : CreateGroupsObject(engine, regexp, program, groupValues);
        if (hasIndices)
        {
            slots[3] = MakeMatchIndicesIndexPairArray(realm, regexp, program, captures);
        }

        array.InitializeProperties(shape, slots);
        return array;
    }

    /// <summary>Creates the shape of the arrays RegExpBuiltinExec returns (see <see cref="JsEngine.RegExpMatchShape"/>).</summary>
    internal static Shape CreateMatchResultShape(ShapeRoots roots, bool hasIndices)
    {
        var shape = AddMatchResultProperty(roots.GetRoot(ShapeKind.Array), IndexKey);
        shape = AddMatchResultProperty(shape, InputKey);
        shape = AddMatchResultProperty(shape, GroupsKey);
        return hasIndices ? AddMatchResultProperty(shape, IndicesKey) : shape;

        static Shape AddMatchResultProperty(Shape shape, in PropertyKey key) => shape.AddProperty(key, PropertyFlags.Default) ?? throw new InvalidOperationException("The shape of a match result cannot be created");
    }

    /// <summary>
    /// Creates the groups object of a match (OrdinaryObjectCreate(null), then CreateDataPropertyOrThrow for each named
    /// group): <paramref name="values"/> has the value of each property of <see cref="RegExpProgram.GroupPropertyKeys"/>,
    /// and becomes the slots of the object.
    /// </summary>
    private static JsObject CreateGroupsObject(JsEngine engine, JsRegExpObject regexp, RegExpProgram program, JsValue[] values)
    {
        var groups = new JsObject(prototype: null);
        if (GetGroupsShape(engine, regexp, program) is { } shape)
        {
            groups.InitializeProperties(shape, values);
        }
        else
        {
            // Too many names for a shape: the object uses a property table
            var keys = program.GroupPropertyKeys;
            for (var i = 0; i < keys.Length; i++)
            {
                groups.SetOwnSlot(keys[i], values[i], PropertyFlags.Default);
            }
        }

        return groups;
    }

    /// <summary>Gets the shape of the groups objects of a program (data properties in the order of <see cref="RegExpProgram.GroupPropertyKeys"/>), or null when the object must use a property table.</summary>
    private static Shape? GetGroupsShape(JsEngine engine, JsRegExpObject regexp, RegExpProgram program)
    {
        if (ReferenceEquals(regexp.GroupsShapeProgram, program))
            return regexp.GroupsShape;

        Shape? shape = engine.ShapeRoots.GetRoot(ShapeKind.Ordinary);
        foreach (var key in program.GroupPropertyKeys)
        {
            shape = shape.AddProperty(key, PropertyFlags.Default);
            if (shape is null)
                break;
        }

        regexp.GroupsShape = shape;
        regexp.GroupsShapeProgram = program;
        return shape;
    }

    /// <summary>MakeMatchIndicesIndexPairArray</summary>
    private static JsArray MakeMatchIndicesIndexPairArray(JsRealm realm, JsRegExpObject regexp, RegExpProgram program, int[] captures)
    {
        var groupCount = captures.Length / 2;
        var array = new JsArray(realm.Intrinsics.ArrayPrototype);
        var groupProperties = program.GroupProperties;
        var groupValues = program.HasNamedGroups ? new JsValue[program.GroupPropertyKeys.Length] : null;
        for (var i = 0; i < groupCount; i++)
        {
            var start = captures[i * 2];
            var end = captures[(i * 2) + 1];
            JsValue pair = start < 0 || end < 0 ? JsValue.Undefined : JsArray.Create(realm, [start, end]);
            array.Push(pair);
            if (groupValues is not null && groupProperties[i] is var property and >= 0 && !pair.IsUndefined)
            {
                groupValues[property] = pair;
            }
        }

        array.CreateDataPropertyOrThrow(GroupsKey, groupValues is null ? JsValue.Undefined : CreateGroupsObject(realm.Engine, regexp, program, groupValues));
        return array;
    }

    private static JsValue GetCapture(JsString input, int[] captures, int index)
    {
        var start = captures[index * 2];
        var end = captures[(index * 2) + 1];
        if (start < 0 || end < 0)
            return JsValue.Undefined;

        return JsValue.FromJsString(input.Slice(start, end - start));
    }

    /// <summary>RegExpExec(R, S)</summary>
    public static JsValue RegExpExec(JsObject regexp, JsString input)
    {
        if (TryGetBuiltinExec(regexp, out var builtin))
            return BuiltinExec(builtin.Realm, builtin, input);

        var exec = regexp.Get(ExecKey);
        if (exec.IsCallable)
        {
            var result = exec.AsObject().Call(regexp, [JsValue.FromJsString(input)]);
            if (!result.IsObject && !result.IsNull)
                return ThrowHelper.ThrowTypeError<JsValue>("The result of exec must be an object or null");

            return result;
        }

        if (regexp is not JsRegExpObject { Matcher: not null } regexpObject)
            return ThrowHelper.ThrowTypeError<JsValue>("RegExp exec method called on an incompatible receiver");

        return BuiltinExec(CurrentRealm, regexpObject, input);
    }

    /// <summary>
    /// Gets whether RegExpExec(R, S) would call the intrinsic exec of the current realm: the "exec" property of R is the
    /// one of %RegExp.prototype%, reached without running code. The match can then skip the creation of the result
    /// array.
    /// </summary>
    private static bool TryGetBuiltinExec(JsObject regexp, out JsRegExpObject builtin)
    {
        builtin = null!;
        if (regexp is not JsRegExpObject { Matcher: not null } candidate || !ReferenceEquals(candidate.Realm, CurrentRealm))
            return false;

        var intrinsics = candidate.Realm.Intrinsics;
        if (!ReferenceEquals(candidate.PrototypeSlot, intrinsics.RegExpPrototype) || candidate.GetOwnProperty(ExecKey, out _))
            return false;

        if (!intrinsics.RegExpPrototype.GetOwnProperty(ExecKey, out var descriptor) || !descriptor.IsDataDescriptor || descriptor.Value.Cell != intrinsics.RegExpPrototypeExec)
            return false;

        builtin = candidate;
        return true;
    }

    /// <summary>
    /// RegExpExec(R, S) when the intrinsic exec runs: the capture slots and the program that matched, or null; otherwise
    /// the result object. The program must be kept with the slots when code of the script can run before they are read:
    /// RegExp.prototype.compile changes the program of R.
    /// </summary>
    /// <param name="regexp">R</param>
    /// <param name="input">S</param>
    /// <param name="scratch">Whether the caller reads the capture slots before the next match, and does not keep them.</param>
    private static (int[]? Captures, RegExpProgram? Program, JsValue Result) RegExpExecRaw(JsObject regexp, JsString input, bool scratch = false)
    {
        if (TryGetBuiltinExec(regexp, out var builtin))
        {
            var captures = BuiltinExecCore(builtin.Realm, builtin, input, scratch);
            return captures is null ? (null, null, JsValue.Null) : (captures, builtin.Matcher, default);
        }

        return (null, null, RegExpExec(regexp, input));
    }

    /// <summary>AdvanceStringIndex(S, index, unicode)</summary>
    public static double AdvanceStringIndex(ReadOnlySpan<char> input, double index, bool unicode)
    {
        if (!unicode || index + 1 >= input.Length)
            return index + 1;

        var i = (int)index;
        return char.IsHighSurrogate(input[i]) && char.IsLowSurrogate(input[i + 1]) ? index + 2 : index + 1;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // RegExp.prototype
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>RegExpHasFlag(R, codeUnit)</summary>
    private static JsValue HasFlag(JsBuiltinFunction function, JsValue thisValue, char flag)
    {
        if (thisValue.Cell is not JsObject obj)
            return ThrowHelper.ThrowTypeError<JsValue>("RegExp flag getter called on a non-object");

        if (obj is not JsRegExpObject { Matcher: not null } regexp)
        {
            if (ReferenceEquals(obj, function.Realm.Intrinsics.RegExpPrototype))
                return JsValue.Undefined;

            return ThrowHelper.ThrowTypeError<JsValue>("RegExp flag getter called on an incompatible receiver");
        }

        return (regexp.RecordFlags & RegExpFlagsExtensions.FromChar(flag)) != 0;
    }

    /// <summary>get RegExp.prototype.flags</summary>
    private static JsValue GetFlags(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype.flags getter called on a non-object");

        if (TryGetIntactFlags(regexp, out var intactFlags))
            return FlagsStrings[(int)intactFlags] ??= ToFlagsString(intactFlags);

        Span<char> result = stackalloc char[8];
        var length = 0;
        foreach (var (name, flag) in (ReadOnlySpan<(string, char)>)[("hasIndices", 'd'), ("global", 'g'), ("ignoreCase", 'i'), ("multiline", 'm'), ("dotAll", 's'), ("unicode", 'u'), ("unicodeSets", 'v'), ("sticky", 'y')])
        {
            if (JsOperations.ToBoolean(regexp.Get(name)))
            {
                result[length++] = flag;
            }
        }

        return new string(result[..length]);
    }

    /// <summary>get RegExp.prototype.source</summary>
    private static JsValue GetSource(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject obj)
            return ThrowHelper.ReturnTypeError("RegExp.prototype.source getter called on a non-object");

        if (obj is not JsRegExpObject { Matcher: not null } regexp)
        {
            if (ReferenceEquals(obj, function.Realm.Intrinsics.RegExpPrototype))
                return "(?:)";

            return ThrowHelper.ReturnTypeError("RegExp.prototype.source getter called on an incompatible receiver");
        }

        return EscapeRegExpPattern(regexp.OriginalSource, regexp.RecordFlags);
    }

    /// <summary>EscapeRegExpPattern(P, F): escapes the slashes and the line terminators, so that "/" + P + "/" + F is a literal.</summary>
    public static string EscapeRegExpPattern(string pattern, RegExpFlags flags)
    {
        if (pattern.Length == 0)
            return "(?:)";

        if (pattern.AsSpan().IndexOfAny("/\n\r\u2028\u2029") < 0)
            return pattern;

        var unicodeSets = (flags & RegExpFlags.UnicodeSets) != 0;
        var builder = new StringBuilder(Math.Min(pattern.Length, MaxInitialCapacity) + 8);
        var classDepth = 0;
        var nextCheck = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            CheckBuilder(builder, i, ref nextCheck);
            var c = pattern[i];
            switch (c)
            {
                case '\\':
                    builder.Append(c);
                    if (i + 1 < pattern.Length)
                    {
                        i++;
                        AppendEscaped(builder, pattern[i], afterBackslash: true);
                    }

                    break;

                case '[':
                    if (classDepth == 0 || unicodeSets)
                    {
                        classDepth++;
                    }

                    builder.Append(c);
                    break;

                case ']':
                    if (classDepth > 0)
                    {
                        classDepth--;
                    }

                    builder.Append(c);
                    break;

                case '/' when classDepth == 0:
                    builder.Append("\\/");
                    break;

                default:
                    AppendEscaped(builder, c, afterBackslash: false);
                    break;
            }
        }

        StringOperations.CheckLength(builder.Length);
        return builder.ToString();

        static void AppendEscaped(StringBuilder builder, char c, bool afterBackslash)
        {
            var escape = c switch
            {
                '\n' => "n",
                '\r' => "r",
                '\u2028' => "u2028",
                '\u2029' => "u2029",
                _ => null,
            };

            if (escape is null)
            {
                builder.Append(c);
            }
            else
            {
                if (!afterBackslash)
                {
                    builder.Append('\\');
                }

                builder.Append(escape);
            }
        }
    }

    /// <summary>RegExp.prototype.test(S)</summary>
    private static JsValue Test(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype.test called on a non-object");

        var input = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var (captures, _, result) = RegExpExecRaw(regexp, input, scratch: true);
        return captures is not null || result.IsObject;
    }

    /// <summary>RegExp.prototype.toString()</summary>
    private static JsValue ToString(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype.toString called on a non-object");

        var pattern = JsOperations.ToString(regexp.Get(SourceKey));
        var flags = GetFlagsString(regexp);
        var length = 2L + pattern.Length + flags.Length;
        StringOperations.CheckLength(length);
        JsEngine.EnsureCurrentCanAllocate(length * sizeof(char));
        return "/" + pattern + "/" + flags;
    }

    /// <summary>RegExp.prototype.compile(pattern, flags) (Annex B, with the checks of the legacy RegExp features)</summary>
    private static JsValue Compile(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsRegExpObject { Matcher: not null } regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype.compile called on an incompatible receiver");

        if (!ReferenceEquals(CurrentRealm, regexp.Realm))
            return ThrowHelper.ReturnTypeError("RegExp.prototype.compile called on a RegExp of another realm");

        if (!regexp.LegacyFeaturesEnabled)
            return ThrowHelper.ReturnTypeError("RegExp.prototype.compile called on an instance of a subclass of RegExp");

        var pattern = arguments.Length > 0 ? arguments[0] : default;
        var flags = arguments.Length > 1 ? arguments[1] : default;
        if (pattern.Cell is JsRegExpObject source)
        {
            if (!flags.IsUndefined)
                return ThrowHelper.ReturnTypeError("Cannot supply flags when constructing one RegExp from another");

            return Initialize(regexp, source.OriginalSource, source.OriginalFlags);
        }

        return Initialize(regexp, pattern, flags);
    }

    /// <summary>RegExp.prototype[%Symbol.match%](string)</summary>
    private static JsValue SymbolMatch(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype[Symbol.match] called on a non-object");

        var input = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var flags = GetFlagsString(regexp);
        if (!flags.Contains('g', StringComparison.Ordinal))
            return RegExpExec(regexp, input);

        var fullUnicode = flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal);
        regexp.Set(LastIndexKey, 0, throwOnFailure: true);
        var array = new JsArray(function.Realm.Intrinsics.ArrayPrototype);
        if (TryGetBuiltinExec(regexp, out var builtin) && (builtin.RecordFlags & RegExpFlags.Global) != 0)
            return MatchGlobal(builtin, input, fullUnicode, array);

        while (true)
        {
            JsEngine.CountCurrentWork(1);
            var (captures, _, result) = RegExpExecRaw(regexp, input, scratch: true);
            JsString matched;
            if (captures is not null)
            {
                matched = input.Slice(captures[0], captures[1] - captures[0]);
            }
            else if (result.Cell is JsObject resultObject)
            {
                matched = JsOperations.ToJsString(resultObject.Get(ZeroKey));
            }
            else
            {
                return array.Length == 0 ? JsValue.Null : array;
            }

            array.Push(JsValue.FromJsString(matched));
            if (matched.Length == 0)
            {
                var thisIndex = JsOperations.ToLength(regexp.Get(LastIndexKey));
                regexp.Set(LastIndexKey, AdvanceStringIndex(input.AsSpan(), thisIndex, fullUnicode), throwOnFailure: true);
            }
        }
    }

    /// <summary>RegExp.prototype[%Symbol.matchAll%](string)</summary>
    private static JsValue SymbolMatchAll(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype[Symbol.matchAll] called on a non-object");

        var input = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var intrinsics = function.Realm.Intrinsics;
        var constructor = ObjectOperations.SpeciesConstructor(regexp, intrinsics.RegExp);
        var flags = GetFlagsString(regexp);
        var matcher = JsOperations.Construct(constructor, [regexp, flags]).AsObject();
        var lastIndex = JsOperations.ToLength(regexp.Get(LastIndexKey));
        matcher.Set(LastIndexKey, lastIndex, throwOnFailure: true);
        var global = flags.Contains('g', StringComparison.Ordinal);
        var fullUnicode = flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal);
        return new JsRegExpStringIterator(intrinsics.RegExpStringIteratorPrototype, matcher, input, global, fullUnicode);
    }

    /// <summary>%RegExpStringIteratorPrototype%.next()</summary>
    private static JsValue IteratorNext(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsRegExpStringIterator iterator)
            return ThrowHelper.ReturnTypeError("%RegExpStringIteratorPrototype%.next called on an incompatible receiver");

        var realm = function.Realm;
        if (iterator.Done)
            return IteratorOperations.CreateIteratorResultObject(realm, JsValue.Undefined, done: true);

        var match = RegExpExec(iterator.IteratingRegExp, iterator.IteratedString);
        if (match.IsNull)
        {
            iterator.Done = true;
            return IteratorOperations.CreateIteratorResultObject(realm, JsValue.Undefined, done: true);
        }

        if (!iterator.Global)
        {
            iterator.Done = true;
            return IteratorOperations.CreateIteratorResultObject(realm, match, done: false);
        }

        var matched = JsOperations.ToString(match.AsObject().Get(ZeroKey));
        if (matched.Length == 0)
        {
            var regexp = iterator.IteratingRegExp;
            var thisIndex = JsOperations.ToLength(regexp.Get(LastIndexKey));
            regexp.Set(LastIndexKey, AdvanceStringIndex(iterator.IteratedString.AsSpan(), thisIndex, iterator.FullUnicode), throwOnFailure: true);
        }

        return IteratorOperations.CreateIteratorResultObject(realm, match, done: false);
    }

    /// <summary>RegExp.prototype[%Symbol.replace%](string, replaceValue)</summary>
    private static JsValue SymbolReplace(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype[Symbol.replace] called on a non-object");

        var inputString = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var input = inputString.ToString();
        var length = input.Length;
        var replaceValue = arguments.Length > 1 ? arguments[1] : default;
        var functionalReplace = replaceValue.IsCallable;
        string? replaceTemplate = null;
        if (!functionalReplace)
        {
            replaceTemplate = JsOperations.ToString(replaceValue);
        }

        var flags = GetFlagsString(regexp);
        var global = flags.Contains('g', StringComparison.Ordinal);
        var fullUnicode = flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal);
        if (global)
        {
            regexp.Set(LastIndexKey, 0, throwOnFailure: true);
        }

        // The results: the capture slots of the intrinsic exec with the program that matched, or the objects of a custom exec
        var results = new List<(int[]? Captures, RegExpProgram? Program, JsObject? Object)>();
        if (global && TryGetBuiltinExec(regexp, out var builtin) && (builtin.RecordFlags & RegExpFlags.Global) != 0)
        {
            CollectGlobalMatches(builtin, inputString, fullUnicode, results);
        }
        else
        {
            CollectMatches(regexp, inputString, global, fullUnicode, results);
        }

        // Nothing is replaced: the result is the input
        if (results.Count == 0)
            return JsValue.FromJsString(inputString);

        var builder = new StringBuilder();
        var nextSourcePosition = 0;
        foreach (var (captures, program, resultObject) in results)
        {
            // The matched text is only copied for the replacer function: it can be most of a long input
            ReadOnlySpan<char> matched;
            JsValue matchedValue = default;
            int position;
            JsValue[] captureValues;
            JsValue namedCaptures;
            if (captures is not null)
            {
                position = captures[0];
                matched = input.AsSpan(position, captures[1] - position);
                if (functionalReplace)
                {
                    matchedValue = JsValue.FromJsString(inputString.Slice(position, matched.Length));
                }

                captureValues = new JsValue[(captures.Length / 2) - 1];
                for (var i = 0; i < captureValues.Length; i++)
                {
                    captureValues[i] = GetCapture(inputString, captures, i + 1);
                }

                // The groups object is only read by the replacer function and by "$<". The replacer function can compile
                // another pattern in the RegExp: the groups are the ones of the program that matched
                namedCaptures = program!.HasNamedGroups && (functionalReplace || replaceTemplate!.Contains("$<", StringComparison.Ordinal))
                    ? CreateGroups((JsRegExpObject)regexp, program, captureValues)
                    : JsValue.Undefined;
            }
            else
            {
                var result = resultObject!;
                var resultLength = JsOperations.LengthOfArrayLike(result);
                var capturesCount = Math.Max(resultLength - 1, 0);

                // The script chooses the length: as for the lists of arguments, a RangeError before the elements are read
                if (capturesCount > (functionalReplace ? PropertyOperations.MaxArgumentListLength : MaxCustomCaptures))
                {
                    ThrowHelper.ThrowRangeError("Too many captures in the result of exec");
                }

                var matchedString = JsOperations.ToJsString(result.Get(ZeroKey));
                matchedValue = JsValue.FromJsString(matchedString);
                matched = matchedString.AsSpan();
                var positionValue = JsOperations.ToIntegerOrInfinity(result.Get(IndexKey));
                position = (int)Math.Clamp(positionValue, 0, length);
                var captureList = new List<JsValue>((int)Math.Min(capturesCount, 16));
                for (var i = 0; i < capturesCount; i++)
                {
                    JsEngine.CountCurrentWork(1);
                    var capture = result.Get(PropertyKey.FromInteger(i + 1));
                    captureList.Add(capture.IsUndefined ? capture : JsOperations.ToString(capture));
                }

                captureValues = [.. captureList];
                namedCaptures = result.Get(GroupsKey);
            }

            string replacement;
            if (functionalReplace)
            {
                var replacerArguments = new List<JsValue>(captureValues.Length + 4) { matchedValue };
                replacerArguments.AddRange(captureValues);
                replacerArguments.Add(position);
                replacerArguments.Add(JsValue.FromJsString(inputString));
                if (!namedCaptures.IsUndefined)
                {
                    replacerArguments.Add(namedCaptures);
                }

                replacement = JsOperations.ToString(JsOperations.Call(replaceValue, JsValue.Undefined, [.. replacerArguments]));
            }
            else
            {
                var namedObject = namedCaptures.IsUndefined ? null : JsOperations.ToObject(namedCaptures);
                replacement = GetSubstitution(matched, input, position, captureValues, namedObject, replaceTemplate!);
            }

            if (position >= nextSourcePosition)
            {
                StringOperations.Append(builder, input.AsSpan(nextSourcePosition, position - nextSourcePosition));
                StringOperations.Append(builder, replacement);
                nextSourcePosition = position + matched.Length;
            }
        }

        if (nextSourcePosition >= length)
            return builder.ToString();

        StringOperations.Append(builder, input.AsSpan(nextSourcePosition, length - nextSourcePosition));
        return builder.ToString();
    }

    // The maximum number of captures read from the result of a custom exec: the specification has no limit, but the script
    // chooses the length (up to 2^53 - 1)
    private const int MaxCustomCaptures = 1 << 24;

    /// <summary>
    /// The matches of a global RegExp whose exec is the intrinsic one (the loop of RegExp.prototype[%Symbol.replace%]): no code of
    /// the script runs between the matches, so lastIndex (a writable data property, that the caller just set to 0) is not read
    /// and written for each one. The state after the loop is the same: lastIndex is 0 (the last match failed), and the legacy
    /// static properties are the ones of the last successful match.
    /// </summary>
    private static void CollectGlobalMatches(JsRegExpObject regexp, JsString input, bool fullUnicode, List<(int[]? Captures, RegExpProgram? Program, JsObject? Object)> results)
    {
        var matcher = regexp.Matcher!;
        var sticky = (regexp.RecordFlags & RegExpFlags.Sticky) != 0;
        var engine = JsEngine.Current;
        double lastIndex = 0;
        int[]? lastCaptures = null;
        while (lastIndex <= input.Length)
        {
            var captures = matcher.Exec(input, (int)lastIndex, sticky, engine);
            if (captures is null)
                break;

            results.Add((captures, matcher, null));
            lastCaptures = captures;
            lastIndex = captures[1] == captures[0] ? AdvanceStringIndex(input.AsSpan(), captures[1], fullUnicode) : captures[1];
        }

        regexp.Set(LastIndexKey, 0, throwOnFailure: true);
        if (lastCaptures is not null)
        {
            UpdateLegacyStaticProperties(regexp.Realm, regexp, input, lastCaptures);
        }
    }

    /// <summary>
    /// The matched substrings of a global RegExp whose exec is the intrinsic one (the loop of RegExp.prototype[%Symbol.match%]),
    /// with the same shortcut as <see cref="CollectGlobalMatches"/>.
    /// </summary>
    private static JsValue MatchGlobal(JsRegExpObject regexp, JsString input, bool fullUnicode, JsArray array)
    {
        var matcher = regexp.Matcher!;
        var sticky = (regexp.RecordFlags & RegExpFlags.Sticky) != 0;
        var engine = JsEngine.Current;
        var captures = GetScratchCaptures(matcher);
        int[]? lastCaptures = null;
        double lastIndex = 0;
        while (lastIndex <= input.Length && matcher.Exec(input, (int)lastIndex, sticky, engine, captures) is not null)
        {
            var (start, end) = (captures[0], captures[1]);
            array.Push(JsValue.FromJsString(input.Slice(start, end - start)));
            lastCaptures ??= new int[captures.Length];
            captures.CopyTo(lastCaptures, 0);
            lastIndex = start == end ? AdvanceStringIndex(input.AsSpan(), end, fullUnicode) : end;
        }

        regexp.Set(LastIndexKey, 0, throwOnFailure: true);
        if (lastCaptures is null)
            return JsValue.Null;

        UpdateLegacyStaticProperties(regexp.Realm, regexp, input, lastCaptures);
        return array;
    }

    /// <summary>The matches of the loop of RegExp.prototype[%Symbol.replace%], with the steps of RegExpExec for each one.</summary>
    private static void CollectMatches(JsObject regexp, JsString input, bool global, bool fullUnicode, List<(int[]? Captures, RegExpProgram? Program, JsObject? Object)> results)
    {
        while (true)
        {
            JsEngine.CountCurrentWork(1);
            var (captures, program, result) = RegExpExecRaw(regexp, input);
            if (captures is null && result.Cell is not JsObject)
                break;

            var resultObject = result.Cell as JsObject;
            results.Add((captures, program, resultObject));
            if (!global)
                break;

            var matchedLength = captures is not null ? captures[1] - captures[0] : JsOperations.ToString(resultObject!.Get(ZeroKey)).Length;
            if (matchedLength == 0)
            {
                var thisIndex = JsOperations.ToLength(regexp.Get(LastIndexKey));
                regexp.Set(LastIndexKey, AdvanceStringIndex(input.AsSpan(), thisIndex, fullUnicode), throwOnFailure: true);
            }
        }
    }

    private static JsObject CreateGroups(JsRegExpObject regexp, RegExpProgram program, ReadOnlySpan<JsValue> captureValues)
    {
        // captureValues has the value of each group: the group i + 1 is at i
        var groupProperties = program.GroupProperties;
        var groupValues = new JsValue[program.GroupPropertyKeys.Length];
        for (var i = 0; i < captureValues.Length; i++)
        {
            var value = captureValues[i];
            if (groupProperties[i + 1] is var property and >= 0 && !value.IsUndefined)
            {
                groupValues[property] = value;
            }
        }

        return CreateGroupsObject(regexp.Realm.Engine, regexp, program, groupValues);
    }

    // The characters of a replacement template that are read before their work is counted
    private const int TemplateWorkInterval = 1024;

    /// <summary>GetSubstitution(matched, str, position, captures, namedCaptures, replacementTemplate)</summary>
    public static string GetSubstitution(ReadOnlySpan<char> matched, string input, int position, ReadOnlySpan<JsValue> captures, JsObject? namedCaptures, string template)
    {
        var dollar = template.IndexOf('$', StringComparison.Ordinal);
        if (dollar < 0)
            return template;

        JsEngine.EnsureCurrentCanAllocate(((long)template.Length + matched.Length) * sizeof(char));
        var builder = new StringBuilder(template.Length + matched.Length);
        builder.Append(template, 0, dollar);

        // Without named groups, "$<" is a literal. Once no ">" is left, it is one until the end of the template: the rest
        // of the template is not searched again for each "$<"
        var canReferenceNamedCapture = namedCaptures is not null;
        var i = dollar;
        var countedPosition = dollar;
        while (i < template.Length)
        {
            if (i - countedPosition >= TemplateWorkInterval)
            {
                JsEngine.CountCurrentWork(i - countedPosition);
                countedPosition = i;
            }

            var c = template[i];
            if (c != '$' || i + 1 >= template.Length)
            {
                builder.Append(c);
                i++;
                continue;
            }

            var next = template[i + 1];
            switch (next)
            {
                case '$':
                    builder.Append('$');
                    i += 2;
                    break;

                case '`':
                    StringOperations.Append(builder, input.AsSpan(0, position));
                    i += 2;
                    break;

                case '&':
                    StringOperations.Append(builder, matched);
                    i += 2;
                    break;

                case '\'':
                    {
                        var tailPosition = Math.Min(position + matched.Length, input.Length);
                        StringOperations.Append(builder, input.AsSpan(tailPosition));
                        i += 2;
                        break;
                    }

                case >= '0' and <= '9':
                    {
                        var digitCount = i + 2 < template.Length && char.IsAsciiDigit(template[i + 2]) ? 2 : 1;
                        var index = digitCount == 2 ? ((next - '0') * 10) + (template[i + 2] - '0') : next - '0';
                        if (index > captures.Length && digitCount == 2)
                        {
                            digitCount = 1;
                            index = next - '0';
                        }

                        if (index >= 1 && index <= captures.Length)
                        {
                            var capture = captures[index - 1];
                            if (!capture.IsUndefined)
                            {
                                StringOperations.Append(builder, capture.AsString());
                            }
                        }
                        else
                        {
                            builder.Append(template, i, 1 + digitCount);
                        }

                        i += 1 + digitCount;
                        break;
                    }

                case '<':
                    {
                        var greaterThan = canReferenceNamedCapture ? template.IndexOf('>', i, StringComparison.Ordinal) : -1;
                        if (greaterThan < 0)
                        {
                            canReferenceNamedCapture = false;
                            builder.Append("$<");
                            i += 2;
                            break;
                        }

                        var groupName = template[(i + 2)..greaterThan];
                        var capture = namedCaptures!.Get(groupName);
                        if (!capture.IsUndefined)
                        {
                            StringOperations.Append(builder, JsOperations.ToString(capture));
                        }

                        i = greaterThan + 1;
                        break;
                    }

                default:
                    builder.Append('$');
                    i++;
                    break;
            }
        }

        JsEngine.EnsureCurrentCanAllocate((long)builder.Length * sizeof(char));
        return builder.ToString();
    }

    /// <summary>RegExp.prototype[%Symbol.search%](string)</summary>
    private static JsValue SymbolSearch(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype[Symbol.search] called on a non-object");

        var input = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var previousLastIndex = regexp.Get(LastIndexKey);
        if (!JsOperations.SameValue(previousLastIndex, 0))
        {
            regexp.Set(LastIndexKey, 0, throwOnFailure: true);
        }

        var (captures, _, result) = RegExpExecRaw(regexp, input, scratch: true);
        var index = captures?[0];
        var currentLastIndex = regexp.Get(LastIndexKey);
        if (!JsOperations.SameValue(currentLastIndex, previousLastIndex))
        {
            regexp.Set(LastIndexKey, previousLastIndex, throwOnFailure: true);
        }

        if (index is { } matchIndex)
            return matchIndex;

        if (result.Cell is not JsObject resultObject)
            return -1;

        return resultObject.Get(IndexKey);
    }

    /// <summary>RegExp.prototype[%Symbol.split%](string, limit)</summary>
    private static JsValue SymbolSplit(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (thisValue.Cell is not JsObject regexp)
            return ThrowHelper.ReturnTypeError("RegExp.prototype[Symbol.split] called on a non-object");

        var inputString = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        var input = inputString.ToString();
        var limit = arguments.Length > 1 ? arguments[1] : default;
        var realm = function.Realm;
        var constructor = ObjectOperations.SpeciesConstructor(regexp, realm.Intrinsics.RegExp);
        var flags = GetFlagsString(regexp);
        var unicodeMatching = flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal);
        var newFlags = flags;
        if (!flags.Contains('y', StringComparison.Ordinal))
        {
            StringOperations.CheckLength(flags.Length + 1L);
            newFlags = flags + "y";
        }

        var splitter = JsOperations.Construct(constructor, [regexp, newFlags]).AsObject();
        var array = new JsArray(realm.Intrinsics.ArrayPrototype);
        var lim = limit.IsUndefined ? uint.MaxValue : JsOperations.ToUint32(limit);
        if (lim == 0)
            return array;

        var size = input.Length;
        if (size == 0)
        {
            var (captures, _, result) = RegExpExecRaw(splitter, inputString);
            if (captures is null && result.IsNull)
            {
                array.Push(input);
            }

            return array;
        }

        // When the splitter is a RegExp of this realm that runs the intrinsic exec, nothing observes the sticky attempts
        // at each position: a single search finds the next position where a sticky match succeeds
        if (ReferenceEquals(constructor, realm.Intrinsics.RegExp) && TryGetBuiltinExec(splitter, out var builtinSplitter))
            return SplitBuiltin(realm, builtinSplitter, inputString, input, unicodeMatching, lim);

        var lastMatchEnd = 0;
        var searchIndex = 0;
        while (searchIndex < size)
        {
            splitter.Set(LastIndexKey, searchIndex, throwOnFailure: true);
            var (captures, _, result) = RegExpExecRaw(splitter, inputString);
            if (captures is null && result.IsNull)
            {
                searchIndex = (int)AdvanceStringIndex(input, searchIndex, unicodeMatching);
                continue;
            }

            var matchEnd = captures is not null ? Math.Min(captures[1], size) : (int)Math.Min(JsOperations.ToLength(splitter.Get(LastIndexKey)), size);
            if (matchEnd == lastMatchEnd)
            {
                searchIndex = (int)AdvanceStringIndex(input, searchIndex, unicodeMatching);
                continue;
            }

            array.Push(input[lastMatchEnd..searchIndex]);
            if (array.Length == lim)
                return array;

            lastMatchEnd = matchEnd;
            if (captures is not null)
            {
                for (var i = 1; i < captures.Length / 2; i++)
                {
                    array.Push(GetCapture(inputString, captures, i));
                    if (array.Length == lim)
                        return array;
                }
            }
            else
            {
                var resultObject = result.AsObject();
                var numberOfCaptures = Math.Max(JsOperations.LengthOfArrayLike(resultObject) - 1, 0);
                for (long i = 1; i <= numberOfCaptures; i++)
                {
                    JsEngine.CountCurrentWork(1);
                    array.Push(resultObject.Get(PropertyKey.FromInteger(i)));
                    if (array.Length == lim)
                        return array;
                }
            }

            searchIndex = lastMatchEnd;
        }

        array.Push(input[lastMatchEnd..]);
        return array;
    }

    /// <summary>
    /// The loop of RegExp.prototype[%Symbol.split%] when the splitter runs the intrinsic exec: no code of the script runs, so
    /// the matches share a runner and the legacy static properties are only updated for the last one.
    /// </summary>
    /// <param name="realm">The realm of the array.</param>
    /// <param name="splitter">The splitter.</param>
    /// <param name="inputString">S</param>
    /// <param name="input">The characters of S, which is not empty.</param>
    /// <param name="unicodeMatching">Whether the splitter matches code points.</param>
    /// <param name="limit">The maximum length of the array, not 0.</param>
    private static JsArray SplitBuiltin(JsRealm realm, JsRegExpObject splitter, JsString inputString, string input, bool unicodeMatching, uint limit)
    {
        var size = input.Length;
        var matcher = splitter.Matcher!;
        if (matcher.IsEmpty && !unicodeMatching)
        {
            // Each code unit is an item. The last match is the one that ends the last item, or the one before the last
            // code unit: the end of the string is not a separator
            var count = (int)Math.Min(limit, (uint)size);
            var characters = JsArray.CreateFromCharacters(realm, input.AsSpan(0, count));
            var lastIndex = Math.Min(count, size - 1);
            UpdateLegacyStaticProperties(splitter.Realm, splitter, inputString, [lastIndex, lastIndex]);
            return characters;
        }

        var array = new JsArray(realm.Intrinsics.ArrayPrototype);
        var engine = JsEngine.Current;

        // The next match is written to an array while the other one keeps the last match
        var captures = GetScratchCaptures(matcher);
        var otherCaptures = new int[captures.Length];
        int[]? lastCaptures = null;
        var runner = RegExpRunner.Rent();
        try
        {
            var lastMatchEnd = 0;
            var searchIndex = 0;
            while (searchIndex < size)
            {
                if (matcher.Exec(runner, input, searchIndex, sticky: false, engine, captures) is null || captures[0] >= size)
                    break;

                lastCaptures = captures;
                (captures, otherCaptures) = (otherCaptures, captures);
                var (matchStart, matchEnd) = (lastCaptures[0], lastCaptures[1]);

                // An empty match at the end of the previous one is not a separator
                if (matchEnd != lastMatchEnd)
                {
                    array.Push(GetSplitItem(input, lastMatchEnd, matchStart));
                    if (array.Length == limit)
                        return array;

                    lastMatchEnd = matchEnd;
                    for (var i = 2; i < lastCaptures.Length; i += 2)
                    {
                        var (start, end) = (lastCaptures[i], lastCaptures[i + 1]);
                        array.Push(start < 0 || end < 0 ? JsValue.Undefined : GetSplitItem(input, start, end));
                        if (array.Length == limit)
                            return array;
                    }
                }

                // A search from the position of an empty match finds this match again, which is then not a separator
                searchIndex = matchStart == matchEnd ? (int)AdvanceStringIndex(input, matchEnd, unicodeMatching) : matchEnd;
            }

            array.Push(GetSplitItem(input, lastMatchEnd, size));
            return array;
        }
        finally
        {
            RegExpRunner.Return(runner);
            if (lastCaptures is not null)
            {
                UpdateLegacyStaticProperties(splitter.Realm, splitter, inputString, lastCaptures);
            }
        }
    }

    // The strings of one ASCII character are shared: a substring is not allocated to find them
    private static JsValue GetSplitItem(string input, int start, int end)
    {
        return end - start == 1 ? JsValue.FromJsString(JsString.Create(input[start])) : input[start..end];
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Legacy static properties (https://github.com/tc39/proposal-regexp-legacy-features)
    // ------------------------------------------------------------------------------------------------------------------

    // The keys and the callbacks are shared by the realms
    private static readonly (PropertyKey Name, BuiltinFunctionCallback Getter, BuiltinFunctionCallback? Setter)[] LegacyAccessors =
    [
        ("input", GetLegacyInput, SetLegacyInput),
        ("$_", GetLegacyInput, SetLegacyInput),
        ("lastMatch", GetLegacyLastMatch, null),
        ("$&", GetLegacyLastMatch, null),
        ("lastParen", GetLegacyLastParen, null),
        ("$+", GetLegacyLastParen, null),
        ("leftContext", GetLegacyLeftContext, null),
        ("$`", GetLegacyLeftContext, null),
        ("rightContext", GetLegacyRightContext, null),
        ("$'", GetLegacyRightContext, null),
        ("$1", CreateLegacyParenGetter(1), null),
        ("$2", CreateLegacyParenGetter(2), null),
        ("$3", CreateLegacyParenGetter(3), null),
        ("$4", CreateLegacyParenGetter(4), null),
        ("$5", CreateLegacyParenGetter(5), null),
        ("$6", CreateLegacyParenGetter(6), null),
        ("$7", CreateLegacyParenGetter(7), null),
        ("$8", CreateLegacyParenGetter(8), null),
        ("$9", CreateLegacyParenGetter(9), null),
    ];

    private static void DefineLegacyAccessors(JsRealm realm, JsObject constructor)
    {
        foreach (var (name, getter, setter) in LegacyAccessors)
        {
            realm.DefineAccessor(constructor, name, getter, setter);
        }
    }

    private static JsValue GetLegacyLastMatch(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget) => GetLegacy(function, thisValue, static s => s.LastMatch);

    private static JsValue GetLegacyLastParen(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget) => GetLegacy(function, thisValue, static s => s.LastParen);

    private static JsValue GetLegacyLeftContext(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget) => GetLegacy(function, thisValue, static s => s.LeftContext);

    private static JsValue GetLegacyRightContext(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget) => GetLegacy(function, thisValue, static s => s.RightContext);

    private static BuiltinFunctionCallback CreateLegacyParenGetter(int index)
    {
        Func<RegExpLegacyStaticProperties, JsString?> slot = s => s.GetParen(index);
        return (function, thisValue, _, _) => GetLegacy(function, thisValue, slot);
    }

    /// <summary>GetLegacyRegExpStaticProperty(%RegExp%, thisValue, internalSlotName)</summary>
    private static JsValue GetLegacy(JsBuiltinFunction function, JsValue thisValue, Func<RegExpLegacyStaticProperties, JsString?> slot)
    {
        var intrinsics = function.Realm.Intrinsics;
        if (thisValue.Cell != intrinsics.RegExp)
            return ThrowHelper.ThrowTypeError<JsValue>("The legacy RegExp static properties are only available on RegExp itself");

        var value = slot(intrinsics.RegExpLegacyStatics);
        if (value is null)
            return ThrowHelper.ThrowTypeError<JsValue>("The legacy RegExp static properties are not available after a match of a RegExp subclass");

        return JsValue.FromJsString(value);
    }

    private static JsValue GetLegacyInput(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        return GetLegacy(function, thisValue, s => s.Input);
    }

    /// <summary>SetLegacyRegExpStaticProperty(%RegExp%, thisValue, [[RegExpInput]], val)</summary>
    private static JsValue SetLegacyInput(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var intrinsics = function.Realm.Intrinsics;
        if (thisValue.Cell != intrinsics.RegExp)
            return ThrowHelper.ReturnTypeError("The legacy RegExp static properties are only available on RegExp itself");

        intrinsics.RegExpLegacyStatics.Input = JsOperations.ToJsString(arguments.Length > 0 ? arguments[0] : default);
        return JsValue.Undefined;
    }
}

/// <summary>A RegExp String Iterator (https://tc39.es/ecma262/#sec-regexp-string-iterator-objects).</summary>
internal sealed class JsRegExpStringIterator : JsObject
{
    public JsRegExpStringIterator(JsObject prototype, JsObject regexp, JsString input, bool global, bool fullUnicode)
        : base(prototype)
    {
        IteratingRegExp = regexp;
        IteratedString = input;
        Global = global;
        FullUnicode = fullUnicode;
    }

    /// <summary>[[IteratingRegExp]]</summary>
    public JsObject IteratingRegExp { get; }

    /// <summary>[[IteratedString]]</summary>
    public JsString IteratedString { get; }

    /// <summary>[[Global]]</summary>
    public bool Global { get; }

    /// <summary>[[Unicode]]</summary>
    public bool FullUnicode { get; }

    /// <summary>[[Done]]</summary>
    public bool Done { get; set; }
}
