using System.Collections.Concurrent;

namespace Meziantou.Framework.UndoRedo.Tests;

public sealed class UndoRedoManagerTests
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private static (UndoRedoDelegateAction Action, List<string> Log) CreateLoggingAction(string name)
    {
        var log = new List<string>();
        var action = new UndoRedoDelegateAction(
            execute: _ => { log.Add($"do:{name}"); return ValueTask.CompletedTask; },
            unexecute: _ => { log.Add($"undo:{name}"); return ValueTask.CompletedTask; });
        return (action, log);
    }

    [Fact]
    public async Task ReadmeExample_RecordUndoRedo()
    {
        #region UndoRedoManager_RecordUndoRedo
        var manager = new UndoRedoManager();
        var list = new List<int>();

        await manager.RecordActionAsync(
            execute: () => list.Add(1),
            unexecute: () => list.RemoveAt(list.Count - 1));
        Assert.Equal([1], list);

        await manager.UndoAsync();
        Assert.Empty(list);

        await manager.RedoAsync();
        Assert.Equal([1], list);
        #endregion
    }

    [Fact]
    public async Task ReadmeExample_DelegateAction()
    {
        #region UndoRedoManager_DelegateAction
        var manager = new UndoRedoManager();
        var items = new List<string>();

        // Asynchronous execute, synchronous unexecute
        var action = new UndoRedoDelegateAction(
            execute: async cancellationToken =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
                items.Add("item");
            },
            unexecute: () => items.Remove("item"));

        await manager.RecordActionAsync(action);
        Assert.Equal(["item"], items);
        #endregion
    }

    [Fact]
    public void ReadmeExample_MaxHistoryDepth()
    {
        #region UndoRedoManager_MaxHistoryDepth
        var manager = new UndoRedoManager(maxHistoryDepth: 100);
        #endregion

        Assert.Equal(100, manager.MaxHistoryDepth);
    }

    [Fact]
    public async Task ReadmeExample_CustomAction()
    {
        var manager = new UndoRedoManager();
        var list = new List<int>();

        #region UndoRedoManager_RecordCustomAction
        await manager.RecordActionAsync(new AddItemAction(list, 42));
        #endregion

        Assert.Equal([42], list);
        await manager.UndoAsync(CancellationToken);
        Assert.Empty(list);
    }

    [Fact]
    public async Task ReadmeExample_Transaction()
    {
        #region UndoRedoManager_Transaction
        var manager = new UndoRedoManager();
        var list = new List<int>();

        await using (var transaction = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(() => list.Add(1), () => list.Remove(1));
            await manager.RecordActionAsync(() => list.Add(2), () => list.Remove(2));
            await transaction.CommitAsync();
        }

        Assert.Equal([1, 2], list);

        // A single UndoAsync reverts both actions
        await manager.UndoAsync();
        Assert.Empty(list);
        #endregion
    }

    [Fact]
    public async Task UndoRedoManager_Example()
    {
        #region UndoRedoManager_Usage
        var manager = new UndoRedoManager();
        var list = new List<int>();

        // Asynchronous execute and unexecute delegates
        await manager.RecordActionAsync(
            execute: ct => { list.Add(1); return ValueTask.CompletedTask; },
            unexecute: ct => { list.RemoveAt(list.Count - 1); return ValueTask.CompletedTask; });

        // Synchronous execute and unexecute delegates
        await manager.RecordActionAsync(
            execute: () => list.Add(2),
            unexecute: () => list.RemoveAt(list.Count - 1));
        Assert.Equal([1, 2], list);

        await manager.UndoAsync();
        Assert.Equal([1], list);

        await manager.RedoAsync();
        Assert.Equal([1, 2], list);
        #endregion
    }

    [Fact]
    public async Task UndoRedoDelegateAction_Example()
    {
        #region UndoRedoDelegateAction_Usage
        var savedContents = new List<string>();

        async ValueTask SaveAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(1, cancellationToken);
            savedContents.Add("content");
        }

        void Restore() => savedContents.RemoveAt(savedContents.Count - 1);

        // Asynchronous execute, synchronous unexecute
        var action = new UndoRedoDelegateAction(
            execute: ct => SaveAsync(ct),
            unexecute: () => Restore());

        var manager = new UndoRedoManager();
        await manager.RecordActionAsync(action);
        Assert.Equal(["content"], savedContents);

        await manager.UndoAsync();
        Assert.Empty(savedContents);
        #endregion
    }

    [Fact]
    public async Task RecordAction_ExecutesActionAndEnablesUndo()
    {
        var manager = new UndoRedoManager();
        var (action, log) = CreateLoggingAction("a");

        await manager.RecordActionAsync(action, CancellationToken);

        Assert.Equal(["do:a"], log);
        Assert.True(manager.CanUndo);
        Assert.False(manager.CanRedo);
    }

    [Fact]
    public async Task Undo_RevertsAction_Redo_ReExecutes()
    {
        var manager = new UndoRedoManager();
        var (action, log) = CreateLoggingAction("a");
        await manager.RecordActionAsync(action, CancellationToken);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["do:a", "undo:a"], log);
        Assert.False(manager.CanUndo);
        Assert.True(manager.CanRedo);

        await manager.RedoAsync(CancellationToken);
        Assert.Equal(["do:a", "undo:a", "do:a"], log);
        Assert.True(manager.CanUndo);
        Assert.False(manager.CanRedo);
    }

    [Fact]
    public async Task RecordAction_AfterUndo_ClearsRedoBuffer()
    {
        var manager = new UndoRedoManager();
        await manager.RecordActionAsync(CreateLoggingAction("a").Action, CancellationToken);
        await manager.UndoAsync(CancellationToken);
        Assert.True(manager.CanRedo);

        await manager.RecordActionAsync(CreateLoggingAction("b").Action, CancellationToken);

        Assert.False(manager.CanRedo);
        Assert.True(manager.CanUndo);
    }

    [Fact]
    public async Task Clear_EmptiesBothBuffers()
    {
        var manager = new UndoRedoManager();
        await manager.RecordActionAsync(CreateLoggingAction("a").Action, CancellationToken);
        await manager.UndoAsync(CancellationToken);

        manager.Clear();

        Assert.False(manager.CanUndo);
        Assert.False(manager.CanRedo);
    }

    [Fact]
    public async Task UndoRedoDelegateAction_RunsProvidedDelegates()
    {
        var manager = new UndoRedoManager();
        var value = 0;

        await manager.RecordActionAsync(
            execute: _ => { value = 42; return ValueTask.CompletedTask; },
            unexecute: _ => { value = 0; return ValueTask.CompletedTask; },
            CancellationToken);

        Assert.Equal(42, value);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, value);
    }

    [Fact]
    public async Task Merge_CollapsesConsecutiveActionsIntoSingleUndoStep()
    {
        var manager = new UndoRedoManager();
        var sum = 0;
        var first = new AddAction(v => sum += v, v => sum -= v, value: 1);
        var second = new AddAction(v => sum += v, v => sum -= v, value: 2) { AllowToMergeWithPrevious = true };

        // first executes (sum=1), then second executes (sum=3) and is merged into first.

        await manager.RecordActionAsync(first, CancellationToken);
        await manager.RecordActionAsync(second, CancellationToken);

        Assert.Equal(3, sum);
        Assert.Single(manager.UndoableActions);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, sum); // both reverted in a single undo
        Assert.False(manager.CanUndo);
    }

    [Fact]
    public async Task Merge_ClearsRedoBuffer()
    {
        var manager = new UndoRedoManager();
        var sum = 0;

        await manager.RecordActionAsync(new AddAction(v => sum += v, v => sum -= v, value: 1), CancellationToken);
        await manager.RecordActionAsync(new AddAction(v => sum += v, v => sum -= v, value: 2), CancellationToken);
        await manager.UndoAsync(CancellationToken);
        Assert.True(manager.CanRedo);

        // Recording moves the history forward, so the redo buffer must be dropped even when the action is merged.
        await manager.RecordActionAsync(new AddAction(v => sum += v, v => sum -= v, value: 4) { AllowToMergeWithPrevious = true }, CancellationToken);

        Assert.False(manager.CanRedo);
        Assert.Equal(5, sum);
        Assert.Single(manager.UndoableActions);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, sum);
    }

    [Fact]
    public async Task Merge_RefusedByPreviousAction_RecordsItsOwnStep()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);

        // The previous action is a delegate action, whose TryToMergeAsync always refuses.
        var refused = new UndoRedoDelegateAction(() => log.Add("do:b"), () => log.Add("undo:b")) { AllowToMergeWithPrevious = true };
        await manager.RecordActionAsync(refused, CancellationToken);

        Assert.Equal(2, manager.UndoableActions.Count);

        await manager.UndoAsync(CancellationToken);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["do:a", "do:b", "undo:b", "undo:a"], log);
    }

    [Fact]
    public async Task Merge_OnAnEmptyHistory_RecordsItsOwnStep()
    {
        var manager = new UndoRedoManager();
        var sum = 0;

        await manager.RecordActionAsync(new AddAction(v => sum += v, v => sum -= v, value: 1) { AllowToMergeWithPrevious = true }, CancellationToken);

        Assert.Equal(1, sum);
        Assert.Single(manager.UndoableActions);
    }

    [Fact]
    public async Task Merge_InsideATransaction_CollapsesTheActions()
    {
        var manager = new UndoRedoManager();
        var sum = 0;

        var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate);
        await manager.RecordActionAsync(new AddAction(v => sum += v, v => sum -= v, value: 1), CancellationToken);
        await manager.RecordActionAsync(new AddAction(v => sum += v, v => sum -= v, value: 2) { AllowToMergeWithPrevious = true }, CancellationToken);
        await transaction.CommitAsync(CancellationToken);

        Assert.Equal(3, sum);
        Assert.Single(manager.UndoableActions);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, sum);
    }

    [Fact]
    public async Task Merge_ThatThrows_StillRecordsTheAppliedActionAndClearsRedo()
    {
        var manager = new UndoRedoManager();
        var doc = new List<string>();

        await manager.RecordActionAsync(new ThrowingMergeAction(doc, "p"), CancellationToken);
        await manager.RecordActionAsync(() => doc.Add("y"), () => doc.Remove("y"), CancellationToken);
        await manager.UndoAsync(CancellationToken);
        Assert.True(manager.CanRedo);

        var following = new UndoRedoDelegateAction(() => doc.Add("n"), () => doc.Remove("n")) { AllowToMergeWithPrevious = true };
        await Assert.ThrowsAsync<InvalidCastException>(async () => await manager.RecordActionAsync(following, CancellationToken));

        // The action was applied, so the history must describe it and the superseded redo entry must be gone.
        Assert.Equal(["p", "n"], doc);
        Assert.Equal(2, manager.UndoableActions.Count);
        Assert.False(manager.CanRedo);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["p"], doc);
    }

    [Fact]
    public async Task Merge_FromInsideTryToMergeAsync_CannotChangeTheHistory()
    {
        var manager = new UndoRedoManager();
        var doc = new List<string>();
        var reentrant = new ReentrantMergeAction(doc, "p", manager);

        await manager.RecordActionAsync(reentrant, CancellationToken);
        await manager.RecordActionAsync(
            new UndoRedoDelegateAction(() => doc.Add("n"), () => doc.Remove("n")) { AllowToMergeWithPrevious = true },
            CancellationToken);

        Assert.True(reentrant.ObservedActionIsExecuting);
        Assert.True(reentrant.UndoWasRejected);
        Assert.Equal(["p", "n"], doc);
        Assert.Equal(2, manager.UndoableActions.Count);
    }

    [Fact]
    public async Task UndoRedoTransaction_Example()
    {
        #region UndoRedoTransaction_Usage
        var manager = new UndoRedoManager();
        var list = new List<string>();

        await using (var transaction = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(() => list.Add("first"), () => list.Remove("first"));
            await manager.RecordActionAsync(() => list.Add("second"), () => list.Remove("second"));
            await transaction.CommitAsync();
        }

        Assert.Equal(["first", "second"], list);

        // A single UndoAsync reverts both actions
        await manager.UndoAsync();
        Assert.Empty(list);
        #endregion
    }

    [Fact]
    public async Task Transaction_GroupsActionsIntoSingleUndoStep()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        await using (var transaction = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(_ => { log.Add("do:a"); return ValueTask.CompletedTask; }, _ => { log.Add("undo:a"); return ValueTask.CompletedTask; }, CancellationToken);
            await manager.RecordActionAsync(_ => { log.Add("do:b"); return ValueTask.CompletedTask; }, _ => { log.Add("undo:b"); return ValueTask.CompletedTask; }, CancellationToken);

            // A deferred transaction runs nothing until it is committed.
            Assert.Empty(log);
            await transaction.CommitAsync(CancellationToken);
        }

        Assert.Equal(["do:a", "do:b"], log);
        Assert.Single(manager.UndoableActions);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["do:a", "do:b", "undo:b", "undo:a"], log); // reverted in reverse order
        Assert.False(manager.CanUndo);

        await manager.RedoAsync(CancellationToken);
        Assert.Equal(["do:a", "do:b", "undo:b", "undo:a", "do:a", "do:b"], log);
    }

    [Fact]
    public async Task Transaction_Immediate_RunsActionsAsTheyAreRecorded()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        await using (var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate))
        {
            await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
            Assert.Equal(["do:a"], log);

            await manager.RecordActionAsync(() => log.Add("do:b"), () => log.Add("undo:b"), CancellationToken);
            await transaction.CommitAsync(CancellationToken);
        }

        Assert.Equal(["do:a", "do:b"], log);
        Assert.Single(manager.UndoableActions);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["do:a", "do:b", "undo:b", "undo:a"], log);
    }

    [Fact]
    public async Task Transaction_Rollback_RevertsExecutedActions()
    {
        var manager = new UndoRedoManager();
        var value = 0;

        var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate);
        await manager.RecordActionAsync(_ => { value += 1; return ValueTask.CompletedTask; }, _ => { value -= 1; return ValueTask.CompletedTask; }, CancellationToken);
        await manager.RecordActionAsync(_ => { value += 10; return ValueTask.CompletedTask; }, _ => { value -= 10; return ValueTask.CompletedTask; }, CancellationToken);
        Assert.Equal(11, value);

        await transaction.RollbackAsync(CancellationToken);

        Assert.Equal(0, value);
        Assert.False(manager.CanUndo);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task Transaction_Nested_Commit_UndoRevertsEveryAction(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        var outer = manager.CreateTransaction(mode);
        var inner = manager.CreateTransaction(mode);
        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await inner.CommitAsync(CancellationToken);
        await outer.CommitAsync(CancellationToken);

        Assert.Equal(["do:a"], log);
        Assert.Single(manager.UndoableActions);

        // The outer transaction only holds an already-applied nested transaction; undo must still revert it.
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["do:a", "undo:a"], log);
        Assert.False(manager.CanUndo);
        Assert.True(manager.CanRedo);

        await manager.RedoAsync(CancellationToken);
        Assert.Equal(["do:a", "undo:a", "do:a"], log);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task Transaction_Nested_RollbackOuter_RevertsTheCommittedInnerTransaction(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        var outer = manager.CreateTransaction(mode);
        var inner = manager.CreateTransaction(mode);
        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await inner.CommitAsync(CancellationToken);

        await outer.RollbackAsync(CancellationToken);

        // Whatever the inner transaction applied must be reverted; nothing may stay applied without a way back.
        var expected = mode is TransactionExecutionMode.Immediate ? new[] { "do:a", "undo:a" } : [];
        Assert.Equal(expected, log);
        Assert.False(manager.CanUndo);
        Assert.False(manager.CanRedo);
    }

    [Fact]
    public async Task Transaction_Nested_RecordsSingleUndoStep()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        await using (var outer = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(_ => { log.Add("do:a"); return ValueTask.CompletedTask; }, _ => { log.Add("undo:a"); return ValueTask.CompletedTask; }, CancellationToken);
            await using (var inner = manager.CreateTransaction())
            {
                await manager.RecordActionAsync(_ => { log.Add("do:b"); return ValueTask.CompletedTask; }, _ => { log.Add("undo:b"); return ValueTask.CompletedTask; }, CancellationToken);
                await inner.CommitAsync(CancellationToken);
            }

            await outer.CommitAsync(CancellationToken);
        }

        Assert.Single(manager.UndoableActions);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["do:a", "do:b", "undo:b", "undo:a"], log);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred, TransactionExecutionMode.Immediate)]
    [InlineData(TransactionExecutionMode.Immediate, TransactionExecutionMode.Deferred)]
    public void Transaction_NestingADifferentExecutionMode_Throws(TransactionExecutionMode outerMode, TransactionExecutionMode innerMode)
    {
        var manager = new UndoRedoManager();
        _ = manager.CreateTransaction(outerMode);

        // Mixing the modes would execute the nested actions before the enclosing ones, so undo would
        // not be the inverse of execute.
        Assert.Throws<InvalidOperationException>(() => manager.CreateTransaction(innerMode));
    }

    [Fact]
    public async Task Transaction_Dispose_RollsBackWhenNotCommitted()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        await using (manager.CreateTransaction(TransactionExecutionMode.Immediate))
        {
            await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        }

        Assert.Equal(["do:a", "undo:a"], log);
        Assert.False(manager.CanUndo);
        Assert.Equal(0, manager.TransactionDepth);
    }

    [Fact]
    public async Task Transaction_ExceptionInTheScope_DiscardsTheWorkAndKeepsTheOriginalException()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        var exception = await Assert.ThrowsAsync<FormatException>(async () =>
        {
            await using (manager.CreateTransaction())
            {
                await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
                throw new FormatException("the caller failed");
            }
        });

        Assert.Equal("the caller failed", exception.Message);
        Assert.Empty(log); // the abandoned work must never be applied on the way out
        Assert.False(manager.CanUndo);
    }

    [Fact]
    public async Task Transaction_ActionThatFailsToExecute_IsNotPartOfTheTransaction()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate);
        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(
            () => throw new InvalidOperationException("boom"),
            () => log.Add("undo:b"),
            CancellationToken));
        await transaction.CommitAsync(CancellationToken);

        Assert.Equal(["do:a"], log);

        await manager.UndoAsync(CancellationToken);
        await manager.RedoAsync(CancellationToken);

        // The failed action must not run for the first time during redo.
        Assert.Equal(["do:a", "undo:a", "do:a"], log);
    }

    [Fact]
    public async Task Transaction_CommitOuterWhileInnerIsOpen_Throws()
    {
        var manager = new UndoRedoManager();
        var outer = manager.CreateTransaction();
        var inner = manager.CreateTransaction();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await outer.CommitAsync(CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await outer.RollbackAsync(CancellationToken));

        await inner.CommitAsync(CancellationToken);
        await outer.CommitAsync(CancellationToken);
    }

    [Fact]
    public async Task Transaction_CompletedTwice_Throws()
    {
        var manager = new UndoRedoManager();

        var outer = manager.CreateTransaction();
        var inner = manager.CreateTransaction();
        await inner.CommitAsync(CancellationToken);

        // Completing an already completed transaction must not silently complete the enclosing one.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await inner.CommitAsync(CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await inner.RollbackAsync(CancellationToken));

        // Disposing an already completed transaction stays a no-op.
        await inner.DisposeAsync();

        await outer.CommitAsync(CancellationToken);
    }

    [Fact]
    public async Task Transaction_CommitFailure_RevertsAlreadyExecutedActionsAndStaysOpen()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        var transaction = manager.CreateTransaction();
        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await manager.RecordActionAsync(() => throw new InvalidOperationException("boom"), () => log.Add("undo:b"), CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await transaction.CommitAsync(CancellationToken));

        Assert.Equal(["do:a", "undo:a"], log);
        Assert.False(manager.CanUndo);

        // The transaction is left open so the caller can still roll it back or retry.
        Assert.False(transaction.IsCompleted);
        Assert.Equal(1, manager.TransactionDepth);

        await transaction.RollbackAsync(CancellationToken);
        Assert.True(transaction.IsCompleted);
    }

    [Fact]
    public async Task Transaction_RollbackFailure_StaysOpenSoItCanBeRetried()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        var failOnUndo = true;

        var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate);
        await manager.RecordActionAsync(
            () => log.Add("do:a"),
            () => { if (failOnUndo) throw new InvalidOperationException("boom"); log.Add("undo:a"); },
            CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await transaction.RollbackAsync(CancellationToken));
        Assert.False(transaction.IsCompleted);
        Assert.Equal(1, manager.TransactionDepth);

        failOnUndo = false;
        await transaction.RollbackAsync(CancellationToken);

        Assert.Equal(["do:a", "undo:a"], log);
        Assert.True(transaction.IsCompleted);
        Assert.Equal(0, manager.TransactionDepth);
    }

    [Fact]
    public async Task Transaction_UndoFailure_ReappliesRevertedActions()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        var failOnUndo = true;

        await using (var transaction = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
            await manager.RecordActionAsync(
                () => log.Add("do:b"),
                () => { if (failOnUndo) throw new InvalidOperationException("boom"); log.Add("undo:b"); },
                CancellationToken);
            await manager.RecordActionAsync(() => log.Add("do:c"), () => log.Add("undo:c"), CancellationToken);
            await transaction.CommitAsync(CancellationToken);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.UndoAsync(CancellationToken));

        // "b" failed to revert, so "c" is re-applied and the step stays fully executed and undoable.
        Assert.Equal(["do:a", "do:b", "do:c", "undo:c", "do:c"], log);
        Assert.True(manager.CanUndo);
        Assert.False(manager.CanRedo);

        failOnUndo = false;
        log.Clear();
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["undo:c", "undo:b", "undo:a"], log);
    }

    [Fact]
    public async Task Transaction_Commit_CanceledBetweenActions_RevertsAlreadyExecutedActionsAndStaysOpen()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        using var cts = new CancellationTokenSource();
        CancellationToken? revertToken = null;

        var transaction = manager.CreateTransaction();
        await manager.RecordActionAsync(
            () => log.Add("do:a"),
            ct => { revertToken = ct; log.Add("undo:a"); return ValueTask.CompletedTask; },
            CancellationToken);
        await manager.RecordActionAsync(() => { log.Add("do:b"); cts.Cancel(); }, () => log.Add("undo:b"), CancellationToken);
        await manager.RecordActionAsync(() => log.Add("do:c"), () => log.Add("undo:c"), CancellationToken);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(async () => await transaction.CommitAsync(cts.Token));

        Assert.Equal(cts.Token, exception.CancellationToken);
        Assert.Equal(["do:a", "do:b", "undo:b", "undo:a"], log);
        Assert.Equal(CancellationToken.None, revertToken);
        Assert.False(transaction.IsCompleted);
        Assert.False(manager.ActionIsExecuting);
        Assert.Empty(manager.UndoableActions);

        log.Clear();
        await transaction.CommitAsync(CancellationToken);
        Assert.Equal(["do:a", "do:b", "do:c"], log);

        log.Clear();
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["undo:c", "undo:b", "undo:a"], log);
    }

    [Fact]
    public async Task Transaction_Commit_CanceledBetweenActions_DisposeLeavesNothingApplied()
    {
        #region UndoRedoTransaction_Canceled
        var manager = new UndoRedoManager();
        var list = new List<int>();
        using var cancellationTokenSource = new CancellationTokenSource();

        try
        {
            await using var transaction = manager.CreateTransaction();
            await manager.RecordActionAsync(() => list.Add(1), () => list.Remove(1));
            await manager.RecordActionAsync(
                execute: () => { list.Add(2); cancellationTokenSource.Cancel(); },
                unexecute: () => list.Remove(2));
            await manager.RecordActionAsync(() => list.Add(3), () => list.Remove(3));

            // The second action cancels the token, so the commit stops before the third one
            await transaction.CommitAsync(cancellationTokenSource.Token);
        }
        catch (OperationCanceledException)
        {
        }

        // The actions that already ran were reverted
        Assert.Empty(list);
        Assert.False(manager.CanUndo);
        #endregion

        Assert.Equal(0, manager.TransactionDepth);
    }

    [Fact]
    public async Task Transaction_Commit_CanceledByTheLastAction_Succeeds()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        using var cts = new CancellationTokenSource();

        var transaction = manager.CreateTransaction();
        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await manager.RecordActionAsync(() => { log.Add("do:b"); cts.Cancel(); }, () => log.Add("undo:b"), CancellationToken);
        await transaction.CommitAsync(cts.Token);

        Assert.Equal(["do:a", "do:b"], log);
        Assert.True(transaction.IsCompleted);
        Assert.True(manager.CanUndo);
    }

    [Fact]
    public async Task Transaction_Commit_CanceledBetweenActionsAndRevertFails_ThrowsAggregateException()
    {
        var manager = new UndoRedoManager();
        using var cts = new CancellationTokenSource();

        var transaction = manager.CreateTransaction();
        await manager.RecordActionAsync(() => cts.Cancel(), () => throw new NotSupportedException("cannot revert a"), CancellationToken);
        await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);

        var exception = await Assert.ThrowsAsync<AggregateException>(async () => await transaction.CommitAsync(cts.Token));

        Assert.Collection(
            exception.InnerExceptions,
            first => Assert.IsType<OperationCanceledException>(first),
            second => Assert.IsType<NotSupportedException>(second));
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task Transaction_Undo_CanceledBetweenActions_ReappliesRevertedActions(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        using var cts = new CancellationTokenSource();
        CancellationToken? reapplyToken = null;

        await using (var transaction = manager.CreateTransaction(mode))
        {
            await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
            await manager.RecordActionAsync(() => log.Add("do:b"), () => { log.Add("undo:b"); cts.Cancel(); }, CancellationToken);
            await manager.RecordActionAsync(
                ct => { reapplyToken = ct; log.Add("do:c"); return ValueTask.CompletedTask; },
                () => log.Add("undo:c"),
                CancellationToken);
            await transaction.CommitAsync(CancellationToken);
        }

        log.Clear();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await manager.UndoAsync(cts.Token));

        Assert.Equal(["undo:c", "undo:b", "do:b", "do:c"], log);
        Assert.Equal(CancellationToken.None, reapplyToken);
        Assert.True(manager.CanUndo);
        Assert.False(manager.CanRedo);

        log.Clear();
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["undo:c", "undo:b", "undo:a"], log);
    }

    [Fact]
    public async Task Transaction_Redo_CanceledBetweenActions_RevertsAlreadyExecutedActions()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        using var cts = new CancellationTokenSource();
        var cancelOnExecute = false;

        await using (var transaction = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(
                () => { log.Add("do:a"); if (cancelOnExecute) cts.Cancel(); },
                () => log.Add("undo:a"),
                CancellationToken);
            await manager.RecordActionAsync(() => log.Add("do:b"), () => log.Add("undo:b"), CancellationToken);
            await transaction.CommitAsync(CancellationToken);
        }

        await manager.UndoAsync(CancellationToken);

        log.Clear();
        cancelOnExecute = true;
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await manager.RedoAsync(cts.Token));

        Assert.Equal(["do:a", "undo:a"], log);
        Assert.False(manager.CanUndo);
        Assert.True(manager.CanRedo);

        log.Clear();
        await manager.RedoAsync(CancellationToken);
        Assert.Equal(["do:a", "do:b"], log);
    }

    [Fact]
    public async Task Transaction_Rollback_CanceledBetweenActions_StaysOpenSoItCanBeRetried()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        using var cts = new CancellationTokenSource();

        var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate);
        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await manager.RecordActionAsync(() => log.Add("do:b"), () => { log.Add("undo:b"); cts.Cancel(); }, CancellationToken);

        log.Clear();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await transaction.RollbackAsync(cts.Token));

        Assert.Equal(["undo:b", "do:b"], log);
        Assert.False(transaction.IsCompleted);
        Assert.Equal(1, manager.TransactionDepth);

        log.Clear();
        await transaction.RollbackAsync(CancellationToken);
        Assert.Equal(["undo:b", "undo:a"], log);
        Assert.True(transaction.IsCompleted);
    }

    [Theory]
    [InlineData("a", true, "do:a undo:a", false, "undo:d undo:c undo:b undo:a")]
    [InlineData("b", true, "do:a do:b undo:b undo:a", true, "undo:d undo:c undo:b do:b do:c do:d")]
    [InlineData("c", true, "do:a do:b do:c undo:c undo:b undo:a", true, "undo:d undo:c do:c do:d")]
    [InlineData("d", false, "do:a do:b do:c do:d", true, "undo:d do:d")]
    public async Task Transaction_Nested_CanceledBetweenActions_IsAllOrNothing(string cancelingAction, bool commitIsCanceled, string expectedCommit, bool undoIsCanceled, string expectedUndo)
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        using var commitCts = new CancellationTokenSource();
        using var undoCts = new CancellationTokenSource();

        // "a", then "b" and "c" in a nested transaction, then "d"
        var outer = manager.CreateTransaction();
        await RecordAsync("a");
        var inner = manager.CreateTransaction();
        await RecordAsync("b");
        await RecordAsync("c");
        await inner.CommitAsync(CancellationToken);
        await RecordAsync("d");

        if (commitIsCanceled)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await outer.CommitAsync(commitCts.Token));
        }
        else
        {
            await outer.CommitAsync(commitCts.Token);
        }

        Assert.Equal(expectedCommit, string.Join(' ', log));

        // The step must be fully applied whether it was applied at once or retried
        if (commitIsCanceled)
        {
            log.Clear();
            await outer.CommitAsync(CancellationToken);
            Assert.Equal("do:a do:b do:c do:d", string.Join(' ', log));
        }

        log.Clear();
        if (undoIsCanceled)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await manager.UndoAsync(undoCts.Token));
        }
        else
        {
            await manager.UndoAsync(undoCts.Token);
        }

        Assert.Equal(expectedUndo, string.Join(' ', log));
        Assert.Equal(undoIsCanceled, manager.CanUndo);
        Assert.Equal(!undoIsCanceled, manager.CanRedo);

        if (undoIsCanceled)
        {
            log.Clear();
            await manager.UndoAsync(CancellationToken);
            Assert.Equal("undo:d undo:c undo:b undo:a", string.Join(' ', log));
        }

        ValueTask RecordAsync(string name) => manager.RecordActionAsync(
            () => Run($"do:{name}", name, commitCts),
            () => Run($"undo:{name}", name, undoCts),
            CancellationToken);

        void Run(string entry, string name, CancellationTokenSource cts)
        {
            log.Add(entry);

            // Undoing also runs as the compensation of a canceled commit, and must not cancel the undo that follows
            if (name == cancelingAction && (cts == commitCts || outer.IsCompleted))
            {
                cts.Cancel();
            }
        }
    }

    [Fact]
    public async Task Transaction_CompensationFailure_ThrowsAggregateExceptionPreservingBothCauses()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        var transaction = manager.CreateTransaction();
        await manager.RecordActionAsync(() => log.Add("do:a"), () => throw new NotSupportedException("cannot revert a"), CancellationToken);
        await manager.RecordActionAsync(() => throw new InvalidOperationException("boom"), () => log.Add("undo:b"), CancellationToken);

        var exception = await Assert.ThrowsAsync<AggregateException>(async () => await transaction.CommitAsync(CancellationToken));

        Assert.Collection(
            exception.InnerExceptions,
            first => Assert.IsType<InvalidOperationException>(first),
            second => Assert.IsType<NotSupportedException>(second));
        Assert.Equal(["do:a"], log); // "a" is knowingly left applied
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transaction_CompensationFailureDuringCommit_CommitResumesFromTheAppliedActions(bool nested)
    {
        var manager = new UndoRedoManager();
        var document = new FailingDocument();
        var transaction = await CreateTransactionAsync(manager, document, nested);

        // "c" is reverted, then "b" cannot be
        document.FailOn("do:d", "undo:b");
        await Assert.ThrowsAsync<AggregateException>(async () => await transaction.CommitAsync(CancellationToken));
        Assert.Equal(["a", "b"], document.Values);
        Assert.False(transaction.IsCompleted);

        document.FailOn();
        await transaction.CommitAsync(CancellationToken);
        Assert.Equal(["a", "b", "c", "d"], document.Values);
        Assert.True(transaction.IsCompleted);

        await manager.UndoAsync(CancellationToken);
        Assert.Empty(document.Values);
        await manager.RedoAsync(CancellationToken);
        Assert.Equal(["a", "b", "c", "d"], document.Values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transaction_CompensationFailureDuringCommit_RollbackRevertsTheAppliedActions(bool nested)
    {
        var manager = new UndoRedoManager();
        var document = new FailingDocument();
        var transaction = await CreateTransactionAsync(manager, document, nested);

        document.FailOn("do:d", "undo:b");
        await Assert.ThrowsAsync<AggregateException>(async () => await transaction.CommitAsync(CancellationToken));

        // The rollback reports the failure as long as the actions cannot be reverted, and does not apply the other ones
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await transaction.RollbackAsync(CancellationToken));
        Assert.Equal(["a", "b"], document.Values);
        Assert.False(transaction.IsCompleted);

        document.FailOn();
        await transaction.RollbackAsync(CancellationToken);
        Assert.Empty(document.Values);
        Assert.True(transaction.IsCompleted);
        Assert.False(manager.CanUndo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transaction_CompensationFailureDuringUndoAndRedo_CanBeRetried(bool nested)
    {
        var manager = new UndoRedoManager();
        var document = new FailingDocument();
        var transaction = await CreateTransactionAsync(manager, document, nested);
        await transaction.CommitAsync(CancellationToken);

        document.FailOn("undo:b", "do:d");
        await Assert.ThrowsAsync<AggregateException>(async () => await manager.UndoAsync(CancellationToken));

        // The outer transaction applies the nested one again, which fails on "d" and reverts "c"
        Assert.Equal(nested ? ["a", "b"] : ["a", "b", "c"], document.Values);
        Assert.True(manager.CanUndo);

        document.FailOn();
        await manager.UndoAsync(CancellationToken);
        Assert.Empty(document.Values);

        document.FailOn("do:d", "undo:b");
        await Assert.ThrowsAsync<AggregateException>(async () => await manager.RedoAsync(CancellationToken));
        Assert.Equal(["a", "b"], document.Values);
        Assert.True(manager.CanRedo);

        document.FailOn();
        await manager.RedoAsync(CancellationToken);
        Assert.Equal(["a", "b", "c", "d"], document.Values);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Transaction_CompensationFailureDuringImmediateRollback_CanBeCommittedOrRolledBack(bool nested, bool commit)
    {
        var manager = new UndoRedoManager();
        var document = new FailingDocument();
        var outer = nested ? manager.CreateTransaction(TransactionExecutionMode.Immediate) : null;
        var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate);
        foreach (var value in new[] { "a", "b", "c", "d" })
        {
            await manager.RecordActionAsync(document.CreateAction(value), CancellationToken);
        }

        document.FailOn("undo:b", "do:d");
        await Assert.ThrowsAsync<AggregateException>(async () => await transaction.RollbackAsync(CancellationToken));
        Assert.Equal(["a", "b", "c"], document.Values);

        // "e" would be applied while "d" is not
        document.FailOn();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(document.CreateAction("e"), CancellationToken));
        Assert.Equal(["a", "b", "c"], document.Values);

        if (commit)
        {
            await transaction.CommitAsync(CancellationToken);
            Assert.Equal(["a", "b", "c", "d"], document.Values);
        }
        else
        {
            await transaction.RollbackAsync(CancellationToken);
            Assert.Empty(document.Values);
        }

        if (outer is not null)
        {
            await outer.CommitAsync(CancellationToken);
        }

        Assert.False(manager.ActionIsExecuting);
        Assert.Equal(commit, manager.CanUndo);
        await manager.UndoAsync(CancellationToken);
        Assert.Empty(document.Values);
    }

    [Fact]
    public async Task Transaction_CompensationFailureWhileRecordingItAgain_CanBeRecordedAgain()
    {
        var manager = new UndoRedoManager();
        var document = new FailingDocument();
        var transaction = await CreateTransactionAsync(manager, document, nested: true);
        await transaction.CommitAsync(CancellationToken);
        await manager.UndoAsync(CancellationToken);

        document.FailOn("do:d", "undo:b");
        await Assert.ThrowsAsync<AggregateException>(async () => await manager.RecordActionAsync(transaction, CancellationToken));
        Assert.Equal(["a", "b"], document.Values);

        document.FailOn();
        await manager.RecordActionAsync(transaction, CancellationToken);
        Assert.Equal(["a", "b", "c", "d"], document.Values);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(transaction, CancellationToken));

        await manager.UndoAsync(CancellationToken);
        Assert.Empty(document.Values);
    }

    /// <summary>Opens a transaction that appends "a", "b", "c" and "d", where "b", "c" and "d" can belong to a nested transaction.</summary>
    private static async Task<UndoRedoTransaction> CreateTransactionAsync(UndoRedoManager manager, FailingDocument document, bool nested)
    {
        var transaction = manager.CreateTransaction();
        await manager.RecordActionAsync(document.CreateAction("a"), CancellationToken);
        var nestedTransaction = nested ? manager.CreateTransaction() : null;
        await manager.RecordActionAsync(document.CreateAction("b"), CancellationToken);
        await manager.RecordActionAsync(document.CreateAction("c"), CancellationToken);
        await manager.RecordActionAsync(document.CreateAction("d"), CancellationToken);
        if (nestedTransaction is not null)
        {
            await nestedTransaction.CommitAsync(CancellationToken);
        }

        return transaction;
    }

    /// <summary>A list of values whose changes can fail, and must be reverted in the reverse order.</summary>
    private sealed class FailingDocument
    {
        private string[] _failures = [];

        public List<string> Values { get; } = [];

        public void FailOn(params string[] operations) => _failures = operations;

        public UndoRedoDelegateAction CreateAction(string value)
            => new(
                () =>
                {
                    ThrowIfFailing("do:" + value);
                    Values.Add(value);
                },
                () =>
                {
                    ThrowIfFailing("undo:" + value);
                    Assert.Equal(value, Values[^1]);
                    Values.RemoveAt(Values.Count - 1);
                });

        private void ThrowIfFailing(string operation)
        {
            if (_failures.Contains(operation, StringComparer.Ordinal))
                throw new InvalidOperationException(operation);
        }
    }

    [Fact]
    public async Task Transaction_FromAnotherManager_CannotBeRecorded()
    {
        var first = new UndoRedoManager();
        var second = new UndoRedoManager();

        var transaction = first.CreateTransaction();
        await first.RecordActionAsync(() => { }, () => { }, CancellationToken);
        await transaction.CommitAsync(CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await second.RecordActionAsync(transaction, CancellationToken));
    }

    [Fact]
    public async Task Transaction_ThatIsStillOpen_CannotBeRecorded()
    {
        var manager = new UndoRedoManager();
        var other = new UndoRedoManager();
        var transaction = manager.CreateTransaction();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await other.RecordActionAsync(transaction, CancellationToken));
    }

    [Fact]
    public async Task Execute_ForwardsCancellationToken()
    {
        var manager = new UndoRedoManager();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var action = new UndoRedoDelegateAction(
            execute: ct => { ct.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; },
            unexecute: _ => ValueTask.CompletedTask);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await manager.RecordActionAsync(action, cts.Token));
    }

    [Fact]
    public async Task CancelledToken_RunsNothing()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();
        using var cts = new CancellationTokenSource();

        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await manager.RecordActionAsync(() => log.Add("do:b"), () => log.Add("undo:b"), cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await manager.UndoAsync(cts.Token));

        Assert.Equal(["do:a"], log);
        Assert.True(manager.CanUndo);
        Assert.Single(manager.UndoableActions);
    }

    [Fact]
    public async Task Merge_ForwardsCancellationToken()
    {
        var manager = new UndoRedoManager();
        var sum = 0;
        using var cts = new CancellationTokenSource();

        await manager.RecordActionAsync(new AddAction(v => sum += v, v => sum -= v, value: 1), cts.Token);

        await cts.CancelAsync();
        var second = new AddAction(v => sum += v, v => sum -= v, value: 2) { AllowToMergeWithPrevious = true };

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await manager.RecordActionAsync(second, cts.Token));

        // The cancelled recording must leave neither the model nor the history changed.
        Assert.Equal(1, sum);
        Assert.Single(manager.UndoableActions);
    }

    [Fact]
    public async Task HistoryChanged_RaisedOnRecordUndoRedoAndClear()
    {
        var manager = new UndoRedoManager();
        var count = 0;
        manager.HistoryChanged += (_, _) => count++;

        await manager.RecordActionAsync(CreateLoggingAction("a").Action, CancellationToken);
        await manager.UndoAsync(CancellationToken);
        await manager.RedoAsync(CancellationToken);
        manager.Clear();

        Assert.Equal(4, count);
    }

    [Fact]
    public async Task HistoryChanged_RaisedOnceForACommittedTransactionAndNotForARollback()
    {
        var manager = new UndoRedoManager();
        var count = 0;
        manager.HistoryChanged += (_, _) => count++;

        await using (var transaction = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);
            await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);
            await transaction.CommitAsync(CancellationToken);
        }

        Assert.Equal(1, count);

        await using (manager.CreateTransaction(TransactionExecutionMode.Immediate))
        {
            await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);
        }

        Assert.Equal(1, count); // a rollback does not change the history
    }

    [Fact]
    public async Task HistoryChanged_HandlerThatThrows_ReportsTheOperationAsCompleted()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        manager.HistoryChanged += (_, _) => throw new InvalidOperationException("a binding blew up");

        var exception = await Assert.ThrowsAsync<UndoRedoNotificationException>(async () => await manager.UndoAsync(CancellationToken));

        // The undo did happen, so the caller must be able to tell this apart from a failed undo and not retry.
        Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Equal(["do:a", "undo:a"], log);
        Assert.False(manager.CanUndo);
        Assert.True(manager.CanRedo);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task HistoryChanged_HandlerThatThrows_LeavesTheTransactionCommitted(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var list = new List<string>();
        manager.HistoryChanged += (_, _) => throw new InvalidOperationException("a binding blew up");

        var transaction = manager.CreateTransaction(mode);
        await using (transaction)
        {
            await manager.RecordActionAsync(() => list.Add("a"), () => list.Remove("a"), CancellationToken);
            await manager.RecordActionAsync(() => list.Add("b"), () => list.Remove("b"), CancellationToken);
            var exception = await Assert.ThrowsAsync<UndoRedoNotificationException>(async () => await transaction.CommitAsync(CancellationToken));
            Assert.IsType<InvalidOperationException>(exception.InnerException);
            Assert.True(transaction.IsCompleted);
        }

        // Disposing the transaction must not roll back what is in the history.
        Assert.Equal(["a", "b"], list);
        Assert.Equal([transaction], manager.UndoableActions);

        await Assert.ThrowsAsync<UndoRedoNotificationException>(async () => await manager.UndoAsync(CancellationToken));
        Assert.Empty(list);
        Assert.False(manager.CanUndo);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task Transaction_Commit_MergeThatThrows_LeavesTheTransactionCommitted(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var list = new List<string>();
        await manager.RecordActionAsync(new ThrowingMergeAction(list, "previous"), CancellationToken);

        var transaction = manager.CreateTransaction(mode);
        transaction.AllowToMergeWithPrevious = true;
        await using (transaction)
        {
            await manager.RecordActionAsync(() => list.Add("a"), () => list.Remove("a"), CancellationToken);
            await Assert.ThrowsAsync<InvalidCastException>(async () => await transaction.CommitAsync(CancellationToken));
            Assert.True(transaction.IsCompleted);
        }

        Assert.Equal(["previous", "a"], list);
        Assert.Equal(2, manager.UndoableActions.Count);
        Assert.Equal(0, manager.TransactionDepth);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["previous"], list);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task HistoryChanged_OnCommit_IsRaisedOnceTheTransactionIsCompleted(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var states = new List<(bool CanUndo, int TransactionDepth, bool ActionIsExecuting, int UndoSteps)>();
        manager.HistoryChanged += (_, _) => states.Add((manager.CanUndo, manager.TransactionDepth, manager.ActionIsExecuting, manager.UndoableActions.Count));

        await using (var transaction = manager.CreateTransaction(mode))
        {
            await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);
            await transaction.CommitAsync(CancellationToken);
        }

        Assert.Equal([(true, 0, false, 1)], states);
    }

    [Fact]
    public async Task PropertyChanged_RaisedWhenAnActionStartsAndCompletes()
    {
        var manager = new UndoRedoManager();
        await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);

        var changes = new List<(string? Name, bool ActionIsExecuting, bool CanUndo, int UndoSteps)>();
        manager.PropertyChanged += (_, e) => changes.Add((e.PropertyName, manager.ActionIsExecuting, manager.CanUndo, manager.UndoableActions.Count));

        var completion = new TaskCompletionSource();
        var task = manager.RecordActionAsync(_ => new ValueTask(completion.Task), () => { }, CancellationToken);

        Assert.False(manager.CanUndo);
        Assert.Equal(
            [
                (nameof(UndoRedoManager.ActionIsExecuting), true, false, 1),
                (nameof(UndoRedoManager.CanUndo), true, false, 1),
                (nameof(UndoRedoManager.CanRedo), true, false, 1),
            ],
            changes);

        changes.Clear();
        completion.SetResult();
        await task;

        // The history is up to date in the first notification that shows that the action is completed.
        Assert.All(changes, change => Assert.Equal((false, true, 2), (change.ActionIsExecuting, change.CanUndo, change.UndoSteps)));
        Assert.Contains(nameof(UndoRedoManager.ActionIsExecuting), changes.Select(change => change.Name));
        Assert.Contains(nameof(UndoRedoManager.CanUndo), changes.Select(change => change.Name));
        Assert.Contains(nameof(UndoRedoManager.CanRedo), changes.Select(change => change.Name));
    }

    [Theory]
    [InlineData("record")]
    [InlineData("record in a transaction")]
    [InlineData("commit")]
    [InlineData("rollback")]
    [InlineData("undo")]
    [InlineData("redo")]
    public async Task PropertyChanged_RaisedWhenAnActionFails(string operation)
    {
        var manager = new UndoRedoManager();
        var fail = false;
        void MayFail()
        {
            if (fail)
                throw new InvalidCastException("boom");
        }

        await manager.RecordActionAsync(MayFail, MayFail, CancellationToken);
        await manager.RecordActionAsync(MayFail, MayFail, CancellationToken);
        await manager.UndoAsync(CancellationToken);

        UndoRedoTransaction? transaction = null;
        if (operation is "record in a transaction" or "commit" or "rollback")
        {
            transaction = manager.CreateTransaction(operation is "commit" ? TransactionExecutionMode.Deferred : TransactionExecutionMode.Immediate);
            await manager.RecordActionAsync(MayFail, MayFail, CancellationToken);
        }

        var expected = (manager.CanUndo, manager.CanRedo, ActionIsExecuting: false);
        (bool CanUndo, bool CanRedo, bool ActionIsExecuting) displayed = expected;
        var executionStates = new List<bool>();
        manager.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(UndoRedoManager.CanUndo):
                    displayed.CanUndo = manager.CanUndo;
                    break;
                case nameof(UndoRedoManager.CanRedo):
                    displayed.CanRedo = manager.CanRedo;
                    break;
                case nameof(UndoRedoManager.ActionIsExecuting):
                    displayed.ActionIsExecuting = manager.ActionIsExecuting;
                    executionStates.Add(manager.ActionIsExecuting);
                    break;
            }
        };

        fail = true;
        await Assert.ThrowsAsync<InvalidCastException>(async () => await (operation switch
        {
            "commit" => transaction!.CommitAsync(CancellationToken),
            "rollback" => transaction!.RollbackAsync(CancellationToken),
            "undo" => manager.UndoAsync(CancellationToken),
            "redo" => manager.RedoAsync(CancellationToken),
            _ => manager.RecordActionAsync(MayFail, MayFail, CancellationToken),
        }));

        Assert.Equal([true, false], executionStates);
        Assert.Equal(expected, displayed);
        Assert.Equal((manager.CanUndo, manager.CanRedo, manager.ActionIsExecuting), displayed);
    }

    [Fact]
    public async Task PropertyChanged_NotRaisedForAnActionThatDoesNotRunYet()
    {
        var manager = new UndoRedoManager();
        await using var transaction = manager.CreateTransaction();
        var notifications = 0;
        manager.PropertyChanged += (_, _) => notifications++;

        await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);

        Assert.Equal(0, notifications);
    }

    [Fact]
    public async Task PropertyChanged_HandlerThatThrows_DoesNotPreventTheOperation()
    {
        var manager = new UndoRedoManager();
        var list = new List<string>();
        var historyChanges = 0;
        manager.PropertyChanged += (_, e) => throw new InvalidCastException(e.PropertyName);
        manager.HistoryChanged += (_, _) => historyChanges++;

        async Task AssertNotificationFailure(Func<ValueTask> operation)
        {
            var exception = await Assert.ThrowsAsync<UndoRedoNotificationException>(async () => await operation());
            Assert.IsType<InvalidCastException>(exception.InnerException);
            Assert.False(manager.ActionIsExecuting);
        }

        await AssertNotificationFailure(() => manager.RecordActionAsync(() => list.Add("a"), () => list.Remove("a"), CancellationToken));
        Assert.Equal(["a"], list);
        Assert.True(manager.CanUndo);
        Assert.Equal(1, historyChanges);

        await AssertNotificationFailure(() => manager.UndoAsync(CancellationToken));
        Assert.Empty(list);
        Assert.Equal(2, historyChanges);

        await AssertNotificationFailure(() => manager.RedoAsync(CancellationToken));
        Assert.Equal(["a"], list);
        Assert.Equal(3, historyChanges);

        Assert.Throws<UndoRedoNotificationException>(manager.Clear);
        Assert.False(manager.CanUndo);
        Assert.Equal(4, historyChanges);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task PropertyChanged_HandlerThatThrows_CompletesTheTransaction(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var list = new List<string>();
        var fail = false;
        manager.PropertyChanged += (_, _) =>
        {
            if (fail)
                throw new InvalidCastException("binding");
        };

        var outer = manager.CreateTransaction(mode);
        var inner = manager.CreateTransaction(mode);
        await manager.RecordActionAsync(() => list.Add("a"), () => list.Remove("a"), CancellationToken);

        fail = true;
        await Assert.ThrowsAsync<UndoRedoNotificationException>(async () => await inner.CommitAsync(CancellationToken));
        Assert.True(inner.IsCompleted);
        Assert.Equal(1, manager.TransactionDepth);

        await Assert.ThrowsAsync<UndoRedoNotificationException>(async () => await outer.CommitAsync(CancellationToken));
        Assert.True(outer.IsCompleted);
        Assert.Equal(0, manager.TransactionDepth);
        Assert.Equal(["a"], list);
        Assert.Equal([outer], manager.UndoableActions);

        fail = false;
        var discarded = manager.CreateTransaction(mode);
        await manager.RecordActionAsync(() => list.Add("b"), () => list.Remove("b"), CancellationToken);

        fail = true;
        await Assert.ThrowsAsync<UndoRedoNotificationException>(async () => await discarded.RollbackAsync(CancellationToken));
        Assert.True(discarded.IsCompleted);
        Assert.Equal(0, manager.TransactionDepth);
        Assert.Equal(["a"], list);
    }

    [Fact]
    public async Task PropertyChanged_HandlerThatThrows_KeepsTheExceptionOfTheFailedAction()
    {
        var manager = new UndoRedoManager();
        manager.PropertyChanged += (_, _) => throw new InvalidOperationException("binding");

        await Assert.ThrowsAsync<InvalidCastException>(async () => await manager.RecordActionAsync(() => throw new InvalidCastException("boom"), () => { }, CancellationToken));

        Assert.False(manager.ActionIsExecuting);
        Assert.False(manager.CanUndo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PropertyChanged_HandlerThatThrows_KeepsTheExceptionOfTheFailedMerge(bool inTransaction)
    {
        var manager = new UndoRedoManager();
        var list = new List<string>();
        var transaction = inTransaction ? manager.CreateTransaction(TransactionExecutionMode.Immediate) : null;
        await manager.RecordActionAsync(new ThrowingMergeAction(list, "previous"), CancellationToken);

        var fail = true;
        manager.PropertyChanged += (_, _) =>
        {
            if (fail)
                throw new InvalidOperationException("binding");
        };

        var following = new UndoRedoDelegateAction(() => list.Add("a"), () => list.Remove("a")) { AllowToMergeWithPrevious = true };
        await Assert.ThrowsAsync<InvalidCastException>(async () => await manager.RecordActionAsync(following, CancellationToken));
        Assert.False(manager.ActionIsExecuting);
        Assert.Equal(["previous", "a"], list);

        fail = false;
        if (transaction is not null)
        {
            await transaction.RollbackAsync(CancellationToken);
            Assert.Empty(list);
        }
        else
        {
            await manager.UndoAsync(CancellationToken);
            Assert.Equal(["previous"], list);
        }
    }

    [Fact]
    public async Task PropertyChanged_HandlerThatThrows_CreateTransactionLeavesNoOpenTransaction()
    {
        var manager = new UndoRedoManager();
        var fail = true;
        var displayedDepth = 0;
        manager.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UndoRedoManager.TransactionDepth))
            {
                displayedDepth = manager.TransactionDepth;
            }

            if (fail)
                throw new InvalidCastException("binding");
        };

        var exception = Assert.Throws<UndoRedoNotificationException>(() => manager.CreateTransaction());
        Assert.IsType<InvalidCastException>(exception.InnerException);
        Assert.Equal(0, manager.TransactionDepth);
        Assert.Equal(0, displayedDepth);

        fail = false;
        await manager.RecordActionAsync(() => { }, () => { }, CancellationToken);
        await manager.UndoAsync(CancellationToken);
        Assert.True(manager.CanRedo);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task Transaction_ThatIsApplied_CannotBeRecordedAgain(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var count = 0;

        var transaction = manager.CreateTransaction(mode);
        await manager.RecordActionAsync(() => count++, () => count--, CancellationToken);
        await transaction.CommitAsync(CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(transaction, CancellationToken));
        Assert.Single(manager.UndoableActions);
        Assert.Equal(1, count);

        // Once reverted, it can be recorded again, like the other actions.
        await manager.UndoAsync(CancellationToken);
        await manager.RecordActionAsync(transaction, CancellationToken);
        Assert.Single(manager.UndoableActions);
        Assert.Empty(manager.RedoableActions);
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public async Task Transaction_WithANestedTransactionRecordedOnItsOwn_CannotBeRecordedAgain(TransactionExecutionMode mode)
    {
        var manager = new UndoRedoManager();
        var list = new List<string>();

        var outer = manager.CreateTransaction(mode);
        await manager.RecordActionAsync(() => list.Add("a"), () => list.Remove("a"), CancellationToken);
        var middle = manager.CreateTransaction(mode);
        var inner = manager.CreateTransaction(mode);
        await manager.RecordActionAsync(() => list.Add("b"), () => list.Remove("b"), CancellationToken);
        await inner.CommitAsync(CancellationToken);
        await middle.CommitAsync(CancellationToken);
        await outer.CommitAsync(CancellationToken);
        await manager.UndoAsync(CancellationToken);

        // In an open transaction, where the inner transaction may not be applied yet
        await using (manager.CreateTransaction(mode))
        {
            await manager.RecordActionAsync(inner, CancellationToken);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(outer, CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(middle, CancellationToken));
        }

        Assert.Empty(list);

        // In the history
        await manager.RecordActionAsync(inner, CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(outer, CancellationToken));
        Assert.Equal(["b"], list);
        Assert.Equal([inner], manager.UndoableActions);

        await manager.UndoAsync(CancellationToken);
        await manager.RecordActionAsync(outer, CancellationToken);
        Assert.Equal(["a", "b"], list);

        await manager.UndoAsync(CancellationToken);
        Assert.Empty(list);
    }

    [Fact]
    public async Task Transaction_ThatIsPartOfAnOpenTransaction_CannotBeRecordedAgain()
    {
        var manager = new UndoRedoManager();
        var list = new List<string>();

        await using (var outer = manager.CreateTransaction())
        {
            var middle = manager.CreateTransaction();
            var inner = manager.CreateTransaction();
            await manager.RecordActionAsync(() => list.Add("a"), () => list.Remove("a"), CancellationToken);
            await inner.CommitAsync(CancellationToken);
            await middle.CommitAsync(CancellationToken);

            // They are not applied yet, but they are when the outer transaction is committed.
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(middle, CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(inner, CancellationToken));
            await outer.CommitAsync(CancellationToken);
        }

        Assert.Equal(["a"], list);
        await manager.UndoAsync(CancellationToken);
        Assert.Empty(list);
    }

    [Theory]
    [InlineData(TransactionExecutionMode.Deferred)]
    [InlineData(TransactionExecutionMode.Immediate)]
    public void SynchronizationContext_ActionsAndEventsRunOnTheContextOfTheCaller(TransactionExecutionMode mode)
    {
        var log = new List<string>();
        SingleThreadSynchronizationContext.Run(async () =>
        {
            var threadId = Environment.CurrentManagedThreadId;
            void Log(string value) => log.Add(Environment.CurrentManagedThreadId == threadId ? value : value + ":other thread");
            UndoRedoDelegateAction CreateAction(string name) => new(
                execute: async ct => { Log("do" + name); await Task.Delay(1, ct).ConfigureAwait(false); },
                unexecute: async ct => { Log("undo" + name); await Task.Delay(1, ct).ConfigureAwait(false); });

            var manager = new UndoRedoManager();
            manager.HistoryChanged += (_, _) => Log("HistoryChanged");
            manager.PropertyChanged += (_, _) =>
            {
                if (Environment.CurrentManagedThreadId != threadId)
                {
                    Log("PropertyChanged");
                }
            };

            await using (var transaction = manager.CreateTransaction(mode))
            {
                await manager.RecordActionAsync(CreateAction("1"), CancellationToken);
                await manager.RecordActionAsync(CreateAction("2"), CancellationToken);
                await transaction.CommitAsync(CancellationToken);
            }

            await manager.UndoAsync(CancellationToken);
            await manager.RedoAsync(CancellationToken);

            await using (manager.CreateTransaction(TransactionExecutionMode.Immediate))
            {
                await manager.RecordActionAsync(CreateAction("3"), CancellationToken);
                await manager.RecordActionAsync(CreateAction("4"), CancellationToken);
            }
        });

        Assert.Equal(["do1", "do2", "HistoryChanged", "undo2", "undo1", "HistoryChanged", "do1", "do2", "HistoryChanged", "do3", "do4", "undo4", "undo3"], log);
    }

    [Fact]
    public void SynchronizationContext_CompensationRunsOnTheContextOfTheCaller()
    {
        var log = new List<string>();
        SingleThreadSynchronizationContext.Run(async () =>
        {
            var threadId = Environment.CurrentManagedThreadId;
            var failingAction = "";
            async ValueTask Run(string value, CancellationToken cancellationToken)
            {
                log.Add(Environment.CurrentManagedThreadId == threadId ? value : value + ":other thread");
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
                if (failingAction == value)
                    throw new InvalidCastException("boom");
            }

            UndoRedoDelegateAction CreateAction(string name) => new(ct => Run("do" + name, ct), ct => Run("undo" + name, ct));

            var manager = new UndoRedoManager();
            var transaction = manager.CreateTransaction();
            await manager.RecordActionAsync(CreateAction("1"), CancellationToken);
            await manager.RecordActionAsync(CreateAction("2"), CancellationToken);
            await manager.RecordActionAsync(CreateAction("3"), CancellationToken);

            failingAction = "do3";
            await Assert.ThrowsAsync<InvalidCastException>(async () => await transaction.CommitAsync(CancellationToken));
            log.Add("|");

            failingAction = "undo1";
            await transaction.CommitAsync(CancellationToken);
            log.Add("|");
            await Assert.ThrowsAsync<InvalidCastException>(async () => await manager.UndoAsync(CancellationToken));
        });

        Assert.Equal(["do1", "do2", "do3", "undo2", "undo1", "|", "do1", "do2", "do3", "|", "undo3", "undo2", "undo1", "do2", "do3"], log);
    }

    [Fact]
    public void SynchronizationContext_MergeRunsOnTheContextOfTheCaller()
    {
        SingleThreadSynchronizationContext.Run(async () =>
        {
            var threadId = Environment.CurrentManagedThreadId;
            var manager = new UndoRedoManager();
            var previous = new ThreadRecordingMergeAction();
            await manager.RecordActionAsync(previous, CancellationToken);
            await manager.RecordActionAsync(
                new UndoRedoDelegateAction(async ct => await Task.Delay(1, ct).ConfigureAwait(false), () => { }) { AllowToMergeWithPrevious = true },
                CancellationToken);

            Assert.Equal(threadId, previous.MergeThreadId);
            Assert.Equal(threadId, Environment.CurrentManagedThreadId);
            Assert.Single(manager.UndoableActions);
        });
    }

    [Fact]
    public async Task PropertyChanged_RaisedForTheBindableMembers()
    {
        var manager = new UndoRedoManager();
        var changed = new List<string>();
        manager.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        await manager.RecordActionAsync(CreateLoggingAction("a").Action, CancellationToken);

        Assert.Contains(nameof(UndoRedoManager.CanUndo), changed);
        Assert.Contains(nameof(UndoRedoManager.CanRedo), changed);
        Assert.Contains(nameof(UndoRedoManager.UndoableActions), changed);
        Assert.Contains(nameof(UndoRedoManager.RedoableActions), changed);

        changed.Clear();
        var transaction = manager.CreateTransaction();
        Assert.Contains(nameof(UndoRedoManager.CanUndo), changed);

        await transaction.RollbackAsync(CancellationToken);
    }

    [Fact]
    public async Task CanUndoAndCanRedo_AreFalseWhileATransactionIsOpen()
    {
        var manager = new UndoRedoManager();
        await manager.RecordActionAsync(CreateLoggingAction("a").Action, CancellationToken);
        await manager.UndoAsync(CancellationToken);
        await manager.RedoAsync(CancellationToken);
        Assert.True(manager.CanUndo);

        var transaction = manager.CreateTransaction();

        // They gate the operations, so they must not advertise something that is guaranteed to throw.
        Assert.False(manager.CanUndo);
        Assert.False(manager.CanRedo);
        Assert.Equal(1, manager.TransactionDepth);

        await transaction.RollbackAsync(CancellationToken);
        Assert.True(manager.CanUndo);
    }

    [Fact]
    public async Task UndoRedoAndClear_WhenTransactionOpen_Throw()
    {
        var manager = new UndoRedoManager();
        await manager.RecordActionAsync(CreateLoggingAction("a").Action, CancellationToken);
        var transaction = manager.CreateTransaction();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.UndoAsync(CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RedoAsync(CancellationToken));
        Assert.Throws<InvalidOperationException>(manager.Clear);

        await transaction.RollbackAsync(CancellationToken);
    }

    [Fact]
    public async Task UndoRedoDelegateAction_SupportsSyncDelegates()
    {
        var manager = new UndoRedoManager();
        var value = 0;

        var action = new UndoRedoDelegateAction(execute: () => value = 1, unexecute: () => value = 0);
        await manager.RecordActionAsync(action, CancellationToken);

        Assert.Equal(1, value);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, value);
    }

    [Fact]
    public async Task UndoRedoDelegateAction_SupportsMixedSyncAndAsyncDelegates()
    {
        var manager = new UndoRedoManager();
        var value = 0;

        // async execute, sync unexecute
        var action = new UndoRedoDelegateAction(
            execute: async ct => { await Task.Yield(); value = 5; },
            unexecute: () => value = 0);
        await manager.RecordActionAsync(action, CancellationToken);

        Assert.Equal(5, value);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, value);

        // sync execute, async unexecute
        var other = new UndoRedoDelegateAction(
            execute: () => value = 7,
            unexecute: async ct => { await Task.Yield(); value = 0; });
        await manager.RecordActionAsync(other, CancellationToken);

        Assert.Equal(7, value);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, value);
    }

    [Fact]
    public async Task RecordActionAsync_SupportsSyncDelegateOverload()
    {
        var manager = new UndoRedoManager();
        var value = 0;

        await manager.RecordActionAsync(execute: () => value = 1, unexecute: () => value = 0, CancellationToken);

        Assert.Equal(1, value);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, value);
    }

    [Fact]
    public async Task RecordActionAsync_SupportsMixedDelegateOverloads()
    {
        var manager = new UndoRedoManager();
        var value = 0;

        // async execute, sync unexecute
        await manager.RecordActionAsync(execute: async ct => { await Task.Yield(); value = 5; }, unexecute: () => value = 0, CancellationToken);
        Assert.Equal(5, value);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, value);

        // sync execute, async unexecute
        await manager.RecordActionAsync(execute: () => value = 7, unexecute: async ct => { await Task.Yield(); value = 0; }, CancellationToken);
        Assert.Equal(7, value);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(0, value);
    }

    [Fact]
    public async Task RecordAction_FromInsideAnExecutingAction_Throws()
    {
        var manager = new UndoRedoManager();
        var log = new List<string>();

        var action = new UndoRedoDelegateAction(
            execute: async ct =>
            {
                Assert.True(manager.ActionIsExecuting);
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(() => log.Add("do:inner"), () => log.Add("undo:inner"), ct));
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.UndoAsync(ct));
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RedoAsync(ct));
                Assert.Throws<InvalidOperationException>(manager.Clear);
                Assert.Throws<InvalidOperationException>(() => manager.CreateTransaction());
                log.Add("do:outer");
            },
            unexecute: () => log.Add("undo:outer"));

        await manager.RecordActionAsync(action, CancellationToken);

        Assert.Equal(["do:outer"], log);
        Assert.False(manager.ActionIsExecuting);
        Assert.Single(manager.UndoableActions);
    }

    [Fact]
    public async Task ActionIsExecuting_IsResetAfterAFailedAction()
    {
        var manager = new UndoRedoManager();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(
            () => throw new InvalidOperationException("boom"),
            () => { },
            CancellationToken));

        Assert.False(manager.ActionIsExecuting);
        Assert.False(manager.CanUndo);
    }

    [Fact]
    public async Task RecordAction_SameInstanceTwice_Throws()
    {
        var manager = new UndoRedoManager();
        var count = 0;
        var action = new UndoRedoDelegateAction(() => count++, () => count--);

        await manager.RecordActionAsync(action, CancellationToken);

        // Recording it again would add an undo step that reverts nothing.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await manager.RecordActionAsync(action, CancellationToken));

        Assert.Equal(1, count);
        Assert.Single(manager.UndoableActions);
    }

    [Fact]
    public async Task UndoableActions_IsASnapshotOrderedFromMostRecent()
    {
        var manager = new UndoRedoManager();
        var (first, _) = CreateLoggingAction("a");
        var (second, _) = CreateLoggingAction("b");

        await manager.RecordActionAsync(first, CancellationToken);
        await manager.RecordActionAsync(second, CancellationToken);

        var snapshot = manager.UndoableActions;
        Assert.Equal([second, first], snapshot);

        // Reading again without a change reuses the same snapshot instead of copying the buffer.
        Assert.Same(snapshot, manager.UndoableActions);

        // Recording more actions must not change a snapshot taken earlier.
        await manager.RecordActionAsync(CreateLoggingAction("c").Action, CancellationToken);
        Assert.Equal([second, first], snapshot);
        Assert.Equal(3, manager.UndoableActions.Count);

        await manager.UndoAsync(CancellationToken);
        Assert.Equal(2, manager.UndoableActions.Count);
        Assert.Single(manager.RedoableActions);
    }

    [Fact]
    public async Task MaxHistoryDepth_DropsTheOldestSteps()
    {
        var manager = new UndoRedoManager(maxHistoryDepth: 2);
        var log = new List<string>();

        await manager.RecordActionAsync(() => log.Add("do:a"), () => log.Add("undo:a"), CancellationToken);
        await manager.RecordActionAsync(() => log.Add("do:b"), () => log.Add("undo:b"), CancellationToken);
        await manager.RecordActionAsync(() => log.Add("do:c"), () => log.Add("undo:c"), CancellationToken);

        Assert.Equal(2, manager.MaxHistoryDepth);
        Assert.Equal(2, manager.UndoableActions.Count);

        log.Clear();
        await manager.UndoAsync(CancellationToken);
        await manager.UndoAsync(CancellationToken);
        Assert.Equal(["undo:c", "undo:b"], log); // "a" was dropped and can no longer be undone
        Assert.False(manager.CanUndo);
    }

    [Fact]
    public void MaxHistoryDepth_MustBeStrictlyPositive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UndoRedoManager(maxHistoryDepth: 0));
    }

    [Fact]
    public async Task Description_IsExposedOnTheRecordedActions()
    {
        var manager = new UndoRedoManager();
        var action = new UndoRedoDelegateAction(() => { }, () => { }) { Description = "Insert paragraph" };

        await manager.RecordActionAsync(action, CancellationToken);

        Assert.Equal("Insert paragraph", manager.UndoableActions[0].Description);
    }

    private sealed class AddAction(Action<int> add, Action<int> subtract, int value) : UndoRedoActionBase
    {
        // The total amount this action is responsible for; grows when following actions are merged in.
        private int _value = value;

        protected override ValueTask ExecuteCoreAsync(CancellationToken cancellationToken)
        {
            add(_value);
            return ValueTask.CompletedTask;
        }

        protected override ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken)
        {
            subtract(_value);
            return ValueTask.CompletedTask;
        }

        public override ValueTask<bool> TryToMergeAsync(IUndoRedoAction followingAction, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The following action is in the same applied state as this one; absorb its value so a single
            // UnExecute reverts both actions.
            if (followingAction is AddAction other)
            {
                _value += other._value;
                return new(true);
            }

            return new(false);
        }
    }

    private sealed class ThrowingMergeAction(List<string> document, string tag) : UndoRedoActionBase
    {
        protected override ValueTask ExecuteCoreAsync(CancellationToken cancellationToken)
        {
            document.Add(tag);
            return ValueTask.CompletedTask;
        }

        protected override ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken)
        {
            document.Remove(tag);
            return ValueTask.CompletedTask;
        }

        public override ValueTask<bool> TryToMergeAsync(IUndoRedoAction followingAction, CancellationToken cancellationToken = default)
            => throw new InvalidCastException("the merge implementation did not expect this action type");
    }

    private sealed class ThreadRecordingMergeAction : UndoRedoActionBase
    {
        public int MergeThreadId { get; private set; }

        protected override ValueTask ExecuteCoreAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

        protected override ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public override ValueTask<bool> TryToMergeAsync(IUndoRedoAction followingAction, CancellationToken cancellationToken = default)
        {
            MergeThreadId = Environment.CurrentManagedThreadId;
            return new(true);
        }
    }

    /// <summary>Runs the callbacks one after the other on the thread that calls <see cref="Run"/>, as the message loop of a UI framework does.</summary>
    private sealed class SingleThreadSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

        public static void Run(Func<Task> func)
        {
            var previousContext = Current;
            using var context = new SingleThreadSynchronizationContext();
            SetSynchronizationContext(context);
            try
            {
                var task = func();
                _ = task.ContinueWith(_ => context._queue.CompleteAdding(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                foreach (var (callback, state) in context._queue.GetConsumingEnumerable())
                {
                    callback(state);
                }

                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previousContext);
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public void Dispose() => _queue.Dispose();
    }

    private sealed class ReentrantMergeAction(List<string> document, string tag, UndoRedoManager manager) : UndoRedoActionBase
    {
        public bool ObservedActionIsExecuting { get; private set; }

        public bool UndoWasRejected { get; private set; }

        protected override ValueTask ExecuteCoreAsync(CancellationToken cancellationToken)
        {
            document.Add(tag);
            return ValueTask.CompletedTask;
        }

        protected override ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken)
        {
            document.Remove(tag);
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<bool> TryToMergeAsync(IUndoRedoAction followingAction, CancellationToken cancellationToken = default)
        {
            ObservedActionIsExecuting = manager.ActionIsExecuting;
            try
            {
                await manager.UndoAsync(cancellationToken);
            }
            catch (InvalidOperationException)
            {
                UndoWasRejected = true;
            }

            return false;
        }
    }

    [Fact]
    public async Task DocumentationExample_GettingStarted()
    {
        #region UndoRedo_GettingStarted
        var manager = new UndoRedoManager();
        var document = new List<string>();

        // Each recorded action runs immediately and becomes one undo step
        await manager.RecordActionAsync(
            execute: () => document.Add("Hello"),
            unexecute: () => document.RemoveAt(document.Count - 1));
        await manager.RecordActionAsync(
            execute: () => document.Add("World"),
            unexecute: () => document.RemoveAt(document.Count - 1));
        Assert.Equal(["Hello", "World"], document);

        await manager.UndoAsync();
        Assert.Equal(["Hello"], document);
        Assert.True(manager.CanUndo);
        Assert.True(manager.CanRedo);

        // Recording a new action clears the redo history
        await manager.RecordActionAsync(
            execute: () => document.Add("Everyone"),
            unexecute: () => document.RemoveAt(document.Count - 1));
        Assert.Equal(["Hello", "Everyone"], document);
        Assert.False(manager.CanRedo);
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_History()
    {
        #region UndoRedo_History
        var manager = new UndoRedoManager();
        var shapes = new List<string>();

        await manager.RecordActionAsync(new UndoRedoDelegateAction(() => shapes.Add("circle"), () => shapes.Remove("circle")) { Description = "Add circle" });
        await manager.RecordActionAsync(new UndoRedoDelegateAction(() => shapes.Add("square"), () => shapes.Remove("square")) { Description = "Add square" });
        await manager.UndoAsync();

        // The most recent action comes first
        Assert.Equal(["Add circle"], manager.UndoableActions.Select(action => action.Description));
        Assert.Equal(["Add square"], manager.RedoableActions.Select(action => action.Description));
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_Notifications()
    {
        #region UndoRedo_Notifications
        var manager = new UndoRedoManager();
        var changedProperties = new List<string?>();
        var historyChanges = 0;
        manager.PropertyChanged += (sender, e) => changedProperties.Add(e.PropertyName);
        manager.HistoryChanged += (sender, e) => historyChanges++;

        await manager.RecordActionAsync(() => { }, () => { });

        // Refresh the Undo and Redo commands of the UI from these notifications
        Assert.Contains(nameof(UndoRedoManager.CanUndo), changedProperties);
        Assert.Contains(nameof(UndoRedoManager.UndoableActions), changedProperties);
        Assert.Equal(1, historyChanges);
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_DeferredTransaction()
    {
        #region UndoRedoTransaction_Deferred
        var manager = new UndoRedoManager();
        var list = new List<int>();

        await using (var transaction = manager.CreateTransaction())
        {
            await manager.RecordActionAsync(() => list.Add(1), () => list.Remove(1));

            // In the default Deferred mode, the actions run when the transaction is committed
            Assert.Empty(list);

            await transaction.CommitAsync();
        }

        Assert.Equal([1], list);
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_ImmediateTransaction()
    {
        #region UndoRedoTransaction_Immediate
        var manager = new UndoRedoManager();
        var list = new List<int>();

        await using (var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate))
        {
            await manager.RecordActionAsync(() => list.Add(1), () => list.Remove(1));
            await manager.RecordActionAsync(() => list.Add(2), () => list.Remove(2));

            // In Immediate mode, the actions run as they are recorded
            Assert.Equal([1, 2], list);

            // Rolling back reverts them, and nothing is added to the history
            await transaction.RollbackAsync();
        }

        Assert.Empty(list);
        Assert.False(manager.CanUndo);
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_TransactionNotCommitted()
    {
        #region UndoRedoTransaction_NotCommitted
        var manager = new UndoRedoManager();
        var list = new List<int>();

        static void Validate(List<int> values)
        {
            if (values.Sum() > 10)
                throw new InvalidOperationException("The total cannot exceed 10");
        }

        try
        {
            await using var transaction = manager.CreateTransaction(TransactionExecutionMode.Immediate);
            await manager.RecordActionAsync(() => list.Add(4), () => list.Remove(4));
            await manager.RecordActionAsync(() => list.Add(8), () => list.Remove(8));
            Validate(list); // throws, so CommitAsync is never called
            await transaction.CommitAsync();
        }
        catch (InvalidOperationException)
        {
        }

        // Disposing the transaction without committing it rolled it back
        Assert.Empty(list);
        Assert.False(manager.CanUndo);
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_Merge()
    {
        #region UndoRedoManager_Merge
        var manager = new UndoRedoManager();
        var document = new StringBuilder();

        await manager.RecordActionAsync(new InsertTextAction(document, "Hel"));
        await manager.RecordActionAsync(new InsertTextAction(document, "lo") { AllowToMergeWithPrevious = true });
        Assert.Equal("Hello", document.ToString());

        // Both insertions are a single undo step
        Assert.Single(manager.UndoableActions);
        await manager.UndoAsync();
        Assert.Equal("", document.ToString());
        #endregion
    }

    #region UndoRedoActionBase_MergeAction
    internal sealed class InsertTextAction(StringBuilder document, string text) : UndoRedoActionBase
    {
        private string _text = text;

        protected override ValueTask ExecuteCoreAsync(CancellationToken cancellationToken)
        {
            document.Append(_text);
            return ValueTask.CompletedTask;
        }

        protected override ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken)
        {
            document.Remove(document.Length - _text.Length, _text.Length);
            return ValueTask.CompletedTask;
        }

        public override ValueTask<bool> TryToMergeAsync(IUndoRedoAction followingAction, CancellationToken cancellationToken = default)
        {
            if (followingAction is InsertTextAction other)
            {
                // The following text is already in the document (or, in a Deferred transaction, neither text is):
                // take it over so that UnExecuteCoreAsync removes both texts
                _text += other._text;
                return ValueTask.FromResult(true);
            }

            return ValueTask.FromResult(false);
        }
    }
    #endregion

    #region UndoRedoActionBase_CustomAction
    internal sealed class AddItemAction(IList<int> list, int value) : UndoRedoActionBase
    {
        protected override ValueTask ExecuteCoreAsync(CancellationToken cancellationToken)
        {
            list.Add(value);
            return ValueTask.CompletedTask;
        }

        protected override ValueTask UnExecuteCoreAsync(CancellationToken cancellationToken)
        {
            list.Remove(value);
            return ValueTask.CompletedTask;
        }
    }
    #endregion
}
