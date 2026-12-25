using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform;
using Meziantou.Framework.WebPlatform.Dom;

[assembly: InternalsVisibleTo("Meziantou.Framework.HtmlToMarkdown.Tool.Tests")]

namespace Meziantou.Framework.HtmlToMarkdownTool;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // The bytes of a page that another program writes: the console would decode them with its code page
        await using var inputStream = Console.IsInputRedirected ? Console.OpenStandardInput() : null;
        return await MainImpl(args, configure: null, input: null, inputStream).ConfigureAwait(false);
    }

    internal static Task<int> MainImpl(string[] args, Action<InvocationConfiguration>? configure)
    {
        return MainImpl(args, configure, input: null);
    }

    internal static Task<int> MainImpl(string[] args, Action<InvocationConfiguration>? configure, TextReader? input, Stream? inputStream = null)
    {
        // The encodings of the pages that declare a legacy encoding
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var defaultOptions = new HtmlToMarkdownOptions();

        var inputOption = new Option<string?>("--input")
        {
            Description = "Path to the HTML file to convert. If omitted, reads from stdin",
        };
        var outputOption = new Option<string?>("--output")
        {
            Description = "Path to the Markdown file to write. If omitted, writes to stdout",
        };
        var emphasisMarkerOption = new Option<EmphasisMarker>("--emphasis-marker")
        {
            Description = "Marker used for emphasis",
            DefaultValueFactory = _ => defaultOptions.EmphasisMarker,
            CustomParser = ParseEnum<EmphasisMarker>,
        };
        var headingStyleOption = new Option<HeadingStyle>("--heading-style")
        {
            Description = "Style used for headings",
            DefaultValueFactory = _ => defaultOptions.HeadingStyle,
            CustomParser = ParseEnum<HeadingStyle>,
        };
        var codeBlockStyleOption = new Option<CodeBlockStyle>("--code-block-style")
        {
            Description = "Style used for code blocks",
            DefaultValueFactory = _ => defaultOptions.CodeBlockStyle,
            CustomParser = ParseEnum<CodeBlockStyle>,
        };
        var codeBlockFenceCharacterOption = new Option<char>("--code-block-fence-character")
        {
            Description = "Fence character used for fenced code blocks",
            DefaultValueFactory = _ => defaultOptions.CodeBlockFenceCharacter,
            CustomParser = result => ParseCharacter(result, ['`', '~']),
        };
        var unorderedListMarkerOption = new Option<char>("--unordered-list-marker")
        {
            Description = "Marker used for unordered lists",
            DefaultValueFactory = _ => defaultOptions.UnorderedListMarker,
            CustomParser = result => ParseCharacter(result, ['-', '*', '+']),
        };
        var thematicBreakOption = new Option<string>("--thematic-break")
        {
            Description = "Text used for horizontal rules",
            DefaultValueFactory = _ => defaultOptions.ThematicBreak,
        };
        var lineBreakStyleOption = new Option<LineBreakStyle>("--line-break-style")
        {
            Description = "Style used for line breaks",
            DefaultValueFactory = _ => defaultOptions.LineBreakStyle,
            CustomParser = ParseEnum<LineBreakStyle>,
        };
        var simplePunctuationOption = new Option<bool>("--simple-punctuation")
        {
            Description = "Convert smart punctuation characters to simple ASCII punctuation",
            DefaultValueFactory = _ => defaultOptions.UseSimplePunctuation,
        };
        var emojiShortcodeModeOption = new Option<EmojiShortcodeMode>("--emoji-shortcode-mode")
        {
            Description = "Mode used to convert emoji to shortcodes",
            DefaultValueFactory = _ => defaultOptions.EmojiShortcodeMode,
            CustomParser = ParseEnum<EmojiShortcodeMode>,
        };
        var unknownElementHandlingOption = new Option<UnknownElementHandling>("--unknown-element-handling")
        {
            Description = "Handling of unknown HTML elements",
            DefaultValueFactory = _ => defaultOptions.UnknownElementHandling,
            CustomParser = ParseEnum<UnknownElementHandling>,
        };

        var subscriptStyleOption = new Option<SubscriptStyle>("--subscript-style")
        {
            Description = "Style used for subscript (sub) elements",
            DefaultValueFactory = _ => defaultOptions.SubscriptStyle,
            CustomParser = ParseEnum<SubscriptStyle>,
        };
        var superscriptStyleOption = new Option<SuperscriptStyle>("--superscript-style")
        {
            Description = "Style used for superscript (sup) elements",
            DefaultValueFactory = _ => defaultOptions.SuperscriptStyle,
            CustomParser = ParseEnum<SuperscriptStyle>,
        };
        var underlineStyleOption = new Option<UnderlineStyle>("--underline-style")
        {
            Description = "Style used for underline (u) elements",
            DefaultValueFactory = _ => defaultOptions.UnderlineStyle,
            CustomParser = ParseEnum<UnderlineStyle>,
        };
        var keyboardStyleOption = new Option<KeyboardStyle>("--keyboard-style")
        {
            Description = "Style used for keyboard input (kbd) elements",
            DefaultValueFactory = _ => defaultOptions.KeyboardStyle,
            CustomParser = ParseEnum<KeyboardStyle>,
        };
        var embeddedContentStyleOption = new Option<EmbeddedContentStyle>("--embedded-content-style")
        {
            Description = "Style used for video, audio and iframe elements",
            DefaultValueFactory = _ => defaultOptions.EmbeddedContentStyle,
            CustomParser = ParseEnum<EmbeddedContentStyle>,
        };
        var ignoreCssWhiteSpaceOption = new Option<bool>("--ignore-css-white-space")
        {
            Description = "Collapse the whitespace of the text even when a style attribute preserves it",
            DefaultValueFactory = _ => !defaultOptions.UseCssWhiteSpace,
        };
        var tableSpanHandlingOption = new Option<TableSpanHandling>("--table-span-handling")
        {
            Description = "Handling of the colspan and rowspan attributes of table cells",
            DefaultValueFactory = _ => defaultOptions.TableSpanHandling,
            CustomParser = ParseEnum<TableSpanHandling>,
        };
        var complexTableHandlingOption = new Option<ComplexTableHandling>("--complex-table-handling")
        {
            Description = "Handling of the tables that a pipe table cannot represent",
            DefaultValueFactory = _ => defaultOptions.ComplexTableHandling,
            CustomParser = ParseEnum<ComplexTableHandling>,
        };

        var rootCommand = new RootCommand("Convert HTML to Markdown using Meziantou.Framework.HtmlToMarkdown");
        rootCommand.Options.Add(inputOption);
        rootCommand.Options.Add(outputOption);
        rootCommand.Options.Add(emphasisMarkerOption);
        rootCommand.Options.Add(headingStyleOption);
        rootCommand.Options.Add(codeBlockStyleOption);
        rootCommand.Options.Add(codeBlockFenceCharacterOption);
        rootCommand.Options.Add(unorderedListMarkerOption);
        rootCommand.Options.Add(thematicBreakOption);
        rootCommand.Options.Add(lineBreakStyleOption);
        rootCommand.Options.Add(simplePunctuationOption);
        rootCommand.Options.Add(emojiShortcodeModeOption);
        rootCommand.Options.Add(unknownElementHandlingOption);
        rootCommand.Options.Add(subscriptStyleOption);
        rootCommand.Options.Add(superscriptStyleOption);
        rootCommand.Options.Add(underlineStyleOption);
        rootCommand.Options.Add(keyboardStyleOption);
        rootCommand.Options.Add(embeddedContentStyleOption);
        rootCommand.Options.Add(ignoreCssWhiteSpaceOption);
        rootCommand.Options.Add(tableSpanHandlingOption);
        rootCommand.Options.Add(complexTableHandlingOption);
        rootCommand.SetAction((parseResult, cancellationToken) =>
        {
            var options = new HtmlToMarkdownOptions
            {
                EmphasisMarker = parseResult.GetValue(emphasisMarkerOption),
                HeadingStyle = parseResult.GetValue(headingStyleOption),
                CodeBlockStyle = parseResult.GetValue(codeBlockStyleOption),
                CodeBlockFenceCharacter = parseResult.GetValue(codeBlockFenceCharacterOption),
                UnorderedListMarker = parseResult.GetValue(unorderedListMarkerOption),
                ThematicBreak = parseResult.GetRequiredValue(thematicBreakOption),
                LineBreakStyle = parseResult.GetValue(lineBreakStyleOption),
                UseSimplePunctuation = parseResult.GetValue(simplePunctuationOption),
                EmojiShortcodeMode = parseResult.GetValue(emojiShortcodeModeOption),
                UnknownElementHandling = parseResult.GetValue(unknownElementHandlingOption),
                SubscriptStyle = parseResult.GetValue(subscriptStyleOption),
                SuperscriptStyle = parseResult.GetValue(superscriptStyleOption),
                UnderlineStyle = parseResult.GetValue(underlineStyleOption),
                KeyboardStyle = parseResult.GetValue(keyboardStyleOption),
                EmbeddedContentStyle = parseResult.GetValue(embeddedContentStyleOption),
                UseCssWhiteSpace = !parseResult.GetValue(ignoreCssWhiteSpaceOption),
                TableSpanHandling = parseResult.GetValue(tableSpanHandlingOption),
                ComplexTableHandling = parseResult.GetValue(complexTableHandlingOption),
            };

            return ConvertAsync(
                parseResult.GetValue(inputOption),
                parseResult.GetValue(outputOption),
                options,
                input,
                inputStream,
                parseResult.InvocationConfiguration.Output,
                parseResult.InvocationConfiguration.Error,
                cancellationToken);
        });

        var invocationConfiguration = new InvocationConfiguration();
        configure?.Invoke(invocationConfiguration);
        return rootCommand.Parse(args).InvokeAsync(invocationConfiguration);
    }

    private static async Task<int> ConvertAsync(
        string? inputFile,
        string? outputFile,
        HtmlToMarkdownOptions options,
        TextReader? input,
        Stream? inputStream,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        Document document;
        if (string.IsNullOrWhiteSpace(inputFile) && inputStream is not null)
        {
            using var content = new MemoryStream();
            await inputStream.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
            document = ParseBytes(content.ToArray());
        }
        else if (string.IsNullOrWhiteSpace(inputFile))
        {
            document = HtmlDocumentParser.ParseDocument(await (input ?? Console.In).ReadToEndAsync(cancellationToken).ConfigureAwait(false));
        }
        else
        {
            var inputPath = FullPath.FromPath(inputFile);
            if (!File.Exists(inputPath))
            {
                await error.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"The input file '{inputPath}' does not exist").AsMemory(), cancellationToken);
                return 1;
            }

            byte[] bytes;
            try
            {
                bytes = await File.ReadAllBytesAsync(inputPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"The input file '{inputPath}' cannot be read: {ex.Message}").AsMemory(), cancellationToken);
                return 1;
            }

            document = ParseBytes(bytes);
        }

        // The content of the body is converted: the head of a complete document is ignored
        var markdown = HtmlToMarkdown.Convert(document, options);
        if (markdown.Length > 0)
        {
            markdown += "\n";
        }

        if (string.IsNullOrWhiteSpace(outputFile))
        {
            await output.WriteAsync(markdown.AsMemory(), cancellationToken);
            return 0;
        }

        var outputPath = FullPath.FromPath(outputFile);
        try
        {
            outputPath.CreateParentDirectory();
            await File.WriteAllTextAsync(outputPath, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"The output file '{outputPath}' cannot be written: {ex.Message}").AsMemory(), cancellationToken);
            return 1;
        }

        return 0;
    }

    // The page can declare its encoding, with a byte order mark or a meta element
    private static Document ParseBytes(byte[] bytes) => new HtmlDocumentParser(new HtmlParserOptions { DefaultEncoding = "utf-8" }).Parse(bytes);

    private static char ParseCharacter(ArgumentResult result, ReadOnlySpan<char> values)
    {
        if (result.Tokens is [{ Value: [var value] }] && values.Contains(value))
            return value;

        var expectedValues = string.Join(", ", values.ToArray().Select(c => $"'{c}'"));
        result.AddError($"The value of the option '{GetOptionName(result)}' must be one of these characters: {expectedValues}");
        return default;
    }

    // Enum.TryParse accepts any number, including the ones that are not one of the values, and combines the values of a list
    private static T ParseEnum<T>(ArgumentResult result)
        where T : struct, Enum
    {
        if (result.Tokens is [var token] && !token.Value.Contains(',', StringComparison.Ordinal) && Enum.TryParse<T>(token.Value, ignoreCase: true, out var value) && Enum.IsDefined(value))
            return value;

        result.AddError($"The value of the option '{GetOptionName(result)}' must be one of: {string.Join(", ", Enum.GetNames<T>())}");
        return default;
    }

    private static string? GetOptionName(ArgumentResult result) => (result.Parent as OptionResult)?.Option.Name;
}
