using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The state of the parsing of a <c>multiProcessElementsType</c> tag: the role and the tag for messages, and the depth of nested calculator elements.</summary>
internal sealed class IccMpeParseContext
{
    /// <summary>The largest nesting of calculator elements: a sub-element is smaller than its calculator, so cycles are impossible, but deep nesting would exhaust the call stack.</summary>
    public const int MaxDepth = 16;

    /// <summary>
    /// The largest cost of one evaluation of a tag (see <see cref="IccMpeElement.Cost"/>): each color of an image is
    /// evaluated, so the work of a conversion is this cost times the number of distinct colors
    /// (<see cref="IccPipeline.EnsureWithinBudget"/> bounds the product). Real profiles need a few hundred units, or a few
    /// thousand for a lookup table of many inputs.
    /// </summary>
    public const long MaxCost = 1 << 16;

    /// <summary>The largest cost of the sampling of the calculator curves of a tag, when the profile is read.</summary>
    public const long MaxSamplingCost = MaxCost * 512;

    /// <summary>The cost of a power, a root, a logarithm, an exponential or an inverse trigonometric function.</summary>
    public const int TranscendentalCost = 8;

    /// <summary>The cost of a trigonometric function: the reduction of a large angle takes longer than its sine.</summary>
    public const int TrigonometricCost = 16;

    /// <summary>The largest number of channels between two elements and of scratch values of a tag.</summary>
    public const int MaxChannels = 65_535;

    public IccMpeParseContext(string role, uint tagSignature)
    {
        Role = role;
        TagSignature = tagSignature;
    }

    public string Role { get; }

    public uint TagSignature { get; }

    public int Depth { get; set; }

    /// <summary>
    /// Gets or sets the largest number of values the elements of the tag may store: the processing elements may refer to
    /// the same or overlapping data many times, and each reference would otherwise allocate it again.
    /// </summary>
    public long AllocationLimit { get; set; } = long.MaxValue;

    /// <summary>Gets or sets the cost spent sampling the calculator curves of the tag when it is read.</summary>
    public long SamplingCost { get; set; }

    /// <summary>Gets the number of values the elements of the tag store.</summary>
    public long Allocated { get; private set; }

    /// <summary>Accounts for the values an element stores, before it allocates them.</summary>
    /// <exception cref="UnsupportedImageFeatureException">The elements of the tag store too many values.</exception>
    public void Allocate(long count)
    {
        Allocated += count;
        if (Allocated > AllocationLimit)
            throw Unsupported(string.Create(CultureInfo.InvariantCulture, $"the processing elements store more than {AllocationLimit} values, more than their data contain."), "ICC processing elements too large to evaluate");
    }

    public InvalidImageContentException Invalid(string message)
        => new($"The {Role} ICC profile is invalid: in the {IccReader.FormatSignature(TagSignature)} tag, {message}", ImageFormat.Unknown);

    public UnsupportedImageFeatureException Unsupported(string message, string feature)
        => new($"The {Role} ICC profile is not supported: in the {IccReader.FormatSignature(TagSignature)} tag, {message}", ImageFormat.Unknown, feature);
}
