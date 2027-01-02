namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Runs the program of the transform that the archive contains.</summary>
internal sealed class ZpaqInterpretedTransform(ReadOnlySpan<byte> program, int hashBits, int memoryBits) : ZpaqTransform
{
    private readonly ZpaqVirtualMachine _machine = new(program, hashBits, memoryBits, hasOutput: true);

    public override bool IsSuspended => _machine.IsSuspended;

    public override int Process(ReadOnlySpan<byte> input, Span<byte> output, ref int written)
    {
        var position = 0;
        do
        {
            _machine.Run(input[position++], output, ref written);
        }
        while (position < input.Length && !_machine.IsSuspended);

        return position;
    }

    // The end of a segment is the input 2^32 - 1
    public override void Complete(Span<byte> output, ref int written) => _machine.Run(uint.MaxValue, output, ref written);

    public override void Resume(Span<byte> output, ref int written) => _machine.Resume(output, ref written);
}
