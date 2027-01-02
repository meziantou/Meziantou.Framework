namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Transforms the decoded data of a block into its content. The transform keeps its state between the segments.</summary>
internal abstract class ZpaqTransform
{
    /// <summary>Gets a value indicating whether the transform waits for space in the output: call <see cref="Resume"/>.</summary>
    public abstract bool IsSuspended { get; }

    /// <summary>Transforms data. The transform must not be suspended, and the output must have some space.</summary>
    /// <returns>The number of bytes of <paramref name="input"/> that are read: at least 1.</returns>
    /// <exception cref="InvalidDataException">The data are not valid.</exception>
    public abstract int Process(ReadOnlySpan<byte> input, Span<byte> output, ref int written);

    /// <summary>Ends a segment. The transform can be suspended after the call.</summary>
    /// <exception cref="InvalidDataException">The data are not valid.</exception>
    public abstract void Complete(Span<byte> output, ref int written);

    /// <summary>Continues a transform that is suspended.</summary>
    public abstract void Resume(Span<byte> output, ref int written);
}
