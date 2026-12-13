// PPMd var.I rev. 1 encoder, a port of 7-Zip's Ppmd8Enc.c (Igor Pavlov, public domain), which is based on PPMd var.I (2002)
// by Dmitry Shkarin (public domain). It updates the model exactly as the decoder does, so that the decoder of
// Ppmd8Model.cs and the one of 7-Zip read what it writes.
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Compression.Internals.Ppmd;

internal sealed partial class Ppmd8Model
{
    /// <summary>Encodes a symbol (Ppmd8_EncodeSymbol): a byte, or -1 for the end marker (an escape down to the order-0 context).</summary>
    public void EncodeSymbol(ref PpmdCarrylessRangeEncoder rc, int symbol)
    {
        var memory = _memory;
        ref var mc = ref Ctx(memory, _minContext);
        if (mc.NumStats != 0)
        {
            uint summFreq = mc.SummFreq;
            var states = PpmdMemory.States(memory, mc.Stats, mc.NumStats + 1);
            uint sum = states[0].Freq;
            if (states[0].Symbol == symbol)
            {
                rc.Encode(0, sum, summFreq);
                _foundState = mc.Stats;
                Update1_0();
                return;
            }

            _prevSuccess = 0;
            var index = PpmdMemory.FindAfterFirst(states, symbol, ref sum);
            if (index > 0)
            {
                rc.Encode(sum, states[index].Freq, summFreq);
                _foundState = mc.Stats + ((uint)index * StateSize);
                Update1();
                return;
            }

            rc.Encode(sum, summFreq - sum, summFreq);
            ResetMask();
            PpmdMemory.Mask(states, _charMask);
        }
        else
        {
            ref var prob = ref GetBinSumm();
            uint size0 = prob;
            ref var oneState = ref St(memory, _minContext + 2);
            if (oneState.Symbol == symbol)
            {
                rc.EncodeBit0(size0);
                prob = (ushort)(prob + (1 << IntBits) - GetMean(prob));
                _foundState = _minContext + 2;
                UpdateBin();
                return;
            }

            rc.EncodeBit1(size0);
            prob = (ushort)(prob - GetMean(prob));
            _initEsc = ExpEscape[(prob >> 10) & 15];
            ResetMask();
            Mask(oneState.Symbol);
            _prevSuccess = 0;
        }

        EncodeAfterEscape(ref rc, symbol);
    }

    /// <summary>Encodes a symbol that is not in the current context, after its escape, in the contexts of the lower orders.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EncodeAfterEscape(ref PpmdCarrylessRangeEncoder rc, int symbol)
    {
        var memory = _memory;
        while (true)
        {
            uint numMasked = Ctx(memory, _minContext).NumStats;
            do
            {
                _orderFall++;
                var suffix = Ctx(memory, _minContext).Suffix;
                if (suffix == 0)
                    return; // The end marker

                _minContext = suffix;
            }
            while (Ctx(memory, _minContext).NumStats == numMasked);

            ref var see = ref MakeEscFreq(numMasked, out var escFreq);
            ref var mc = ref Ctx(memory, _minContext);
            var states = PpmdMemory.States(memory, mc.Stats, mc.NumStats + 1);
            var index = PpmdMemory.FindAndMask(states, _charMask, symbol, out var sum);
            if (index >= 0)
            {
                // The total is the escape frequency and the frequencies of all the symbols that are not masked
                rc.Encode(sum, states[index].Freq, sum + PpmdMemory.SumNotMasked(states[index..], _charMask) + escFreq);
                see.Update();
                _foundState = mc.Stats + ((uint)index * StateSize);
                Update2();
                return;
            }

            var escapeTotal = sum + escFreq;
            see.Summ = (ushort)(see.Summ + escapeTotal);
            rc.Encode(sum, escapeTotal - sum, escapeTotal);
        }
    }
}
