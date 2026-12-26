using System.Numerics;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Charts;

/// <summary>
/// The force-directed layout of d3-force (ISC license), run for a fixed number of ticks so it is deterministic: the nodes
/// start on d3's phyllotaxis spiral, and the jiggle that separates coincident nodes comes from d3's seeded LCG. The forces
/// are, in this order, the link force (springs of a given length), the many-body force (a repulsion between every pair of
/// nodes, summed exactly for the small networks, and with the Barnes–Hut approximation for the others) and the
/// centering force.
/// </summary>
internal sealed class ForceLayout
{
    // Under this number of nodes, the exact sum is as fast as the quadtree
    internal const int MaxExactCount = 256;

    private const double InitialRadius = 10;
    private static readonly double InitialAngle = Math.PI * (3 - Math.Sqrt(5));

    private readonly int _count;
    private readonly IReadOnlyList<(int Source, int Target)> _links;
    private readonly double[] _linkStrengths;
    private readonly double[] _linkBiases;
    private readonly Func<double> _random = CirclePacking.CreateRandom();
    private readonly ForceQuadtree? _quadtree;

    public ForceLayout(int count, IReadOnlyList<(int Source, int Target)> links)
    {
        _count = count;
        _links = links;
        X = new double[count];
        Y = new double[count];
        VX = new double[count];
        VY = new double[count];
        _quadtree = count > MaxExactCount ? new ForceQuadtree(count) : null;
        for (var i = 0; i < count; i++)
        {
            var radius = InitialRadius * Math.Sqrt(0.5 + i);
            var angle = i * InitialAngle;
            X[i] = radius * Math.Cos(angle);
            Y[i] = radius * Math.Sin(angle);
        }

        // d3: the strength of a link is 1 / the degree of its less connected end; the bias moves the less connected end more
        var degrees = new int[count];
        foreach (var (source, target) in links)
        {
            degrees[source]++;
            degrees[target]++;
        }

        _linkStrengths = new double[links.Count];
        _linkBiases = new double[links.Count];
        for (var i = 0; i < links.Count; i++)
        {
            var (source, target) = links[i];
            _linkStrengths[i] = 1.0 / Math.Min(degrees[source], degrees[target]);
            _linkBiases[i] = degrees[source] / (double)(degrees[source] + degrees[target]);
        }
    }

    public double[] X { get; }

    public double[] Y { get; }

    public double[] VX { get; }

    public double[] VY { get; }

    public double Alpha { get; private set; } = 1;

    /// <summary>Gets or sets the length of the links. The default is 30, as d3.</summary>
    public double LinkDistance { get; set; } = 30;

    /// <summary>Gets or sets the strength of the many-body force: negative values repel. The default is -30, as d3.</summary>
    public double ManyBodyStrength { get; set; } = -30;

    /// <summary>The number of ticks d3 runs until alpha goes under 0.001: 300.</summary>
    public static int DefaultTicks => (int)Math.Ceiling(Math.Log(AlphaMin) / Math.Log(1 - AlphaDecay));

    private static double AlphaMin => 0.001;

    private static double AlphaDecay => 1 - Math.Pow(AlphaMin, 1.0 / 300);

    private const double VelocityDecay = 0.6;

    public void Run(int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            Tick();
        }
    }

    public void Tick()
    {
        Alpha += (0 - Alpha) * AlphaDecay;
        ApplyLinks();
        ApplyManyBody();
        for (var i = 0; i < _count; i++)
        {
            VX[i] *= VelocityDecay;
            X[i] += VX[i];
            VY[i] *= VelocityDecay;
            Y[i] += VY[i];
        }

        ApplyCenter();
    }

    private double Jiggle() => (_random() - 0.5) * 1e-6;

    private void ApplyLinks()
    {
        for (var i = 0; i < _links.Count; i++)
        {
            var (source, target) = _links[i];
            var x = X[target] + VX[target] - X[source] - VX[source];
            if (x is 0)
            {
                x = Jiggle();
            }

            var y = Y[target] + VY[target] - Y[source] - VY[source];
            if (y is 0)
            {
                y = Jiggle();
            }

            var length = Math.Sqrt((x * x) + (y * y));
            length = (length - LinkDistance) / length * Alpha * _linkStrengths[i];
            x *= length;
            y *= length;
            var bias = _linkBiases[i];
            VX[target] -= x * bias;
            VY[target] -= y * bias;
            VX[source] += x * (1 - bias);
            VY[source] += y * (1 - bias);
        }
    }

    private void ApplyManyBody()
    {
        var strength = ManyBodyStrength * Alpha;
        if (_quadtree is null)
        {
            ApplyManyBodyExactly(strength);
        }
        else if (_quadtree.Build(X, Y, strength))
        {
            ApplyManyBodyWithQuadtree(_quadtree, strength);
        }
    }

    private void ApplyManyBodyExactly(double strength)
    {
        for (var i = 0; i < _count; i++)
        {
            var (xi, yi) = (X[i], Y[i]);
            var (vx, vy) = (VX[i], VY[i]);
            var j = i + 1;
            if (Vector.IsHardwareAccelerated)
            {
                for (; j <= _count - Vector<double>.Count; j += Vector<double>.Count)
                {
                    var x = new Vector<double>(X, j) - new Vector<double>(xi);
                    var y = new Vector<double>(Y, j) - new Vector<double>(yi);
                    if (Vector.EqualsAny(x, Vector<double>.Zero) || Vector.EqualsAny(y, Vector<double>.Zero))
                    {
                        // The jiggle of the nodes comes from a generator, in the order of the nodes
                        for (var k = j; k < j + Vector<double>.Count; k++)
                        {
                            (vx, vy) = ApplyForce(k, xi, yi, vx, vy, strength);
                        }

                        continue;
                    }

                    var w = GetWeight((x * x) + (y * y), new Vector<double>(strength));
                    x *= w;
                    y *= w;

                    // The forces are added one after the other, so every machine computes the same values
                    for (var k = 0; k < Vector<double>.Count; k++)
                    {
                        vx += x[k];
                        vy += y[k];
                    }

                    (new Vector<double>(VX, j) - x).CopyTo(VX, j);
                    (new Vector<double>(VY, j) - y).CopyTo(VY, j);
                }
            }

            for (; j < _count; j++)
            {
                (vx, vy) = ApplyForce(j, xi, yi, vx, vy, strength);
            }

            VX[i] = vx;
            VY[i] = vy;
        }
    }

    // The force between two nodes moves them in opposite directions
    private (double VX, double VY) ApplyForce(int node, double otherX, double otherY, double otherVX, double otherVY, double strength)
    {
        var (x, y) = GetForce(X[node] - otherX, Y[node] - otherY, strength);
        VX[node] -= x;
        VY[node] -= y;
        return (otherVX + x, otherVY + y);
    }

    private void ApplyManyBodyWithQuadtree(ForceQuadtree quadtree, double strength)
    {
        for (var i = 0; i < _count; i++)
        {
            var force = GetForce(quadtree, i, strength);
            VX[i] += force[0];
            VY[i] += force[1];
        }
    }

    // The sum of the forces of the cells and of the nodes on a node, in the order of the tree: x and y are the elements of
    // the vectors
    private Vector128<double> GetForce(ForceQuadtree quadtree, int node, double strength)
    {
        var position = Vector128.Create(X[node], Y[node]);
        var force = Vector128<double>.Zero;
        var cells = quadtree.OrderedCells;
        var index = 0;
        while ((uint)index < (uint)cells.Length)
        {
            ref readonly var cell = ref cells[index];
            var offset = cell.Center - position;
            var squares = offset * offset;
            var length = squares[0] + squares[1];
            if (cell.SquaredReach < length)
            {
                if (length >= 1 && offset[0] != 0 && offset[1] != 0)
                {
                    force += offset * (cell.Strength / length);
                    index = cell.Next;
                    continue;
                }

                // The leaf of the node itself does not push it
                if (cell.IsSharedLeaf || cell.FirstNode != node)
                {
                    force += GetForce(offset, cell.Strength);
                    index = cell.Next;
                    continue;
                }
            }

            // The only node of a leaf is at its center: the force is the one of the cell, which is always far enough
            if (cell.IsSharedLeaf)
            {
                for (var other = cell.FirstNode; other >= 0; other = quadtree.NextNodes[other])
                {
                    if (other != node)
                    {
                        force += GetForce(Vector128.Create(X[other], Y[other]) - position, strength);
                    }
                }
            }

            index++;
        }

        return force;
    }

    private Vector128<double> GetForce(Vector128<double> offset, double strength)
    {
        var (x, y) = GetForce(offset[0], offset[1], strength);
        return Vector128.Create(x, y);
    }

    private (double X, double Y) GetForce(double x, double y, double strength)
    {
        var l = (x * x) + (y * y);
        if (x is 0)
        {
            x = Jiggle();
            l += x * x;
        }

        if (y is 0)
        {
            y = Jiggle();
            l += y * y;
        }

        // The smallest distance is 1: closer nodes do not push harder than nodes at a distance of 1
        if (l < 1)
        {
            l = Math.Sqrt(l);
        }

        var w = strength / l;
        return (x * w, y * w);
    }

    // The factor of the offsets, from their squared lengths, as GetForce
    private static Vector<double> GetWeight(Vector<double> length, Vector<double> strength)
    {
        var isClose = Vector.LessThan(length, Vector<double>.One);
        if (Vector.EqualsAny(isClose, Vector<long>.AllBitsSet))
        {
            length = Vector.ConditionalSelect(isClose, Vector.SquareRoot(length), length);
        }

        return strength / length;
    }

    private void ApplyCenter()
    {
        if (_count is 0)
            return;

        var sx = 0.0;
        var sy = 0.0;
        for (var i = 0; i < _count; i++)
        {
            sx += X[i];
            sy += Y[i];
        }

        sx /= _count;
        sy /= _count;
        for (var i = 0; i < _count; i++)
        {
            X[i] -= sx;
            Y[i] -= sy;
        }
    }
}
