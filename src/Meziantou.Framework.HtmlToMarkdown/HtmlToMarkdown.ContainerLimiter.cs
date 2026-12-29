namespace Meziantou.Framework;

public static partial class HtmlToMarkdown
{
    /// <summary>
    /// Limits the markers and the indentation of the containers (block quotes, lists and definitions) in the Markdown of a
    /// document. Each line starts with the ones of all its containers, so a long code block in nested lists would be written with
    /// hundreds of characters per line. The content of the containers that are too deep is written in the last level, as the one of the
    /// containers over <c>DocumentBuilder.MaximumContainerDepth</c>.
    /// </summary>
    private sealed class ContainerLimiter
    {
        // The prefixes of a document can always have this length
        private const long MaximumPrefixLength = 1_000_000;

        // In a larger document, the prefixes can be this number of times as long as the content
        private const int MaximumPrefixRatio = 16;

        // The length of the prefixes that the containers of each depth write
        private readonly List<long> _prefixLengths = [];

        // The number of characters of the content, about: the syntax and the escapes are not counted
        private long _contentLength;

        public static void Limit(List<Block> blocks)
        {
            var limiter = new ContainerLimiter();
            var lineCount = limiter.Measure(blocks, depth: 0);
            var remaining = Math.Max(MaximumPrefixLength, MaximumPrefixRatio * (limiter._contentLength + lineCount));
            for (var depth = 0; depth < limiter._prefixLengths.Count; depth++)
            {
                remaining -= limiter._prefixLengths[depth];
                if (remaining < 0)
                {
                    RemoveContainers(blocks, depth);
                    return;
                }
            }
        }

        /// <summary>Returns the number of lines of the blocks, with the ones that separate them.</summary>
        private long Measure(List<Block> blocks, int depth)
        {
            long lineCount = 0;
            foreach (var block in blocks)
            {
                lineCount += 1 + Measure(block, depth);
            }

            return Math.Max(1, lineCount);
        }

        private long Measure(Block block, int depth)
        {
            switch (block)
            {
                case Quote quote:
                    return MeasureContainer(quote.Children, prefixLength: 2, depth);

                case Definition definition:
                    return MeasureContainer(definition.Children, prefixLength: 4, depth);

                case ListBlock list:
                    long lineCount = 0;
                    foreach (var item in list.Items)
                    {
                        lineCount += MeasureContainer(item.Children, list.IsOrdered ? GetDigitCount(item.Number) + 2 : 2, depth);
                    }

                    return lineCount;

                case Paragraph paragraph:
                    return Measure(paragraph.Content);

                case Heading heading:
                    return Measure(heading.Content);

                case Term term:
                    return Measure(term.Content);

                case CodeBlock codeBlock:
                    return 2 + Measure(codeBlock.Content);

                case RawHtmlBlock rawHtml:
                    return Measure(rawHtml.Html);

                case Table table:
                    long rowCount = 0;
                    foreach (var group in table.RowGroups)
                    {
                        rowCount += group.Count;
                        foreach (var row in group)
                        {
                            _contentLength += row.Cells.Count;
                        }
                    }

                    return rowCount + 1;

                default:
                    return 1;
            }
        }

        private long MeasureContainer(List<Block> children, int prefixLength, int depth)
        {
            if (_prefixLengths.Count == depth)
                _prefixLengths.Add(0);

            var lineCount = Measure(children, depth + 1);
            _prefixLengths[depth] += prefixLength * lineCount;
            return lineCount;
        }

        private long Measure(List<InlineToken> content)
        {
            long lineCount = 1;
            foreach (var token in content)
            {
                lineCount += token.Kind is InlineTokenKind.LineBreak or InlineTokenKind.BlockSeparator ? 1 : Measure(token.Text) - 1;
            }

            return lineCount;
        }

        private long Measure(string text)
        {
            _contentLength += text.Length;
            return 1 + text.AsSpan().Count('\n');
        }

        private static int GetDigitCount(int number)
        {
            var count = 1;
            while (number >= 10)
            {
                number /= 10;
                count++;
            }

            return count;
        }

        /// <summary>Replaces the containers that are nested in <paramref name="maximumDepth"/> containers by their content.</summary>
        private static void RemoveContainers(List<Block> blocks, int maximumDepth)
        {
            if (maximumDepth == 0)
            {
                var content = new List<Block>();
                AddContent(content, blocks);
                blocks.Clear();
                blocks.AddRange(content);
                return;
            }

            foreach (var block in blocks)
            {
                foreach (var children in GetChildren(block))
                {
                    RemoveContainers(children, maximumDepth - 1);
                }
            }
        }

        private static void AddContent(List<Block> target, List<Block> blocks)
        {
            foreach (var block in blocks)
            {
                if (block is Quote or Definition or ListBlock)
                {
                    foreach (var children in GetChildren(block))
                    {
                        AddContent(target, children);
                    }
                }
                else
                {
                    target.Add(block);
                }
            }
        }

        private static IEnumerable<List<Block>> GetChildren(Block block) => block switch
        {
            Quote quote => [quote.Children],
            Definition definition => [definition.Children],
            ListBlock list => list.Items.Select(item => item.Children),
            _ => [],
        };
    }
}
