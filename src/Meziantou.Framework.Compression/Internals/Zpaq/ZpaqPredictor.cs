using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// A context mixing model: it predicts the next bit of the data from the previous ones. The encoder and the decoder use the
/// same model, so the predictions are integers, which do not depend on the platform.
/// </summary>
internal sealed class ZpaqPredictor
{
    private const int RowLength = 16;

    private readonly ZpaqVirtualMachine _machine;
    private readonly ZpaqComponent[] _components;
    private readonly int[] _predictions;
    private readonly uint[] _contexts;

    // The bits of the current byte, after a 1
    private int _partialByte = 1;

    // The same bits as two nibbles, each after a 1: the index of an item in the tables
    private int _partialNibbles = 1;

    public ZpaqPredictor(ZpaqBlockHeader header)
    {
        _machine = new ZpaqVirtualMachine(header.ContextProgram, header.ContextHashBits, header.ContextMemoryBits, hasOutput: false);
        _components = new ZpaqComponent[header.ComponentCount];
        _predictions = new int[header.ComponentCount];
        _contexts = new uint[header.ComponentCount];
        var definitions = header.Components;
        for (var i = 0; i < _components.Length; i++)
        {
            _components[i] = CreateComponent(definitions, out _predictions[i]);
            definitions = definitions[ZpaqBlockHeader.GetComponentLength((ZpaqComponentType)definitions[0])..];
        }
    }

    private static ZpaqComponent CreateComponent(ReadOnlySpan<byte> definition, out int prediction)
    {
        prediction = 0;
        int bits = definition[1];
        var component = new ZpaqComponent { Type = (ZpaqComponentType)definition[0] };
        switch (component.Type)
        {
            case ZpaqComponentType.Const:
                prediction = (definition[1] - 128) * 4;
                break;

            case ZpaqComponentType.Cm:
                component.Limit = definition[2] * 4u;
                component.Predictions = ZpaqMemory.Allocate<uint>(bits);
                component.Predictions.AsSpan().Fill(0x80000000);
                break;

            case ZpaqComponentType.Icm:
                component.RowBits = bits + 2;
                component.Table = ZpaqMemory.Allocate<byte>(bits, 64);
                component.Predictions = new uint[256];
                for (var i = 0; i < component.Predictions.Length; i++)
                {
                    component.Predictions[i] = ZpaqTables.GetInitialProbability(i);
                }

                break;

            case ZpaqComponentType.Match:
                component.Predictions = ZpaqMemory.Allocate<uint>(bits);
                component.Table = ZpaqMemory.Allocate<byte>(definition[2]);
                component.Table[0] = 1;
                break;

            case ZpaqComponentType.Avg:
                component.Input1 = definition[1];
                component.Input2 = definition[2];
                component.Rate = definition[3];
                break;

            case ZpaqComponentType.Mix2:
                component.Input1 = definition[2];
                component.Input2 = definition[3];
                component.Rate = definition[4];
                component.Mask = definition[5];
                component.Weights2 = ZpaqMemory.Allocate<ushort>(bits);
                component.Weights2.AsSpan().Fill(32768);
                break;

            case ZpaqComponentType.Mix:
                component.Input1 = definition[2];
                component.Input2 = definition[3];
                component.Rate = definition[4];
                component.Mask = definition[5];
                component.RowBits = bits;
                component.Weights = ZpaqMemory.Allocate<int>(bits, component.Input2);
                component.Weights.AsSpan().Fill(65536 / component.Input2);
                break;

            case ZpaqComponentType.Isse:
                component.Input1 = definition[2];
                component.RowBits = bits + 2;
                component.Table = ZpaqMemory.Allocate<byte>(bits, 64);
                component.Weights = new int[512];
                for (var i = 0; i < 256; i++)
                {
                    component.Weights[i * 2] = 1 << 15;
                    component.Weights[(i * 2) + 1] = ClampWeight(Stretch(ZpaqTables.GetInitialProbability(i) >> 8) * 1024);
                }

                break;

            case ZpaqComponentType.Sse:
                component.Input1 = definition[2];
                component.Limit = definition[4] * 4u;
                component.Predictions = ZpaqMemory.Allocate<uint>(bits, 32);
                for (var i = 0; i < component.Predictions.Length; i++)
                {
                    component.Predictions[i] = ((uint)Squash(((i & 31) * 64) - 992) << 17) | definition[3];
                }

                break;
        }

        return component;
    }

    /// <summary>Predicts the next bit: the probability of a 1, in [0, 32767].</summary>
    public int Predict()
    {
        var predictions = _predictions;
        var contexts = _contexts;
        var components = _components;
        for (var i = 0; i < components.Length; i++)
        {
            var component = components[i];
            switch (component.Type)
            {
                case ZpaqComponentType.Cm:
                    {
                        var items = component.Predictions;
                        component.Context = (contexts[i] ^ (uint)_partialNibbles) & (uint)(items.Length - 1);
                        predictions[i] = Stretch(items[component.Context] >> 17);
                        break;
                    }

                case ZpaqComponentType.Icm:
                    {
                        if (IsNibbleStart())
                        {
                            component.Row = FindRow(component.Table, component.RowBits, contexts[i] + (16 * (uint)_partialByte));
                        }

                        component.Context = component.Table[component.Row + (uint)(_partialNibbles & 15)];
                        predictions[i] = Stretch(component.Predictions[component.Context] >> 8);
                        break;
                    }

                case ZpaqComponentType.Match:
                    {
                        if (component.MatchLength is 0)
                        {
                            predictions[i] = 0;
                        }
                        else
                        {
                            var table = component.Table;
                            var item = table[(component.Limit - component.MatchOffset) & (uint)(table.Length - 1)];
                            component.Row = ((uint)item >> (int)(7 - component.Context)) & 1;
                            var rate = 2048 / (int)component.MatchLength;
                            predictions[i] = Stretch((uint)((component.Row is 0 ? rate : -rate) & 32767));
                        }

                        break;
                    }

                case ZpaqComponentType.Avg:
                    predictions[i] = ((predictions[component.Input1] * component.Rate) + (predictions[component.Input2] * (256 - component.Rate))) >> 8;
                    break;

                case ZpaqComponentType.Mix2:
                    {
                        var weights = component.Weights2;
                        component.Context = (contexts[i] + (uint)(_partialByte & component.Mask)) & (uint)(weights.Length - 1);
                        int weight = weights[component.Context];
                        predictions[i] = ((weight * predictions[component.Input1]) + ((65536 - weight) * predictions[component.Input2])) >> 16;
                        break;
                    }

                case ZpaqComponentType.Mix:
                    {
                        var row = (contexts[i] + (uint)(_partialByte & component.Mask)) & (uint)((1 << component.RowBits) - 1);
                        component.Context = row * (uint)component.Input2;
                        var weights = component.Weights.AsSpan((int)component.Context, component.Input2);
                        predictions[i] = ClampPrediction(Mix(weights, predictions.AsSpan(component.Input1, component.Input2)) >> 8);
                        break;
                    }

                case ZpaqComponentType.Isse:
                    {
                        if (IsNibbleStart())
                        {
                            component.Row = FindRow(component.Table, component.RowBits, contexts[i] + (16 * (uint)_partialByte));
                        }

                        component.Context = component.Table[component.Row + (uint)(_partialNibbles & 15)];
                        var weights = component.Weights;
                        var index = component.Context * 2;
                        predictions[i] = ClampPrediction(((weights[index] * predictions[component.Input1]) + (weights[index + 1] * 64)) >> 16);
                        break;
                    }

                case ZpaqComponentType.Sse:
                    {
                        var items = component.Predictions;
                        var level = Math.Clamp(predictions[component.Input1] + 992, 0, 1983);
                        var weight = (uint)level & 63;
                        var index = (((contexts[i] + (uint)_partialByte) * 32) & (uint)(items.Length - 1)) + ((uint)level >> 6);
                        predictions[i] = Stretch((((items[index] >> 10) * (64 - weight)) + ((items[index + 1] >> 10) * weight)) >> 13);
                        component.Context = index + (weight >> 5);
                        break;
                    }
            }
        }

        return Squash(predictions[^1]);
    }

    /// <summary>Updates the model with the value of the bit that was predicted.</summary>
    public void Update(int bit)
    {
        var predictions = _predictions;
        var contexts = _contexts;
        var components = _components;
        for (var i = 0; i < components.Length; i++)
        {
            var component = components[i];
            switch (component.Type)
            {
                case ZpaqComponentType.Cm:
                case ZpaqComponentType.Sse:
                    {
                        ref var item = ref component.Predictions[component.Context];
                        var count = item & 1023;
                        var error = (bit * 32767) - (int)(item >> 17);
                        item += (uint)((error * ZpaqTables.UpdateRates[count]) & -1024) + (count < component.Limit ? 1u : 0);
                        break;
                    }

                case ZpaqComponentType.Icm:
                    {
                        component.Table[component.Row + (uint)(_partialNibbles & 15)] = ZpaqTables.States[(component.Context * 4) + (uint)bit];
                        ref var item = ref component.Predictions[component.Context];
                        item += (uint)(((bit * 32767) - (int)(item >> 8)) >> 2);
                        break;
                    }

                case ZpaqComponentType.Match:
                    UpdateMatch(component, contexts[i], bit);
                    break;

                case ZpaqComponentType.Mix2:
                    {
                        var error = (((bit * 32767) - Squash(predictions[i])) * component.Rate) >> 5;
                        ref var weight = ref component.Weights2[component.Context];
                        weight = (ushort)Math.Clamp(weight + (((error * (predictions[component.Input1] - predictions[component.Input2])) + (1 << 12)) >> 13), 0, 65535);
                        break;
                    }

                case ZpaqComponentType.Mix:
                    {
                        var error = (((bit * 32767) - Squash(predictions[i])) * component.Rate) >> 4;
                        var weights = component.Weights.AsSpan((int)component.Context, component.Input2);
                        UpdateWeights(weights, predictions.AsSpan(component.Input1, component.Input2), error);
                        break;
                    }

                case ZpaqComponentType.Isse:
                    {
                        var error = (bit * 32767) - Squash(predictions[i]);
                        var weights = component.Weights;
                        var index = component.Context * 2;
                        weights[index] = ClampWeight(weights[index] + (((error * predictions[component.Input1]) + (1 << 12)) >> 13));
                        weights[index + 1] = ClampWeight(weights[index + 1] + ((error + 16) >> 5));
                        component.Table[component.Row + (uint)(_partialNibbles & 15)] = ZpaqTables.States[(component.Context * 4) + (uint)bit];
                        break;
                    }
            }
        }

        _partialByte = (_partialByte * 2) + bit;
        if (_partialByte >= 256)
        {
            var written = 0;
            _machine.Run((uint)(_partialByte - 256), [], ref written);
            _machine.CopyContexts(contexts);
            _partialByte = 1;
            _partialNibbles = 1;
        }
        else if (_partialByte is >= 16 and < 32)
        {
            _partialNibbles = ((_partialNibbles & 15) << 5) | (bit << 4) | 1;
        }
        else
        {
            _partialNibbles = (_partialNibbles & 0x1F0) | ((((_partialNibbles & 15) * 2) + bit) & 15);
        }
    }

    private bool IsNibbleStart() => _partialByte is 1 or (>= 16 and < 32);

    private static void UpdateMatch(ZpaqComponent component, uint context, int bit)
    {
        var table = component.Table;
        var mask = (uint)table.Length - 1;
        if (component.Row != (uint)bit)
        {
            component.MatchLength = 0;
        }

        ref var item = ref table[component.Limit & mask];
        item = (byte)((item * 2) + bit);
        component.Context++;
        if (component.Context is not 8)
            return;

        component.Context = 0;
        component.Limit = (component.Limit + 1) & mask;
        ref var position = ref component.Predictions[context & (uint)(component.Predictions.Length - 1)];
        if (component.MatchLength is 0)
        {
            component.MatchOffset = component.Limit - position;
            if ((component.MatchOffset & mask) is not 0)
            {
                while (component.MatchLength < 255
                    && table[(component.Limit - component.MatchLength - 1) & mask] == table[(component.Limit - component.MatchLength - component.MatchOffset - 1) & mask])
                {
                    component.MatchLength++;
                }
            }
        }
        else if (component.MatchLength < 255)
        {
            component.MatchLength++;
        }

        position = component.Limit;
    }

    private static int Mix(ReadOnlySpan<int> weights, ReadOnlySpan<int> predictions)
    {
        // The sums wrap around, so the order of the additions does not change the result
        var result = 0;
        var i = 0;
        if (Vector128.IsHardwareAccelerated && weights.Length >= Vector128<int>.Count)
        {
            var sum = Vector128<int>.Zero;
            for (; i <= weights.Length - Vector128<int>.Count; i += Vector128<int>.Count)
            {
                sum += (Vector128.Create(weights[i..]) >> 8) * Vector128.Create(predictions[i..]);
            }

            result = Vector128.Sum(sum);
        }

        for (; i < weights.Length; i++)
        {
            result += (weights[i] >> 8) * predictions[i];
        }

        return result;
    }

    private static void UpdateWeights(Span<int> weights, ReadOnlySpan<int> predictions, int error)
    {
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= weights.Length - Vector128<int>.Count; i += Vector128<int>.Count)
            {
                var values = Vector128.Create(weights[i..]) + (((Vector128.Create(predictions[i..]) * error) + Vector128.Create(1 << 12)) >> 13);
                Vector128.Clamp(values, Vector128.Create(-(1 << 19)), Vector128.Create((1 << 19) - 1)).CopyTo(weights[i..]);
            }
        }

        for (; i < weights.Length; i++)
        {
            weights[i] = ClampWeight(weights[i] + (((error * predictions[i]) + (1 << 12)) >> 13));
        }
    }

    /// <summary>
    /// Gets the index of the row of a context in a table of bit histories. The first byte of a row checks the context. When none
    /// of the 3 rows that can have the context has it, the one whose first history is the shortest is replaced.
    /// </summary>
    private static uint FindRow(byte[] table, int rowBits, uint context)
    {
        // The shift is not masked, as the number of rows can be up to 2^32
        var check = (byte)((ulong)context >> rowBits);
        var row0 = (context * RowLength) & (uint)(table.Length - RowLength);
        if (table[row0] == check)
            return row0;

        var row1 = row0 ^ RowLength;
        if (table[row1] == check)
            return row1;

        var row2 = row0 ^ (RowLength * 2);
        if (table[row2] == check)
            return row2;

        var priority0 = table[row0 + 1];
        var priority1 = table[row1 + 1];
        var priority2 = table[row2 + 1];
        var row = priority0 <= priority1 && priority0 <= priority2 ? row0
            : priority1 < priority2 ? row1
            : row2;
        table.AsSpan((int)row, RowLength).Clear();
        table[row] = check;
        return row;
    }

    private static int Squash(int prediction) => ZpaqTables.Squash[prediction + 2048];

    private static int Stretch(uint probability) => ZpaqTables.Stretch[probability];

    private static int ClampPrediction(int value) => Math.Clamp(value, -2048, 2047);

    private static int ClampWeight(int value) => Math.Clamp(value, -(1 << 19), (1 << 19) - 1);
}
