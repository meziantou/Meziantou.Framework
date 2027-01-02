namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The header of a block: the sizes of the memories of its two programs, its context model, and the program that computes the contexts.</summary>
internal sealed class ZpaqBlockHeader
{
    // hh hm ph pm n, the end of the components, and the end of the program
    private const int MinLength = 7;

    private readonly byte[] _data;
    private readonly int _componentsEnd;

    private ZpaqBlockHeader(byte[] data, int componentsEnd, double memoryUsage)
    {
        _data = data;
        _componentsEnd = componentsEnd;
        MemoryUsage = memoryUsage;
    }

    /// <summary>Gets the base-2 logarithm of the number of integers of the memory H of the context program.</summary>
    public int ContextHashBits => _data[0];

    /// <summary>Gets the base-2 logarithm of the number of bytes of the memory M of the context program.</summary>
    public int ContextMemoryBits => _data[1];

    /// <summary>Gets the base-2 logarithm of the number of integers of the memory H of the post-processor.</summary>
    public int PostHashBits => _data[2];

    /// <summary>Gets the base-2 logarithm of the number of bytes of the memory M of the post-processor.</summary>
    public int PostMemoryBits => _data[3];

    /// <summary>Gets the number of components of the model: the data are not modeled when it is 0.</summary>
    public int ComponentCount => _data[4];

    /// <summary>Gets the definitions of the components, each one being a type followed by its parameters.</summary>
    public ReadOnlySpan<byte> Components => _data.AsSpan(5, _componentsEnd - 5);

    /// <summary>Gets the program that computes the contexts.</summary>
    public ReadOnlySpan<byte> ContextProgram => _data.AsSpan(_componentsEnd + 1);

    /// <summary>Gets the number of bytes that decoding the block allocates. It can be larger than what an integer represents.</summary>
    public double MemoryUsage { get; }

    /// <summary>Gets the length of the definition of a component, its type included, or 0 when the type is not valid.</summary>
    public static int GetComponentLength(ZpaqComponentType type) => type switch
    {
        ZpaqComponentType.Const => 2,
        ZpaqComponentType.Cm => 3,
        ZpaqComponentType.Icm => 2,
        ZpaqComponentType.Match => 3,
        ZpaqComponentType.Avg => 4,
        ZpaqComponentType.Mix2 => 6,
        ZpaqComponentType.Mix => 6,
        ZpaqComponentType.Isse => 3,
        ZpaqComponentType.Sse => 5,
        _ => 0,
    };

    /// <summary>Parses the header of a block, after its level and its length.</summary>
    /// <param name="data">The header, which the result keeps.</param>
    /// <param name="level">The level of the block: 1 or 2.</param>
    /// <exception cref="InvalidDataException">The header is not valid.</exception>
    public static ZpaqBlockHeader Parse(byte[] data, int level)
    {
        if (data.Length < MinLength)
            throw new InvalidDataException("The header of a ZPAQ block is too short.");

        var count = data[4];
        if (level is 1 && count is 0)
            throw new InvalidDataException("A ZPAQ block of level 1 has no context model.");

        var memory = (4 * Math.ScaleB(1, data[0])) + Math.ScaleB(1, data[1]) + (4 * Math.ScaleB(1, data[2])) + Math.ScaleB(1, data[3]);
        var position = 5;
        for (var i = 0; i < count; i++)
        {
            var length = position < data.Length ? GetComponentLength((ZpaqComponentType)data[position]) : 0;

            // The end of the components and the one of the program follow
            if (length is 0 || position + length + 2 > data.Length)
                throw new InvalidDataException("The context model of a ZPAQ block is not valid.");

            memory += ValidateComponent(data.AsSpan(position, length), i);
            position += length;
        }

        if (data[position] is not 0 || data[^1] is not 0)
            throw new InvalidDataException("The header of a ZPAQ block is not valid.");

        return new ZpaqBlockHeader(data, position, memory);
    }

    /// <summary>Throws an <see cref="InvalidDataException"/> when decoding the block needs more memory than the limit.</summary>
    public void EnsureMemoryUsage(long maxMemoryUsage)
    {
        if (MemoryUsage > maxMemoryUsage)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"A ZPAQ block needs {MemoryUsage:F0} bytes of memory, which is more than the limit ({maxMemoryUsage} bytes)."));
    }

    /// <summary>Checks the parameters of a component, and returns the number of bytes it allocates.</summary>
    private static double ValidateComponent(ReadOnlySpan<byte> component, int index)
    {
        var size = Math.ScaleB(1, component[1]);
        switch ((ZpaqComponentType)component[0])
        {
            case ZpaqComponentType.Cm:
                return 4 * size;

            case ZpaqComponentType.Icm:
                return (64 * size) + 1024;

            case ZpaqComponentType.Match:
                return (4 * size) + Math.ScaleB(1, component[2]);

            case ZpaqComponentType.Avg:
                ValidateInput(component[1], index);
                ValidateInput(component[2], index);
                return 0;

            case ZpaqComponentType.Mix2:
                ValidateInput(component[2], index);
                ValidateInput(component[3], index);
                return 2 * size;

            case ZpaqComponentType.Mix:
                ValidateInput(component[2], index);
                if (component[3] is 0 || component[3] > index - component[2])
                    throw new InvalidDataException("The number of inputs of a mixer of a ZPAQ block is not valid.");

                return 4 * size * component[3];

            case ZpaqComponentType.Isse:
                ValidateInput(component[2], index);
                return (64 * size) + 2048;

            case ZpaqComponentType.Sse:
                ValidateInput(component[2], index);
                if (component[3] > component[4] * 4)
                    throw new InvalidDataException("The limit of an estimator of a ZPAQ block is not valid.");

                return 128 * size;

            default:
                return 0;
        }
    }

    private static void ValidateInput(int input, int index)
    {
        if (input >= index)
            throw new InvalidDataException("A component of a ZPAQ block uses the prediction of a component that follows it.");
    }
}
