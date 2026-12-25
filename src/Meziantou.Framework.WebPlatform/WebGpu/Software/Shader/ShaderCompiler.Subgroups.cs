using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// The subgroup and quad built-in functions (https://gpuweb.github.io/gpuweb/wgsl/#subgroup-builtin-functions). The lanes of a
/// batch are split in subgroups of <see cref="ShaderExecution.SubgroupSize"/> lanes, and the active invocations of a subgroup are
/// the lanes of the mask of the call. A quad is 4 consecutive lanes of a subgroup. The helper invocations are active only for the
/// quad functions (https://gpuweb.github.io/gpuweb/wgsl/#subgroup-builtin-functions allows either).
/// </summary>
internal sealed partial class ShaderCompiler
{
    private ShaderValue CompileSubgroup(string name, WgslCallExpression call, WgslType resultType)
    {
        // The quad functions read the lanes of a quad, which always run together
        if (name.StartsWith("subgroup", StringComparison.Ordinal))
        {
            _program.UsesSubgroups = true;
        }

        switch (name)
        {
            case "subgroupElect":
                return CompileSubgroupElect();
            case "subgroupBallot":
                return CompileSubgroupBallot(CompileValue(call.Arguments[0]));
        }

        var value = CompileValue(call.Arguments[0]);
        switch (name)
        {
            case "subgroupBroadcastFirst":
                return CompileSubgroupShuffle(value, index: null, quad: false, static (_, first, _) => first);
            case "subgroupBroadcast" or "subgroupShuffle":
                return CompileSubgroupShuffle(value, CompileValue(call.Arguments[1]), quad: false, static (_, _, index) => (long)index);
            case "subgroupShuffleXor":
                return CompileSubgroupShuffle(value, CompileValue(call.Arguments[1]), quad: false, static (id, _, mask) => id ^ (long)mask);
            case "subgroupShuffleUp":
                return CompileSubgroupShuffle(value, CompileValue(call.Arguments[1]), quad: false, static (id, _, delta) => id - (long)delta);
            case "subgroupShuffleDown":
                return CompileSubgroupShuffle(value, CompileValue(call.Arguments[1]), quad: false, static (id, _, delta) => id + (long)delta);
            case "quadBroadcast":
                return CompileSubgroupShuffle(value, CompileValue(call.Arguments[1]), quad: true, static (id, _, index) => (id & ~3L) + (long)index);
            case "quadSwapX":
                return CompileSubgroupShuffle(value, index: null, quad: true, static (id, _, _) => id ^ 1);
            case "quadSwapY":
                return CompileSubgroupShuffle(value, index: null, quad: true, static (id, _, _) => id ^ 2);
            case "quadSwapDiagonal":
                return CompileSubgroupShuffle(value, index: null, quad: true, static (id, _, _) => id ^ 3);
        }

        var kind = resultType.ScalarType!.Kind;
        var (operation, identity) = GetSubgroupOperation(name, kind);
        var scan = name.Contains("Inclusive", StringComparison.Ordinal) ? SubgroupScan.Inclusive : name.Contains("Exclusive", StringComparison.Ordinal) ? SubgroupScan.Exclusive : SubgroupScan.None;
        return CompileSubgroupReduce(value, resultType, operation, identity, scan);
    }

    /// <summary>The operation of a reduction and its identity, the value of the exclusive scans for the first invocation.</summary>
    private static (Func<uint, uint, uint> Operation, uint Identity) GetSubgroupOperation(string name, WgslScalarKind kind)
    {
        var isFloat = kind is WgslScalarKind.F32 or WgslScalarKind.F16;
        if (name.EndsWith("Add", StringComparison.Ordinal))
            return (ShaderOperations.GetBinary(WgslBinaryOperator.Add, kind), 0);

        if (name.EndsWith("Mul", StringComparison.Ordinal))
            return (ShaderOperations.GetBinary(WgslBinaryOperator.Multiply, kind), isFloat ? ShaderOperations.FromSingle(1) : 1);

        return name switch
        {
            "subgroupMin" => kind switch
            {
                WgslScalarKind.I32 => (static (a, b) => (uint)Math.Min((int)a, (int)b), 0),
                WgslScalarKind.U32 => (static (a, b) => Math.Min(a, b), 0),
                _ => (static (a, b) => ShaderOperations.FromSingle(MathF.Min(ShaderOperations.ToSingle(a), ShaderOperations.ToSingle(b))), 0),
            },
            "subgroupMax" => kind switch
            {
                WgslScalarKind.I32 => (static (a, b) => (uint)Math.Max((int)a, (int)b), 0),
                WgslScalarKind.U32 => (static (a, b) => Math.Max(a, b), 0),
                _ => (static (a, b) => ShaderOperations.FromSingle(MathF.Max(ShaderOperations.ToSingle(a), ShaderOperations.ToSingle(b))), 0),
            },
            "subgroupAnd" or "subgroupAll" => (static (a, b) => a & b, 0),
            "subgroupOr" or "subgroupAny" => (static (a, b) => a | b, 0),
            _ => (static (a, b) => a ^ b, 0),
        };
    }

    /// <summary>The active invocations of a subgroup function: the lanes of the mask, without the helper invocations.</summary>
    private static ulong[] GetActiveLanes(ShaderExecution execution, ulong[] mask)
    {
        if (!execution.IsQuad)
            return mask;

        var active = new ulong[execution.Words];
        ShaderMask.AndNot(mask, execution.Helpers, active);
        return active;
    }

    /// <summary>Runs an action for the active lanes of each subgroup of a mask: the first lane of the subgroup and its active lanes.</summary>
    private static void ForEachSubgroup<TState>(ShaderExecution execution, ulong[] mask, TState state, Action<ShaderExecution, int, List<int>, TState> action)
    {
        mask = GetActiveLanes(execution, mask);
        var size = execution.SubgroupSize;
        var active = new List<int>(size);
        var current = -1;
        foreach (var lane in ShaderMask.Lanes(mask))
        {
            var start = lane - (lane % size);
            if (start != current)
            {
                if (active.Count > 0)
                {
                    action(execution, current, active, state);
                }

                active.Clear();
                current = start;
            }

            active.Add(lane);
        }

        if (active.Count > 0)
        {
            action(execution, current, active, state);
        }
    }

    private ShaderValue CompileSubgroupElect()
    {
        var register = AddResult(1, work: 4);
        return new ShaderValue(register, WgslScalarType.Bool, (execution, mask) =>
        {
            var result = execution.Registers[register];
            ForEachSubgroup(execution, mask, result, static (_, _, active, result) =>
            {
                foreach (var lane in active)
                {
                    result[lane] = lane == active[0] ? 1u : 0u;
                }
            });
        });
    }

    /// <summary>subgroupBallot: the bit i of the result is set when the invocation i of the subgroup is active and its predicate is true.</summary>
    private ShaderValue CompileSubgroupBallot(ShaderValue predicate)
    {
        var register = AddResult(4, work: 4);
        return new ShaderValue(register, new WgslVectorType(4, WgslScalarType.U32), (execution, mask) =>
        {
            predicate.Run(execution, mask);
            ForEachSubgroup(execution, mask, (Source: execution.Registers[predicate.Register], Result: execution.Registers[register]), static (execution, start, active, registers) =>
            {
                Span<uint> words = stackalloc uint[4];
                foreach (var lane in active)
                {
                    if (registers.Source[lane] != 0)
                    {
                        var id = lane - start;
                        words[id >> 5] |= 1u << (id & 31);
                    }
                }

                var lanes = execution.Lanes;
                foreach (var lane in active)
                {
                    for (var c = 0; c < 4; c++)
                    {
                        registers.Result[(c * lanes) + lane] = words[c];
                    }
                }
            });
        });
    }

    /// <summary>
    /// The functions that read the value of another invocation of the subgroup. The source is computed from the id of the
    /// invocation in the subgroup, the id of the first active invocation and the index argument.
    /// The value of a source that is not an invocation of the batch is zero (the value of an inactive invocation is indeterminate).
    /// </summary>
    private ShaderValue CompileSubgroupShuffle(ShaderValue value, ShaderValue? index, bool quad, Func<long, long, uint, long> source)
    {
        var count = value.Type.ComponentCount;
        var register = AddResult(count, work: 4);
        return new ShaderValue(register, value.Type, (execution, mask) =>
        {
            value.Run(execution, mask);
            index?.Run(execution, mask);
            var lanes = execution.Lanes;
            var size = execution.SubgroupSize;
            var values = execution.Registers[value.Register];
            var indices = index is null ? null : execution.Registers[index.Register];
            var result = execution.Registers[register];
            var first = -1L;
            var subgroup = -1;
            foreach (var lane in ShaderMask.Lanes(quad ? mask : GetActiveLanes(execution, mask)))
            {
                var start = lane - (lane % size);
                if (start != subgroup)
                {
                    subgroup = start;
                    first = lane - start;
                }

                var id = source(lane - start, first, indices is null ? 0 : indices[lane]);
                var from = start + id;
                for (var c = 0; c < count; c++)
                {
                    result[(c * lanes) + lane] = id >= 0 && id < size && from < lanes ? values[(c * lanes) + from] : 0;
                }
            }
        });
    }

    /// <summary>The reductions, the inclusive scans and the exclusive scans of the active invocations of a subgroup, by increasing id, for each component.</summary>
    private ShaderValue CompileSubgroupReduce(ShaderValue value, WgslType resultType, Func<uint, uint, uint> operation, uint identity, SubgroupScan scan)
    {
        var count = resultType.ComponentCount;
        var register = AddResult(count, work: 4);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            value.Run(execution, mask);
            var state = (Source: execution.Registers[value.Register], Result: execution.Registers[register], Count: count, Operation: operation, Identity: identity, Scan: scan);
            ForEachSubgroup(execution, mask, state, static (execution, _, active, state) =>
            {
                var lanes = execution.Lanes;
                for (var c = 0; c < state.Count; c++)
                {
                    var offset = c * lanes;
                    var accumulator = state.Source[offset + active[0]];
                    if (state.Scan != SubgroupScan.None)
                    {
                        state.Result[offset + active[0]] = state.Scan == SubgroupScan.Inclusive ? accumulator : state.Identity;
                    }

                    for (var i = 1; i < active.Count; i++)
                    {
                        var lane = active[i];
                        var previous = accumulator;
                        accumulator = state.Operation(accumulator, state.Source[offset + lane]);
                        if (state.Scan != SubgroupScan.None)
                        {
                            state.Result[offset + lane] = state.Scan == SubgroupScan.Inclusive ? accumulator : previous;
                        }
                    }

                    if (state.Scan == SubgroupScan.None)
                    {
                        foreach (var lane in active)
                        {
                            state.Result[offset + lane] = accumulator;
                        }
                    }
                }
            });
        });
    }

    private enum SubgroupScan
    {
        None,
        Inclusive,
        Exclusive,
    }
}
