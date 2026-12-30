# Architecture of Meziantou.Framework.JavaScriptEngine

The engine implements ECMAScript (ES2025 + Annex B, the finished proposals, Temporal and ECMA-402 Intl). It is validated
by test262 (`tests/Meziantou.Framework.JavaScriptEngine.Test262`).

## Pipeline

```
source text ──Parsing/JsParser──▶ Ast (Program, nodes) ──Compiler──▶ bytecode (FunctionTemplate) ──Interpreter──▶ values
                                                                              │                            ▲
                                                                              └─JitCompiler (hot)─▶ .NET code (DynamicMethod)
```

| Folder | Content |
|---|---|
| `Text/` | `SourceText`: the text, its URL, the line map (ECMAScript line terminators) and the line/column offsets of inline scripts. |
| `Ast/` | The syntax tree: one sealed class per node (`Node.Start`/`End` are UTF-16 offsets), with the `NodeType` enum for fast dispatch. ESTree-like shapes. |
| `Parsing/` | `JsParser` (hand-written recursive descent, all early errors), `ParserOptions` (goal and eval context). Syntax errors throw `JsSyntaxErrorException`. |
| `Compiler/` | Scope analysis and the bytecode generator (the nested functions are compiled on their first call: see "Lazy compilation"). |
| `Interpreter/` | The bytecode interpreter: frames on the heap, no .NET recursion for JavaScript-to-JavaScript calls. A call in tail position of strict code (`OpCode.TailCall`) replaces the frame of its caller (proper tail calls), unless the caller is the entry frame of the run, a [[Construct]], or a handler covers the call. |
| `Runtime/` | The object model and the abstract operations shared by everything. |
| `Builtins/` | The built-in objects of the realm: one static class per built-in (e.g. `ArrayBuiltins`). |
| `Temporal/` | The Temporal objects (`JsPlainDate`, `JsZonedDateTime`... with their internal slots), the abstract operations (`TemporalOperations`: exact `Int128` epoch nanoseconds and time durations, the rounding family), the RFC 9557 / ISO 8601 parser (`TemporalParser`) and the calendars (`ITemporalCalendar`, `TemporalCalendars`: ISO 8601, and in `Temporal/Calendars/` the calendars of ECMA-402 ported from ICU4X: `NonIsoTemporalCalendar` implements the NonISO* operations of the Intl era and monthCode proposal from the primitives of each calendar, `TemporalCalendarData` holds the year data of the Chinese, Korean and Umm al-Qura calendars). |
| `TimeZones/` | The embedded IANA time zone database used by Date and Temporal (`TimeZoneDatabase`, `NamedTimeZone`). |

## Lazy compilation

The parser parses the whole source text with its early errors, but the compiler only compiles the top level: the body of
a nested function is compiled on its first call, as V8 does (`Compiler/ScopeAnalyzer.Lazy.cs`, `Compiler/LazyFunction.cs`).

- The scope analysis of the enclosing code does not visit the body of a nested function: a scan collects the names of
  its identifiers (a superset of its free variables) and, for an arrow function, whether it uses the `this`,
  `new.target` or `super` of its enclosing function. These bindings are stored in the environments (captured), as if the
  function referenced them. The syntax tree of the body is then dropped.
- The template of the function (`FunctionTemplate`) has what creating the function object needs (the name, the length,
  the flags, the source range, the environment of the name of a named function expression) and a `LazyFunction`: the
  position and the kind of the function in the source text, and an immutable copy of the scopes that enclose it
  (`ScopeSnapshot`: the bindings, where they are stored, the environments).
- On the first call (`FunctionTemplate.EnsureCompiled`, from the creation of the frame), the function is parsed again
  (`JsParser.ParseLazyFunction`: the syntax tree has the positions of the first parse), analyzed in new scopes created
  from the snapshot, and compiled. The template stays immutable and shareable: the code is compiled once under a lock,
  and published to the other threads once it is complete. The nested functions of the function are lazy in turn.
- A function that contains a direct eval (in its body or in a nested function) is compiled with its enclosing code: the
  eval code can reference any binding. The function of a dynamic function (the Function constructor) is compiled
  immediately; its nested functions are lazy.
- A lazily compiled function that references a binding stored in a register of its enclosing code (the scan missed a
  name) is an internal error (`InvalidOperationException`), not a wrong result.

## Values

`JsValue` is a 16-byte struct: a `JsCell? Cell` and a `double`. `default(JsValue)` is `undefined`; a number keeps its
value in the struct (no allocation) with `Cell == NumberCell.Instance`; every other value is the cell itself:
`NullCell`, `BooleanCell.True/False`, `JsString` (flat or rope), `JsSymbol`, `JsBigInt` (`BigInteger`), `JsObject`.
`JsValue.Hole` marks an uninitialized binding (TDZ) or an array hole; it must never escape to user code.

`JsValue.Kind` is a field read (`JsCell.Kind`). Prefer `value.IsNumber` + `value.NumberValue`, `value.Cell is JsString s`,
`value.TryGetObject()` in hot paths.

Strings: `JsString.Create(string)`, `JsString.Concat(a, b)` (ropes), `jsString.ToString()` flattens. Use
`JsValue.FromJsString(s)` to wrap one. A string longer than `JsString.MaxLength` must throw a RangeError (check with
`JsString.CanConcat`). The maximum is half of the one of .NET, so that a message can contain a string of any length.
A rope read by index becomes an ordinary .NET string the first time; only a rope that extends such a string and is read by
index too gets a buffer with room for the next characters (a loop that appends to a string and reads it).

A template literal builds its string once: `OpCode.TemplateToString` converts each substitution right after it is
evaluated (a number stays a number) and keeps the length of the string so far on the stack, so the RangeError of a too
long string comes before the next substitution, as with a chain of `+`; `OpCode.TemplateConcat` then copies the parts
shorter than 64 characters to one flat string and joins the longer ones without copying them (`JsString.ConcatTemplate`).
A tagged template does not use them.

## Property keys and descriptors

`PropertyKey` is a struct: an array index (`uint` < 2^32-1, `IsArrayIndex`), a string or a `JsSymbol`. It has implicit
conversions from `string` and `JsSymbol`. Convert a value with `JsOperations.ToPropertyKey`.

`PropertyDescriptor` is the spec type: `Value`, `Get`, `Set`, `Flags` (`PropertyFlags.Writable|Enumerable|Configurable`)
and `Fields` (`DescriptorFields`: which fields are present). `PropertyDescriptor.Data(value, flags)` and
`PropertyDescriptor.Accessor(get, set, flags)` create complete descriptors.

## Objects

`JsObject` implements the ordinary internal methods; the exotic objects override them (all `internal virtual`):
`GetPrototypeOf`, `SetPrototypeOf`, `IsExtensible`, `PreventExtensions`, `GetOwnProperty`, `DefineOwnProperty`,
`HasProperty`, `Get(key, receiver)`, `Set(key, value, receiver)`, `Delete`, `OwnPropertyKeys`, and `Call` /
`Construct(arguments, newTarget)`. The `Ordinary*` methods are the ordinary versions, callable from an override.

An exotic object must set `ObjectFlags.Exotic` in its constructor: the fast paths of the ordinary objects (direct slot
reads) are disabled for it. `ObjectFlags.Callable`/`Constructor` give `IsCallable`/`IsConstructor`.

`JsObject.Class` (`ObjectClass`) identifies the internal slots of the built-in objects (e.g. `ObjectClass.Map` for
[[MapData]]): test it instead of the .NET type when the spec says "has a [[XxxData]] internal slot".

Storage: the named properties are in a `PropertyMap`: a `Shape` shared with the objects that got the same properties in
the same order (the keys and the attributes; the values are in the slots of the object), or a `PropertyTable` of the
object (dictionary mode: after a deletion other than the last property, a reconfiguration, a lazy property, an array
index outside the elements, more than 64 properties). The array indices with the default attributes are in a dense
`JsValue[]` (holes are `JsValue.Hole`). See "Performance" below. `SetOwnSlot`/`RemoveOwnSlot` write the storage without any check
(use them only on objects being created, or after the spec checks). `DefineBuiltIn(key, value, flags)` defines a
built-in property (default: writable, configurable, not enumerable), `DefineBuiltInAccessor`, `DefineLazy` (computed on
first read).

Spec helpers on `JsObject`: `Get(key)`, `Set(key, value, throwOnFailure)`, `CreateDataProperty(OrThrow)`,
`DefinePropertyOrThrow`, `DeletePropertyOrThrow`, `HasOwnProperty`. In `ObjectOperations`: `GetFunctionRealm`,
`GetPrototypeFromConstructor`, `GetPrototypeForConstruct`, `OrdinaryHasInstance`, `InstanceOf`, `SpeciesConstructor`,
`CreateNonEnumerableDataPropertyOrThrow`. In `IteratorOperations`: `GetIterator`, `IteratorStepValue`, `IteratorClose`,
`IteratorCloseOnThrow`, `IterableToList`, `CreateIteratorResultObject`.

## Abstract operations

`JsOperations` (internal) has the conversions and comparisons of the spec: `ToPrimitive`, `ToBoolean`, `ToNumber`,
`ToNumeric`, `ToString`/`ToJsString`, `ToPropertyKey`, `ToObject`, `ToIntegerOrInfinity`, `ToInt32`, `ToUint32`,
`ToLength`, `ToIndex`, `SameValue`, `SameValueZero`, `IsStrictlyEqual`, `IsLooselyEqual`, `GetMethod`, `GetV`, `Call`,
`Invoke`, `Construct`, `IsCallable`, `IsConstructor`, `IsArray`, `TypeOf`, `LengthOfArrayLike`.
`NumberFormatting.ToString(double)` is Number::toString; `NumberParsing.StringToNumber` is StringToNumber.

## Errors

A JavaScript exception thrown by .NET code is a `JsException` carrying the thrown `JsValue`. Throw the native errors with
`ThrowHelper.ThrowTypeError("message")` (and `ThrowRangeError`, `ThrowReferenceError`, `ThrowSyntaxError`, generic
versions `ThrowTypeError<T>` for expressions): they create the error object in the current realm of the engine. A
`JsTerminationException` stops the script (limits, cancellation) and must never be caught by JavaScript code: never catch
`Exception` in the engine; catch `JsException` only.

A .NET exception costs microseconds, 10 to 20 times more than a `throw` statement that the script catches. The callback of a
built-in function returns the errors that scripts often catch instead: `return ThrowHelper.ReturnTypeError("message")` (and
`ReturnRangeError`, `ReturnSyntaxError`, `ReturnError`). The result is a `ThrowCompletion`, a value that is not visible to
the code. The instructions of the calls use `JsObject.CallCompletion` and `ConstructCompletion`, and handle it as a `throw`
statement. All the other callers use `Call` and `Construct`, which throw it as a `JsException`: they never see it. Rules:

- Only return it from a `BuiltinFunctionCallback`, or from a helper whose result the callback returns after testing
  `result.Cell is ThrowCompletion` (`JsonParser.Parse`, `BigIntOperations.PrimitiveToBigIntCompletion`). A caller of such a helper
  that cannot return it calls `ThrowCompletion.ThrowIfError`. Everywhere else, throw.
- Do not return it from a `try` block whose `catch` handles the errors: the `catch` does not run.
- A `Jit*` helper of a call stores it in the slot of the callee and returns false: the interpreter runs the instruction, and
  finds the error instead of a function. The compiled code copies this slot to the frame (`JitSpillCallee`), or the interpreter
  would call the function again.
- The errors that cross a built-in function (a callback of `forEach` that throws) and the ones of the getters, of the iterators
  and of `super(...)` in the compiled code are still .NET exceptions.

## Engine, realms, intrinsics

`JsEngine` is an agent: `JsEngine.Current` is the engine running on the thread (set by `engine.Enter()` at every public
entry point), `engine.CurrentRealm` is the realm of the running execution context. A call into a built-in function
switches the current realm to the realm of the function (`JsBuiltinFunction.Call`), and checks the recursion limit.

The thread that enters the engine owns it (`_ownerThreadId`) until it leaves its outermost scope. `JsEngine.Current` alone
does not prove it: a scope disposed on another thread (an `await` in the scope) releases the engine, but the first thread
keeps it in `Current`. The entry points check the owner (`AcquireOwnership`), and the public members that need a scope use
`JsEngine.CurrentEntered`.

`JsRealm` owns the `Intrinsics` and the global object. `Intrinsics` is a partial class: the intrinsics
are created on first use, and the globals are listed in `Intrinsics.Globals.cs`. `JsRealm.GlobalThis` is the this
value of the global code ([[GlobalThisValue]]): the global object, unless the host sets another object with
`SetGlobalThis` (the WindowProxy of a browser window); the code reads it at run time (`LoadGlobalThis`, the this of the
sloppy functions called without this value, the indirect evals).

### Writing a built-in

```csharp
internal static class MapBuiltins
{
    public static void Initialize(Intrinsics intrinsics)
    {
        var realm = intrinsics.Realm;
        var prototype = intrinsics.MapPrototype;
        var constructor = realm.CreateBuiltinFunction("Map", 0, Construct, isConstructor: true);
        constructor.DefineBuiltIn("prototype", prototype, PropertyFlags.None);
        prototype.DefineBuiltIn("constructor", constructor);
        realm.DefineMethod(prototype, "get", 1, Get);
        realm.DefineAccessor(prototype, "size", GetSize, setter: null);
        prototype.DefineBuiltIn(WellKnownSymbols.ToStringTag, "Map", PropertyFlags.Configurable);
    }

    // newTarget is null for [[Call]]
    private static JsValue Construct(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (newTarget is null)
            return ThrowHelper.ThrowTypeError<JsValue>("Constructor Map requires 'new'");

        var prototype = ObjectOperations.GetPrototypeForConstruct(function, newTarget, static i => i.MapPrototype);
        ...
    }
}
```

- The function names and lengths, the property attributes and the order of the observable operations follow the spec
  exactly (test262 checks them, e.g. `propertyHelper.js`).
- Read the arguments with `arguments.Length > i ? arguments[i] : default` (missing arguments are `undefined`).
- The objects created by a built-in are created in the realm of the function (`function.Realm`); the errors thrown by a
  built-in are created in the current realm (`ThrowHelper`), which is the realm of the function while it runs.
- Register the built-in in `Intrinsics` (a prototype property created in the constructor of `Intrinsics` when other
  built-ins reference it, and a call in `InitializeBuiltins`).

## Jobs and promises

The job queue of the agent is in `JsEngine.Jobs.cs`. A job is a `JsJob`: a static `JsJobAction(state, argument)` (no
closure), its state and argument, and the realm it runs in. `engine.EnqueuePromiseJob` / `EnqueueGenericJob` (callable
from any thread) / `EnqueueTimeoutJob` go through the host hooks (`JsHost`, `engine.HostHooks`), whose default
implementations queue the jobs in the engine. `engine.RunJobs()` runs the promise jobs first, then the generic jobs and
the due timeout jobs (on the `TimeProvider` of the options), until the queue is empty; it clears the WeakRef kept
objects after each job. A job exception goes to `JsHost.ReportJobException` (default: rethrown by `RunJobs`).
`WaitForJobsAsync` waits for a signal, completed when a job comes from outside the engine, or when a thread leaves the
engine with jobs in the queue (`ReleaseOwnership`): not when a promise job is queued, because the waiter would run the jobs
while the script still uses the engine.
`EnterNestedJobQueue()` redirects the new jobs to a separate queue until it is disposed. A host that has its own event
loop overrides `EnqueueGenericJob` / `EnqueueTimeoutJob`: it gets a `JsHostJob`, which it runs later with `Run()` (in
the realm of the job; the promise jobs it enqueues wait for the next `RunJobs`). The other hooks:
HostPromiseRejectionTracker, HostMakeJobCallback / HostCallJobCallback (a host state captured by `then` and restored when
the reaction runs). The .NET continuations (below) have no function object: `MakeContinuationHostDefined` captures their
host state, and `CallContinuation` restores it around `JsContinuation.Invoke()`; when it returns null (the default),
nothing is allocated and the continuation is called directly.

`JsPromise` (`Runtime/JsPromise.cs`) has the promise abstract operations: `PromiseCapability.Create(C)` /
`CreateIntrinsic(realm)` (NewPromiseCapability; the capabilities of %Promise% do not create the resolving functions
until they are needed), `capability.Resolve(value)` / `Reject(reason)`, `JsPromise.PromiseResolve(C, x)`,
`JsPromise.PerformPromiseThen(promise, onFulfilled, onRejected, capability)`. For `await`:
`JsPromise.PromiseResolve(realm, value)` and `JsPromise.PerformPromiseThen(promise, PromiseContinuation, PromiseContinuation, state)`
(.NET continuations: no function object is created).

## Explicit resource management

`Runtime/DisposableOperations.cs` has the operations of `using` / `await using`: `NewDisposeCapability()`,
`AddDisposableResource(capability, value, hint)` (hint `DisposeHint.SyncDispose` / `AsyncDispose`), `GetDisposeMethod`,
and `DisposeResources(capability, completion)`, where a completion is the thrown value of a throw completion or null
(any other completion): it returns the thrown value of the resulting completion (SuppressedError chaining), or null when
the original completion stands. For `await using`, the interpreter drives an `AsyncDisposeResourcesOperation`: while
`MoveNext(out value)` returns true, it performs `Await(value)` like the `await` operator, then calls
`SetAwaitResult(thrownOrNull)`; at the end `Completion` is the resulting completion. Built-in code uses
`DisposeResourcesAsync`, which drives it with promise continuations and returns a promise.

## Intl (ECMA-402)

`Intl/` has the services of ECMA-402, installed by `Runtime/Intrinsics.Intl.cs`. Every locale data comes from the
embedded CLDR data (`Intl/Data/`, `CldrData.Default`): never from the globalization of .NET. The default locale is
`JsEngineOptions.DefaultLocale` ("en-US").

- `Intl/Locale/LanguageTag.cs`: the parser of the Unicode BCP 47 locale identifiers (IsStructurallyValidLanguageTag)
  and `Canonicalize()` (CanonicalizeUnicodeLocaleId, with the alias rules of `LocaleCanonicalizer`).
  `LocaleCanonicalizer.CanonicalizeUnicodeValue(key, value)` is CanonicalizeUValue.
- `Intl/IntlOperations.cs`: CanonicalizeLocaleList, ResolveLocale (the lookup matcher for both matchers; a service gives
  the supported values of its relevant extension keys with a `LocaleKeyData` delegate, and optionally its own
  [[AvailableLocales]]), SupportedLocales, GetOptionsObject, CoerceOptionsToObject, GetOption (`GetStringOption`,
  `GetBooleanOption`), GetNumberOption, DefaultNumberOption.
- `Intl/Locale/LocaleInfo.cs`: the available calendars, collations, currencies, numbering systems and units
  (Intl.supportedValuesOf), and the regional preferences of a locale (calendars, hour cycles, week, time zones).
- `Intl/NumberFormat/IntlDecimal.cs`: the Intl mathematical values (exact decimal values, with negative zero, NaN and
  the infinities): from a Number, a BigInt, or a string (ToIntlMathematicalValue). Since Intl.NumberFormat v3, a Number
  is converted with Number::toString, so its shortest round-tripping decimal is rounded (`FromNumber`:
  `(1.005).toLocaleString("en", { maximumFractionDigits: 2 })` is "1.01", as in browsers); RelativeTimeFormat keeps
  the exact binary value of the spec text (`FromDouble`, ℝ(value)).
  `DigitOptions` is SetNumberFormatDigitOptions and FormatNumericToString (ToRawPrecision, ToRawFixed, the rounding
  modes, increments and priorities): Intl.PluralRules and Intl.NumberFormat share it, and so can the other services
  that format numbers.
- `Intl/NumberFormat/NumberFormatter.cs`: PartitionNumberPattern, from the CLDR number patterns (`NumberPattern`),
  the symbols of the numbering system and the compact, unit and currency patterns; the parts are grouped as the
  modifiers of ICU (outer, middle, inner) for the collapsing of the ranges (PartitionNumberRangePattern). Where ECMA-402
  leaves the output to the implementation, it follows ICU (Node.js is a convenient oracle to compare with).
- `Intl/Collator/`: Intl.Collator and String.prototype.localeCompare, a UCA collator over the CLDR root collation.
  `RootCollation` converts allkeys_CLDR.txt to 64-bit CEs (`CollationWeights`: 32-bit primaries, a root primary `p` is
  `p << 16` so that a tailoring can insert weights after it; the implicit pairs are single primaries) and derives the
  sorted root weights, the variable range and the script groups of `[reorder]`. `CollationBuilder` applies the rules of
  a tailoring as ICU's CollationBuilder (lists of nodes after the root primaries, then consecutive weights in the gaps):
  resets, `[before n]`, the special positions, prefixes, extensions, contractions, `[suppressContractions]`.
  `CollationTable` computes the CEs of a string in NFD (prefix mappings, contiguous and discontiguous contractions,
  implicit weights, numeric collation). `TailoredCollation` caches the table of each tailoring (the rules are the key)
  and `StringCollator` compares two strings with the settings (strength, case level, case first, shifted, numeric,
  backwards secondary, reordering): it skips the common prefix up to a safe boundary, compares the characters below
  U+0300 with precomputed CEs and an early exit on the first primary difference, and decomposes the other strings in
  thread-static buffers (no allocation). Node.js (ICU) is the oracle: the orders of every tailoring match it.
- `Intl/DateTimeFormat/`: Intl.DateTimeFormat with the amendments of Temporal (the formats of the Temporal types,
  `DateTimeFormatBuiltins`) and the toLocaleString methods of Date and of the Temporal types. A format is a UTS 35
  pattern (`DateTimeFormatRecord`); the components that resolvedOptions reports are read from the pattern. The patterns
  come from `DateTimePatternGenerator`, a port of ICU's DateTimePatternGenerator (the skeleton of the options matched
  against the CLDR availableFormats, the field widths adjusted, the date and the time combined with dateTimeFormats,
  the appendItems), so the formats are the ones of V8 and SpiderMonkey; "basic" uses it too. The hour fields use the
  [[HourCycle]] (V8's ReplaceHourCycleInPattern). `DateIntervalFormatter` is ICU's DateIntervalFormat (the CLDR
  intervalFormats and the fallbacks). `DateTimeLocalTimeCalculator` computes ToLocalTime with the calendars of Temporal
  (`TemporalCalendars`), `TimeZoneNameFormatter` the time zone names (metazones, generic and location formats, localized
  GMT, as ICU's TimeZoneFormat). The narrow no-break spaces of CLDR are spaces, as in the browsers.
- `Intl/Segmenter/`: Intl.Segmenter. The graphemes and the sentences are the ones of UAX #29 (Meziantou.Framework.Unicode);
  the words are the ones of the word break iterator of ICU, as V8 uses it (`WordBreaker`: the root rules of `word.txt`,
  then the dictionary break engines of `dictbe.cpp` for the segments that have Han, kana, Thai, Lao, Khmer or Burmese
  characters). The engines and the word lists of ICU are in Meziantou.Framework.Unicode.Dictionaries
  (`IcuDictionaryBreakEngine`, `IcuWordDictionary`, shared with Meziantou.Framework.WebPlatform): the Chinese and Japanese
  engine keeps the segmentation of a run of kana and kanji whose words have the smallest total cost, the other ones the
  longest words followed by other words of the list. A list is decompressed and loaded into a trie on the first use of
  its script (about 3 MB of memory for Chinese and Japanese). `WordBreaker` keeps what is specific to the break iterator
  of ICU: the runs given to the engines and the unhandled engine (`EngineStack`). `Corpus/SegmenterV8.jsonl` of the
  tests has words recorded with V8.

## Performance

- Interpreter (`JsInterpreter.Execute`): the dispatch loop only has the frequent instructions; the others are one small
  method each (`JsInterpreter.Instructions.cs`, reached through `ExecuteCold`: `frame.Pc` is the position of the
  instruction, they return the new stack pointer). Keep the loop small: a big method makes the JIT spill `pc`/`sp`,
  zero a large frame and stop inlining. The slow paths are calls that take values (no `ref` to the locals of the loop).
  `JsValue.Store`/`StoreNumber` skip the write barrier when a number overwrites a number: the stores of the operand
  stack, of the registers, of the cached property and global stores (the slots of the objects, the bindings of the global
  lexical declarations) use them. The write barriers are 20-30% of the CPU time of the benchmarks that call functions
  (Calls, Classes, ClosureCreate, Polymorphic on Arm64): the hot paths avoid writing a reference that does not change
  (`JsEngine.SwitchRealm`).
- Compiled code (`Interpreter/JitCompiler.cs`, helpers in `JsInterpreter.Jit.cs`): a function whose calls and loop
  iterations reach `JsEngineOptions.CompilationThreshold` (`FunctionTemplate.HotCount`, counted when the interpreter
  enters the frame and at the backward jumps) is compiled once to a `DynamicMethod` (`FunctionTemplate.JitCode`, shared
  by the engines), when `RuntimeFeature.IsDynamicCodeSupported`. The compiler gets only a `JitCodeKey` (the bytecode,
  `RegisterCount`, `MaxStack`, the handlers and the name), never the template, the engine or the realm, and the IL
  references no object: the constants, keys, objects, inline caches and flags are read from `frame.Code` at run time.
  So the templates with equal keys share their code through `JitCodeCache.Shared` (an LRU of 64 entries, under a lock):
  eval in a loop of same-shaped code (test262 evals each code unit) compiles once instead of once per script. A new
  input of the compiler must be added to `JitCodeKey`. It is an accelerator of the interpreter, not a separate
  model: the depth of the operand stack is known at each instruction, and each instruction is a call of a small `Jit*`
  helper that the .NET JIT inlines, with the same semantics as the dispatch loop, or of `ExecuteCold`. In a function
  with a loop that stays in the compiled code (no call that pushes a frame), the registers and the operand stack are in
  a local buffer of the compiled method while it runs (`JitFrameBuffers`, an inline array: the slots are constant offsets
  of the local), not in `Frame.Values`: the .NET JIT knows the stores are not in the heap, so they have no write barrier.
  With at most 32 registers and stack slots, the values are in separate locals, which the .NET JIT keeps in CPU registers;
  the buffer then only gets the values that changed before an instruction that may throw, when a handler of the function
  can read them.
  A function whose loops all have calls gets the buffer too, because these loops usually stay in the compiled code
  (built-in functions, direct calls), but its code counts the times it leaves for the interpreter (`JitCountExit`): when
  it often does (a callee with a handler, a cold callee), `FunctionTemplate.CountJitCodeExit` replaces it once by the code
  that keeps the values in the `Frame` (`JitCodeKey.KeepsValuesInFrame`), because each exit and entry copies the buffer.
  The other functions write each slot about once between two copies of the buffer, so they keep the values in the
  `Frame`. A constant or a register pushed, then stored to a register by the next instruction (the TDZ initialization
  of the bindings, `let x = 0`), is written to the register directly, without the slot of the stack (a write barrier
  when the stack is in the frame): the code of the store stays for the jumps to it. The buffer is copied from the frame at the entry points, and copied back before the
  interpreter reads the frame: before the instructions of `ExecuteCold` (the stack, and the registers for the few that
  use them; the stack is copied again after them), when the compiled code returns to the interpreter, and in an
  exception filter (a filter runs in the first pass of the exception dispatch, before the filter of `JsInterpreter.Run`
  that finds the handler in the frame). An analysis of the bytecode gives the registers and slots that may have changed
  since the buffer was loaded: only these are copied back, with `JsValue.Store` (inline code for a few values). The calls
  that do not push a frame read their arguments in the buffer. The stores of the
  registers and stack slots write the two fields of the value separately (`JsValue.StoreFields` in the buffer,
  `JsValue.Store` in the frame): a copy of the whole value is a single 16-byte load that the CPU cannot forward from the
  store of the number alone that the arithmetic just did, or from the two stores of the result of a call (a stall in each
  iteration of the loops, much longer on x64 than on Arm64: measure both). On Windows x64, a function returns a value in a
  buffer of its caller: a direct copy to a local makes it this buffer, in memory in the whole method (`JsValue.StoreResult`). A function with more registers and stack slots than the largest buffer
  keeps them in the `Frame` (constant offsets of `ref values[stackBase]`). The compiled code returns to the
  interpreter (`frame.Pc` is the instruction, `frame.Sp` its stack) at the instructions that change the running frame
  (calls that push a frame, return, throw, yield, await) and on the paths the interpreter handles without a .NET
  exception (the TypeError of a property of null...): the calls of closures still push their frames in the loop of the
  interpreter, with no .NET recursion, except the calls of the leaf functions. A leaf function (`JitCompiler.IsLeaf`) is
  small and has no loop, no handler, no call that pushes a frame and no instruction of `ExecuteCold`: its compiled code
  runs from its start to its return. Its values are in locals without a buffer, and `FunctionTemplate.LeafJitCode` is
  called directly by the compiled code of its callers and by the built-in functions (`JsInterpreter.CallLeaf`). When a
  leaf function leaves its compiled code (the TypeError of a property of null), the interpreter ends the call, and the
  next calls use the interpreter (`DisableLeafCalls`). The other functions without handler, tail call or direct eval
  (`JitCompiler.CanBeCalledDirectly`) are called by the compiled code of their callers too (`CallDirect`), with a frame
  of the pool: the interpreter runs the rest of the call when the compiled code leaves an instruction to it. These calls
  use the .NET stack, so at most 64 are nested (`MaxDirectCallDepth`): the next ones push their frames in the loop of the
  interpreter. A function that throws is not called directly anymore, because a .NET exception would cross each level.
  Give a `Jit*` helper to an instruction that small functions use,
  rather than leaving it to `ExecuteCold`: it copies the stack to the frame and back, and the function is not a leaf. The
  depth of the stack after such an instruction comes from `BytecodeBuilder.GetStackEffect`: when it is wrong, the compiled
  code returns to the interpreter each time. The accesses to own data properties that hit the first entry of their inline
  cache are inline too. The .NET JIT stops inlining in a method that has 512 locals, and each inlined call creates some:
  the frequent operations (the position, the copies, the arithmetic, the cached properties) are written in IL on the
  fields, with shared locals, so that the large functions stay below this limit. A helper that is not inlined must
  receive the values, not references to the locals: they would not be in CPU registers anymore. The interpreter enters the compiled code again at an entry point (the start, the
  handlers, after a call, a yield or an await, the targets of the backward jumps: on-stack replacement), which checks
  `frame.Sp` and returns at once when it is not the expected depth. Any change to the semantics of an instruction of
  the dispatch loop must be made in its `Jit*` helper too: `InterpreterTests.Run`, test262 (each test runs
  interpreted, then with `CompilationThreshold = 1`) and the `javascript-compiled-code` fuzz target compare both. The bytecode compiled for a debugger (with `DebugStatement` instructions) stays interpreted.
- Frames: the ordinary calls rent their `Frame` from `engine.FramePool` (a stack of free frames; the arguments are copied
  after the registers in `Frame.Values`); generators, async functions, scripts, modules and eval code have frames of
  their own. Nothing may use a pooled frame after its call. A cleared frame has no new.target: a call only writes it
  when it has one. A frame of the pool keeps the code (and its inline caches), the realm, the environment, the function
  and the script of its last call: the next call writes them only when they change (the frames of the pool are old
  objects, each write of a reference runs the write barrier of the GC, and the calls of a loop reuse the same frame for
  the same function). For the same reason, the execution context stack (`FrameStack`) does not clear the slot of a
  popped frame: it clears its slots when it becomes empty. `JsEngine.RemoveRealm` empties the pool (`FramePool.Clear`),
  so that its frames do not keep the removed realm alive. The calls of the leaf functions use a small table of frames by
  template (`FramePool.RentLeaf`): the next call of the same function only writes the arguments and `this`, and clears
  them after (the compiled code writes nothing else in the frame).
- Bytecode: comparisons and logical nots followed by a conditional jump are fused (`JumpIfLessThan`...), loops test their
  condition at the end, updates whose value is not used are prefix updates (`IncrementLocal` on a register), method calls
  use `GetMethod`. A backward jump counts an interrupt point.
- Shapes (`Runtime/Shape.cs`): the empty shapes are static (`Shape.EmptyOrdinary`, `EmptyArray`, `EmptyIndexedExotic`);
  the shapes with properties belong to an engine (`engine.ShapeRoots`) and are not thread-safe. The exotic objects whose
  named properties are not ordinary (proxies, namespaces, host objects that override their internal methods) never get
  a shape. The typed arrays get one: only their canonical numeric string keys are exotic, and the inline caches skip
  these keys. The new function objects, arguments objects and RegExp objects get their final shape and
  slots at once (`ClosureShapes`, `ArgumentsShapes`, `RegExpShape`: the shapes the transitions of the engine give); the
  arguments are their dense elements (`InitializeDenseElements`).
- `Object.freeze` and `Object.seal` move an object whose properties are all in its shape to the shape with the same keys
  and the new attributes (`Shape.Frozen`, `JsObject.TrySetShapeIntegrityLevel`), not to a property table: the frozen
  objects share their shape and use the inline caches. An array with elements still gets a property table.
- The private elements of an object are in a small array searched by the identity of the name (`PrivateElementTable`).
  The public fields of a class use the inline caches of DefineField.
- The `prototype` object of a function or a generator is created when the property is first read. The property has the
  `Lazy` attribute in the shape (`Shape.LazySlot`), and the object moves to the shape with the same keys without this
  attribute (`Shape.Resolved`) when the object is created (`JsObject.EvaluateLazySlot`). No hot path checks for a
  missing value: an inline cache is keyed by the shape, and `GetMapForCache` creates the value before an access is
  cached. Code that reads `Slots` with the positions of a shape must check `PropertyFlags.Lazy`.
- Regular expression literals: each evaluation creates an object, but the site (`RegExpLiteralSite`, in the objects of the
  code) keeps the program compiled by the first evaluation, so the next ones neither parse the flags nor look up the
  process-wide `RegExpProgramCache`, and store `lastIndex` without a [[Set]].
- [[Set]] of an ordinary object (`JsObject.OrdinarySet`) without the property walks its prototype chain once
  (`TryAddPropertyForSet`) and adds the property, instead of the steps of the spec that look up the key again (4 times on
  the receiver for a property table); a setter, a read-only property, a lazy property (its factory is host code, which
  could define the property on the receiver) or an exotic object of the chain takes the steps of the spec.
  `CreateListFromArrayLike` (`apply`, `Reflect.apply`...) copies the dense elements of the arrays and of the ordinary
  objects; it counts each element as work (the limits stop a long list of a sparse object) and rejects a list longer than
  500,000 elements (`PropertyOperations.MaxArgumentListLength`, the limit of SpiderMonkey) with a RangeError. A spread argument (`f(...a)`) of an array without holes copies its elements at once
  (`JsObject.CopyPackedDenseElements`).
- Inline caches (`Runtime/InlineCache.cs`, `Interpreter/JsInterpreter.InlineCaches.cs`): GetProperty, GetMethod,
  SetProperty, DefineField, LoadGlobal and LoadGlobalOrUndefined have the index of their cache as last operand
  (`FunctionTemplate.Caches`; the templates of a `JsPreparedScript` or a `JsPreparedModule`, which several engines run,
  have caches per engine: `JsEngine.GetInlineCaches`, with a small direct-mapped cache of the recent templates in front of
  its dictionary. An entry is immutable, and the entries that apply to the static empty shapes check their engine). The
  entries that depend on other objects check the epoch of `InlineCache`: the objects are flagged `InlineCacheHolder` (the
  positions of their properties are remembered: a removal, a reconfiguration or a compaction increments the epoch) or
  `InlineCachePrototype` (the absence of a property is remembered: any change does). A Get of a property that neither
  the receiver nor its prototypes have is cached too (`PropertyCacheKind.Absent`: undefined), such as an optional member
  of an options object. GetElement has the index of its cache as only operand: a string or symbol key is cached by its instance
  (`PropertyCacheEntry.ElementKey`) and the map of the receiver, so a site that reads the properties of the same
  objects with the same key strings (e.g. the values of an enum object) neither converts the key nor compares strings;
  a site that misses too often (new key strings) is not cached anymore. The global lexical declarations increment
  `GlobalEnvironment.LexicalVersion`. A site
  keeps up to 4 entries (`PropertyCacheEntry.Next`, the most recent first: the dispatch loop checks the first one, the
  miss path the others); with more receivers, or after 16 misses, it becomes megamorphic: Get and Set then use the cache
  of the engine (`MegamorphicCache`, found by the map, the prototype and the key), the other instructions are not cached.
- Elements: the dense storage doubles when it grows. The storages of the large object heap (85 KB and more) have the
  sizes of the shared array pools: they are rented, and the storage that a growth replaces goes back to the pool (the
  storage never leaves its object). An array whose length is known (`new Array(n)`, the result of `map`) grows faster
  up to its length once it has 1024 elements.
- Iteration: `IteratorStepValue` calls the native step of the built-in next methods (`JsBuiltinFunction.IteratorStep`:
  no result object, for the arrays, the maps, the sets, the strings and the generators), and `GetIterator` of an array iterates the array without an iterator object while
  `Intrinsics.IsArrayIterationIntact()` (the iterator object is created if something needs it). for-in enumerates the
  shapes (`ForInEnumerator`).
- Realms: a realm only creates %Object.prototype%, %Function.prototype%, %Array.prototype% (without their properties) and
  the global object. The other intrinsics are created on first use, by a getter that calls `EnsureXxx`: it creates the
  prototype, then the constructor and the properties. The properties of these three prototypes are created when their
  property table is first read (`JsObject.UseLazyProperties`, `Intrinsics.CreateLazyProperties`); a table that has an
  index does not pay for the check. The creation of an intrinsic must not be observable: a script may have changed or
  frozen any other object before, so an `Initialize` method must not read a property of an object it does not create,
  and the prototype of an object must be set when the object is created.
  The properties of the global object are in one static list, in order (`Intrinsics.Globals.cs`), and nearly all of them
  are lazy: the table of the global object is a copy of a template, with the same index and hash codes (copied on the
  first change: `PropertyTable.UnshareIndex`). The built-in

  methods are in static tables (`BuiltinMethodTable`, a collection expression of `BuiltinMethod` in the built-in class,
  shared by the realms of the process): `JsRealm.DefineMethods` defines them in order, and their function objects are
  created on first access (one `LazyBuiltinMethodTable` per object and table: the slot of a lazy property has its cell
  and an index, `LazyCell.Evaluate(index)`). A table entry is static: it cannot capture a local, use `DefineMethod` for
  that. `DefineAccessor` creates the accessor functions on first access (`LazyBuiltinAccessorPair`); use
  `DefineEagerMethod` when a built-in needs the function object (an intrinsic, a function shared by two properties, an
  iterator step). The evaluation of a lazy property does not invalidate the inline caches (they evaluate a lazy
  property before remembering it).
- Property tables (`Runtime/PropertyTable.cs`): 32-byte entries, an open-addressing index above 8 properties, with the
  hash codes of the keys stored by position next to it (a probe compares the hashes first, and a removal or a growth of
  the index does not hash the string keys again: a dictionary-like object that adds and deletes keys). The bits of the
  hash codes are mixed before they pick a slot: an array index is its own hash code, and the runs of consecutive indices
  of a sparse array would otherwise fill runs of slots that the probe of a missing index walks through. An object
  with lazy properties (prototypes, global objects) uses a table, not a chain of shapes; a host can size it once with
  `JsObject.ReserveProperties` (and read the size of an object with `JsObject.OwnPropertyCount`, as the WebIDL bindings
  of WebPlatform do). A `BuiltinMethodTable` learns the number of properties of the objects that get its methods
  (`PropertyTable.CapacityHint`): the next realms allocate their tables once, at their final size
  (`JsObject.ReservePropertiesForBuiltIns`, also called before the constants of Math and Number).
- Host objects: `JsHostObject(prototype, target, hasOrdinaryInternalMethods: true)` creates a host object that uses the
  fast paths (it must not override the methods that read or write properties).
  `JsHostObject.HasCallInternalMethod` gives a host object a [[Call]] internal method (`CallCore`, which runs in the
  realm of the caller), and `IsHtmlDdaObject` an [[IsHTMLDDA]] internal slot: both are used by `document.all`.
  `JsHostObject.RejectsPrivateElements` (the `ObjectFlags.RejectsPrivateElements` flag) is HostEnsureCanAddPrivateElement:
  `PrivateFieldAdd` and `PrivateMethodOrAccessorAdd` throw a TypeError for the object (WebPlatform sets it on the
  WindowProxy and Location objects).
- FinalizationRegistry (`Runtime/JsWeakCollections.cs`): each target has a finalizable sentinel that references the
  registry with a weak GC handle. The GC clears it before running the finalizers, so a sentinel whose registry is
  unreachable too schedules no cleanup: the objects of its realm and of the host may already be finalized.
  `JsHostObject.InitializeErrorData` gives it an [[ErrorData]] internal slot (its `Class` becomes `ObjectClass.Error`)
  and a stack trace (`ErrorStackTrace`), used by `DOMException`; `JsErrorObject.GetStackTrace`/`TrySetStackTrace` read
  and write the stack of both kinds of error objects.
- Benchmarks (`benchmarks/Meziantou.Framework.JavaScriptEngine.Benchmarks`, net10.0): `quick [workload|file.js]`,
  `profile <workload|file.js|Parse|CreateRealm> <seconds>` (allocations, GC, CPU time per run), `harness <testharness.js>`,
  `dump <workload|file.js>` (the bytecode), and BenchmarkDotNet (`EngineBenchmarks`, `ParseBenchmarks`). Run them with
  `DOTNET_TieredCompilation=0` for steady-state timings of short runs.

## Tests

- `tests/Meziantou.Framework.JavaScriptEngine.Tests`: unit tests (xUnit, the repo's `Assert`).
- `tests/Meziantou.Framework.JavaScriptEngine.Test262`: the conformance runner. Fetch the suites with
  `dotnet run eng/javascriptengine/fetch-tests.cs`. `test262-skip.txt` lists the tests that are not run (with the
  reason); `expectations/<area>.txt` the known failures (`<id>:<mode>`, optional `# reason`). Update with
  `TEST262_UPDATE_EXPECTATIONS=1 dotnet test -f net10.0` (one target framework: the processes of the target frameworks
  run concurrently). Filter with `TEST262_FILTER=a|b` (substrings of the test ids). The update also regenerates
  the conformance page of the documentation (`docs/JavaScriptEngine/10-Conformance.md`).
- The number conversions (StringToNumber, parseFloat, the numeric literals, JSON.parse, Number::toString) are checked
  against a sample of parse-number-fxx-test-data (`Tests/Corpus/ParseNumberFxx.md`). The whole corpus (5.3 million
  lines) is an optional suite: `dotnet run eng/javascriptengine/fetch-tests.cs parse-number-fxx-test-data`, then
  `NumberBuiltinsTests.ParseNumberFxx_FullCorpus` checks it.
- `tests/Meziantou.Framework.JavaScriptEngine.WebToolingBenchmark`: real-world programs (V8's Web Tooling Benchmark:
  babel, typescript, prettier, terser...) whose results are compared with the results of Node.js. The same fetch script
  downloads the benchmark and its npm packages; see the readme of the project.
- `tests/Meziantou.Framework.JavaScriptEngine.NpmPackages`: about 60 current npm packages (lightningcss-wasm, sass,
  tailwindcss, Vue, date-fns, d3...) used by small workloads, which run as ES modules in a page of
  Meziantou.Framework.WebPlatform (with an import map and Meziantou.Framework.WasmEngine); the results are compared with the results of
  Chromium. `fetch-tests.cs npm-packages` installs the packages of its `package-lock.json` and writes their import map;
  see the readme of the project.
- The fetch script reads the suites and the npm tarballs from their snapshots in
  [meziantou/test-corpus-javascriptengine](https://github.com/meziantou/test-corpus-javascriptengine)
  (`eng/javascriptengine/corpus.mirror.json`, see [the mirror of the test corpora](../../../tools/Meziantou.Framework.TestCorpus/readme.md)),
  else from upstream, with a warning. After a change of a pin (`test262.json`, `web-tooling-benchmark.json`, the
  `package-lock.json` of the npm packages), `dotnet run eng/javascriptengine/fetch-tests.cs -- --publish` publishes
  their snapshots and rewrites `corpus.mirror.json`, to commit with the change.

## Conventions and pitfalls

- The build treats the analyzer warnings as errors. Public members need XML documentation.
- Write the non-ASCII characters of the source as `\uXXXX` escapes (never raw characters): the tools that write files
  sometimes turn an escape into the raw character, so check the files for characters above U+007F after writing them.
- No reflection, no dynamic code: the engine is trimming- and AOT-compatible.
- Never use the globalization of .NET (cultures, `CompareInfo`, `string.Normalize`, `TimeZoneInfo` names): the engine
  must behave the same in invariant-globalization mode. Unicode data comes from `Meziantou.Framework.Unicode`.
