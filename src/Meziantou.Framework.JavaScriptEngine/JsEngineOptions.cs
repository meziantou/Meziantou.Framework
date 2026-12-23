namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The options of a <see cref="JsEngine"/>: the limits of the scripts and the host services.</summary>
/// <remarks>
/// <para>
/// The engine copies the options when it is created: changing the instance given to the constructor afterwards does not
/// change the engine, so one instance can configure several engines. <see cref="JsEngine.Options"/> is the copy of the
/// engine.
/// </para>
/// <para>
/// The limits (<see cref="RecursionLimit"/>, <see cref="Timeout"/>, <see cref="MemoryLimit"/>, <see cref="MaxStatements"/>,
/// <see cref="RegExpTimeout"/>, <see cref="MaxBigIntBitLength"/> and <see cref="CancellationToken"/>) can be changed through <see cref="JsEngine.Options"/>
/// on the thread of the engine: the change applies from the next check of the limits. So can <see cref="CanBlock"/> and
/// <see cref="Debugger"/>. The other options configure the engine for its whole life: setting them on
/// <see cref="JsEngine.Options"/> throws an <see cref="InvalidOperationException"/>.
/// </para>
/// </remarks>
public sealed class JsEngineOptions
{
    // The copy of an engine: the options that configure the engine cannot change
    private bool _isEngineCopy;
    private bool _enableV8StackTraceApi;
    private bool _exposeExceptionDetails;
    private bool _allowStringCompilation = true;
    private bool _enableCompilation = true;
    private int _compilationThreshold = DefaultCompilationThreshold;
    private JsHost? _host;
    private JsModuleLoader? _moduleLoader;
    private string _defaultLocale = "en-US";
    private string? _timeZone;
    private TimeProvider _timeProvider = TimeProvider.System;
    private Random _random = Random.Shared;
    private long _maxBigIntBitLength = DefaultMaxBigIntBitLength;

    /// <summary>The default value of <see cref="MaxBigIntBitLength"/>, and its maximum: 2^30 bits, the limit of V8.</summary>
    internal const long DefaultMaxBigIntBitLength = 1L << 30;

    /// <summary>The minimum value of <see cref="MaxBigIntBitLength"/>: the values of a <c>BigInt64Array</c> must fit.</summary>
    internal const long MinMaxBigIntBitLength = 64;

    /// <summary>
    /// Gets or sets the maximum depth of the calls (JavaScript functions and re-entries from .NET); a deeper call throws a
    /// RangeError. The calls that go through .NET (the callback of a built-in, a getter, a generator...) use 1 to 3 KB of the
    /// stack of the thread each: they throw the same RangeError before the stack overflows, whatever the limit.
    /// </summary>
    public int RecursionLimit { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum duration of an entry into JavaScript (a script, a callback...), or null for no limit.</summary>
    /// <remarks>
    /// When an entry starts without a timeout and a .NET function sets one while the entry runs, the time is counted from
    /// the next check of the limits instead of the start of the entry.
    /// </remarks>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of bytes allocated by the thread during an entry into JavaScript (a script, a
    /// callback...), or null for no limit. The allocations are measured with <see cref="GC.GetAllocatedBytesForCurrentThread"/>.
    /// </summary>
    public long? MemoryLimit { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of statements of an entry into JavaScript, or null for no limit. The engine counts
    /// the iterations of the loops and the calls, which bound the work of a script as the statements do.
    /// </summary>
    public long? MaxStatements { get; set; }

    /// <summary>
    /// Gets or sets the maximum duration of a regular expression match, or null for no limit (the matches are still bounded
    /// by <see cref="Timeout"/>). A match that exceeds it stops the script (<see cref="JsTerminationReason.Timeout"/>).
    /// </summary>
    public TimeSpan? RegExpTimeout { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of bits of a BigInt value computed by a script. An operation whose result would be
    /// larger (<c>**</c>, <c>*</c>, <c>&lt;&lt;</c>, <c>+</c>, <c>-</c>, <c>BigInt.asUintN</c>, the conversion of a string such as
    /// <c>BigInt("123...")</c>) throws a RangeError, as in V8 and SpiderMonkey; the size of the result is checked before
    /// it is computed. The default, which is also the maximum, is 2^30 bits (the limit of V8); SpiderMonkey limits the
    /// values to 2^20 bits. The cost of the multiplication, the exponentiation and the conversions from and to strings grows
    /// faster than the size of the values: a lower limit bounds the work of every operation, where <see cref="Timeout"/>
    /// and <see cref="MemoryLimit"/> only stop it. The BigInt literals of the source code are not limited, as the size of
    /// the code bounds them.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 64 or greater than 2^30.</exception>
    public long MaxBigIntBitLength
    {
        get => _maxBigIntBitLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinMaxBigIntBitLength);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, DefaultMaxBigIntBitLength);
            _maxBigIntBitLength = value;
        }
    }

    /// <summary>
    /// Gets or sets whether the scripts can block the thread with <c>Atomics.wait</c> (the [[CanBlock]] field of the agent).
    /// When false, <c>Atomics.wait</c> throws a TypeError, as on the main thread of a browser; <c>Atomics.waitAsync</c> still
    /// works. A blocking wait is bounded by <see cref="Timeout"/> and <see cref="CancellationToken"/> either way. The engine
    /// ignores the value and never blocks when it runs on the browser (WebAssembly).
    /// </summary>
    public bool CanBlock { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the realms have the stack trace API of V8 (https://v8.dev/docs/stack-trace-api), used by some
    /// npm packages: <c>Error.captureStackTrace(object, constructorOpt)</c> defines the <c>stack</c> property of an object,
    /// and <c>Error.stackTraceLimit</c> (10 by default) sets the number of frames of the stack traces. They are not part of
    /// ECMAScript, so they are disabled by default. <c>Error.prepareStackTrace</c> is not supported.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public bool EnableV8StackTraceApi
    {
        get => _enableV8StackTraceApi;
        set
        {
            EnsureNotEngineCopy();
            _enableV8StackTraceApi = value;
        }
    }

    /// <summary>
    /// Gets or sets whether the scripts can read the type and the message of the .NET exceptions that stop them. When a .NET
    /// exception that is not a <see cref="JsException"/> stops an async function, an async generator or a module, it goes to
    /// the host, and the promise that the scripts can observe is rejected with an <c>Error</c>; when it is thrown by the
    /// <see cref="ModuleLoader"/>, the import is rejected with a TypeError. By default, the message of these errors is
    /// generic: the message of a .NET exception can contain a path, a connection string or other data that an untrusted
    /// script must not read. Set it to true to debug scripts that you trust. The default is false.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public bool ExposeExceptionDetails
    {
        get => _exposeExceptionDetails;
        set
        {
            EnsureNotEngineCopy();
            _exposeExceptionDetails = value;
        }
    }

    /// <summary>
    /// Gets or sets whether the scripts can compile code given as a string: <c>eval</c>, <c>new Function(...)</c>, the
    /// constructors of the generator and async functions, and <c>ShadowRealm.prototype.evaluate</c>. When it is false, they
    /// throw an EvalError, before <see cref="JsHost.EnsureCanCompileStrings"/> is called. The default is true.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public bool AllowStringCompilation
    {
        get => _allowStringCompilation;
        set
        {
            EnsureNotEngineCopy();
            _allowStringCompilation = value;
        }
    }

    /// <summary>
    /// Gets or sets whether the functions that run often are compiled to .NET code, which the .NET JIT compiles to machine
    /// code. The other functions are interpreted. The compilation is skipped where the runtime cannot generate code (Native
    /// AOT, see <see cref="System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported"/>), and for the code
    /// compiled for a <see cref="Debugger"/>. The default is true.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public bool EnableCompilation
    {
        get => _enableCompilation;
        set
        {
            EnsureNotEngineCopy();
            _enableCompilation = value;
        }
    }

    /// <summary>The default value of <see cref="CompilationThreshold"/>.</summary>
    internal const int DefaultCompilationThreshold = 1000;

    /// <summary>
    /// Gets or sets how many times a function runs before it is compiled to .NET code (<see cref="EnableCompilation"/>): the
    /// calls of the function and the iterations of its loops are counted, and the function is compiled when the count
    /// reaches the threshold. A lower threshold compiles more functions, sooner: the code is faster once compiled, but the
    /// compilation takes time and memory, which the functions that run a few times do not recover. 1 compiles every
    /// function on its first call. The default is 1000.
    /// </summary>
    /// <remarks>
    /// The count is kept with the code of the function: the engines that run the same <see cref="JsPreparedScript"/> count
    /// together, and a function compiled by one of them runs compiled in the others (unless their
    /// <see cref="EnableCompilation"/> is false).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public int CompilationThreshold
    {
        get => _compilationThreshold;
        set
        {
            EnsureNotEngineCopy();
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _compilationThreshold = value;
        }
    }

    /// <summary>Gets or sets the token that stops the running script when it is canceled.</summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>Gets or sets the clock of <c>Date.now()</c>, <c>new Date()</c> and the time zone of the dates.</summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public TimeProvider TimeProvider
    {
        get => _timeProvider;
        set
        {
            EnsureNotEngineCopy();
            _timeProvider = value;
        }
    }

    /// <summary>
    /// Gets or sets the generator of <c>Math.random()</c>, unless the realm has its own (<see cref="JsRealm.Random"/>). Use a
    /// seeded generator (e.g. <c>new Random(42)</c>) to get the same values on every run. The engine calls it under a lock
    /// on the instance (except <see cref="Random.Shared"/>, which is thread-safe), so the engines of several threads can
    /// share one instance. The default is <see cref="Random.Shared"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public Random Random
    {
        get => _random;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            EnsureNotEngineCopy();
            _random = value;
        }
    }

    /// <summary>
    /// Gets or sets the identifier of the IANA time zone of the local time of the scripts (e.g. "Europe/Paris"), or null to
    /// use the local time zone of <see cref="TimeProvider"/> (a Windows identifier is mapped to its IANA identifier). The
    /// engine uses its own copy of the IANA time zone database, so the local times do not depend on the operating system.
    /// A local time zone that is not in the database, such as a zone created by <see cref="TimeZoneInfo.CreateCustomTimeZone(string, TimeSpan, string, string)"/>,
    /// uses its own rules: a zone without daylight saving time is an offset time zone ("+05:00"), and a zone with daylight
    /// saving time keeps its identifier. Set this property to "UTC" to use UTC instead. An identifier that is not a time
    /// zone of the database (such as an offset) throws an <see cref="InvalidOperationException"/> when the scripts first
    /// use the local time zone.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public string? TimeZone
    {
        get => _timeZone;
        set
        {
            EnsureNotEngineCopy();
            _timeZone = value;
        }
    }

    /// <summary>
    /// Gets or sets the default locale of Intl (ECMA-402 DefaultLocale), a BCP 47 language tag such as "fr-FR". The
    /// engine uses its own copy of the CLDR data, so the results do not depend on the operating system; a tag that is not
    /// valid or that matches no locale of the data is replaced by "en-US".
    /// </summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public string DefaultLocale
    {
        get => _defaultLocale;
        set
        {
            EnsureNotEngineCopy();
            _defaultLocale = value;
        }
    }

    /// <summary>Gets or sets the loader of the modules imported by the scripts and the modules, or null when the scripts cannot import modules.</summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public JsModuleLoader? ModuleLoader
    {
        get => _moduleLoader;
        set
        {
            EnsureNotEngineCopy();
            _moduleLoader = value;
        }
    }

    /// <summary>
    /// Gets or sets the debugger that receives the execution events of the scripts (a statement runs, a <c>debugger</c>
    /// statement), or null. The code compiled while it is null raises no event and does not pay for it.
    /// </summary>
    public JsDebugger? Debugger { get; set; }

    /// <summary>Gets or sets the host-defined operations (promise rejection tracking, job callbacks, compilation of strings...), or null for the default ones.</summary>
    /// <exception cref="InvalidOperationException">The options are the ones of an engine (<see cref="JsEngine.Options"/>).</exception>
    public JsHost? Host
    {
        get => _host;
        set
        {
            EnsureNotEngineCopy();
            _host = value;
        }
    }

    /// <summary>Creates the copy of the options used by an engine.</summary>
    internal JsEngineOptions CreateEngineCopy()
    {
        return new JsEngineOptions
        {
            RecursionLimit = RecursionLimit,
            Timeout = Timeout,
            MemoryLimit = MemoryLimit,
            MaxStatements = MaxStatements,
            RegExpTimeout = RegExpTimeout,
            MaxBigIntBitLength = MaxBigIntBitLength,
            CanBlock = CanBlock,
            CancellationToken = CancellationToken,
            TimeProvider = TimeProvider,
            Random = Random,
            TimeZone = TimeZone,
            DefaultLocale = DefaultLocale,
            ModuleLoader = ModuleLoader,
            Host = Host,
            EnableV8StackTraceApi = EnableV8StackTraceApi,
            ExposeExceptionDetails = ExposeExceptionDetails,
            AllowStringCompilation = AllowStringCompilation,
            EnableCompilation = EnableCompilation,
            CompilationThreshold = CompilationThreshold,
            Debugger = Debugger,
            _isEngineCopy = true,
        };
    }

    private void EnsureNotEngineCopy()
    {
        if (_isEngineCopy)
            throw new InvalidOperationException("This option configures the engine for its whole life: set it in the options given to the constructor of the engine");
    }
}
