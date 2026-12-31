using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.UndoRedo.Fuzz;

/// <summary>Runs each operation on an <see cref="UndoRedoManager"/>, and computes its expected result.</summary>
/// <remarks>
/// The document is a list of values, and an action appends some. Reverting the actions in any order other than the reverse one is
/// detected by the actions themselves: they check that the values they remove are the last ones.
/// </remarks>
internal sealed class UndoRedoModel
{
    private readonly UndoRedoManager _manager;
    private readonly List<int> _document = [];
    private int _nextValue;

    // The expected state
    private readonly List<int> _expectedDocument = [];
    private readonly List<Step> _undo = [];
    private readonly List<Step> _redo = [];
    private readonly List<OpenTransaction> _transactions = [];

    // The content of the transactions that were committed
    private readonly Dictionary<IUndoRedoAction, OpenTransaction> _committed = [];

    // What a UI that reads the properties only when they are notified displays
    private (bool CanUndo, bool CanRedo, bool ActionIsExecuting, int TransactionDepth, int UndoSteps, int RedoSteps) _displayed;

    // The faults of the current operation, and what happened during it
    private Fault _fault;
    private int _actionsBeforeFault;
    private int _actionsBeforeCompensationFault;
    private bool _recoverWithTheOppositeOperation;
    private int _notificationsBeforeFault;
    private bool _asynchronous;
    private CancellationTokenSource? _cancellationTokenSource;
    private bool _actionThrew;
    private bool _faultOccurred;
    private bool _compensationThrew;
    private bool _mergeThrew;
    private bool _handlerThrew;
    private bool _merged;
    private int _historyChanges;
    private ExceptionDispatchInfo? _assertionFailure;

    public UndoRedoModel(int maxHistoryDepth)
    {
        _manager = new UndoRedoManager(maxHistoryDepth);
        _manager.PropertyChanged += (_, e) => Check(() => Display(e));
        _manager.PropertyChanged += (_, _) => ThrowIfHandlerFault();
        _manager.HistoryChanged += (_, _) => Check(OnHistoryChanged);
        _manager.HistoryChanged += (_, _) => ThrowIfHandlerFault();
    }

    /// <summary>Sets the faults of the next operation.</summary>
    /// <param name="actionFault">Bits 0-1: the <see cref="Fault"/>; bits 2-4: the number of actions that run before it; bits 5-6: the position of the action of the compensation that throws, or 0; bit 7: the actions complete asynchronously.</param>
    /// <param name="handlerFault">Bits 0-3: the position of the notification whose handler throws, or 0; bit 4: a commit whose compensation fails is rolled back instead of retried, and conversely.</param>
    public void SetFaults(byte actionFault, byte handlerFault)
    {
        _fault = (Fault)(actionFault & 0b11);
        _actionsBeforeFault = (actionFault >> 2) & 0b111;
        _actionsBeforeCompensationFault = (actionFault >> 5) & 0b11;
        _asynchronous = (actionFault & 0x80) != 0;
        _notificationsBeforeFault = handlerFault % 16;
        _recoverWithTheOppositeOperation = (handlerFault & 0x10) != 0;
    }

    public void Record(bool allowToMerge)
    {
        var value = _nextValue++;
        var action = new AppendAction(this, value) { AllowToMergeWithPrevious = allowToMerge };
        if (Run(cancellationToken => _manager.RecordActionAsync(action, cancellationToken), isValid: true, changesHistory: _transactions.Count == 0))
        {
            OnRecorded(action, [value]);
        }
    }

    public void RecordUndoneTransaction()
    {
        if (_redo.FindLast(step => step.Action is UndoRedoTransaction) is { } step)
        {
            RecordCommittedTransaction(step.Action);
        }
    }

    /// <summary>Records on its own a transaction that is nested in an undone one.</summary>
    public void RecordNestedTransaction()
    {
        if (_redo.FindLast(step => step.Action is UndoRedoTransaction) is { } step && _committed[step.Action].Recorded.OfType<UndoRedoTransaction>().LastOrDefault() is { } nested)
        {
            RecordCommittedTransaction(nested);
        }
    }

    private void RecordCommittedTransaction(IUndoRedoAction action)
    {
        // It is already recorded when an open transaction holds it, or holds a part of it
        var content = _committed[action];
        var isValid = !_transactions.Exists(transaction => transaction.Recorded.Contains(action) || transaction.Recorded.Overlaps(content.Recorded));
        if (Run(cancellationToken => _manager.RecordActionAsync(action, cancellationToken), isValid, changesHistory: _transactions.Count == 0))
        {
            OnRecorded(action, [.. content.Values]);
        }
    }

    public void RecordAppliedTransaction()
    {
        if (_undo.FindLast(step => step.Action is UndoRedoTransaction) is not { } step)
            return;

        Run(cancellationToken => _manager.RecordActionAsync(step.Action, cancellationToken), isValid: false, changesHistory: false);
    }

    private void OnRecorded(IUndoRedoAction action, List<int> values)
    {
        if (_transactions.Count > 0)
        {
            var transaction = _transactions[^1];
            transaction.Values.AddRange(values);
            transaction.Recorded.Add(action);
            if (_committed.TryGetValue(action, out var content))
            {
                transaction.Recorded.UnionWith(content.Recorded);
            }

            if (transaction.Mode is TransactionExecutionMode.Immediate)
            {
                _expectedDocument.AddRange(values);
            }

            return;
        }

        _expectedDocument.AddRange(values);
        AddToHistory(action, values);
    }

    private void AddToHistory(IUndoRedoAction action, List<int> values)
    {
        _redo.Clear();
        if (_merged)
        {
            _undo[^1].Values.AddRange(values);
            return;
        }

        _undo.Add(new Step(action, values));
        if (_undo.Count > _manager.MaxHistoryDepth)
        {
            _undo.RemoveAt(0);
        }
    }

    public void Undo()
    {
        var isValid = _transactions.Count == 0;
        var hasStep = isValid && _undo.Count > 0;
        if (Run(_manager.UndoAsync, isValid, changesHistory: hasStep) && hasStep)
        {
            var step = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(step);
            _expectedDocument.RemoveRange(_expectedDocument.Count - step.Values.Count, step.Values.Count);
        }
    }

    public void Redo()
    {
        var isValid = _transactions.Count == 0;
        var hasStep = isValid && _redo.Count > 0;
        if (Run(_manager.RedoAsync, isValid, changesHistory: hasStep) && hasStep)
        {
            var step = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(step);
            _expectedDocument.AddRange(step.Values);
        }
    }

    public void Clear()
    {
        var isValid = _transactions.Count == 0;
        if (Run(_ => { _manager.Clear(); return ValueTask.CompletedTask; }, isValid, changesHistory: isValid))
        {
            _undo.Clear();
            _redo.Clear();
        }
    }

    public void CreateTransaction(TransactionExecutionMode mode)
    {
        UndoRedoTransaction? transaction = null;
        var isValid = _transactions.Count == 0 || _transactions[^1].Mode == mode;
        Run(_ => { transaction = _manager.CreateTransaction(mode); return ValueTask.CompletedTask; }, isValid, changesHistory: false);

        // The transaction is not opened when a handler throws
        FuzzAssert.Equal(isValid && !_handlerThrew, transaction is not null, "The transaction is not in the expected state");
        if (transaction is not null)
        {
            _transactions.Add(new OpenTransaction(transaction, mode, _expectedDocument.Count));
        }
    }

    public void Commit(bool allowToMerge)
    {
        if (_transactions.Count == 0)
            return;

        var transaction = _transactions[^1];
        transaction.Transaction.AllowToMergeWithPrevious = allowToMerge;
        var isRecorded = _transactions.Count == 1 && transaction.Recorded.Count > 0;
        var isCompleted = Run(transaction.Transaction.CommitAsync, isValid: true, changesHistory: isRecorded, retry: !_recoverWithTheOppositeOperation);
        FuzzAssert.Equal(isCompleted, transaction.Transaction.IsCompleted, "IsCompleted does not match the result of the commit");
        if (!isCompleted)
        {
            if (_compensationThrew)
            {
                SetFaults(actionFault: 0, handlerFault: 0);
                Rollback(dispose: false);
                FuzzAssert.True(transaction.Transaction.IsCompleted, "The rollback did not recover from the failed compensation");
            }

            return;
        }

        _transactions.RemoveAt(_transactions.Count - 1);
        _committed.Add(transaction.Transaction, transaction);
        if (_transactions.Count > 0)
        {
            var parent = _transactions[^1];
            parent.Values.AddRange(transaction.Values);
            if (transaction.Recorded.Count > 0)
            {
                parent.Recorded.Add(transaction.Transaction);
                parent.Recorded.UnionWith(transaction.Recorded);
            }
        }
        else if (isRecorded)
        {
            if (transaction.Mode is TransactionExecutionMode.Deferred)
            {
                _expectedDocument.AddRange(transaction.Values);
            }

            AddToHistory(transaction.Transaction, [.. transaction.Values]);
        }

        // Disposing a committed transaction does nothing
        SetFaults(actionFault: 0, handlerFault: 0);
        Run(_ => transaction.Transaction.DisposeAsync(), isValid: true, changesHistory: false);
    }

    public void CommitOutermost()
    {
        if (_transactions.Count < 2)
            return;

        Run(_transactions[0].Transaction.CommitAsync, isValid: false, changesHistory: false);
    }

    public void Rollback(bool dispose)
    {
        if (_transactions.Count == 0)
            return;

        var transaction = _transactions[^1];
        if (dispose && _fault is Fault.Cancel)
        {
            // DisposeAsync has no cancellation token, so there is nothing to compensate
            _actionsBeforeCompensationFault = 0;
        }

        var isCompleted = Run(dispose ? _ => transaction.Transaction.DisposeAsync() : transaction.Transaction.RollbackAsync, isValid: true, changesHistory: false, retry: !_recoverWithTheOppositeOperation);
        FuzzAssert.Equal(isCompleted, transaction.Transaction.IsCompleted, "IsCompleted does not match the result of the rollback");
        if (isCompleted)
        {
            _transactions.RemoveAt(_transactions.Count - 1);
            _expectedDocument.RemoveRange(transaction.DocumentLength, _expectedDocument.Count - transaction.DocumentLength);
        }
        else if (_compensationThrew)
        {
            SetFaults(actionFault: 0, handlerFault: 0);
            Commit(allowToMerge: false);
            FuzzAssert.True(transaction.Transaction.IsCompleted, "The commit did not recover from the failed compensation");
        }
    }

    public void Validate()
    {
        FuzzAssert.True(_expectedDocument.SequenceEqual(_document), $"The document is [{string.Join(',', _document)}] instead of [{string.Join(',', _expectedDocument)}]");
        FuzzAssert.True(_undo.Select(step => step.Action).Reverse().SequenceEqual(_manager.UndoableActions), $"There are {_manager.UndoableActions.Count} undoable actions, and {_undo.Count} expected");
        FuzzAssert.True(_redo.Select(step => step.Action).Reverse().SequenceEqual(_manager.RedoableActions), $"There are {_manager.RedoableActions.Count} redoable actions, and {_redo.Count} expected");
        FuzzAssert.False(_manager.ActionIsExecuting, "No action is executing");
        FuzzAssert.Equal(_transactions.Count, _manager.TransactionDepth, "The number of open transactions is not the expected one");
        FuzzAssert.Equal(_transactions.Count == 0 && _undo.Count > 0, _manager.CanUndo, "CanUndo is not the expected value");
        FuzzAssert.Equal(_transactions.Count == 0 && _redo.Count > 0, _manager.CanRedo, "CanRedo is not the expected value");
        FuzzAssert.Equal((_manager.CanUndo, _manager.CanRedo, _manager.ActionIsExecuting, _manager.TransactionDepth, _undo.Count, _redo.Count), _displayed, "A change was not notified");
    }

    /// <summary>Runs an operation, and checks that it reports the fault that occurred during it.</summary>
    /// <remarks>When the compensation fails too, the document is partially changed: the operation is retried without fault, and must then complete, unless <paramref name="retry"/> is <see langword="false"/>.</remarks>
    /// <returns><see langword="true"/> when the operation completed: a merge or a handler that throws does not prevent it, whereas an action does.</returns>
    private bool Run(Func<CancellationToken, ValueTask> operation, bool isValid, bool changesHistory, bool retry = true)
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        _cancellationTokenSource = cancellationTokenSource;
        _actionThrew = false;
        _faultOccurred = false;
        _compensationThrew = false;
        _mergeThrew = false;
        _handlerThrew = false;
        _merged = false;
        _historyChanges = 0;

        var isCompleted = false;
        try
        {
            QueueSynchronizationContext.Run(() => operation(cancellationTokenSource.Token));
            isCompleted = true;
            FuzzAssert.True(isValid, "The operation is not valid");
            FuzzAssert.False(_actionThrew || _mergeThrew || _handlerThrew, "The operation did not report the exception");
        }
        catch (InvalidOperationException) when (!isValid)
        {
        }
        catch (ActionException)
        {
            FuzzAssert.True(_actionThrew, "No action failed");
        }
        catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
        {
        }
        catch (AggregateException)
        {
            FuzzAssert.True(_compensationThrew, "The compensation did not fail");
        }
        catch (MergeException)
        {
            isCompleted = true;
            FuzzAssert.True(_mergeThrew && !_actionThrew, "The operation reported the wrong exception");
        }
        catch (UndoRedoNotificationException exception) when (exception.InnerException is HandlerException)
        {
            isCompleted = true;
            FuzzAssert.True(_handlerThrew && !_actionThrew && !_mergeThrew, "The operation reported the wrong exception");
        }

        _assertionFailure?.Throw();
        FuzzAssert.Equal(isCompleted && changesHistory ? 1 : 0, _historyChanges, "HistoryChanged was not raised the expected number of times");
        if (_compensationThrew && retry)
        {
            FuzzAssert.False(isCompleted, "The operation did not report the failure of the compensation");
            SetFaults(actionFault: 0, handlerFault: 0);
            isCompleted = Run(operation, isValid, changesHistory);
            FuzzAssert.True(isCompleted, "The operation did not recover from the failed compensation");
        }

        return isCompleted;
    }

    /// <summary>Runs the assertions of a callback. The manager catches the exceptions of the callbacks and only reports one, so the failure is kept for <see cref="Run"/> to report.</summary>
    private void Check(Action assertions)
    {
        try
        {
            assertions();
        }
        catch (FuzzAssertionException exception)
        {
            _assertionFailure ??= ExceptionDispatchInfo.Capture(exception);
            throw;
        }
    }

    private async ValueTask RunActionAsync(Action change)
    {
        FuzzAssert.True(_manager.ActionIsExecuting && !_manager.CanUndo && !_manager.CanRedo, "The manager does not report that an action is executing");
        FuzzAssert.True(_displayed is { ActionIsExecuting: true, CanUndo: false, CanRedo: false }, "The start of the action was not notified");
        FuzzAssert.True(SynchronizationContext.Current is QueueSynchronizationContext, "The action does not run on the context of the caller");

        if (_asynchronous)
        {
            await Task.Yield();
        }

        if (_faultOccurred && _actionsBeforeCompensationFault > 0 && --_actionsBeforeCompensationFault == 0)
        {
            _compensationThrew = true;
            throw new ActionException();
        }

        if (_fault is Fault.Throw or Fault.Cancel && _actionsBeforeFault-- == 0)
        {
            // A single fault for each operation, and possibly another one for its compensation
            var fault = _fault;
            _fault = Fault.None;
            _faultOccurred = true;
            if (fault is Fault.Throw)
            {
                _actionThrew = true;
                throw new ActionException();
            }

            await _cancellationTokenSource!.CancelAsync();
        }

        change();
    }

    private void Display(PropertyChangedEventArgs e)
    {
        FuzzAssert.True(SynchronizationContext.Current is QueueSynchronizationContext, "The handler does not run on the context of the caller");
        switch (e.PropertyName)
        {
            case nameof(UndoRedoManager.CanUndo):
                _displayed.CanUndo = _manager.CanUndo;
                break;

            case nameof(UndoRedoManager.CanRedo):
                _displayed.CanRedo = _manager.CanRedo;
                break;

            case nameof(UndoRedoManager.ActionIsExecuting):
                _displayed.ActionIsExecuting = _manager.ActionIsExecuting;
                break;

            case nameof(UndoRedoManager.TransactionDepth):
                _displayed.TransactionDepth = _manager.TransactionDepth;
                break;

            case nameof(UndoRedoManager.UndoableActions):
                _displayed.UndoSteps = _manager.UndoableActions.Count;
                break;

            case nameof(UndoRedoManager.RedoableActions):
                _displayed.RedoSteps = _manager.RedoableActions.Count;
                break;

            default:
                FuzzAssert.Fail($"Unknown property '{e.PropertyName}'");
                break;
        }
    }

    private void OnHistoryChanged()
    {
        _historyChanges++;
        FuzzAssert.True(SynchronizationContext.Current is QueueSynchronizationContext, "The handler does not run on the context of the caller");
        FuzzAssert.False(_manager.ActionIsExecuting, "HistoryChanged is raised while an action is executing");
        FuzzAssert.Equal(0, _manager.TransactionDepth, "HistoryChanged is raised while a transaction is open");
        FuzzAssert.Equal(_manager.UndoableActions.Count > 0, _manager.CanUndo, "CanUndo is not up to date when HistoryChanged is raised");
        FuzzAssert.Equal(_manager.RedoableActions.Count > 0, _manager.CanRedo, "CanRedo is not up to date when HistoryChanged is raised");
    }

    private void ThrowIfHandlerFault()
    {
        if (_notificationsBeforeFault > 0 && --_notificationsBeforeFault == 0)
        {
            _handlerThrew = true;
            throw new HandlerException();
        }
    }

    private enum Fault
    {
        None,
        Throw,
        Cancel,
        ThrowInMerge,
    }

    private sealed record Step(IUndoRedoAction Action, List<int> Values);

    private sealed record OpenTransaction(UndoRedoTransaction Transaction, TransactionExecutionMode Mode, int DocumentLength)
    {
        public List<int> Values { get; } = [];

        public HashSet<IUndoRedoAction> Recorded { get; } = [];
    }

#pragma warning disable CA1032 // Implement standard exception constructors: they only identify the faults
    private sealed class ActionException : Exception;

    private sealed class MergeException : Exception;

    private sealed class HandlerException : Exception;
#pragma warning restore CA1032

    private sealed class AppendAction(UndoRedoModel model, int value) : UndoRedoActionBase
    {
        private readonly List<int> _values = [value];

        protected override ValueTask ExecuteCoreAsync(CancellationToken cancellationToken)
            => model.RunActionAsync(() => model._document.AddRange(_values));

        protected override ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken)
            => model.RunActionAsync(() =>
            {
                var document = model._document;
                FuzzAssert.True(document.TakeLast(_values.Count).SequenceEqual(_values), "The actions are not reverted in the reverse order");
                document.RemoveRange(document.Count - _values.Count, _values.Count);
            });

        public override async ValueTask<bool> TryToMergeAsync(IUndoRedoAction followingAction, CancellationToken cancellationToken = default)
        {
            model.Check(() => FuzzAssert.True(model._manager.ActionIsExecuting && !model._manager.CanUndo, "The manager does not report that a merge is running"));
            if (model._asynchronous)
            {
                await Task.Yield();
            }

            if (model._fault is Fault.ThrowInMerge)
            {
                model._mergeThrew = true;
                throw new MergeException();
            }

            if (followingAction is not AppendAction append)
                return false;

            _values.AddRange(append._values);
            model._merged = true;
            return true;
        }
    }

    /// <summary>Runs the callbacks on the thread that calls <see cref="Run"/>, as the message loop of a UI framework does.</summary>
    private sealed class QueueSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = [];

        public static void Run(Func<ValueTask> operation)
        {
            var previousContext = Current;
            var context = new QueueSynchronizationContext();
            SetSynchronizationContext(context);
            try
            {
                var task = operation().AsTask();
                while (context._queue.TryDequeue(out var item))
                {
                    item.Callback(item.State);
                }

                // Nothing else is asynchronous, so the operation would only be pending if it had left the context
                FuzzAssert.True(task.IsCompleted, "The operation continues outside of the context of the caller");
                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previousContext);
            }
        }

        // Only the thread that runs the operation posts, as long as the library stays on the context
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));
    }
}
