using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Mermaid.Benchmarks;

[MemoryDiagnoser]
public class MermaidParseBenchmarks
{
    private static readonly string[] SequenceArrows = ["->>", "-->>", "->", "-->", "-x", "--x", "-)", "--)", "<<->>", "<<-->>"];
    private static readonly string[] FlowchartShapes = ["[{0}]", "({0})", "([{0}])", "[[{0}]]", "[({0})]", "(({0}))", "{{{0}}}", "{{{{{0}}}}}", "[/{0}/]", "[\\{0}\\]", ">{0}]"];

    private string _sequenceDiagram = "";
    private string _flowchart = "";

    [GlobalSetup]
    public void Setup()
    {
        _sequenceDiagram = CreateSequenceDiagram();
        _flowchart = CreateFlowchart();
    }

    [Benchmark]
    public MermaidDocument Parse_SequenceDiagram() => MermaidDocument.Parse(_sequenceDiagram);

    [Benchmark]
    public MermaidDocument Parse_Flowchart() => MermaidDocument.Parse(_flowchart);

    // About 1000 statements: participants, messages with every kind of arrow, blocks, notes and activations
    private static string CreateSequenceDiagram()
    {
        var sb = new StringBuilder();
        sb.Append("sequenceDiagram\n");
        sb.Append("    autonumber\n");
        for (var i = 0; i < 20; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"    participant Service{i} as Service number {i}\n");
        }

        for (var i = 0; i < 100; i++)
        {
            var from = "Service" + (i % 20).ToString(CultureInfo.InvariantCulture);
            var to = "Service" + ((i * 7 + 3) % 20).ToString(CultureInfo.InvariantCulture);
            sb.Append(CultureInfo.InvariantCulture, $"    loop Every {i} seconds\n");
            sb.Append(CultureInfo.InvariantCulture, $"        {from}{SequenceArrows[i % SequenceArrows.Length]}+{to}: Request number {i}\n");
            sb.Append("        alt is successful\n");
            sb.Append(CultureInfo.InvariantCulture, $"            {to}-->>-{from}: Response with a longer text for message {i}\n");
            sb.Append("        else is failed\n");
            sb.Append(CultureInfo.InvariantCulture, $"            {to}--x{from}: Failure {i}\n");
            sb.Append("        end\n");
            sb.Append(CultureInfo.InvariantCulture, $"        Note over {from},{to}: A note about the exchange {i}\n");
            sb.Append("    end\n");
            sb.Append(CultureInfo.InvariantCulture, $"    {from}->>{from}: Self call {i}\n");
        }

        return sb.ToString();
    }

    // 400 vertices of every shape, linked by 450 edges, some of them labeled
    private static string CreateFlowchart()
    {
        var sb = new StringBuilder();
        sb.Append("flowchart TD\n");
        for (var i = 0; i < 400; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"    n{i}");
            sb.Append(string.Format(CultureInfo.InvariantCulture, FlowchartShapes[i % FlowchartShapes.Length], "Node " + i.ToString(CultureInfo.InvariantCulture)));
            sb.Append('\n');
        }

        for (var i = 1; i < 400; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"    n{i / 2} --> n{i}\n");
        }

        for (var i = 0; i < 50; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"    n{i} -->|label {i}| n{i + 100}\n");
        }

        return sb.ToString();
    }
}
