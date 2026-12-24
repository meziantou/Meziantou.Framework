namespace Meziantou.Framework.NodeJs.Internal;

/// <summary>Code that already counts for the concurrency limit of a host or of a pool, so the calls it makes on this host or pool do not wait for the limit, which could never end.</summary>
/// <remarks>
/// The code is a <see cref="JSCallback"/> delegate, as the JavaScript code that calls it may hold the limit of the host while it waits, or a function run by <see cref="NodeJsHostPool.RunAsync{T}(Func{NodeJsHost, Task{T}}, CancellationToken)"/>.
/// The scope flows to the code started by the delegate or the function, which can outlive it: the scope no longer applies once the delegate or the function completes.
/// </remarks>
internal sealed class ConcurrencyScope
{
    private static readonly AsyncLocal<ConcurrencyScope?> CurrentScope = new();

    private ConcurrencyScope? _parent;
    private volatile bool _isCompleted;

    private ConcurrencyScope(object owner, ConcurrencyScope? parent)
    {
        Owner = owner;
        _parent = parent;
    }

    /// <summary>Gets the <see cref="NodeJsHost"/> or the <see cref="NodeJsHostPool"/> whose limit does not apply.</summary>
    private object Owner { get; }

    /// <summary>Starts a scope in the current asynchronous context, in addition to the scopes that already apply. It is not visible to the caller of the current async method.</summary>
    public static ConcurrencyScope Start(object owner)
    {
        var scope = new ConcurrencyScope(owner, SkipCompletedScopes(CurrentScope.Value));
        CurrentScope.Value = scope;
        return scope;
    }

    /// <summary>Ends the scope. It must be called before releasing the limit, so the code that outlives the scope never exceeds the limit.</summary>
    public void Complete() => _isCompleted = true;

    /// <summary>Gets a value indicating whether the current code already counts for the limit of <paramref name="owner"/>.</summary>
    public static bool IsActive(object owner)
    {
        foreach (var activeOwner in GetActiveOwners())
        {
            if (activeOwner == owner)
                return true;
        }

        return false;
    }

    /// <summary>Gets the hosts and the pools whose limit does not apply to the current code, starting from the innermost scope.</summary>
    public static IEnumerable<object> GetActiveOwners()
    {
        var scope = SkipCompletedScopes(CurrentScope.Value);
        while (scope is not null)
        {
            yield return scope.Owner;

            // The completed scopes are removed from the chain, so it does not grow when the code started by a scope starts other scopes forever.
            // Concurrent updates are harmless, as a completed scope never applies again.
            scope = scope._parent = SkipCompletedScopes(scope._parent);
        }
    }

    private static ConcurrencyScope? SkipCompletedScopes(ConcurrencyScope? scope)
    {
        while (scope is { _isCompleted: true })
        {
            scope = scope._parent;
        }

        return scope;
    }
}
