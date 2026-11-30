namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The costs (<see cref="Av1Cost"/>) of the levels of the transform blocks of a superblock being searched, from the
/// distributions of <c>coeff_base_eob</c>, <c>coeff_base</c> and <c>coeff_br</c>: the search reads them instead of the
/// distributions, which do not change before the superblock is written. The costs of a transform size and a plane type are
/// computed when the first of its blocks is costed.
/// </summary>
internal sealed class Av1CoefficientCosts
{
    /// <summary>The number of costs of a context of <c>coeff_base_eob</c> and of <c>coeff_base</c>: a level clamped to 3 (and a level of 0, which the first one does not code).</summary>
    public const int BaseStride = 4;

    /// <summary>The number of costs of a context of <c>coeff_br</c>: a level clamped to 15, every symbol of the level included (the levels below 3 code none).</summary>
    public const int RangeStride = 16;

    private const int EobLength = Av1Constants.SigCoefContextsEob * BaseStride;
    private const int BaseLength = Av1Constants.SigCoefContexts * BaseStride;
    private const int RangeLength = Av1Constants.LevelContexts * RangeStride;
    private const int SetLength = EobLength + BaseLength + RangeLength;

    private readonly ushort[] _costs = new ushort[Av1Constants.TxSizes * Av1Constants.PlaneTypes * SetLength];
    private int _computed;

    /// <summary>Forgets the costs: the distributions changed.</summary>
    public void Invalidate() => _computed = 0;

    /// <summary>Gets the costs of the blocks of a transform size context and a plane type, in the order <see cref="Fill"/> writes them.</summary>
    /// <param name="cdf">The distributions of the tile (<see cref="Av1CdfLayout"/>).</param>
    /// <param name="txSzCtx">The transform size context.</param>
    /// <param name="ptype">The plane type.</param>
    public ReadOnlySpan<ushort> Get(ReadOnlySpan<ushort> cdf, int txSzCtx, int ptype)
    {
        var index = (txSzCtx * Av1Constants.PlaneTypes) + ptype;
        var costs = _costs.AsSpan(index * SetLength, SetLength);
        if ((_computed & (1 << index)) is 0)
        {
            var rangeIndex = (Math.Min(txSzCtx, Av1Constants.Tx32x32) * Av1Constants.PlaneTypes) + ptype;
            Fill(
                cdf.Slice(Av1CdfLayout.CoeffBaseEob + (index * Av1Constants.SigCoefContextsEob * Av1CdfLayout.CoeffBaseEobSize), Av1Constants.SigCoefContextsEob * Av1CdfLayout.CoeffBaseEobSize),
                cdf.Slice(Av1CdfLayout.CoeffBase + (index * Av1Constants.SigCoefContexts * Av1CdfLayout.CoeffBaseSize), Av1Constants.SigCoefContexts * Av1CdfLayout.CoeffBaseSize),
                cdf.Slice(Av1CdfLayout.CoeffBr + (rangeIndex * Av1Constants.LevelContexts * Av1CdfLayout.CoeffBrSize), Av1Constants.LevelContexts * Av1CdfLayout.CoeffBrSize),
                costs);
            _computed |= 1 << index;
        }

        return costs;
    }

    /// <summary>Gets the costs of <c>coeff_base_eob</c>, by context then by level.</summary>
    public static ReadOnlySpan<ushort> GetEobCosts(ReadOnlySpan<ushort> costs) => costs[..EobLength];

    /// <summary>Gets the costs of <c>coeff_base</c>, by context then by level.</summary>
    public static ReadOnlySpan<ushort> GetBaseCosts(ReadOnlySpan<ushort> costs) => costs.Slice(EobLength, BaseLength);

    /// <summary>Gets the costs of the <c>coeff_br</c> symbols of a level, by context then by level.</summary>
    public static ReadOnlySpan<ushort> GetRangeCosts(ReadOnlySpan<ushort> costs) => costs.Slice(EobLength + BaseLength, RangeLength);

    /// <summary>Computes the costs of the distributions of every context of a transform size and a plane type.</summary>
    public static void Fill(ReadOnlySpan<ushort> baseEobCdf, ReadOnlySpan<ushort> baseCdf, ReadOnlySpan<ushort> brCdf, Span<ushort> costs)
    {
        for (var ctx = 0; ctx < Av1Constants.SigCoefContextsEob; ctx++)
        {
            var cdf = baseEobCdf.Slice(ctx * Av1CdfLayout.CoeffBaseEobSize, Av1CdfLayout.CoeffBaseEobSize);
            for (var level = 1; level < BaseStride; level++)
            {
                costs[(ctx * BaseStride) + level] = (ushort)Av1Cost.GetSymbolCost(cdf, level - 1);
            }
        }

        var baseCosts = costs.Slice(EobLength, BaseLength);
        for (var ctx = 0; ctx < Av1Constants.SigCoefContexts; ctx++)
        {
            var cdf = baseCdf.Slice(ctx * Av1CdfLayout.CoeffBaseSize, Av1CdfLayout.CoeffBaseSize);
            for (var level = 0; level < BaseStride; level++)
            {
                baseCosts[(ctx * BaseStride) + level] = (ushort)Av1Cost.GetSymbolCost(cdf, level);
            }
        }

        // A level above 2 is followed by up to four symbols of 0 to 3: the last one is the first that is not 3
        var rangeCosts = costs.Slice(EobLength + BaseLength, RangeLength);
        for (var ctx = 0; ctx < Av1Constants.LevelContexts; ctx++)
        {
            var cdf = brCdf.Slice(ctx * Av1CdfLayout.CoeffBrSize, Av1CdfLayout.CoeffBrSize);
            var whole = Av1Cost.GetSymbolCost(cdf, Av1Constants.BrCdfSize - 1);
            for (var level = Av1Constants.NumBaseLevels + 1; level < RangeStride; level++)
            {
                var (count, last) = Math.DivRem(level - (Av1Constants.NumBaseLevels + 1), Av1Constants.BrCdfSize - 1);
                var cost = count * whole;
                if (count < Av1Constants.CoeffBaseRange / (Av1Constants.BrCdfSize - 1))
                    cost += Av1Cost.GetSymbolCost(cdf, last);

                rangeCosts[(ctx * RangeStride) + level] = (ushort)cost;
            }
        }
    }

    /// <summary>The number of costs that <see cref="Fill"/> writes.</summary>
    internal static int Length => SetLength;
}
