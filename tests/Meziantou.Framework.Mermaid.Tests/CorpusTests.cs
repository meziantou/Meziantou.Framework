using System.Collections.Concurrent;
using System.Reflection;

namespace Meziantou.Framework.Mermaid.Tests;

public sealed class CorpusTests
{
    /// <summary>The texts that name another element, or that another element uses: the diagram is not valid when only one of them changes. The identifiers of the mind maps are not written when Mermaid cannot read them.</summary>
    private static readonly string[] NamesOfOtherElements =
    [
        "GitGraphCherryPick.Parent", "GitGraphDiagram.MainBranchName", "GitGraphMerge.Id", "MindmapNode.Id", "WardleyComponent.Name", "WardleyPipeline.Parent",
    ];

    public static TheoryData<string> Examples()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Corpus"), "*.mmd", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetRelativePath(Path.Combine(AppContext.BaseDirectory, "Corpus"), file).Replace('\\', '/'));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void ExamplesOfTheDocumentation(string name)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Corpus", name));
        var document = MermaidDocument.Parse(text);

        // Written back, the example reads to the same diagram
        var written = MermaidWriter.Write(document.Content);
        Assert.Equal(written, MermaidWriter.Write(MermaidDocument.Parse(written).Content));

        var svg = SvgSceneRenderer.Render(document.Content.CreateScene());
        Assert.StartsWith("<svg", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", svg, StringComparison.Ordinal);
    }

    /// <summary>Sets a hostile text on each text of the models: the writer rejects it, or writes a text that reads to the same drawing.</summary>
    [Theory]
    [InlineData("%%{init: {\"theme\":\"dark\"}}%%")]
    [InlineData("%% x")]
    [InlineData("a%%20b")]
    [InlineData("a #35; \"b\" #1 'c'")]
    [InlineData("first\n%% second\nthird")]
    [InlineData("a;b:c,d")]
    [InlineData("a]b}c)d|e")]
    [InlineData("#quot;x~y`z\\")]
    public void HostileTextsRoundTrip(string hostile)
    {
        var problems = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var written = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        Parallel.ForEach(Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "Corpus")), directory =>
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(directory, "*.mmd", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                CheckHostileTexts(Path.GetRelativePath(Path.GetDirectoryName(directory)!, file), File.ReadAllText(file), hostile, seen, problems, written);
            }
        });

        Assert.Equal("", string.Join('\n', problems.Values.Order(StringComparer.Ordinal)));

        // Most of the texts can be written: rejecting them all would hide the problems
        Assert.HasCountGreaterThan(100, written);
    }

    private static void CheckHostileTexts(string name, string example, string hostile, Dictionary<string, int> seen, ConcurrentDictionary<string, string> problems, ConcurrentDictionary<string, bool> written)
    {
        // The drawing of some examples depends on the order of the statements, which the writer changes
        var content = MermaidDocument.Parse(example).Content;
        if (Render(content) != Render(MermaidDocument.Parse(MermaidWriter.Write(content)).Content))
            return;

        var members = EnumerateTexts(content).Select(text => text.Name).ToList();
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var occurrences = seen.GetValueOrDefault(member);
            if (occurrences >= 3 || NamesOfOtherElements.Contains(member))
                continue;

            seen[member] = occurrences + 1;

            // The example is read again for each text, so a change does not affect the next ones
            content = MermaidDocument.Parse(example).Content;
            string svg;
            string text;
            try
            {
                EnumerateTexts(content).ElementAt(i).SetValue(hostile);
                svg = Render(content);
                text = MermaidWriter.Write(content);
            }
            catch (Exception exception) when (exception is ArgumentException or TargetInvocationException { InnerException: ArgumentException })
            {
                continue;
            }

            written[member] = true;
            if (!MermaidDocument.TryParse(text, options: null, out var parsed, out var error))
            {
                problems.TryAdd(member, $"{name}: {member} does not read back: {error}");
            }
            else if (svg != Render(parsed.Content))
            {
                problems.TryAdd(member, $"{name}: {member} is not the same after the round trip");
            }
        }

        static string Render(ISceneSource content) => SvgSceneRenderer.Render(content.CreateScene());
    }

    /// <summary>Enumerates the texts of a model with the functions that replace them: the properties, and the items of the lists.</summary>
    private static IEnumerable<(string Name, Action<string> SetValue)> EnumerateTexts(object model)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<object>();
        pending.Push(model);
        while (pending.TryPop(out var item))
        {
            if (!visited.Add(item))
                continue;

            var type = item.GetType();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0 || property.Name is "FontFamily")
                    continue;

                var name = type.Name + "." + property.Name;
                var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (propertyType == typeof(string) || propertyType == typeof(DiagramText))
                {
                    if (property.SetMethod is { IsPublic: true })
                    {
                        yield return (name, value => property.SetValue(item, propertyType == typeof(string) ? value : (object)new DiagramText(value)));
                    }

                    continue;
                }

                if (propertyType.IsValueType || propertyType == typeof(DiagramTheme) || propertyType == typeof(DiagramStyle))
                    continue;

                switch (property.GetValue(item))
                {
                    case IList<string> { IsReadOnly: false } texts:
                        for (var i = 0; i < texts.Count; i++)
                        {
                            var index = i;
                            yield return (name + "[]", value => texts[index] = value);
                        }

                        break;
                    case IList<DiagramText> { IsReadOnly: false } texts:
                        for (var i = 0; i < texts.Count; i++)
                        {
                            var index = i;
                            yield return (name + "[]", value => texts[index] = new DiagramText(value));
                        }

                        break;
                    case System.Collections.IEnumerable items:
                        foreach (var child in items)
                        {
                            if (child is not null && IsModel(child.GetType()))
                            {
                                pending.Push(child);
                            }
                        }

                        break;
                    case { } child when IsModel(child.GetType()):
                        pending.Push(child);
                        break;
                }
            }
        }

        static bool IsModel(Type type) => !type.IsValueType && type.Namespace?.StartsWith("Meziantou.Framework", StringComparison.Ordinal) is true;
    }
}
