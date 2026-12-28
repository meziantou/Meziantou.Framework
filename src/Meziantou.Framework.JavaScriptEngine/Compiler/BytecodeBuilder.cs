using System.Diagnostics;

namespace Meziantou.Framework.JavaScriptEngine.Compiler;

/// <summary>Builds the bytecode of a function: the instructions, the constants, the labels, the try regions and the positions.</summary>
/// <remarks>
/// The builders are reused (<see cref="Rent"/>, <see cref="Return"/>): a script has many small functions, and the lists
/// and dictionaries of a builder would be allocated and grown again for each of them.
/// </remarks>
internal sealed class BytecodeBuilder
{
    // The builders of the functions being compiled on the thread are rented (nested functions are compiled while their
    // parent is compiled); a builder whose code grew beyond this size is not kept
    private const int MaxPooledCodeCapacity = 16 * 1024;
    private const int MaxPooledBuilders = 16;

    [ThreadStatic]
    private static Stack<BytecodeBuilder>? s_pool;

    private readonly List<int> _code = [];
    private readonly List<JsValue> _constants = [];

    // The keys are the values, not the numbers: the hash code of a double is a function that a script can invert
    private readonly Dictionary<JsValue, int> _numberConstants = [];
    private readonly Dictionary<string, int> _stringConstants = new(StringComparer.Ordinal);
    private readonly List<PropertyKey> _keys = [];
    private readonly Dictionary<PropertyKey, int> _keyIndices = [];
    private readonly List<object> _objects = [];
    private readonly List<ExceptionHandler> _handlers = [];
    private readonly List<int> _positions = [];
    private readonly List<int> _labelPositions = [];
    private readonly List<int> _callSites = [];
    private readonly List<int> _labelDepths = [];
    private readonly List<(int Position, int Label)> _fixups = [];
    private int _lastPositionOffset = -1;
    private int _cacheCount;

    // The starts of the last three instructions (the last one first) and the position of the last marked label, for the peephole optimizations
    private int _instruction1 = -1;
    private int _instruction2 = -1;
    private int _instruction3 = -1;
    private int _lastLabelPosition = -1;

    public int StackDepth { get; set; }

    public int MaxStack { get; private set; }

    /// <summary>Gets the number of inline caches of the instructions (<see cref="FunctionTemplate.Caches"/>).</summary>
    public int CacheCount => _cacheCount;

    /// <summary>Gets whether the code contains an await (the top-level await of a module).</summary>
    public bool ContainsAwait { get; private set; }

    /// <summary>Gets a builder (from the pool of the thread, or a new one).</summary>
    public static BytecodeBuilder Rent()
    {
        if (s_pool is { Count: > 0 } pool)
            return pool.Pop();

        return new BytecodeBuilder();
    }

    /// <summary>Returns a builder to the pool once its code is built.</summary>
    public void Return()
    {
        if (_code.Capacity > MaxPooledCodeCapacity)
            return;

        var pool = s_pool ??= new Stack<BytecodeBuilder>();
        if (pool.Count >= MaxPooledBuilders)
            return;

        _code.Clear();
        _constants.Clear();
        _numberConstants.Clear();
        _stringConstants.Clear();
        _keys.Clear();
        _keyIndices.Clear();
        _objects.Clear();
        _handlers.Clear();
        _positions.Clear();
        _labelPositions.Clear();
        _callSites.Clear();
        _labelDepths.Clear();
        _fixups.Clear();
        _lastPositionOffset = -1;
        _cacheCount = 0;
        _instruction1 = -1;
        _instruction2 = -1;
        _instruction3 = -1;
        _lastLabelPosition = -1;
        StackDepth = 0;
        MaxStack = 0;
        ContainsAwait = false;
        IsUnreachable = false;
        pool.Push(this);
    }

    /// <summary>Gets the position of the next instruction.</summary>
    public int Position => _code.Count;

    /// <summary>Gets whether the last instruction never falls through (a jump, a throw or a return).</summary>
    public bool IsUnreachable { get; private set; }

    // ------------------------------------------------------------------------------------------------------------------
    // Constants
    // ------------------------------------------------------------------------------------------------------------------

    public int AddConstant(JsValue value)
    {
        if (value.IsNumber)
        {
            var number = value.AsNumber();
            if (!double.IsNaN(number) && !(number == 0 && double.IsNegative(number)))
            {
                if (_numberConstants.TryGetValue(value, out var existing))
                    return existing;

                _numberConstants[value] = _constants.Count;
            }
        }
        else if (value.IsString)
        {
            var text = value.AsString();
            if (_stringConstants.TryGetValue(text, out var existing))
                return existing;

            _stringConstants[text] = _constants.Count;
        }

        _constants.Add(value);
        return _constants.Count - 1;
    }

    public int AddKey(PropertyKey key)
    {
        if (_keyIndices.TryGetValue(key, out var index))
            return index;

        index = _keys.Count;
        _keys.Add(key);
        _keyIndices[key] = index;
        return index;
    }

    public int AddObject(object value)
    {
        _objects.Add(value);
        return _objects.Count - 1;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Instructions
    // ------------------------------------------------------------------------------------------------------------------

    public void Emit(OpCode op)
    {
        if (op == OpCode.GetElement)
        {
            // The operand is the index of the inline cache of the instruction (the string keys)
            EmitCore(op, 0);
            _code.Add(_cacheCount++);
            return;
        }

        Debug.Assert(GetOperandCount(op) == 0, $"{op} has operands");
        if (op == OpCode.Pop && TryRemoveDiscardedValue())
            return;

        EmitCore(op, 0);
    }

    /// <summary>
    /// The value of an assignment or an update whose result is discarded (an expression statement, the update of a for
    /// statement) is not duplicated: <c>Dup; Store; Pop</c> is <c>Store</c>, and <c>Dup; Increment; Store; Pop</c> (a postfix
    /// update) is <c>Increment; Store</c>. No jump targets the removed instructions.
    /// </summary>
    private bool TryRemoveDiscardedValue()
    {
        if (_instruction1 < 0 || _instruction2 < 0 || _lastLabelPosition > _instruction2 || !IsSimpleStore((OpCode)_code[_instruction1]))
            return false;

        int dupPosition;
        if ((OpCode)_code[_instruction2] == OpCode.Dup)
        {
            dupPosition = _instruction2;
            _instruction2 = _instruction3;
        }
        else if ((OpCode)_code[_instruction2] is OpCode.Increment or OpCode.Decrement && _instruction3 >= 0 && (OpCode)_code[_instruction3] == OpCode.Dup && _lastLabelPosition <= _instruction3)
        {
            dupPosition = _instruction3;
        }
        else
        {
            return false;
        }

        _code.RemoveAt(dupPosition);
        _instruction1--;
        if (_instruction2 > dupPosition)
        {
            _instruction2--;
        }

        _instruction3 = -1;
        for (var i = _positions.Count - 2; i >= 0 && _positions[i] > dupPosition; i -= 2)
        {
            _positions[i]--;
        }

        StackDepth--;
        return true;
    }

    private static bool IsSimpleStore(OpCode op) => op is OpCode.StoreLocal or OpCode.StoreLocalChecked or OpCode.StoreContext or OpCode.StoreContextChecked;

    /// <summary>
    /// Turns the last instruction, a call whose result is returned, into its tail call version (the caller emits the
    /// <see cref="OpCode.Return"/> that follows it).
    /// </summary>
    public void MakeLastCallTailCall()
    {
        Debug.Assert(_instruction1 >= 0, "No instruction");
        var tailCall = (OpCode)_code[_instruction1] switch
        {
            OpCode.Call => OpCode.TailCall,
            OpCode.CallSpread => OpCode.TailCallSpread,
            OpCode.CallEval => OpCode.TailCallEval,
            OpCode.CallEvalSpread => OpCode.TailCallEvalSpread,
            _ => throw new InvalidOperationException("The last instruction is not a call"),
        };

        _code[_instruction1] = (int)tailCall;
    }

    /// <summary>
    /// A conditional jump after a comparison or a logical not (no jump targets the instruction between them): the
    /// instruction is removed, and the jump does the comparison (one dispatch, no boolean on the stack).
    /// </summary>
    private OpCode FuseConditionalJump(OpCode op)
    {
        if (_instruction1 < 0 || _lastLabelPosition > _instruction1 || _instruction1 != _code.Count - 1)
            return op;

        var jumpIfTrue = op == OpCode.JumpIfTrue;
        var previous = (OpCode)_code[_instruction1];
        var fused = previous switch
        {
            OpCode.LessThan => jumpIfTrue ? OpCode.JumpIfLessThan : OpCode.JumpIfNotLessThan,
            OpCode.LessThanOrEqual => jumpIfTrue ? OpCode.JumpIfLessThanOrEqual : OpCode.JumpIfNotLessThanOrEqual,
            OpCode.GreaterThan => jumpIfTrue ? OpCode.JumpIfGreaterThan : OpCode.JumpIfNotGreaterThan,
            OpCode.GreaterThanOrEqual => jumpIfTrue ? OpCode.JumpIfGreaterThanOrEqual : OpCode.JumpIfNotGreaterThanOrEqual,
            OpCode.StrictEqual => jumpIfTrue ? OpCode.JumpIfStrictEqual : OpCode.JumpIfStrictNotEqual,
            OpCode.StrictNotEqual => jumpIfTrue ? OpCode.JumpIfStrictNotEqual : OpCode.JumpIfStrictEqual,
            OpCode.LogicalNot => jumpIfTrue ? OpCode.JumpIfFalse : OpCode.JumpIfTrue,
            _ => op,
        };

        if (fused == op)
            return op;

        // Remove the comparison (it has no operand): the fused jump takes its place
        _code.RemoveAt(_instruction1);
        StackDepth -= GetStackEffect(previous, 0);
        _instruction1 = _instruction2;
        _instruction2 = _instruction3;
        _instruction3 = -1;

        // !(a < b): the comparison before the logical not
        return previous == OpCode.LogicalNot ? FuseConditionalJump(fused) : fused;
    }

    public void Emit(OpCode op, int operand)
    {
        if (HasInlineCache(op))
        {
            // The second operand is the index of the inline cache of the instruction
            Emit(op, operand, _cacheCount++);
            return;
        }

        Debug.Assert(GetOperandCount(op) == 1, $"{op} does not have 1 operand");
        EmitCore(op, operand);
        _code.Add(operand);
    }

    /// <summary>Removes the Dup that was just emitted (the next instruction duplicates the value itself).</summary>
    public void RemoveLastDup()
    {
        Debug.Assert(_instruction1 == _code.Count - 1 && (OpCode)_code[_instruction1] == OpCode.Dup, "The last instruction is not a Dup");
        _code.RemoveAt(_instruction1);
        StackDepth--;
        _instruction1 = _instruction2;
        _instruction2 = _instruction3;
        _instruction3 = -1;
    }

    public void Emit(OpCode op, int operand1, int operand2)
    {
        Debug.Assert(GetOperandCount(op) == 2, $"{op} does not have 2 operands");
        EmitCore(op, operand1);
        _code.Add(operand1);
        _code.Add(operand2);
    }

    /// <summary>Emits a StoreGlobal (PutValue of a global reference) with its inline cache.</summary>
    public void EmitStoreGlobal(int name, bool isStrict) => Emit(OpCode.StoreGlobal, name, isStrict ? 1 : 0, _cacheCount++);

    public void Emit(OpCode op, int operand1, int operand2, int operand3)
    {
        Debug.Assert(GetOperandCount(op) == 3, $"{op} does not have 3 operands");
        EmitCore(op, operand1);
        _code.Add(operand1);
        _code.Add(operand2);
        _code.Add(operand3);
    }

    private void EmitCore(OpCode op, int firstOperand)
    {
        _instruction3 = _instruction2;
        _instruction2 = _instruction1;
        _instruction1 = _code.Count;
        _code.Add((int)op);
        StackDepth += GetStackEffect(op, firstOperand);
        Debug.Assert(StackDepth >= 0, $"Negative stack depth after {op}");
        if (StackDepth > MaxStack)
        {
            MaxStack = StackDepth;
        }

        IsUnreachable = op is OpCode.Jump or OpCode.Throw or OpCode.Return or OpCode.ThrowError;
        if (op == OpCode.Await)
        {
            ContainsAwait = true;
        }
    }

    public void EmitPushNumber(double value)
    {
        if (value == Math.Floor(value) && value is >= int.MinValue and <= int.MaxValue && !(value == 0 && double.IsNegative(value)))
        {
            Emit(OpCode.PushInt, (int)value);
        }
        else
        {
            Emit(OpCode.PushConst, AddConstant(value));
        }
    }

    public void EmitPushString(string value) => Emit(OpCode.PushConst, AddConstant(value));

    // ------------------------------------------------------------------------------------------------------------------
    // Labels
    // ------------------------------------------------------------------------------------------------------------------

    public Label DefineLabel()
    {
        _labelPositions.Add(-1);
        _labelDepths.Add(-1);
        return new Label(_labelPositions.Count - 1);
    }

    /// <summary>Marks the position of a label. The stack depth is the one recorded by the jumps to the label (when the code before is unreachable).</summary>
    public void MarkLabel(Label label)
    {
        _labelPositions[label.Id] = _code.Count;
        _lastLabelPosition = _code.Count;
        var depth = _labelDepths[label.Id];
        if (IsUnreachable && depth >= 0)
        {
            StackDepth = depth;
        }
        else if (depth < 0)
        {
            _labelDepths[label.Id] = StackDepth;
        }

        IsUnreachable = false;
    }

    /// <summary>Emits a jump to a label (the operand is patched when the label is marked).</summary>
    public void EmitJump(OpCode op, Label label)
    {
        Debug.Assert(GetOperandCount(op) == 1, $"{op} is not a jump");
        if (op is OpCode.JumpIfTrue or OpCode.JumpIfFalse)
        {
            op = FuseConditionalJump(op);
        }

        var isUnreachable = IsUnreachable;
        EmitCore(op, 0);
        _fixups.Add((_code.Count, label.Id));
        _code.Add(-1);

        // The depth at the target: after the jump for the conditional jumps; for the iteration jumps, the depth without the produced value
        var depthAtTarget = op switch
        {
            OpCode.IteratorNext or OpCode.ForInNext => StackDepth - 1,
            OpCode.IteratorStepFinish or OpCode.JumpIfUndefinedPop or OpCode.AsyncDisposeNext => StackDepth - 1,
            _ => StackDepth,
        };
        RecordLabelDepth(label, depthAtTarget, isUnreachable);
    }

    private void RecordLabelDepth(Label label, int depth, bool isUnreachable)
    {
        if (_labelDepths[label.Id] < 0)
        {
            _labelDepths[label.Id] = depth;
        }

        Debug.Assert(isUnreachable || _labelDepths[label.Id] == depth, $"The jumps to a label have different stack depths: {_labelDepths[label.Id]} and {depth}");
    }

    /// <summary>Sets the stack depth expected at a label that is only reached by an exception handler.</summary>
    public void SetLabelDepth(Label label, int depth) => _labelDepths[label.Id] = depth;

    public int GetLabelPosition(Label label) => _labelPositions[label.Id];

    // ------------------------------------------------------------------------------------------------------------------
    // Try regions and positions
    // ------------------------------------------------------------------------------------------------------------------

    public void AddHandler(int start, int end, Label target, int stackDepth, int environmentRegister, bool rethrows = false)
    {
        _handlers.Add(new ExceptionHandler(start, end, target.Id, stackDepth, environmentRegister, rethrows));
    }

    /// <summary>
    /// Excludes a range from the handlers added until <see cref="EndHandlerExclusion"/>: the code of the range is in their
    /// regions, but it runs outside of them. The range must be added before the handlers of these regions.
    /// </summary>
    /// <returns>The index of the exclusion, for <see cref="EndHandlerExclusion"/>.</returns>
    public int AddHandlerExclusion(int start, int end)
    {
        _handlers.Add(ExceptionHandler.CreateExclusion(start, end));
        return _handlers.Count - 1;
    }

    /// <summary>Ends an exclusion: the handlers added from now on catch the exceptions of its range.</summary>
    public void EndHandlerExclusion(int index) => _handlers[index] = _handlers[index] with { Target = _handlers.Count };

    /// <summary>Records the source offset of the next instruction (for the errors and the stack traces).</summary>
    public void SetPosition(int sourceOffset)
    {
        if (sourceOffset == _lastPositionOffset)
            return;

        _lastPositionOffset = sourceOffset;
        if (_positions.Count >= 2 && _positions[^2] == _code.Count)
        {
            _positions[^1] = sourceOffset;
        }
        else
        {
            _positions.Add(_code.Count);
            _positions.Add(sourceOffset);
        }
    }

    /// <summary>Records the source range of the callee of the next instruction (a call or a new), for the error messages.</summary>
    public void AddCallSite(int calleeStart, int calleeEnd)
    {
        _callSites.Add(_code.Count);
        _callSites.Add(calleeStart);
        _callSites.Add(calleeEnd);
    }

    /// <summary>Gets the triples (pc, callee start, callee end) of the calls, sorted by pc.</summary>
    public int[] GetCallSites() => [.. _callSites];

    // ------------------------------------------------------------------------------------------------------------------
    // Result
    // ------------------------------------------------------------------------------------------------------------------

    public (int[] Code, JsValue[] Constants, PropertyKey[] Keys, object[] Objects, ExceptionHandler[] Handlers, int[] Positions) Build()
    {
        var code = _code.ToArray();
        foreach (var (position, label) in _fixups)
        {
            var target = _labelPositions[label];
            if (target < 0)
                throw new InvalidOperationException("A label is not marked");

            code[position] = target;
        }

        var handlers = new ExceptionHandler[_handlers.Count];
        for (var i = 0; i < handlers.Length; i++)
        {
            var handler = _handlers[i];
            handlers[i] = handler.IsExclusion ? handler : handler with { Target = _labelPositions[handler.Target] };
        }

        // The innermost regions first (they are added when the try statement ends, the inner ones first)
        return (code, [.. _constants], [.. _keys], [.. _objects], handlers, [.. _positions]);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Instruction table
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Gets whether an instruction with a key operand has an inline cache (its last operand is the index of the cache; GetElement has only the index of its cache).</summary>
    public static bool HasInlineCache(OpCode op) => op is OpCode.GetProperty or OpCode.GetMethod or OpCode.SetProperty or OpCode.DefineField or OpCode.LoadGlobal or OpCode.LoadGlobalOrUndefined or OpCode.ResolveGlobal or OpCode.StoreGlobal;

    /// <summary>Gets whether an instruction is a conditional jump with a comparison (left right ->).</summary>
    public static bool IsCompareJump(OpCode op) => op is >= OpCode.JumpIfLessThan and <= OpCode.JumpIfStrictNotEqual;

    public static int GetOperandCount(OpCode op)
    {
        return op switch
        {
            OpCode.PushInt or OpCode.PushConst
                or OpCode.LoadLocal or OpCode.StoreLocal
                or OpCode.LoadName or OpCode.LoadNameOrUndefined or OpCode.LoadNameForCall or OpCode.DeleteName or OpCode.InitializeName
                or OpCode.PushScope
                or OpCode.NewObject or OpCode.LoadArgument or OpCode.LoadRestArguments or OpCode.CreateArguments or OpCode.LoadArgumentsElement or OpCode.CreateArgumentsForRead
                or OpCode.IncrementLocal or OpCode.DecrementLocal
                or OpCode.JumpIfLessThan or OpCode.JumpIfNotLessThan or OpCode.JumpIfLessThanOrEqual or OpCode.JumpIfNotLessThanOrEqual
                or OpCode.JumpIfGreaterThan or OpCode.JumpIfNotGreaterThan or OpCode.JumpIfGreaterThanOrEqual or OpCode.JumpIfNotGreaterThanOrEqual
                or OpCode.JumpIfStrictEqual or OpCode.JumpIfStrictNotEqual
                or OpCode.Jump or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.JumpIfTrueKeep or OpCode.JumpIfFalseKeep
                or OpCode.JumpIfNullishKeep or OpCode.JumpIfNotNullishKeep or OpCode.JumpIfNotUndefinedKeep
                or OpCode.DeleteElement
                or OpCode.CopyDataPropertiesExcluding
                or OpCode.GetSuperProperty or OpCode.SetSuperProperty
                or OpCode.Call or OpCode.TailCall or OpCode.New or OpCode.SuperCall
                or OpCode.CreateClosure or OpCode.CreateClass or OpCode.CreatePrivateName
                or OpCode.SetFunctionNameComputed
                or OpCode.DefineAutoAccessor or OpCode.SetDecoratedMethod or OpCode.ApplyClassDecorators or OpCode.RunClassDecorationInitializers
                or OpCode.GetTemplateObject or OpCode.CreateRegExp
                or OpCode.IteratorNext or OpCode.ForInNext or OpCode.IteratorDelegateStep or OpCode.CreateIterResultDone or OpCode.IteratorStepFinish
                or OpCode.GlobalDeclarationInstantiation or OpCode.EvalDeclarationInstantiation
                or OpCode.InitializeGlobalLexical or OpCode.InitializeGlobalFunction or OpCode.SetGlobalVar
                or OpCode.CallEvalSpread or OpCode.TailCallEvalSpread
                or OpCode.SaveEnvironment or OpCode.RestoreEnvironment
                or OpCode.JumpIfUndefinedPop or OpCode.AddDisposableResource
                or OpCode.ResolveName or OpCode.LoadResolved or OpCode.SetVarBinding or OpCode.AsyncDisposeNext
                or OpCode.GetElement
                => 1,
            OpCode.LoadLocalChecked or OpCode.StoreLocalChecked or OpCode.ThrowConstAssignLocal
                or OpCode.GetProperty or OpCode.GetMethod or OpCode.SetProperty or OpCode.DefineField or OpCode.LoadGlobal or OpCode.LoadGlobalOrUndefined
                or OpCode.ResolveGlobal
                or OpCode.LoadContext or OpCode.StoreContext
                or OpCode.StoreName
                or OpCode.DeleteProperty
                or OpCode.DefineMethod
                or OpCode.GetPrivate or OpCode.SetPrivate or OpCode.PrivateIn
                or OpCode.CallEval or OpCode.TailCallEval
                or OpCode.DefinePrivateMethod or OpCode.CreateElementDecoration
                or OpCode.ThrowError
                or OpCode.StoreResolved
                or OpCode.TemplateToString or OpCode.TemplateConcat
                => 2,
            OpCode.LoadContextChecked or OpCode.StoreContextChecked or OpCode.ThrowConstAssignContext or OpCode.LoadImport
                or OpCode.StoreGlobal
                => 3,
            _ => 0,
        };
    }

    /// <summary>The change of the stack depth by an instruction (on the fall-through path).</summary>
    public static int GetStackEffect(OpCode op, int firstOperand)
    {
        return op switch
        {
            OpCode.PushUndefined or OpCode.PushNull or OpCode.PushTrue or OpCode.PushFalse or OpCode.PushInt or OpCode.PushConst or OpCode.PushHole => 1,
            OpCode.Pop => -1,
            OpCode.Dup => 1,
            OpCode.Dup2 => 2,
            OpCode.Dup3 => 3,
            OpCode.Swap or OpCode.Rot3 or OpCode.Rot3Reverse or OpCode.Rot4 or OpCode.Rot5 => 0,
            OpCode.LoadLocal or OpCode.LoadLocalChecked or OpCode.LoadContext or OpCode.LoadContextChecked or OpCode.LoadImport => 1,
            OpCode.StoreLocal or OpCode.StoreLocalChecked or OpCode.StoreContext or OpCode.StoreContextChecked => -1,
            OpCode.IncrementLocal or OpCode.DecrementLocal => 0,
            OpCode.ThrowConstAssignLocal or OpCode.ThrowConstAssignContext => 0,
            OpCode.LoadGlobal or OpCode.LoadGlobalOrUndefined or OpCode.LoadName or OpCode.LoadNameOrUndefined => 1,
            OpCode.LoadNameForCall => 2,
            OpCode.StoreGlobal or OpCode.StoreName or OpCode.InitializeName => -1,
            OpCode.DeleteName => 1,
            OpCode.PushScope or OpCode.PopScope or OpCode.CopyScope => 0,
            OpCode.PushWith => -1,
            OpCode.LoadArgument or OpCode.LoadRestArguments or OpCode.CreateArguments or OpCode.LoadArgumentsLength or OpCode.CreateArgumentsForRead => 1,
            OpCode.LoadArgumentsElement => 0,
            OpCode.LoadThis or OpCode.LoadFunction or OpCode.LoadNewTarget or OpCode.LoadHomeObject or OpCode.LoadImportMeta or OpCode.LoadGlobalThis => 1,
            OpCode.Add or OpCode.Subtract or OpCode.Multiply or OpCode.Divide or OpCode.Modulo or OpCode.Exponentiate
                or OpCode.LeftShift or OpCode.RightShift or OpCode.UnsignedRightShift
                or OpCode.BitwiseAnd or OpCode.BitwiseOr or OpCode.BitwiseXor
                or OpCode.Equal or OpCode.NotEqual or OpCode.StrictEqual or OpCode.StrictNotEqual
                or OpCode.LessThan or OpCode.LessThanOrEqual or OpCode.GreaterThan or OpCode.GreaterThanOrEqual
                or OpCode.InstanceOf or OpCode.In => -1,
            OpCode.PrivateIn => 0,
            OpCode.Negate or OpCode.ToNumber or OpCode.ToNumeric or OpCode.BitwiseNot or OpCode.LogicalNot or OpCode.TypeOf
                or OpCode.Increment or OpCode.Decrement or OpCode.ToPropertyKey or OpCode.ToObject or OpCode.RequireObjectCoercible => 0,
            OpCode.Jump => 0,
            OpCode.JumpIfTrue or OpCode.JumpIfFalse => -1,
            >= OpCode.JumpIfLessThan and <= OpCode.JumpIfStrictNotEqual => -2,
            OpCode.JumpIfTrueKeep or OpCode.JumpIfFalseKeep or OpCode.JumpIfNullishKeep or OpCode.JumpIfNotNullishKeep or OpCode.JumpIfNotUndefinedKeep => 0,
            OpCode.Throw or OpCode.Return => -1,
            OpCode.ThrowError or OpCode.Debugger or OpCode.DebugStatement => 0,
            OpCode.NewObject or OpCode.NewArray or OpCode.NewArgumentList => 1,
            OpCode.ArrayAppend or OpCode.ArrayAppendSpread or OpCode.ArgumentListAppend or OpCode.ArgumentListAppendSpread => -1,
            OpCode.GetProperty => 0,
            OpCode.GetMethod => 1,
            OpCode.SetProperty => -1,
            OpCode.GetElement => -1,
            OpCode.SetElement => -2,
            OpCode.DeleteProperty => 0,
            OpCode.DeleteElement => -1,
            OpCode.DefineField => -1,
            OpCode.DefineFieldComputed => -2,
            OpCode.DefineMethod => -2,
            OpCode.SetPrototypeLiteral or OpCode.CopyDataProperties => -1,
            OpCode.CopyDataPropertiesExcluding => -firstOperand,
            OpCode.LoadSuperBase => 0,
            OpCode.GetSuperProperty => -1,
            OpCode.GetSuperElement => -2,
            OpCode.SetSuperProperty => -2,
            OpCode.SetSuperElement => -3,
            OpCode.GetPrivate => 0,
            OpCode.SetPrivate => -1,
            OpCode.Call or OpCode.CallEval or OpCode.TailCall or OpCode.TailCallEval => -(firstOperand + 1),
            OpCode.CallSpread or OpCode.CallEvalSpread or OpCode.TailCallSpread or OpCode.TailCallEvalSpread => -2,
            OpCode.New => -firstOperand,
            OpCode.NewSpread => -1,
            OpCode.SuperCall => -(firstOperand + 1),
            OpCode.SuperCallSpread => -2,
            OpCode.SuperCallForward => -1,
            OpCode.ImportCall or OpCode.ImportDeferCall or OpCode.ImportSourceCall => -1,
            OpCode.CreateClosure => 1,
            OpCode.CreateClass => 1,
            OpCode.InitializeInstanceElements => -1,
            OpCode.CreatePrivateName => 1,
            OpCode.DefinePrivateMethod => -4,
            OpCode.CallClassStaticInitializer => -2,
            OpCode.SetHomeObject => -1,
            OpCode.DefineAutoAccessor => -2,
            OpCode.CreateClassDecoration => 1,
            OpCode.AddDecorator => -2,
            OpCode.CreateElementDecoration => 0,
            OpCode.SetDecoratedMethod => -3,
            OpCode.SetDecoratedKey => -2,
            OpCode.SetDecoratedAccessor => -1,
            OpCode.BeginClassDecoration or OpCode.ApplyElementDecorators => -2,
            OpCode.ApplyClassDecorators => 0,
            OpCode.RunClassDecorationInitializers => -1,
            OpCode.RunFieldInitializers or OpCode.RunExtraInitializers => -2,
            OpCode.IteratorCallReturn or OpCode.ThrowIfNotObject => 0,
            OpCode.JumpIfUndefinedPop => 0,
            OpCode.AddDisposableResource => -2,
            OpCode.NewDisposeCapability => 1,
            OpCode.DisposeResources => -3,
            OpCode.AsyncDisposeStart => -2,
            OpCode.AsyncDisposeNext => 0,
            OpCode.AsyncDisposeSetResult => -2,
            OpCode.AsyncDisposeFinish => -1,
            OpCode.RequireObjectCoercibleBase => 0,
            OpCode.ResolveName or OpCode.ResolveGlobal => 1,
            OpCode.LoadResolved => 0,
            OpCode.StoreResolved => -1,
            OpCode.SetFieldInitializer => -2,
            OpCode.DefineClassFieldComputed or OpCode.DefinePrivateField => -3,
            OpCode.SetFunctionName or OpCode.SetFunctionNameComputed => -1,
            OpCode.GetTemplateObject or OpCode.CreateRegExp => 1,
            OpCode.TemplateToString => 0,
            OpCode.TemplateConcat => -firstOperand,
            OpCode.GetIterator or OpCode.GetAsyncIterator => 0,
            OpCode.IteratorNext or OpCode.IteratorNextOrUndefined => 0,
            OpCode.IteratorRest => 0,
            OpCode.IteratorClose or OpCode.IteratorCloseOnThrow => -1,
            OpCode.IteratorIsDone => 0,
            OpCode.IteratorDelegateStep => -2,
            OpCode.IteratorCallNext => 0,
            OpCode.IteratorStepFinish => -1,
            OpCode.IteratorComplete or OpCode.IteratorValue => 0,
            OpCode.ForInPrepare => 0,
            OpCode.ForInNext => 0,
            OpCode.GeneratorStart => 0,
            OpCode.Yield => 1,
            OpCode.Await or OpCode.CreateIterResult or OpCode.CreateIterResultDone => 0,
            OpCode.GlobalDeclarationInstantiation or OpCode.EvalDeclarationInstantiation => 0,
            OpCode.InitializeGlobalLexical or OpCode.InitializeGlobalFunction or OpCode.SetGlobalVar or OpCode.SetVarBinding => -1,
            OpCode.SaveEnvironment or OpCode.RestoreEnvironment => 0,
            OpCode.BindThis or OpCode.CheckThisUninitialized or OpCode.BindThisName => 0,
            OpCode.EnterStrictCode or OpCode.ExitStrictCode => 0,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown opcode"),
        };
    }
}
