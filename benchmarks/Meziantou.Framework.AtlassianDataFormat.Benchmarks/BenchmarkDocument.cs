using System.Globalization;

#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive

namespace Meziantou.Framework.AtlassianDataFormat.Benchmarks;

/// <summary>
/// Generates a document that looks like the description of an issue or a page: paragraphs of text with marks, mentions,
/// emojis, dates and statuses, headings, lists, task lists, code blocks, tables, panels and quotes. The text is mostly
/// plain words, with the characters that Markdown escapes from time to time.
/// </summary>
internal static class BenchmarkDocument
{
    private static readonly string[] Words =
    [
        "the", "issue", "is", "fixed", "in", "the", "next", "release", "when", "we", "deploy", "service", "to", "production",
        "and", "check", "logs", "for", "errors", "after", "migration", "of", "database", "user", "cannot", "login", "with",
        "SSO", "configuration", "update", "dependencies", "performance", "regression", "on", "dashboard", "page", "query",
        "timeout", "cache", "invalidation", "API", "endpoint", "returns", "500", "retry", "policy", "build", "pipeline",
        "snake_case", "a&b", "C#", "v1.2.3", "50%", "(optional)", "e.g.", "-", "x*y", "[draft]", "<T>", "path/to/file.cs",
    ];

    public static string CreateJson(int targetLength)
    {
        var random = new Random(42);
        var blocks = new List<AdfNode>();
        var json = "";
        while (json.Length < targetLength)
        {
            for (var i = 0; i < 50; i++)
            {
                blocks.Add(CreateBlock(random, depth: 0));
            }

            json = new AdfDocument { Content = blocks }.ToJsonString();
        }

        return json;
    }

    private static AdfNode CreateBlock(Random random, int depth)
    {
        var kind = depth > 1 ? random.Next(10) : random.Next(20);
        return kind switch
        {
            < 10 => new AdfParagraph { Content = CreateInlines(random) },
            10 => new AdfHeading { Level = random.Next(1, 4), Content = [Text(Sentence(random, 3, 6))] },
            11 => new AdfBulletList { Content = CreateListItems(random, depth) },
            12 => new AdfOrderedList { Content = CreateListItems(random, depth) },
            13 => new AdfCodeBlock { Language = "csharp", Content = [Text("var value = service.Get(id);\nif (value is null)\n    return;\n\nConsole.WriteLine(value);\n")] },
            14 => new AdfTaskList
            {
                LocalId = Guid(random),
                Content = [.. Enumerable.Range(0, 3).Select(_ => new AdfTaskItem { LocalId = Guid(random), State = random.Next(2) == 0 ? AdfTaskState.Done : AdfTaskState.ToDo, Content = CreateInlines(random) })],
            },
            15 => CreateTable(random),
            16 => new AdfPanel { PanelType = AdfPanelType.Info, Content = [new AdfParagraph { Content = CreateInlines(random) }] },
            17 => new AdfBlockquote { Content = [new AdfParagraph { Content = CreateInlines(random) }] },
            18 => new AdfRule(),
            _ => new AdfParagraph { Content = CreateInlines(random) },
        };
    }

    private static List<AdfNode> CreateListItems(Random random, int depth)
    {
        var items = new List<AdfNode>();
        var count = random.Next(2, 5);
        for (var i = 0; i < count; i++)
        {
            List<AdfNode> content = [new AdfParagraph { Content = CreateInlines(random) }];
            if (depth < 2 && random.Next(4) == 0)
            {
                content.Add(new AdfBulletList { Content = CreateListItems(random, depth + 1) });
            }

            items.Add(new AdfListItem { Content = content });
        }

        return items;
    }

    private static AdfTable CreateTable(Random random)
    {
        var rows = new List<AdfNode>
        {
            new AdfTableRow { Content = [.. Enumerable.Range(0, 3).Select(_ => new AdfTableHeader { Content = [new AdfParagraph { Content = [Text(Sentence(random, 1, 2), new AdfStrongMark())] }] })] },
        };

        for (var i = 0; i < 4; i++)
        {
            rows.Add(new AdfTableRow { Content = [.. Enumerable.Range(0, 3).Select(_ => new AdfTableCell { Content = [new AdfParagraph { Content = CreateInlines(random) }] })] });
        }

        return new AdfTable { Layout = "default", LocalId = Guid(random), Content = rows };
    }

    private static List<AdfNode> CreateInlines(Random random)
    {
        var nodes = new List<AdfNode>();
        var count = random.Next(1, 8);
        for (var i = 0; i < count; i++)
        {
            nodes.Add(random.Next(16) switch
            {
                < 7 => Text(Sentence(random, 3, 15)),
                7 => Text(Sentence(random, 1, 3), new AdfStrongMark()),
                8 => Text(Sentence(random, 1, 3), new AdfEmphasisMark()),
                9 => Text(Sentence(random, 1, 2), new AdfCodeMark()),
                10 => Text(Sentence(random, 1, 4), new AdfLinkMark { Href = "https://example.atlassian.net/browse/PROJ-" + random.Next(10000).ToString(CultureInfo.InvariantCulture) }),
                11 => new AdfMention { Id = Guid(random), Text = "@" + Words[random.Next(Words.Length)], AccessLevel = "" },
                12 => new AdfEmoji { ShortName = ":smile:", Id = "1f604", Text = "😄" },
                13 => new AdfStatus { Text = "IN PROGRESS", Color = "blue", LocalId = Guid(random) },
                14 => new AdfDate { Timestamp = (1_700_000_000_000L + random.Next(1_000_000) * 86_400L).ToString(CultureInfo.InvariantCulture) },
                _ => new AdfHardBreak(),
            });
        }

        return nodes;
    }

    private static AdfText Text(string text, params AdfMark[] marks) => new() { Text = text, Marks = marks };

    private static string Sentence(Random random, int minWords, int maxWords)
    {
        var count = random.Next(minWords, maxWords + 1);
        return string.Join(' ', Enumerable.Range(0, count).Select(_ => Words[random.Next(Words.Length)])) + " ";
    }

    private static string Guid(Random random)
    {
        Span<byte> bytes = stackalloc byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes).ToString();
    }
}
