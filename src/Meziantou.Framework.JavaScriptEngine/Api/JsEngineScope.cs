using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The scope returned by <see cref="JsEngine.Enter"/>: disposing it restores the previous engine of the thread. Dispose it on
/// the thread that entered the engine: do not <c>await</c> in the scope, unless the continuation runs on the same thread.
/// </summary>
public readonly struct JsEngineScope : IDisposable, IEquatable<JsEngineScope>
{
    private readonly JsEngine? _engine;
    private readonly JsEngine? _previous;
    private readonly int _threadId;

    // Whether the scope took the ownership of the engine (the outermost scope of the thread), released by Dispose
    private readonly bool _ownsEngine;

    internal JsEngineScope(JsEngine engine, JsEngine? previous, int threadId, bool ownsEngine)
    {
        _engine = engine;
        _previous = previous;
        _threadId = threadId;
        _ownsEngine = ownsEngine;
    }

    /// <summary>Restores the previous engine of the thread.</summary>
    /// <exception cref="InvalidOperationException">Another thread entered the scope (e.g. the code after an <c>await</c> runs on another thread).</exception>
    public void Dispose()
    {
        if (_engine is null)
            return;

        if (_threadId != Environment.CurrentManagedThreadId)
        {
            _engine.ThrowScopeDisposedOnAnotherThread(_threadId, _ownsEngine);
        }

        JsEngine.RestoreCurrent(_previous);
        if (_ownsEngine)
        {
            _engine.ReleaseOwnership();
        }
    }

    /// <inheritdoc/>
    public bool Equals(JsEngineScope other) => ReferenceEquals(_engine, other._engine) && ReferenceEquals(_previous, other._previous) && _threadId == other._threadId && _ownsEngine == other._ownsEngine;

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is JsEngineScope other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(_engine, _previous, _threadId, _ownsEngine);

    /// <summary>Compares two scopes.</summary>
    public static bool operator ==(JsEngineScope left, JsEngineScope right) => left.Equals(right);

    /// <summary>Compares two scopes.</summary>
    public static bool operator !=(JsEngineScope left, JsEngineScope right) => !left.Equals(right);
}
