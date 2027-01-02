namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>The types of the components of a context model, with their values in the header of a block.</summary>
internal enum ZpaqComponentType : byte
{
    None = 0,

    /// <summary>A fixed prediction.</summary>
    Const = 1,

    /// <summary>A direct context model.</summary>
    Cm = 2,

    /// <summary>An indirect context model: a context selects a bit history, which selects a prediction.</summary>
    Icm = 3,

    /// <summary>A match model.</summary>
    Match = 4,

    /// <summary>A fixed average of two predictions.</summary>
    Avg = 5,

    /// <summary>A mixer of two predictions.</summary>
    Mix2 = 6,

    /// <summary>A mixer of consecutive predictions.</summary>
    Mix = 7,

    /// <summary>An indirect secondary symbol estimator.</summary>
    Isse = 8,

    /// <summary>A secondary symbol estimator.</summary>
    Sse = 9,
}
