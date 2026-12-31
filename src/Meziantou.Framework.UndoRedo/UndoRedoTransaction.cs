namespace Meziantou.Framework.UndoRedo;

/// <summary>
/// Groups several actions into a single undoable/redoable unit. Create one with
/// <see cref="UndoRedoManager.CreateTransaction"/> and commit it to record it as a single step.
/// Committing is all-or-nothing: if one of the actions fails, or if the commit is canceled between two
/// actions, the actions that already ran are reverted before the exception is propagated.
/// </summary>
/// <remarks>
/// Disposal rolls the transaction back unless <see cref="CommitAsync"/> was called, so leaving the scope
/// because of an exception discards the work instead of applying it. Nested transactions must use the same
/// <see cref="TransactionExecutionMode"/> as the transaction they are nested in, and must be completed from
/// the innermost out.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.UndoRedo.Tests/UndoRedoManagerTests.cs" ref:region="UndoRedoTransaction_Usage" ref:dedent="true">
/// var manager = new UndoRedoManager();
/// var list = new List&lt;string&gt;();
///
/// await using (var transaction = manager.CreateTransaction())
/// {
///     await manager.RecordActionAsync(() =&gt; list.Add("first"), () =&gt; list.Remove("first"));
///     await manager.RecordActionAsync(() =&gt; list.Add("second"), () =&gt; list.Remove("second"));
///     await transaction.CommitAsync();
/// }
///
/// Assert.Equal(["first", "second"], list);
///
/// // A single UndoAsync reverts both actions
/// await manager.UndoAsync();
/// Assert.Empty(list);
/// </code>
/// </example>
public sealed class UndoRedoTransaction : IUndoRedoAction, IAsyncDisposable
{
    private readonly UndoRedoManager _manager;
    private readonly List<IUndoRedoAction> _actions = [];
    private bool _completed;

    // The actions are applied in order and reverted in the reverse order, so the applied ones are always the first ones, even
    // when a compensation fails. The action that follows them can be a nested transaction that is itself partially applied.
    private int _appliedCount;

    // Whether all the actions are applied. A transaction without actions can be applied too, so the count is not enough.
    private bool _applied;

    internal UndoRedoTransaction(UndoRedoManager manager, TransactionExecutionMode mode)
    {
        _manager = manager;
        Mode = mode;
    }

    /// <summary>Gets a value indicating when the actions recorded in this transaction are executed.</summary>
    public TransactionExecutionMode Mode { get; }

    /// <summary>Gets a value indicating whether the transaction has been committed or rolled back.</summary>
    public bool IsCompleted => _completed;

    /// <inheritdoc />
    public bool AllowToMergeWithPrevious { get; set; }

    /// <inheritdoc />
    public string? Description { get; set; }

    internal UndoRedoManager Manager => _manager;

    /// <summary>Gets a value indicating whether all the actions of the transaction are currently applied.</summary>
    internal bool IsFullyApplied => _applied;

    /// <summary>Gets a value indicating whether the transaction is applied, at least partially: a failed compensation leaves some actions applied.</summary>
    internal bool IsApplied => _applied || _appliedCount > 0 || PartiallyAppliedAction is not null;

    /// <summary>Gets a value indicating whether a rollback, or a retried commit, of an <see cref="TransactionExecutionMode.Immediate"/> transaction left some of its actions not applied.</summary>
    internal bool IsPartiallyReverted => Mode is TransactionExecutionMode.Immediate && HasActions && !_applied;

    /// <summary>Gets or sets a value indicating whether recording the transaction failed and left it partially applied, so recording it again resumes it.</summary>
    internal bool CanResumeRecording { get; set; }

    private UndoRedoTransaction? PartiallyAppliedAction
        => _appliedCount < _actions.Count && _actions[_appliedCount] is UndoRedoTransaction { IsApplied: true } nested ? nested : null;

    internal bool HasActions => _actions.Count > 0;

    internal IUndoRedoAction? LastAction => _actions.Count > 0 ? _actions[^1] : null;

    /// <summary>
    /// Adds an action to the transaction. In <see cref="TransactionExecutionMode.Immediate"/> mode the action
    /// has already been applied by the manager, which is what makes the transaction itself applied — this is
    /// the only place that state comes from, so a transaction that merely holds applied children still reverts
    /// them on undo or rollback.
    /// </summary>
    internal void Add(IUndoRedoAction action)
    {
        _actions.Add(action);
        if (Mode is TransactionExecutionMode.Immediate)
        {
            _appliedCount = _actions.Count;
            _applied = true;
        }
    }

    /// <summary>Indicates whether <paramref name="transaction"/> was committed in this transaction, directly or in one of its nested transactions.</summary>
    internal bool Contains(UndoRedoTransaction transaction)
        => _actions.Exists(action => action is UndoRedoTransaction nested && (nested == transaction || nested.Contains(transaction)));

    /// <summary>Indicates whether this transaction, or a transaction committed in it directly or not, matches <paramref name="predicate"/>.</summary>
    internal bool ExistsInTree(Predicate<UndoRedoTransaction> predicate)
        => predicate(this) || _actions.Exists(action => action is UndoRedoTransaction nested && nested.ExistsInTree(predicate));

    internal void MarkCompleted() => _completed = true;

    /// <inheritdoc />
    ValueTask IUndoRedoAction.ExecuteAsync(CancellationToken cancellationToken) => ExecuteCoreAsync(cancellationToken);

    /// <inheritdoc />
    ValueTask IUndoRedoAction.UnExecuteAsync(CancellationToken cancellationToken) => UnExecuteCoreAsync(cancellationToken);

    /// <inheritdoc />
    ValueTask<bool> IUndoRedoAction.TryToMergeAsync(IUndoRedoAction followingAction, CancellationToken cancellationToken) => new(false);

    /// <summary>
    /// Applies every action of the transaction that is not applied yet. All-or-nothing: when an action fails, all the
    /// applied actions are reverted before the failure is propagated. An <see cref="AggregateException"/> is thrown if
    /// reverting them also fails; the next call then resumes from the actions that are still applied.
    /// </summary>
    internal async ValueTask ExecuteCoreAsync(CancellationToken cancellationToken)
    {
        if (_applied)
            return;

        try
        {
            await ApplyUpToAsync(_actions.Count, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            // The compensation must run to completion even when the failure was a cancellation.
            await CompensateAsync(exception, () => RevertAppliedActionsAsync(CancellationToken.None)).ConfigureAwait(true);
            throw;
        }

        CanResumeRecording = false;
    }

    /// <summary>
    /// Reverts every applied action of the transaction. All-or-nothing: when an action fails to revert, the actions that
    /// were already reverted are re-applied before the failure is propagated. An <see cref="AggregateException"/>
    /// is thrown if re-applying them also fails; the next call then resumes from the actions that are still applied.
    /// </summary>
    internal async ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken)
    {
        if (!IsApplied)
            return;

        // When the transaction is partially applied, the actions that follow were not applied before the call, so the
        // compensation must not apply them.
        var initialCount = _appliedCount;
        try
        {
            await RevertAppliedActionsAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            await CompensateAsync(exception, () => ApplyUpToAsync(initialCount, CancellationToken.None)).ConfigureAwait(true);
            throw;
        }

        CanResumeRecording = false;
    }

    private static async ValueTask CompensateAsync(Exception exception, Func<ValueTask> compensate)
    {
        try
        {
            await compensate().ConfigureAwait(true);
        }
        catch (Exception compensationException)
        {
            throw new AggregateException(exception, compensationException);
        }
    }

    /// <summary>Applies the actions that are not applied yet, oldest first, until the first <paramref name="count"/> ones are applied.</summary>
    private async ValueTask ApplyUpToAsync(int count, CancellationToken cancellationToken)
    {
        while (_appliedCount < count)
        {
            // A cancellation between two actions is compensated like a failure.
            cancellationToken.ThrowIfCancellationRequested();
            await _actions[_appliedCount].ExecuteAsync(cancellationToken).ConfigureAwait(true);
            _appliedCount++;
        }

        _applied = _appliedCount == _actions.Count;
    }

    /// <summary>Reverts the applied actions, most recent first.</summary>
    private async ValueTask RevertAppliedActionsAsync(CancellationToken cancellationToken)
    {
        if (PartiallyAppliedAction is { } partiallyAppliedAction)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await partiallyAppliedAction.UnExecuteCoreAsync(cancellationToken).ConfigureAwait(true);
        }

        _applied = false;
        while (_appliedCount > 0)
        {
            // A cancellation between two actions is compensated like a failure.
            cancellationToken.ThrowIfCancellationRequested();
            var action = _actions[_appliedCount - 1];
            try
            {
                await action.UnExecuteAsync(cancellationToken).ConfigureAwait(true);
            }
            catch when (action is UndoRedoTransaction { IsFullyApplied: false })
            {
                // The nested transaction is now partially applied, so it is no longer one of the applied actions.
                _appliedCount--;
                throw;
            }

            _appliedCount--;
        }
    }

    /// <summary>Commits the transaction, recording it as a single undo step.</summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="InvalidOperationException">The transaction is already completed, it is not the innermost open transaction, or an action is currently executing.</exception>
    /// <exception cref="AggregateException">An action failed and reverting the actions that already ran failed too, leaving some of them applied. The transaction stays open: committing it again resumes from these actions, and rolling it back reverts them.</exception>
    /// <exception cref="UndoRedoNotificationException">A <see cref="UndoRedoManager.HistoryChanged"/> or <see cref="UndoRedoManager.PropertyChanged"/> handler failed. The transaction was committed.</exception>
    public ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureNotCompleted();

        return _manager.CommitTransactionAsync(this, cancellationToken);
    }

    /// <summary>Rolls back the transaction, reverting any actions that were already executed.</summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <remarks>The transaction stays open if the rollback fails, so it can be retried once the cause is resolved.</remarks>
    /// <exception cref="InvalidOperationException">The transaction is already completed, it is not the innermost open transaction, or an action is currently executing.</exception>
    /// <exception cref="AggregateException">An action failed to revert and re-applying the actions that were already reverted failed too. The transaction stays open: rolling it back again reverts the actions that are still applied.</exception>
    /// <exception cref="UndoRedoNotificationException">A <see cref="UndoRedoManager.PropertyChanged"/> handler failed. The transaction was rolled back.</exception>
    public ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        EnsureNotCompleted();

        return _manager.RollbackTransactionAsync(this, cancellationToken);
    }

    /// <summary>
    /// Rolls the transaction back if it has not already been committed or rolled back, so leaving the scope
    /// because of an exception discards the recorded actions instead of applying them. Call
    /// <see cref="CommitAsync"/> to keep them.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_completed)
            return;

        await RollbackAsync().ConfigureAwait(true);
    }

    private void EnsureNotCompleted()
    {
        if (_completed)
            throw new InvalidOperationException("The transaction is already committed or rolled back.");
    }
}
