using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.UndoRedo.Fuzz;

/// <summary>
/// <c>undoredo-operations</c>: runs a sequence of operations on an <see cref="UndoRedoManager"/>, some with an action, a merge or
/// an event handler that fails, or that cancels the operation. After each operation, the document, the histories and the values
/// that a UI bound to the manager displays must be those of a simple model.
/// </summary>
/// <remarks>
/// The input starts with a byte that selects the maximum depth of the history. Each operation is three bytes: the operation, the
/// fault of the actions and the fault of the event handlers (see <see cref="UndoRedoModel.SetFaults"/>).
/// </remarks>
public static class UndoRedoManagerFuzzTargets
{
    private const int MaxOperations = 64;

    private static readonly int[] MaxHistoryDepths = [int.MaxValue, 1, 2, 5];

    [FuzzTarget("undoredo-operations", MaxLength = 1 + (3 * MaxOperations))]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void Operations(ReadOnlySpan<byte> data)
    {
        var model = new UndoRedoModel(FuzzReader.Pick(MaxHistoryDepths, FuzzReader.ReadByte(ref data)));
        for (var i = 0; i < MaxOperations && !data.IsEmpty; i++)
        {
            var operation = (Operation)(FuzzReader.ReadByte(ref data) % (int)Operation.Count);
            var actionFault = FuzzReader.ReadByte(ref data);
            var handlerFault = FuzzReader.ReadByte(ref data);
            model.SetFaults(actionFault, handlerFault);

            switch (operation)
            {
                case Operation.Record:
                    model.Record(allowToMerge: false);
                    break;

                case Operation.RecordAndMerge:
                    model.Record(allowToMerge: true);
                    break;

                case Operation.Undo:
                    model.Undo();
                    break;

                case Operation.Redo:
                    model.Redo();
                    break;

                case Operation.Clear:
                    model.Clear();
                    break;

                case Operation.CreateDeferredTransaction:
                    model.CreateTransaction(TransactionExecutionMode.Deferred);
                    break;

                case Operation.CreateImmediateTransaction:
                    model.CreateTransaction(TransactionExecutionMode.Immediate);
                    break;

                case Operation.Commit:
                    model.Commit(allowToMerge: false);
                    break;

                case Operation.CommitAndMerge:
                    model.Commit(allowToMerge: true);
                    break;

                case Operation.CommitOutermost:
                    model.CommitOutermost();
                    break;

                case Operation.Rollback:
                    model.Rollback(dispose: false);
                    break;

                case Operation.Dispose:
                    model.Rollback(dispose: true);
                    break;

                case Operation.RecordUndoneTransaction:
                    model.RecordUndoneTransaction();
                    break;

                case Operation.RecordAppliedTransaction:
                    model.RecordAppliedTransaction();
                    break;

                case Operation.RecordNestedTransaction:
                    model.RecordNestedTransaction();
                    break;
            }

            model.Validate();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        const byte None = 0;
        const byte Throw = 1;
        const byte Cancel = 2;
        const byte ThrowInMerge = 3;
        const byte Second = 1 << 2;
        const byte Third = 2 << 2;
        const byte FirstOfCompensation = 1 << 5;
        const byte SecondOfCompensation = 2 << 5;
        const byte Asynchronous = 1 << 7;
        const byte FirstNotification = 1;
        const byte LastNotificationOfACommit = 10;
        const byte OppositeRecovery = 1 << 4;

        yield return ("record, undo, redo, clear", Create([(Operation.Record, None, None), (Operation.Undo, None, None), (Operation.Redo, None, None), (Operation.Clear, None, None)]));
        yield return ("merge", Create([(Operation.Record, None, None), (Operation.RecordAndMerge, None, None), (Operation.RecordAndMerge, ThrowInMerge, None), (Operation.Undo, None, None), (Operation.Undo, None, None), (Operation.Redo, None, None)]));

        foreach (var create in new[] { Operation.CreateDeferredTransaction, Operation.CreateImmediateTransaction })
        {
            yield return ($"{create}: commit", Create([(create, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Commit, None, None), (Operation.Undo, None, None), (Operation.Redo, None, None)]));
            yield return ($"{create}: asynchronous", Create([(create, None, None), (Operation.Record, Asynchronous, None), (Operation.Record, Asynchronous, None), (Operation.Commit, Asynchronous, None), (Operation.Undo, Asynchronous, None), (Operation.Redo, Asynchronous, None)]));
            yield return ($"{create}: rollback", Create([(create, None, None), (Operation.Record, None, None), (Operation.Dispose, None, None), (create, None, None), (Operation.Record, None, None), (Operation.Rollback, Throw, None), (Operation.Rollback, None, None)]));
            yield return ($"{create}: nested", Create([(create, None, None), (Operation.Record, None, None), (create, None, None), (Operation.Record, None, None), (Operation.CommitOutermost, None, None), (Operation.Commit, None, None), (Operation.Commit, None, None), (Operation.Undo, None, None)]));
            yield return ($"{create}: the commit fails", Create([(create, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Commit, Throw | Second | Asynchronous, None), (Operation.Commit, Cancel, None), (Operation.Commit, None, None), (Operation.Undo, Throw | Second | Asynchronous, None)]));
            yield return ($"{create}: the compensation fails", Create([(create, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Rollback, Throw | Third | FirstOfCompensation, None), (create, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Commit, Throw | Third | SecondOfCompensation, None), (Operation.Undo, Throw | Third | SecondOfCompensation, None), (Operation.Redo, Throw | Third | SecondOfCompensation, None), (Operation.Undo, None, None), (Operation.RecordUndoneTransaction, Cancel | Second | FirstOfCompensation, None), (Operation.Undo, None, None)]));
            yield return ($"{create}: the compensation fails, then the opposite operation", Create([(create, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Rollback, Throw | Third | FirstOfCompensation, OppositeRecovery), (create, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Commit, Throw | Third | FirstOfCompensation, OppositeRecovery), (Operation.Undo, None, None)]));
            yield return ($"{create}: the compensation of a nested transaction fails", Create([(create, None, None), (Operation.Record, None, None), (create, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Record, None, None), (Operation.Commit, None, None), (Operation.Commit, Throw | (3 << 2) | SecondOfCompensation, None), (Operation.Undo, Throw | Third | SecondOfCompensation, None), (Operation.Redo, Throw | (3 << 2) | SecondOfCompensation, None), (Operation.Undo, None, None)]));
            yield return ($"{create}: a handler fails during the commit", Create([(create, None, None), (Operation.Record, None, None), (Operation.Commit, None, LastNotificationOfACommit), (Operation.Undo, None, FirstNotification), (create, None, FirstNotification), (Operation.Record, None, FirstNotification)]));
            yield return ($"{create}: the merge fails during the commit", Create([(Operation.Record, None, None), (create, None, None), (Operation.Record, None, None), (Operation.CommitAndMerge, ThrowInMerge, None), (Operation.Undo, None, None)]));
            yield return ($"{create}: recorded twice", Create([(create, None, None), (Operation.Record, None, None), (Operation.Commit, None, None), (Operation.RecordAppliedTransaction, None, None), (Operation.Undo, None, None), (create, None, None), (Operation.RecordUndoneTransaction, None, None), (Operation.RecordUndoneTransaction, None, None), (Operation.Commit, None, None), (Operation.Undo, None, None)]));
            yield return ($"{create}: a nested transaction recorded on its own", Create([(create, None, None), (Operation.Record, None, None), (create, None, None), (Operation.Record, None, None), (Operation.Commit, None, None), (Operation.Commit, None, None), (Operation.Undo, None, None), (create, None, None), (Operation.RecordNestedTransaction, None, None), (Operation.RecordUndoneTransaction, None, None), (Operation.RecordNestedTransaction, None, None), (Operation.Rollback, None, None), (create, None, None), (Operation.RecordUndoneTransaction, None, None), (Operation.RecordNestedTransaction, None, None), (Operation.Commit, None, None), (Operation.Undo, None, None)]));
            yield return ($"{create}: a merge and a handler fail", Create([(Operation.Record, None, None), (Operation.RecordAndMerge, ThrowInMerge, FirstNotification), (create, None, None), (Operation.Record, None, None), (Operation.RecordAndMerge, ThrowInMerge, FirstNotification), (Operation.CommitAndMerge, ThrowInMerge, FirstNotification), (Operation.Undo, None, None)]));
        }

        static byte[] Create((Operation Operation, byte ActionFault, byte HandlerFault)[] operations)
            => [0, .. operations.SelectMany(operation => new[] { (byte)operation.Operation, operation.ActionFault, operation.HandlerFault })];
    }

    private enum Operation
    {
        Record,
        RecordAndMerge,
        Undo,
        Redo,
        Clear,
        CreateDeferredTransaction,
        CreateImmediateTransaction,
        Commit,
        CommitAndMerge,
        CommitOutermost,
        Rollback,
        Dispose,
        RecordUndoneTransaction,
        RecordAppliedTransaction,
        RecordNestedTransaction,
        Count,
    }
}
