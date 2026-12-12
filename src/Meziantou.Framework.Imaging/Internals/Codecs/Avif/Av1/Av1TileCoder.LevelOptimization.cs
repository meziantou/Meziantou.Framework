using System.Diagnostics;
using System.Numerics;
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
    // changed in place
    private void OptimizeLevels(int plane, int startX, int startY, int txSz, int lumaTxType, int planeTxType, scoped ReadOnlySpan<int> coefficients, scoped Span<int> levels, int dcQuantizer, int acQuantizer, int denominator)
    {
        Debug.Assert(_sink is SymbolSink.Cost);
        var count = levels.Length;
        if (!levels.ContainsAnyExcept(0))
            return;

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
        Span<int> dependentOffsets = stackalloc int[DependentCount];
        for (var k = 0; k < DependentCount; k++)
        {
            dependentOffsets[k] = (dependents[2 * k] * stride) + dependents[(2 * k) + 1];
        }

        // The positions after the end of block, and the ones of the padding, have no number: they are not coded
        Span<LevelState> states = stackalloc LevelState[(height + LevelStatePadding) * stride];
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

        for (var i = 0; i < eob; i++)
        {
            var pos = scan[i];
            var row = pos >> bwl;
            var col = pos & (width - 1);
            var position = model.GetPosition(pos);
            ref var state = ref states[position];
            state.Number = (short)(i + 1);
            state.BaseContext = (byte)GetCoeffBaseContextOffset(txSz, txClass, row, col);
            state.RangeContext = (byte)GetCoeffBrContextOffset(txClass, row, col);
            if (levels[pos] is not 0)
            {
                state.Level = (byte)Math.Min(Math.Abs(levels[pos]), MaxCodedLevel);
                model.AddToContexts(position, Math.Min((int)state.Level, Av1Constants.NumBaseLevels + 1), state.Level);
            }
        }

        var gain = Av1ForwardTransform.GetSquaredGain(txSz);

        // An error of a chroma sample weighs more in the RGB pixels than in the squared error of the planes: the chroma
        // levels are lowered with half the multiplier of the rate
        var lambda = plane is 0 ? _decisions.Lambda : _decisions.Lambda / 2;
        var maxSaving = (MaxLevelSavingBits * Av1Cost.Scale * lambda) >> 10;

        // The rate of the end of block and of every coded position, as the levels stand: a candidate only computes the
        // rates that it changes
        var eobRate = GetEobRate(model.TxSz, model.TxSzCtx, model.Ptype, model.TxClass, eob);
        var rate = eobRate;
        for (var i = 0; i < eob; i++)
        {
            rate += model.GetRate(model.GetPosition(scan[i]), Math.Abs(levels[scan[i]]));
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

                var lowered = level > 0 ? level - 1 : level + 1;
                var quantizer = pos is 0 ? dcQuantizer : acQuantizer;
                long before = coefficients[pos] - Av1Quantizer.Dequantize(level, quantizer, denominator, _bitDepth);
                long after = coefficients[pos] - Av1Quantizer.Dequantize(lowered, quantizer, denominator, _bitDepth);
                var addedError = ((((after * after) - (before * before)) << 8) / gain) << 8;
                if (addedError >= maxSaving)
                    continue;

                var position = model.GetPosition(pos);
                var magnitude = Math.Abs(level);
                if (lowered is 0 && c == model.Eob - 1)
                {
                    // The last coefficient goes: the block ends at the previous coefficient that is not zero
                    var newEob = GetPreviousEob(levels, scan, c);

                    // The model costs the coefficients of a block that has some: the only coefficient of a block stays
                    if (newEob is 0)
                        continue;

                    var oldEob = model.Eob;
                    var newEobRate = GetEobRate(model.TxSz, model.TxSzCtx, model.Ptype, model.TxClass, newEob);
                    var rateChange = newEobRate - eobRate + DropLastLevel(ref model, levels, scan, newEob);
                    if (addedError + ((rateChange * lambda) >> 10) < 0)
                    {
                        levels[pos] = 0;
                        eobRate = newEobRate;
                        rate += rateChange;
                        changed = true;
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
                    var rateChange = model.GetRate(position, magnitude - 1) - model.GetRate(position, magnitude);
                    if (rangeChange > 0)
                        rateChange += model.GetDependentsRateChange(position, baseChange, rangeChange, model.Eob);

                    if (addedError + ((rateChange * lambda) >> 10) < 0)
                    {
                        levels[pos] = lowered;
                        model.States[position].Level = (byte)Math.Min(magnitude - 1, MaxCodedLevel);
                        model.AddToContexts(position, -baseChange, -rangeChange);
                        rate += rateChange;
                        changed = true;
                    }
                }
            }

            if (!changed)
                break;
        }

        if (_decisions.ThoroughLevelOptimization)
            model.Eob = TruncateLevels(model, coefficients, levels, scan, ref rate, eobRate, lambda, gain, dcQuantizer, acQuantizer, denominator);

#if DEBUG
        // The model is the coefficient syntax: its rate changes as much as the rate of the syntax
        Debug.Assert(GetCoefficientsRate(plane, startX, startY, txSz, lumaTxType, levels, scan, model.Eob) - initialRate == rate - initialModelRate);
#endif
    }

    // Drops the last coefficients of a block when they cost more than the error they save all together, which the last one
    // alone may not: the coefficients are dropped from the last one, and the block ends where the cost was the lowest. The
    // model is a copy whose positions are not used after that. Returns the end of the block
    private int TruncateLevels(scoped LevelModel model, scoped ReadOnlySpan<int> coefficients, scoped Span<int> levels, Av1Scan scan, scoped ref long rate, long eobRate, long lambda, int gain, int dcQuantizer, int acQuantizer, int denominator)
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
            long after = coefficients[pos];
            var before = after - Av1Quantizer.Dequantize(levels[pos], pos is 0 ? dcQuantizer : acQuantizer, denominator, _bitDepth);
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
