using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.VectorGraphics;

namespace Meziantou.Framework.Mermaid.Benchmarks;

/// <summary>The SVG of the diagrams whose layout and drawing take the most time.</summary>
[MemoryDiagnoser]
public class MermaidRenderBenchmarks
{
    private ISceneSource? _diagram;

    [Params("flowchart", "subgraphs", "sequence", "class", "state", "gantt", "gitGraph", "c4")]
    public string Kind { get; set; } = "flowchart";

    [Params(50, 200)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup() => _diagram = MermaidDocument.Parse(CreateText(Kind, Count)).Content;

    [Benchmark]
    public string ToSvg() => SvgSceneRenderer.Render(_diagram!.CreateScene());

    private static string CreateText(string kind, int count)
    {
        var sb = new StringBuilder();
        sb.Append(kind switch
        {
            "flowchart" or "subgraphs" => "flowchart TD\n",
            "sequence" => "sequenceDiagram\n",
            "class" => "classDiagram\n",
            "state" => "stateDiagram-v2\n",
            "gantt" => "gantt\n    dateFormat YYYY-MM-DD\n    excludes weekends, 2024-03-05\n    section Work\n",
            "gitGraph" => "gitGraph\n    commit id: \"start\"\n    branch develop\n",
            _ => "C4Context\n",
        });
        for (var i = 0; i < count; i++)
        {
            // Each item is linked to an earlier one, and one item out of two to a second one
            var parent = i / 2;
            var other = i * 3 / 4;
            switch (kind)
            {
                case "flowchart":
                    sb.Append(CultureInfo.InvariantCulture, $"    n{i}[\"Step number {i}\"]\n");
                    AppendLinks("n", "-->", string.Empty);
                    break;
                case "subgraphs":
                    sb.Append(CultureInfo.InvariantCulture, $"    subgraph g{i / 5}\n        n{i}[\"Step number {i}\"]\n    end\n");
                    AppendLinks("n", "-->", string.Empty);
                    break;
                case "sequence":
                    sb.Append(CultureInfo.InvariantCulture, $"    Service{i % 8}->>Service{((i * 3) + 1) % 8}: Request number {i}\n");
                    break;
                case "class":
                    sb.Append(CultureInfo.InvariantCulture, $"    class Type{i} {{\n        +int Id\n        +GetName(int index) string\n    }}\n");
                    AppendLinks("Type", "<|--", string.Empty);
                    break;
                case "state":
                    sb.Append(CultureInfo.InvariantCulture, $"    s{i} : State number {i}\n");
                    AppendLinks("s", "-->", " : next");
                    break;
                case "gantt":
                    sb.Append(CultureInfo.InvariantCulture, $"    Task number {i} : t{i}, 2024-{(i % 12) + 1:00}-{(i % 28) + 1:00}, {(i % 9) + 2}d\n");
                    break;
                case "gitGraph":
                    sb.Append(CultureInfo.InvariantCulture, $"    commit id: \"c{i}\"\n");
                    if (i % 5 is 4)
                    {
                        sb.Append(CultureInfo.InvariantCulture, $"    checkout main\n    commit id: \"m{i}\"\n    merge develop\n    checkout develop\n");
                    }

                    break;
                default:
                    sb.Append(CultureInfo.InvariantCulture, $"    System(s{i}, \"System {i}\", \"What the system number {i} does\")\n");
                    if (i > 0)
                    {
                        sb.Append(CultureInfo.InvariantCulture, $"    Rel(s{parent}, s{i}, \"Uses\")\n");
                    }

                    break;
            }

            void AppendLinks(string prefix, string link, string suffix)
            {
                if (i > 0)
                {
                    sb.Append(CultureInfo.InvariantCulture, $"    {prefix}{parent} {link} {prefix}{i}{suffix}\n");
                    if (i % 2 is 0 && other != parent)
                    {
                        sb.Append(CultureInfo.InvariantCulture, $"    {prefix}{other} {link} {prefix}{i}{suffix}\n");
                    }
                }
            }
        }

        return sb.ToString();
    }
}
