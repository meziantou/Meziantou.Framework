using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.UndoRedo;

/// <summary>
/// Records actions and provides asynchronous undo/redo capabilities. Actions can be grouped into
/// transactions and consecutive actions can be merged into a single undo step.
/// </summary>
/// <remarks>
/// This type is not thread-safe; all operations are expected to run on a single logical flow. The actions and the
/// event handlers run on the <see cref="SynchronizationContext"/> the operation was called from, such as the UI thread.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.UndoRedo.Tests/UndoRedoManagerTests.cs" ref:region="UndoRedoManager_Usage" ref:dedent="true">
/// var manager = new UndoRedoManager();
/// var list = new List&lt;int&gt;();
///
/// // Asynchronous execute and unexecute delegates
/// await manager.RecordActionAsync(
///     execute: ct =&gt; { list.Add(1); return ValueTask.CompletedTask; },
///     unexecute: ct =&gt; { list.RemoveAt(list.Count - 1); return ValueTask.CompletedTask; });
///
/// // Synchronous execute and unexecute delegates
/// await manager.RecordActionAsync(
///     execute: () =&gt; list.Add(2),
///     unexecute: () =&gt; list.RemoveAt(list.Count - 1));
/// Assert.Equal([1, 2], list);
///
/// await manager.UndoAsync();
/// Assert.Equal([1], list);
///
/// await manager.RedoAsync();
/// Assert.Equal([1, 2], list);
/// </code>
/// </example>
public sealed class UndoRedoManager : INotifyPropertyChanged
{
    // The awaits of this library use ConfigureAwait(true) on purpose: the code that follows them runs the code of the
    // user (the next action of a transaction, a merge, a compensation, an event handler), which can require the
    // SynchronizationContext of the caller, such as the UI thread.
    private readonly ActionHistory _history;

    // A list rather than a stack so the transaction being completed can reach the one enclosing it.
    private readonly List<UndoRedoTransaction> _transactions = [];

    /// <summary>Initializes a new instance of the <see cref="UndoRedoManager"/> class with an unbounded history.</summary>
    public UndoRedoManager()
        : this(int.MaxValue)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UndoRedoManager"/> class keeping at most <paramref name="maxHistoryDepth"/> undo steps.</summary>
    /// <param name="maxHistoryDepth">The maximum number of undo steps to keep. Once exceeded, the oldest steps are dropped and can no longer be undone.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxHistoryDepth"/> is not strictly positive.</exception>
    public UndoRedoManager(int maxHistoryDepth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxHistoryDepth, 1);

        _history = new ActionHistory(maxHistoryDepth);
    }

    /// <summary>Gets the maximum number of undo steps kept in the history.</summary>
    public int MaxHistoryDepth => _history.MaxDepth;

    /// <summary>Gets a value indicating whether an action is currently being executed, undone, or redone.</summary>
    /// <remarks>
    /// While this is <see langword="true"/>, any operation that changes the history throws an
    /// <see cref="InvalidOperationException"/>. An action must not record, undo, or redo anything itself.
    /// </remarks>
    public bool ActionIsExecuting { get; private set; }

    /// <summary>Gets the number of transactions that are currently open.</summary>
    /// <remarks>Undo, redo and <see cref="Clear"/> are unavailable while this is greater than zero.</remarks>
    public int TransactionDepth => _transactions.Count;

    /// <summary>Gets a value indicating whether <see cref="UndoAsync"/> would revert an action right now.</summary>
    /// <remarks>This is <see langword="false"/> while a transaction is open or an action is executing, so it can be bound directly to a command's availability.</remarks>
    public bool CanUndo => _transactions.Count == 0 && !ActionIsExecuting && _history.CanUndo;

    /// <summary>Gets a value indicating whether <see cref="RedoAsync"/> would re-execute an action right now.</summary>
    /// <remarks>This is <see langword="false"/> while a transaction is open or an action is executing, so it can be bound directly to a command's availability.</remarks>
    public bool CanRedo => _transactions.Count == 0 && !ActionIsExecuting && _history.CanRedo;

    /// <summary>Occurs when the undo/redo buffers change (an action is recorded, undone, redone, or the history is cleared).</summary>
    /// <remarks>
    /// It is raised once the operation has completed: the transaction being committed is closed, and <see cref="CanUndo"/> and
    /// <see cref="CanRedo"/> have their new values. A handler that throws surfaces to the caller as an <see cref="UndoRedoNotificationException"/>.
    /// </remarks>
    public event EventHandler? HistoryChanged;

    /// <inheritdoc />
    /// <remarks>
    /// It is also raised when an action starts, completes or fails, as <see cref="ActionIsExecuting"/>, <see cref="CanUndo"/> and
    /// <see cref="CanRedo"/> change. A handler that throws does not prevent the operation: it surfaces to the caller as an
    /// <see cref="UndoRedoNotificationException"/> once the operation has completed. When the operation itself or a merge fails, the
    /// caller gets the exception of the operation or of the merge.
    /// </remarks>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Executes an action and records it so it can later be undone.</summary>
    /// <param name="action">The action to execute and record.</param>
    /// <param name="cancellationToken">A token to cancel the execution.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">An action is currently executing, or <paramref name="action"/> is a transaction that is still open, that belongs to another manager, or that is, or contains, a transaction already applied or already part of an open transaction. It is also thrown when a failed rollback left some actions of an open <see cref="TransactionExecutionMode.Immediate"/> transaction reverted: commit it or roll it back first.</exception>
    /// <exception cref="AggregateException"><paramref name="action"/> is a transaction, one of its actions failed, and reverting the actions that already ran failed too. Recording it again resumes from the actions that are still applied.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    /// <exception cref="UndoRedoNotificationException">A <see cref="HistoryChanged"/> or <see cref="PropertyChanged"/> handler failed. The action was recorded.</exception>
    public async ValueTask RecordActionAsync(IUndoRedoAction action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        EnsureNoActionIsExecuting();
        EnsureCanBeRecorded(action);
        EnsureNoPartiallyRevertedTransaction();
        cancellationToken.ThrowIfCancellationRequested();

        if (_transactions.Count > 0)
        {
            var transaction = _transactions[^1];

            // An action that fails to execute must not become part of the transaction, otherwise it
            // would be reverted on rollback and executed for the first time on redo.
            var result = await ApplyAsync(transaction.LastAction, action, execute: transaction.Mode is TransactionExecutionMode.Immediate, cancellationToken).ConfigureAwait(true);
            if (!result.Merged)
            {
                transaction.Add(action);
            }

            var notificationFailure = result.NotificationFailure;
            if (result.HasRun)
            {
                SetActionIsExecuting(false, ref notificationFailure);
            }

            // As for an action that fails, the exception of the merge wins over the one of a handler.
            result.MergeFailure?.Throw();
            ThrowIfNotificationFailed(notificationFailure);
            return;
        }

        await RecordInHistoryAsync(action, execute: true, transactionToComplete: null, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Executes an asynchronous execute delegate and an asynchronous unexecute delegate as a single action and records it so it can later be undone.</summary>
    /// <param name="execute">The delegate invoked to apply the change.</param>
    /// <param name="unexecute">The delegate invoked to revert the change.</param>
    /// <param name="cancellationToken">A token to cancel the execution.</param>
    /// <exception cref="ArgumentNullException"><paramref name="execute"/> or <paramref name="unexecute"/> is <see langword="null"/>.</exception>
    public ValueTask RecordActionAsync(Func<CancellationToken, ValueTask> execute, Func<CancellationToken, ValueTask> unexecute, CancellationToken cancellationToken = default)
        => RecordActionAsync(new UndoRedoDelegateAction(execute, unexecute), cancellationToken);

    /// <summary>Executes an asynchronous execute delegate and a synchronous unexecute delegate as a single action and records it so it can later be undone.</summary>
    /// <param name="execute">The delegate invoked to apply the change.</param>
    /// <param name="unexecute">The delegate invoked to revert the change.</param>
    /// <param name="cancellationToken">A token to cancel the execution.</param>
    /// <exception cref="ArgumentNullException"><paramref name="execute"/> or <paramref name="unexecute"/> is <see langword="null"/>.</exception>
    public ValueTask RecordActionAsync(Func<CancellationToken, ValueTask> execute, Action unexecute, CancellationToken cancellationToken = default)
        => RecordActionAsync(new UndoRedoDelegateAction(execute, unexecute), cancellationToken);

    /// <summary>Executes a synchronous execute delegate and an asynchronous unexecute delegate as a single action and records it so it can later be undone.</summary>
    /// <param name="execute">The delegate invoked to apply the change.</param>
    /// <param name="unexecute">The delegate invoked to revert the change.</param>
    /// <param name="cancellationToken">A token to cancel the execution.</param>
    /// <exception cref="ArgumentNullException"><paramref name="execute"/> or <paramref name="unexecute"/> is <see langword="null"/>.</exception>
    public ValueTask RecordActionAsync(Action execute, Func<CancellationToken, ValueTask> unexecute, CancellationToken cancellationToken = default)
        => RecordActionAsync(new UndoRedoDelegateAction(execute, unexecute), cancellationToken);

    /// <summary>Executes a synchronous execute delegate and a synchronous unexecute delegate as a single action and records it so it can later be undone.</summary>
    /// <param name="execute">The delegate invoked to apply the change.</param>
    /// <param name="unexecute">The delegate invoked to revert the change.</param>
    /// <param name="cancellationToken">A token to cancel the execution.</param>
    /// <exception cref="ArgumentNullException"><paramref name="execute"/> or <paramref name="unexecute"/> is <see langword="null"/>.</exception>
    public ValueTask RecordActionAsync(Action execute, Action unexecute, CancellationToken cancellationToken = default)
        => RecordActionAsync(new UndoRedoDelegateAction(execute, unexecute), cancellationToken);

    /// <summary>Reverts the most recently recorded action. Does nothing when there is none.</summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="InvalidOperationException">An action is currently executing, or a transaction is open.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    /// <exception cref="AggregateException">A grouped action failed to revert and re-applying the actions already reverted failed too. Undoing again resumes from the actions that are still applied.</exception>
    /// <exception cref="UndoRedoNotificationException">A <see cref="HistoryChanged"/> or <see cref="PropertyChanged"/> handler failed. The action was reverted.</exception>
    public async ValueTask UndoAsync(CancellationToken cancellationToken = default)
    {
        EnsureNoActionIsExecuting();
        EnsureNoOpenTransaction("undo");
        cancellationToken.ThrowIfCancellationRequested();

        if (_history.PeekUndo() is not { } action)
            return;

        Exception? notificationFailure = null;
        SetActionIsExecuting(true, ref notificationFailure);
        try
        {
            await action.UnExecuteAsync(cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            SetActionIsExecuting(false, ref notificationFailure);
            throw;
        }

        ActionIsExecuting = false;
        _history.MoveTopUndoToRedo();
        RaiseHistoryChanged(actionHasRun: true, ref notificationFailure);
        ThrowIfNotificationFailed(notificationFailure);
    }

    /// <summary>Re-executes the most recently undone action. Does nothing when there is none.</summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="InvalidOperationException">An action is currently executing, or a transaction is open.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    /// <exception cref="AggregateException">A grouped action failed and reverting the actions that already ran failed too. Redoing again resumes from the actions that are still applied.</exception>
    /// <exception cref="UndoRedoNotificationException">A <see cref="HistoryChanged"/> or <see cref="PropertyChanged"/> handler failed. The action was re-executed.</exception>
    public async ValueTask RedoAsync(CancellationToken cancellationToken = default)
    {
        EnsureNoActionIsExecuting();
        EnsureNoOpenTransaction("redo");
        cancellationToken.ThrowIfCancellationRequested();

        if (_history.PeekRedo() is not { } action)
            return;

        Exception? notificationFailure = null;
        SetActionIsExecuting(true, ref notificationFailure);
        try
        {
            await action.ExecuteAsync(cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            SetActionIsExecuting(false, ref notificationFailure);
            throw;
        }

        ActionIsExecuting = false;
        _history.MoveTopRedoToUndo();
        RaiseHistoryChanged(actionHasRun: true, ref notificationFailure);
        ThrowIfNotificationFailed(notificationFailure);
    }

    /// <summary>Empties both the undo and redo buffers.</summary>
    /// <exception cref="InvalidOperationException">An action is currently executing, or a transaction is open.</exception>
    /// <exception cref="UndoRedoNotificationException">A <see cref="HistoryChanged"/> or <see cref="PropertyChanged"/> handler failed. The history was cleared.</exception>
    public void Clear()
    {
        EnsureNoActionIsExecuting();
        EnsureNoOpenTransaction("clear the history");

        _history.Clear();

        Exception? notificationFailure = null;
        RaiseHistoryChanged(actionHasRun: false, ref notificationFailure);
        ThrowIfNotificationFailed(notificationFailure);
    }

    /// <summary>Gets a snapshot of the actions that can be undone, most recent first.</summary>
    /// <remarks>The snapshot is rebuilt when the history changes rather than on every access, so an instance obtained earlier stays unchanged.</remarks>
    public IReadOnlyList<IUndoRedoAction> UndoableActions => _history.UndoableActions;

    /// <summary>Gets a snapshot of the actions that can be redone, most recent first.</summary>
    /// <remarks>The snapshot is rebuilt when the history changes rather than on every access, so an instance obtained earlier stays unchanged.</remarks>
    public IReadOnlyList<IUndoRedoAction> RedoableActions => _history.RedoableActions;

    /// <summary>Begins a transaction that groups subsequent recorded actions into a single undo step.</summary>
    /// <param name="mode">
    /// Whether the recorded actions run when the transaction is committed (<see cref="TransactionExecutionMode.Deferred"/>,
    /// the default) or as they are recorded (<see cref="TransactionExecutionMode.Immediate"/>).
    /// </param>
    /// <returns>
    /// A transaction that must be committed with <see cref="UndoRedoTransaction.CommitAsync"/> to be kept. Disposing it
    /// rolls it back unless it was already completed. Nested transactions must use the same <paramref name="mode"/> as the
    /// transaction they are nested in, and must be completed from the innermost out.
    /// </returns>
    /// <exception cref="InvalidOperationException">An action is currently executing, or <paramref name="mode"/> differs from the enclosing transaction's mode.</exception>
    /// <exception cref="UndoRedoNotificationException">A <see cref="PropertyChanged"/> handler failed. No transaction was opened.</exception>
    public UndoRedoTransaction CreateTransaction(TransactionExecutionMode mode = TransactionExecutionMode.Deferred)
    {
        EnsureNoActionIsExecuting();

        // Mixing the two modes would execute a nested immediate action before the deferred actions recorded
        // before it, so undoing the group would not be the inverse of applying it.
        if (_transactions.Count > 0 && _transactions[^1].Mode != mode)
            throw new InvalidOperationException($"Cannot create a {mode} transaction inside a {_transactions[^1].Mode} one. Nested transactions must use the same execution mode.");

        var transaction = new UndoRedoTransaction(this, mode);
        _transactions.Add(transaction);

        Exception? notificationFailure = null;
        RaiseAvailabilityChanged(ref notificationFailure);
        if (notificationFailure is not null)
        {
            // The caller does not receive the transaction, so it could never complete it. The handlers that succeeded have
            // seen it open, so they are notified again.
            _transactions.Remove(transaction);
            var ignoredFailure = notificationFailure;
            RaiseAvailabilityChanged(ref ignoredFailure);
            throw new UndoRedoNotificationException($"A {nameof(PropertyChanged)} handler threw an exception. The transaction was not opened.", notificationFailure);
        }

        return transaction;
    }

    /// <summary>Commits <paramref name="transaction"/>, which must be the innermost open transaction.</summary>
    internal async ValueTask CommitTransactionAsync(UndoRedoTransaction transaction, CancellationToken cancellationToken)
    {
        EnsureNoActionIsExecuting();
        EnsureIsInnermostTransaction(transaction, "commit");
        cancellationToken.ThrowIfCancellationRequested();

        if (transaction.HasActions && _transactions.Count == 1)
        {
            // The actions of an immediate transaction are already applied, unless a failed rollback left some of them reverted
            await RecordInHistoryAsync(transaction, execute: !transaction.IsFullyApplied, transactionToComplete: transaction, cancellationToken).ConfigureAwait(true);
            return;
        }

        Exception? notificationFailure = null;
        var mustReapply = transaction.IsPartiallyReverted;
        if (mustReapply)
        {
            SetActionIsExecuting(true, ref notificationFailure);
            try
            {
                await transaction.ExecuteCoreAsync(cancellationToken).ConfigureAwait(true);
            }
            catch
            {
                SetActionIsExecuting(false, ref notificationFailure);
                throw;
            }

            ActionIsExecuting = false;
        }

        if (transaction.HasActions)
        {
            // The parent shares this transaction's mode, so the group is either already applied
            // (immediate) or applied by the parent when it is itself committed (deferred).
            _transactions[^2].Add(transaction);
        }

        CompleteTransaction(transaction);

        if (mustReapply)
        {
            RaisePropertyChanged(nameof(ActionIsExecuting), ref notificationFailure);
        }

        RaiseAvailabilityChanged(ref notificationFailure);
        ThrowIfNotificationFailed(notificationFailure);
    }

    /// <summary>Rolls back <paramref name="transaction"/>, which must be the innermost open transaction.</summary>
    internal async ValueTask RollbackTransactionAsync(UndoRedoTransaction transaction, CancellationToken cancellationToken)
    {
        EnsureNoActionIsExecuting();
        EnsureIsInnermostTransaction(transaction, "roll back");

        Exception? notificationFailure = null;
        var isApplied = transaction.IsApplied;
        if (isApplied)
        {
            SetActionIsExecuting(true, ref notificationFailure);
            try
            {
                // The transaction is only completed once the revert succeeded, so a failed rollback can be retried.
                await transaction.UnExecuteCoreAsync(cancellationToken).ConfigureAwait(true);
            }
            catch
            {
                SetActionIsExecuting(false, ref notificationFailure);
                throw;
            }

            ActionIsExecuting = false;
        }

        CompleteTransaction(transaction);

        if (isApplied)
        {
            RaisePropertyChanged(nameof(ActionIsExecuting), ref notificationFailure);
        }

        RaiseAvailabilityChanged(ref notificationFailure);
        ThrowIfNotificationFailed(notificationFailure);
    }

    /// <summary>Closes <paramref name="transaction"/>, which must be the innermost open transaction. The caller raises the notifications.</summary>
    private void CompleteTransaction(UndoRedoTransaction transaction)
    {
        _transactions.RemoveAt(_transactions.Count - 1);
        transaction.MarkCompleted();
    }

    private void EnsureNoActionIsExecuting()
    {
        // Reentrancy would clear ActionIsExecuting while the outer action is still running and would
        // record the inner action as an unrelated undo step.
        if (ActionIsExecuting)
            throw new InvalidOperationException("Cannot change the undo/redo history while an action is executing.");
    }

    private void EnsureNoOpenTransaction(string operation)
    {
        if (_transactions.Count > 0)
            throw new InvalidOperationException($"Cannot {operation} while a transaction is open ({_transactions.Count} open). Commit or roll back the open transactions first.");
    }

    private void EnsureNoPartiallyRevertedTransaction()
    {
        // The action would be applied after actions that are missing, so reverting the group would not be the inverse of applying it.
        if (_transactions.Exists(transaction => transaction.IsPartiallyReverted))
            throw new InvalidOperationException("Cannot record an action because a failure left some actions of an open transaction reverted. Commit the transaction to apply them again, or roll it back.");
    }

    private void EnsureIsInnermostTransaction(UndoRedoTransaction transaction, string operation)
    {
        if (_transactions.Count == 0 || _transactions[^1] != transaction)
            throw new InvalidOperationException($"Cannot {operation} this transaction because it is not the innermost open transaction. Complete the nested transactions first.");
    }

    private void EnsureCanBeRecorded(IUndoRedoAction action)
    {
        if (action is not UndoRedoTransaction transaction)
            return;

        if (!ReferenceEquals(transaction.Manager, this))
            throw new InvalidOperationException("Cannot record a transaction created by another UndoRedoManager.");

        if (!transaction.IsCompleted)
            throw new InvalidOperationException("Cannot record a transaction that is still open. Commit it instead.");

        // Recording the same instance twice would add an undo step that reverts nothing. The transactions committed in a
        // deferred transaction that is still open are not applied yet, but they already belong to its undo step. The nested
        // transactions are checked too, as each of them can be recorded on its own once the whole transaction is undone.
        // A transaction whose recording was interrupted is partially applied but not recorded: recording it again resumes it.
        if (transaction.ExistsInTree(candidate => (candidate.IsApplied && !transaction.CanResumeRecording) || _transactions.Exists(openTransaction => openTransaction.Contains(candidate))))
            throw new InvalidOperationException("The transaction, or a transaction nested in it, is already recorded. A transaction can only be recorded once at a time.");
    }

    /// <summary>
    /// Applies <paramref name="action"/>, adds it to the history, then closes <paramref name="transactionToComplete"/>. When the
    /// action fails, nothing is recorded and the transaction stays open so the caller can roll it back or retry once the cause is resolved.
    /// </summary>
    private async ValueTask RecordInHistoryAsync(IUndoRedoAction action, bool execute, UndoRedoTransaction? transactionToComplete, CancellationToken cancellationToken)
    {
        var result = await ApplyAsync(_history.PeekUndo(), action, execute, cancellationToken).ConfigureAwait(true);

        // Update the whole state before running any code that can throw. Otherwise a failing handler would leave open a
        // transaction that is already in the history, and disposing it would revert its actions.
        ActionIsExecuting = false;
        if (result.Merged)
        {
            _history.RecordMerged();
        }
        else
        {
            _history.Record(action);
        }

        if (transactionToComplete is not null)
        {
            CompleteTransaction(transactionToComplete);
        }

        var notificationFailure = result.NotificationFailure;
        RaiseHistoryChanged(result.HasRun, ref notificationFailure);

        // The action is applied either way, so the buffers are made consistent before a failing merge
        // implementation is reported; otherwise the change would stay applied with no undo entry.
        // As for an action that fails, the exception of the merge wins over the one of a handler.
        result.MergeFailure?.Throw();
        ThrowIfNotificationFailed(notificationFailure);
    }

    /// <summary>
    /// Executes <paramref name="action"/> when <paramref name="execute"/> is <see langword="true"/>, then attempts to merge it into
    /// <paramref name="previous"/>. A failure of the execution is propagated, whereas a failure of the merge is captured.
    /// </summary>
    /// <remarks>
    /// When the result has <see cref="ApplyResult.HasRun"/>, <see cref="ActionIsExecuting"/> is still <see langword="true"/>: the caller
    /// resets it when it records the action, so that no other operation can run in between.
    /// </remarks>
    private async ValueTask<ApplyResult> ApplyAsync(IUndoRedoAction? previous, IUndoRedoAction action, bool execute, CancellationToken cancellationToken)
    {
        if (!execute && (previous is null || !action.AllowToMergeWithPrevious))
            return default;

        Exception? notificationFailure = null;
        SetActionIsExecuting(true, ref notificationFailure);
        if (execute)
        {
            try
            {
                await action.ExecuteAsync(cancellationToken).ConfigureAwait(true);
            }
            catch
            {
                if (action is UndoRedoTransaction transaction)
                {
                    transaction.CanResumeRecording = transaction.IsApplied;
                }

                SetActionIsExecuting(false, ref notificationFailure);
                throw;
            }
        }

        try
        {
            // TryToMergeAsync is user code just like execute and unexecute, so it gets the same reentrancy guard.
            var merged = previous is not null && action.AllowToMergeWithPrevious && await previous.TryToMergeAsync(action, cancellationToken).ConfigureAwait(true);
            return new ApplyResult(HasRun: true, merged, MergeFailure: null, notificationFailure);
        }
        catch (Exception exception)
        {
            return new ApplyResult(HasRun: true, Merged: false, ExceptionDispatchInfo.Capture(exception), notificationFailure);
        }
    }

    private void SetActionIsExecuting(bool value, ref Exception? failure)
    {
        ActionIsExecuting = value;
        RaisePropertyChanged(nameof(ActionIsExecuting), ref failure);
        RaisePropertyChanged(nameof(CanUndo), ref failure);
        RaisePropertyChanged(nameof(CanRedo), ref failure);
    }

    private void RaiseHistoryChanged(bool actionHasRun, ref Exception? failure)
    {
        RaisePropertyChanged(nameof(UndoableActions), ref failure);
        RaisePropertyChanged(nameof(RedoableActions), ref failure);
        if (actionHasRun)
        {
            RaisePropertyChanged(nameof(ActionIsExecuting), ref failure);
        }

        RaiseAvailabilityChanged(ref failure);

        try
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }
    }

    private void RaiseAvailabilityChanged(ref Exception? failure)
    {
        RaisePropertyChanged(nameof(CanUndo), ref failure);
        RaisePropertyChanged(nameof(CanRedo), ref failure);
        RaisePropertyChanged(nameof(TransactionDepth), ref failure);
    }

    /// <summary>Raises <see cref="PropertyChanged"/>. The first failure of the handlers is kept in <paramref name="failure"/> instead of being propagated, so that the operation completes and raises its other notifications.</summary>
    private void RaisePropertyChanged(string propertyName, ref Exception? failure)
    {
        try
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }
    }

    private static void ThrowIfNotificationFailed(Exception? failure)
    {
        if (failure is not null)
            throw new UndoRedoNotificationException($"A {nameof(HistoryChanged)} or {nameof(PropertyChanged)} handler threw an exception. The undo/redo operation itself completed successfully and must not be retried.", failure);
    }

    /// <summary>The result of <see cref="ApplyAsync"/>.</summary>
    /// <param name="HasRun">Whether code of the user was run, so <see cref="ActionIsExecuting"/> must be reset.</param>
    /// <param name="Merged">Whether the action was merged into the previous one, so it must not be recorded.</param>
    /// <param name="MergeFailure">The exception thrown by the merge, to propagate once the action is recorded.</param>
    /// <param name="NotificationFailure">The first exception thrown by a handler of the notifications.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ApplyResult(bool HasRun, bool Merged, ExceptionDispatchInfo? MergeFailure, Exception? NotificationFailure);
}
