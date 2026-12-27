namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// The limit of the work of the search of the rings that contain the other rings of a polygon. The search reads a few
/// nodes for each ring of the usual files, but rings whose boxes contain many rings that they do not contain need a test
/// of each pair.
/// </summary>
internal sealed class ShapefileRingBudget(long limit)
{
    private const long MinimumLimit = 10_000_000;
    private const long NodesPerPosition = 1_000;

    /// <summary>Gets the number of nodes that the search can read.</summary>
    public long Limit { get; } = limit;

    /// <summary>Gets the number of nodes that the search read: nodes of the trees, and blocks of edges.</summary>
    public long Count { get; private set; }

    /// <summary>Creates the budget of a polygon, in proportion to its number of positions.</summary>
    public static ShapefileRingBudget Create(long positionCount) => new(MinimumLimit + (NodesPerPosition * positionCount));

    /// <summary>Counts the read of a node.</summary>
    public void Charge()
    {
        if (++Count > Limit)
            throw new FormatException("The rings of a polygon of the shapefile overlap too much to be grouped into polygons and holes.");
    }
}
