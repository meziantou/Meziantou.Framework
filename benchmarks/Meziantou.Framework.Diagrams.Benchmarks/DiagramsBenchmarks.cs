using System.Globalization;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Diagrams;

namespace Meziantou.Framework.Benchmarks;

[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded benchmark inputs.")]
public class DiagramsBenchmarks
{
    private FlowchartDiagram _flowchart = new();

    [Params(50, 200, 1000)]
    public int NodeCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        // A connected directed acyclic graph: each node hangs from an earlier node, plus about half as many edges again
        // between random pairs, some of them labeled, as in a large generated flowchart
        var random = new Random(42);
        var flowchart = new FlowchartDiagram();
        var nodes = new FlowchartNode[NodeCount];
        for (var i = 0; i < NodeCount; i++)
        {
            nodes[i] = flowchart.AddNode("n" + i.ToString(CultureInfo.InvariantCulture), "Node " + i.ToString(CultureInfo.InvariantCulture));
            if (i > 0)
            {
                flowchart.AddEdge(nodes[random.Next(Math.Max(0, i - 20), i)], nodes[i]);
            }
        }

        for (var i = 0; i < NodeCount / 2; i++)
        {
            var source = random.Next(NodeCount - 1);
            var target = random.Next(source + 1, Math.Min(NodeCount, source + 30));
            flowchart.AddEdge(nodes[source], nodes[target], random.Next(4) == 0 ? "label" : null);
        }

        _flowchart = flowchart;
    }

    [Benchmark]
    public object Flowchart_CreateScene() => _flowchart.CreateScene();
}
