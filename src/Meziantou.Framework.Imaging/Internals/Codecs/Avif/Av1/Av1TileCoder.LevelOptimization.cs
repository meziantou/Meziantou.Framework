using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>
/// The rate-distortion optimization of the quantized levels of a transform block: the quantizer rounds each coefficient
/// on its own, and this pass lowers the levels whose bits cost more than the error they save.
/// </content>
internal ref partial struct Av1TileCoder
{
    // The candidates whose added error is worth more bits than this are not costed: lowering a level by one saves fewer
    // bits than that
    private const int MaxLevelSavingBits = 12;

    // The number of times the levels of a block are lowered by one at most, by a thorough optimization
    private const int MaxPasses = 3;

    // The level from which a level is coded like the larger ones, followed by its Golomb part
    private const int MaxCodedLevel = Av1Constants.NumBaseLevels + Av1Constants.CoeffBaseRange + 1;

    // The positions whose contexts read a level, and how many of them, the first ones, read it for coeff_br
    private const int DependentCount = 5;
    private const int RangeDependentCount = 3;

    // The positions above the block and on its left that the dependents of a position may reach
    private const int LevelStatePadding = 4;

    // The positions whose contexts read the level of a position (get_coeff_base_ctx and the context of coeff_br): the
    // neighbors that the contexts read, with the opposite sign. Five per transform class, as row and column offsets: the
    // context of coeff_br reads the first three only
    private static ReadOnlySpan<sbyte> LevelDependents2D => [0, -1, -1, 0, -1, -1, 0, -2, -2, 0];

    private static ReadOnlySpan<sbyte> LevelDependentsHorizontal => [0, -1, -1, 0, 0, -2, 0, -3, 0, -4];

    private static ReadOnlySpan<sbyte> LevelDependentsVertical => [0, -1, -1, 0, -2, 0, -3, 0, -4, 0];

    // Lowers the levels of a transform block, by one at a time, from the last coefficient to the first one: a level is
    // lowered when the squared error that it adds is worth fewer bits than it saves, with the rates of the coefficient
    // syntax and the contexts of the block. The levels and the coefficients are in the layout of Quant; the levels are
    // changed in place. Returns the end of the block, and the rate of its end and of its coefficients
    [SkipLocalsInit]
    private int OptimizeLevels(int plane, int startX, int startY, int txSz, int lumaTxType, int planeTxType, scoped ReadOnlySpan<int> coefficients, scoped Span<int> levels, int dcQuantizer, int acQuantizer, int denominator, out long rate)
    {
        Debug.Assert(_sink is SymbolSink.Cost);
        var count = levels.Length;
        rate = 0;
        if (!levels.ContainsAnyExcept(0))
            return 0;

        var scan = GetScan(txSz, planeTxType);
        var eob = count;
        while (levels[scan[eob - 1]] is 0)
        {
            eob--;
        }

        var adjTxSz = Av1Tables.AdjustedTxSize[txSz];
        var bwl = Av1Tables.TxWidthLog2[adjTxSz];
        var width = 1 << bwl;
        var height = Av1Tables.TxHeight[adjTxSz];
        Debug.Assert(width * height == count);
        var txSzCtx = (Av1Tables.TxSizeSqr[txSz] + Av1Tables.TxSizeSqrUp[txSz] + 1) >> 1;
        var ptype = plane > 0 ? 1 : 0;
        var txClass = GetTxClass(planeTxType);
        var x4 = startX >> 2;
        var y4 = startY >> 2;
        var w4 = Av1Tables.TxWidth[txSz] >> 2;
        var h4 = Av1Tables.TxHeight[txSz] >> 2;
        var maxX4 = plane > 0 ? _miCols >> _subX : _miCols;
        var maxY4 = plane > 0 ? _miRows >> _subY : _miRows;
        var dcSignContext = GetDcSignContext(_scratch.GetAboveDcContext(plane), _scratch.GetLeftDcContext(plane), x4, y4, w4, h4, maxX4, maxY4);

        var stride = width + LevelStatePadding;
        var dependents = txClass switch
        {
            TxClass2D => LevelDependents2D,
            Av1Constants.TxClassHoriz => LevelDependentsHorizontal,
            _ => LevelDependentsVertical,
        };
        Span<int> dependentOffsets = unsafe(stackalloc int[DependentCount]);
        for (var k = 0; k < DependentCount; k++)
        {
            dependentOffsets[k] = (dependents[2 * k] * stride) + dependents[(2 * k) + 1];
        }

        // The positions after the end of block, and the ones of the padding, have no number: they are not coded
        Span<LevelState> states = unsafe(stackalloc LevelState[(height + LevelStatePadding) * stride]);
        states.Clear();
        var model = new LevelModel
        {
            States = states,
            Dependents = dependentOffsets,
            Origin = (LevelStatePadding * stride) + LevelStatePadding,
            Stride = stride,
            Bwl = bwl,
            Width = width,
            Height = height,
            Eob = eob,
            TxSz = txSz,
            TxSzCtx = txSzCtx,
            Ptype = ptype,
            TxClass = txClass,
            HasDcContext = txClass is TxClass2D,
        };
        var costs = _workspace!.CoefficientCosts.Get(_cdf, txSzCtx, ptype);
        model.EobCosts = Av1CoefficientCosts.GetEobCosts(costs);
        model.BaseCosts = Av1CoefficientCosts.GetBaseCosts(costs);
        model.RangeCosts = Av1CoefficientCosts.GetRangeCosts(costs);
        var dcSign = _cdf.Slice(Av1CdfLayout.DcSign + (((ptype * Av1Constants.DcSignContexts) + dcSignContext) * Av1CdfLayout.DcSignSize), Av1CdfLayout.DcSignSize);
        model.DcSignCost = Av1Cost.GetSymbolCost(dcSign, levels[0] < 0 ? 1 : 0);

        var positions = Av1CoefficientContexts.GetPositions(txSz);
        for (var i = 0; i < eob; i++)
        {
            var pos = scan[i];
            var row = pos >> bwl;
            var col = pos & (width - 1);
            var position = model.GetPosition(pos);
            ref var state = ref states[position];
            state.Number = (short)(i + 1);
            if (txClass is TxClass2D)
            {
                state.BaseContext = (byte)(positions[pos] & Av1CoefficientContexts.OffsetMask);
                state.RangeContext = (byte)((row | col) < 2 ? 7 : 14);
            }
            else
            {
                var index = txClass is Av1Constants.TxClassHoriz ? col : row;
                state.BaseContext = Av1Tables.CoeffBasePosCtxOffset[Math.Min(index, 2)];
                state.RangeContext = (byte)(index is 0 ? 7 : 14);
            }

            var level = levels[pos];
            if (level is not 0)
            {
                state.Level = (byte)Math.Min(GetMagnitude(level), MaxCodedLevel);
                model.AddToContexts(position, Math.Min((int)state.Level, Av1Constants.NumBaseLevels + 1), state.Level);
            }
        }

        // The DC coefficient has a context of its own for coeff_br
        states[model.Origin].RangeContext = 0;
        var gain = Av1ForwardTransform.GetSquaredGain(txSz);
        var dequantizer = new LevelDequantizer(dcQuantizer, acQuantizer, denominator, _bitDepth);
        var lambda = GetLevelLambda(plane, startX, startY, txSz);
        var maxSaving = (MaxLevelSavingBits * Av1Cost.Scale * lambda) >> 10;

        // The smallest added error, in the scale of the coefficients, that is worth maxSaving or more
        var maxAddedError = ((((maxSaving + 255) >> 8) * gain) + 255) >> 8;

        // The rate of the end of block and of every coded position, as the levels stand: a candidate only computes the
        // rates that it changes
        var eobRate = GetEobRate(model.TxSz, model.TxSzCtx, model.Ptype, model.TxClass, eob);
        rate = eobRate;
        for (var i = 0; i < eob; i++)
        {
            var position = model.GetPosition(scan[i]);
            rate += model.GetRate(position, GetMagnitude(levels[scan[i]]));
            model.UpdateDrops(position);
        }

#if DEBUG
        var initialModelRate = rate;
        var initialRate = GetCoefficientsRate(plane, startX, startY, txSz, lumaTxType, levels, scan, eob);
#endif

        // The modes of a luma block are compared with a single pass: the best ones are searched again
        var passes = _decisions.ThoroughLevelOptimization && (_searchesTransformTypes || plane > 0) ? MaxPasses : 1;
        for (var pass = 0; pass < passes; pass++)
        {
            var changed = false;
            for (var c = model.Eob - 1; c >= 0; c--)
            {
                var pos = scan[c];
                var level = levels[pos];
                if (level is 0)
                    continue;

                // The magnitudes, with the sign of the level: the sign changes neither the errors nor the rates
                var sign = level >> 31;
                var magnitude = (level ^ sign) - sign;
                var coefficient = (coefficients[pos] ^ sign) - sign;
                long before = coefficient - dequantizer.Dequantize(magnitude, pos, sign);
                long after = coefficient - dequantizer.Dequantize(magnitude - 1, pos, sign);
                var addedSquares = (after * after) - (before * before);
                if (addedSquares >= maxAddedError)
                    continue;

                var position = model.GetPosition(pos);
                if (magnitude is 1 && c == model.Eob - 1)
                {
                    // The last coefficient goes: the block ends at the previous coefficient that is not zero
                    var newEob = GetPreviousEob(levels, scan, c);

                    // The model costs the coefficients of a block that has some: the only coefficient of a block stays
                    if (newEob is 0)
                        continue;

                    var oldEob = model.Eob;
                    var newEobRate = GetEobRate(model.TxSz, model.TxSzCtx, model.Ptype, model.TxClass, newEob);
                    var rateChange = newEobRate - eobRate + DropLastLevel(ref model, levels, scan, newEob);
                    if (IsWorthLowering(addedSquares, rateChange, gain, lambda))
                    {
                        levels[pos] = 0;
                        eobRate = newEobRate;
                        rate += rateChange;
                        changed = true;
                        model.UpdateDropsOfDependents(position);
                        model.UpdateDrops(model.GetPosition(scan[newEob - 1]));
                    }
                    else
                    {
                        model.Eob = oldEob;
                        model.States[position].Level = 1;
                        model.AddToContexts(position, 1, 1);
                    }
                }
                else
                {
                    // The position and the positions whose contexts read its level
                    var baseChange = magnitude <= Av1Constants.NumBaseLevels + 1 ? 1 : 0;
                    var rangeChange = magnitude <= MaxCodedLevel ? 1 : 0;
                    long rateChange = model.GetRate(position, magnitude - 1) - model.GetRate(position, magnitude) + model.GetDrops(position, baseChange, rangeChange);
                    Debug.Assert(rateChange == model.GetRate(position, magnitude - 1) - model.GetRate(position, magnitude) + (rangeChange > 0 ? model.GetDependentsRateChange(position, baseChange, rangeChange, model.Eob) : 0));
                    if (IsWorthLowering(addedSquares, rateChange, gain, lambda))
                    {
                        levels[pos] = ((magnitude - 1) ^ sign) - sign;
                        model.States[position].Level = (byte)Math.Min(magnitude - 1, MaxCodedLevel);
                        model.AddToContexts(position, -baseChange, -rangeChange);
                        model.UpdateDrops(position);
                        model.UpdateDropsOfDependents(position);
                        rate += rateChange;
                        changed = true;
                    }
                }
            }

            if (!changed)
                break;
        }

        if (_decisions.ThoroughLevelOptimization)
            model.Eob = TruncateLevels(model, coefficients, levels, scan, ref rate, eobRate, lambda, gain, dequantizer);

#if DEBUG
        // The model is the coefficient syntax: its rate changes as much as the rate of the syntax
        Debug.Assert(GetCoefficientsRate(plane, startX, startY, txSz, lumaTxType, levels, scan, model.Eob) - initialRate == rate - initialModelRate);
#endif
        return model.Eob;
    }

    // Whether an error added to the coefficients, squared, is worth fewer bits than a level saves when it is lowered
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWorthLowering(long addedSquares, long rateChange, int gain, long lambda)
        => (addedSquares < 0 || rateChange < 0) && (((addedSquares << 8) / gain) << 8) + ((rateChange * lambda) >> 10) < 0;

    // Drops the last coefficients of a block when they cost more than the error they save all together, which the last one
    // alone may not: the coefficients are dropped from the last one, and the block ends where the cost was the lowest. The
    // model is a copy whose positions are not used after that. Returns the end of the block
    private int TruncateLevels(scoped LevelModel model, scoped ReadOnlySpan<int> coefficients, scoped Span<int> levels, Av1Scan scan, scoped ref long rate, long eobRate, long lambda, int gain, in LevelDequantizer dequantizer)
    {
        var currentRate = rate;
        var lowestEob = model.Eob;
        var end = model.Eob;
        long cost = 0;
        long lowestCost = 0;
        while (true)
        {
            var c = model.Eob - 1;
            var newEob = GetPreviousEob(levels, scan, c);
            if (newEob is 0)
                break;

            var pos = scan[c];
            var sign = levels[pos] >> 31;
            long after = (coefficients[pos] ^ sign) - sign;
            var before = after - dequantizer.Dequantize((levels[pos] ^ sign) - sign, pos, sign);
            var newEobRate = GetEobRate(model.TxSz, model.TxSzCtx, model.Ptype, model.TxClass, newEob);
            var rateChange = newEobRate - eobRate + DropLastLevel(ref model, levels, scan, newEob);
            eobRate = newEobRate;
            currentRate += rateChange;
            cost += ((((after * after) - (before * before)) << 8) / gain << 8) + ((rateChange * lambda) >> 10);
            if (cost < lowestCost)
            {
                lowestCost = cost;
                lowestEob = newEob;
                rate = currentRate;
            }

            // The bits that are left cannot pay for the error that is added
            if (cost - ((currentRate * lambda) >> 10) >= lowestCost)
                break;
        }

        // The levels were left in place: the ones after the lowest cost go
        for (var i = lowestEob; i < end; i++)
        {
            levels[scan[i]] = 0;
        }

        return lowestEob;
    }

    // The end of the block when the coefficient at an index of the scan order goes
    private static int GetPreviousEob(scoped ReadOnlySpan<int> levels, Av1Scan scan, int index)
    {
        while (index > 0 && levels[scan[index - 1]] is 0)
        {
            index--;
        }

        return index;
    }

    // Drops the last coefficient of the model, whose block then ends at newEob, and returns the change of the rates of the
    // positions. The caller changes the level, whose sign and value are still read here
    private static long DropLastLevel(scoped ref LevelModel model, scoped ReadOnlySpan<int> levels, Av1Scan scan, int newEob)
    {
        // The positions from the new last one to the old one go or change, and so do the positions before them whose
        // contexts read the level that goes
        long change = 0;
        for (var i = newEob - 1; i < model.Eob; i++)
        {
            change -= model.GetRate(model.GetPosition(scan[i]), Math.Abs(levels[scan[i]]));
        }

        var position = model.GetPosition(scan[model.Eob - 1]);
        ref var state = ref model.States[position];
        int level = state.Level;
        var baseLevel = Math.Min(level, Av1Constants.NumBaseLevels + 1);
        change += model.GetDependentsRateChange(position, baseLevel, level, newEob - 1);
        state.Level = 0;
        model.AddToContexts(position, -baseLevel, -level);
        model.Eob = newEob;
        var last = scan[newEob - 1];
        return change + model.GetRate(model.GetPosition(last), Math.Abs(levels[last]));
    }

#if DEBUG
    // The rate of the coefficient syntax of a transform block, with the contexts left as they are found
    private long GetCoefficientsRate(int plane, int startX, int startY, int txSz, int lumaTxType, scoped ReadOnlySpan<int> levels, Av1Scan scan, int eob)
    {
        var x4 = startX >> 2;
        var y4 = startY >> 2;
        var w4 = Av1Tables.TxWidth[txSz] >> 2;
        var h4 = Av1Tables.TxHeight[txSz] >> 2;
        Span<byte> contexts = stackalloc byte[4 * 16];
        CopyTransformBlockContexts(contexts, plane, x4, y4, w4, h4, save: true);
        Span<int> ordered = stackalloc int[32 * 32];
        for (var i = 0; i < eob; i++)
        {
            ordered[i] = levels[scan[i]];
        }

        var rate = _rate;
        _rate = 0;
        WriteCoeffs(plane, startX, startY, txSz, lumaTxType, ordered[..eob], eob);
        var result = _rate;
        _rate = rate;
        CopyTransformBlockContexts(contexts, plane, x4, y4, w4, h4, save: false);
        return result;
    }
#endif

    private long GetEobRate(int txSz, int txSzCtx, int ptype, int txClass, int eob)
    {
        var rate = _rate;
        _rate = 0;
        WriteEob(txSz, txSzCtx, ptype, txClass, eob);
        var result = _rate;
        _rate = rate;
        return result;
    }

    // Av1Quantizer.Dequantize for the magnitude of a level, with the sign of the level as a mask of bits: the denominator is a
    // power of two, and the largest magnitude of a negative value is one more than the one of a positive value
    [StructLayout(LayoutKind.Auto)]
    private readonly struct LevelDequantizer(int dcQuantizer, int acQuantizer, int denominator, int bitDepth)
    {
        private readonly int _shift = BitOperations.Log2((uint)denominator);
        private readonly int _max = (1 << (7 + bitDepth)) - 1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Dequantize(int magnitude, int pos, int sign)
            => Math.Min((int)(((long)magnitude * (pos is 0 ? dcQuantizer : acQuantizer)) & 0xFFFFFF) >> _shift, _max - sign);
    }

    // What the rate of a coded position depends on. The sums of the neighbors follow the levels as they change
    [StructLayout(LayoutKind.Sequential)]
    private struct LevelState
    {
        // The scan index of the position plus one, or 0 for a position after the end of block or out of the block
        public short Number;

        // The magnitude of the level, at most MaxCodedLevel
        public byte Level;

        // The sum of the neighbors that the context of coeff_base reads, each one at most 3, and what is added to it
        public byte BaseSum;
        public byte BaseContext;

        // The sum of the neighbors that the context of coeff_br reads, and what is added to it
        public byte RangeSum;
        public byte RangeContext;

        // The change of the rate of the position when the sum that the context of coeff_base reads is one less, and when the
        // one of coeff_br is: 0 for a position that does not read it
        public short BaseDrop;
        public short RangeDrop;
    }

    // The rates of the coefficient syntax of a transform block: the costs of its distributions, and the state of its
    // positions, which have a padding above and on the left
    [StructLayout(LayoutKind.Auto)]
    private ref struct LevelModel
    {
        public Span<LevelState> States;
        public ReadOnlySpan<int> Dependents;
        public ReadOnlySpan<ushort> EobCosts;
        public ReadOnlySpan<ushort> BaseCosts;
        public ReadOnlySpan<ushort> RangeCosts;
        public int Origin;
        public int Stride;
        public int Bwl;
        public int Width;
        public int Height;
        public int Eob;
        public int TxSz;
        public int TxSzCtx;
        public int Ptype;
        public int TxClass;
        public int DcSignCost;

        // Whether the context of coeff_base of the DC coefficient is 0, whatever its neighbors
        public bool HasDcContext;

        // The index of the state of a position of the layout of Quant
        public readonly int GetPosition(int pos) => Origin + pos + ((pos >> Bwl) * LevelStatePadding);

        // Adds to the sums of the positions whose contexts read the level of a position
        public readonly void AddToContexts(int position, int baseChange, int rangeChange)
        {
            for (var k = 0; k < Dependents.Length; k++)
            {
                ref var state = ref States[position + Dependents[k]];
                state.BaseSum = (byte)(state.BaseSum + baseChange);
                if (k < RangeDependentCount)
                    state.RangeSum = (byte)(state.RangeSum + rangeChange);
            }
        }

        // The change of the rates of the positions whose contexts read the level of a position, when the level is one less:
        // the sum of GetDependentsRateChange, from what UpdateDrops keeps
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly int GetDrops(int position, int baseChange, int rangeChange)
        {
            if (rangeChange is 0)
                return 0;

            var states = States;
            var dependents = Dependents;
            var first = states[position + dependents[0]];
            var second = states[position + dependents[1]];
            var third = states[position + dependents[2]];
            var change = first.RangeDrop + second.RangeDrop + third.RangeDrop;
            if (baseChange > 0)
                change += first.BaseDrop + second.BaseDrop + third.BaseDrop + states[position + dependents[3]].BaseDrop + states[position + dependents[4]].BaseDrop;

            return change;
        }

        // Computes BaseDrop and RangeDrop of a position after a change of its level, of its sums or of the end of block
        public readonly void UpdateDrops(int position)
        {
            ref var state = ref States[position];
            if ((uint)(state.Number - 1) >= (uint)Eob)
            {
                state.BaseDrop = 0;
                state.RangeDrop = 0;
                return;
            }

            int level = state.Level;
            var baseDrop = 0;
            if (state.Number != Eob && !(HasDcContext && position == Origin))
            {
                var costs = BaseCosts.Slice((state.BaseContext * Av1CoefficientCosts.BaseStride) + Math.Min(level, Av1Constants.NumBaseLevels + 1));
                baseDrop = costs[GetBaseSumContext(state.BaseSum - 1) * Av1CoefficientCosts.BaseStride] - costs[GetBaseSumContext(state.BaseSum) * Av1CoefficientCosts.BaseStride];
            }

            var rangeDrop = 0;
            if (level > Av1Constants.NumBaseLevels)
            {
                var costs = RangeCosts.Slice((state.RangeContext * Av1CoefficientCosts.RangeStride) + level);
                rangeDrop = costs[GetRangeSumContext(state.RangeSum - 1) * Av1CoefficientCosts.RangeStride] - costs[GetRangeSumContext(state.RangeSum) * Av1CoefficientCosts.RangeStride];
            }

            state.BaseDrop = (short)baseDrop;
            state.RangeDrop = (short)rangeDrop;
        }

        public readonly void UpdateDropsOfDependents(int position)
        {
            foreach (var dependent in Dependents)
            {
                UpdateDrops(position + dependent);
            }
        }

        // The change of the rates of the positions before limit in the scan order whose contexts read the level of a
        // position, when the level lowers the sums of these contexts
        public readonly int GetDependentsRateChange(int position, int baseChange, int rangeChange, int limit)
        {
            var change = 0;
            for (var k = 0; k < Dependents.Length; k++)
            {
                var dependent = position + Dependents[k];
                ref readonly var state = ref States[dependent];

                // A number of 0 wraps around
                if ((uint)(state.Number - 1) >= (uint)limit)
                    continue;

                int level = state.Level;
                if (state.Number != Eob && !(HasDcContext && dependent == Origin))
                {
                    var before = GetBaseSumContext(state.BaseSum);
                    var after = GetBaseSumContext(state.BaseSum - baseChange);
                    if (before != after)
                    {
                        var costs = BaseCosts.Slice((state.BaseContext * Av1CoefficientCosts.BaseStride) + Math.Min(level, Av1Constants.NumBaseLevels + 1));
                        change += costs[after * Av1CoefficientCosts.BaseStride] - costs[before * Av1CoefficientCosts.BaseStride];
                    }
                }

                if (level > Av1Constants.NumBaseLevels && k < RangeDependentCount)
                {
                    var before = GetRangeSumContext(state.RangeSum);
                    var after = GetRangeSumContext(state.RangeSum - rangeChange);
                    if (before != after)
                    {
                        var costs = RangeCosts.Slice((state.RangeContext * Av1CoefficientCosts.RangeStride) + level);
                        change += costs[after * Av1CoefficientCosts.RangeStride] - costs[before * Av1CoefficientCosts.RangeStride];
                    }
                }
            }

            return change;
        }

        // The rate of coeff_base or coeff_base_eob, coeff_br, the sign and the Golomb part of a coded position, with the
        // magnitude of a level
        public readonly int GetRate(int position, int magnitude)
        {
            ref readonly var state = ref States[position];
            var level = Math.Min(magnitude, Av1Constants.NumBaseLevels + 1);
            int rate;
            if (state.Number == Eob)
            {
                rate = EobCosts[(GetCoeffBaseEobContext(Eob - 1, Width, Height) * Av1CoefficientCosts.BaseStride) + level];
            }
            else
            {
                var context = HasDcContext && position == Origin ? 0 : state.BaseContext + GetBaseSumContext(state.BaseSum);
                rate = BaseCosts[(context * Av1CoefficientCosts.BaseStride) + level];
            }

            if (magnitude is 0)
                return rate;

            rate += position == Origin ? DcSignCost : Av1Cost.GetLiteralCost(1);
            if (level > Av1Constants.NumBaseLevels)
            {
                rate += RangeCosts[((state.RangeContext + GetRangeSumContext(state.RangeSum)) * Av1CoefficientCosts.RangeStride) + Math.Min(magnitude, MaxCodedLevel)];
                if (magnitude >= MaxCodedLevel)
                {
                    var length = BitOperations.Log2((uint)(magnitude - (MaxCodedLevel - 1))) + 1;
                    rate += Av1Cost.GetLiteralCost((2 * length) - 1);
                }
            }

            return rate;
        }
    }
}
