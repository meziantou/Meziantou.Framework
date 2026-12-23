using System.Buffers;
using System.Collections.ObjectModel;
using System.Dynamic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Templating;

/// <summary>Represents a text template with embedded code blocks that can be dynamically compiled and executed.</summary>
/// <remarks>
/// Building a template compiles it into an assembly that is loaded in a dedicated collectible
/// <see cref="AssemblyLoadContext"/>. Dispose the template to unload that assembly as soon as the
/// template is no longer needed; otherwise it is unloaded once the template becomes unreachable and
/// the garbage collector runs.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Templating.Tests/TemplateTest.cs" ref:region="Template_Example" ref:dedent="true">
/// using var template = new Template();
/// template.Load("Hello &lt;%=Name%&gt;!");
/// template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
/// var result = template.Run("Meziantou");
/// Assert.Equal("Hello Meziantou!", result);
/// </code>
/// </example>
public class Template : IDisposable
{
    private const string DefaultClassName = "Template";
    private const string DefaultRunMethodName = "Run";
    private const string DefaultWriterParameterName = "__output__";

    // The limits of the #line directive of C#
    private const int MaxLineDirectiveLine = 16_707_565;
    private const int MaxLineDirectiveColumn = 65_536;

    // The files of the framework do not change while the application runs. Reading them is most of the cost of a small template,
    // and the compiler only reuses what it decoded from a file when it gets the same reference. This mode does not keep the
    // exception of a file that cannot be read for now, which would make all the next builds fail.
    private static readonly Lazy<MetadataReference[]> FrameworkReferences = new(CreateFrameworkReferences, LazyThreadSafetyMode.PublicationOnly);

    // A quote, or a line break of C#
    private static readonly SearchValues<char> LineDirectiveFileNameTerminators = SearchValues.Create("\"\r\n\u0085\u2028\u2029");

    private readonly Lock _buildLock = new();

    // The files that the compiler reads during a build, by full path
    private Dictionary<string, ReferencedFile>? _referencedFiles;

    private MethodInfo? _runMethodInfo;
    private AssemblyLoadContext? _assemblyLoadContext;
    private string? _baseClassFullTypeName;
    private string _outputParameterMetadataName = DefaultWriterParameterName;
    private TextPosition _endPosition;
    private DirectiveOrigins _directiveOrigins = new();
    private bool _disposed;

    [NotNull]
    private string? ClassName
    {
        get => string.IsNullOrEmpty(field) ? DefaultClassName : field;
        set;
    }

    [NotNull]
    private string? RunMethodName
    {
        get => string.IsNullOrEmpty(field) ? DefaultRunMethodName : field;
        set;
    }

    /// <summary>Gets or sets the name of the output parameter used in the generated code. A C# keyword is returned with an <c>@</c>, as the code must write it.</summary>
    /// <exception cref="ArgumentException">The name is not a valid C# identifier.</exception>
    /// <exception cref="InvalidOperationException">The property is set while the template is built.</exception>
    [NotNull]
    public string? OutputParameterName
    {
        get => string.IsNullOrEmpty(field) ? DefaultWriterParameterName : field;
        set
        {
            ThrowIfBuilt();
            if (string.IsNullOrEmpty(value))
            {
                field = null;
                _outputParameterMetadataName = DefaultWriterParameterName;
                return;
            }

            if (!CSharpIdentifier.IsValid(value))
                throw new ArgumentException($"The output parameter name '{value}' is not a valid C# identifier.", nameof(value));

            field = CSharpIdentifier.Escape(value);
            _outputParameterMetadataName = CSharpIdentifier.GetMetadataName(value);
        }
    }

    /// <summary>Gets or sets the type of the output parameter.</summary>
    /// <exception cref="InvalidOperationException">The property is set while the template is built.</exception>
    public Type? OutputType
    {
        get;
        set
        {
            ThrowIfBuilt();
            field = value;
        }
    }

    /// <summary>Gets or sets the full type name of the base class for the generated template class.</summary>
    /// <exception cref="InvalidOperationException">The property is set while the template is built.</exception>
    public string? BaseClassFullTypeName
    {
        get => _baseClassFullTypeName;
        set
        {
            ThrowIfBuilt();
            _baseClassFullTypeName = value;
        }
    }

    /// <summary>Gets or sets the delimiter that marks the start of a code block.</summary>
    /// <remarks>The delimiter written twice in the text of the template is written once to the output, and does not start a code block.</remarks>
    /// <exception cref="ArgumentException">The delimiter is empty.</exception>
    /// <exception cref="InvalidOperationException">The property is set while the template is built.</exception>
    public string StartCodeBlockDelimiter
    {
        get;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            ThrowIfBuilt();
            field = value;
        }
    } = "<%";

    /// <summary>Gets or sets the delimiter that marks the end of a code block.</summary>
    /// <exception cref="ArgumentException">The delimiter is empty.</exception>
    /// <exception cref="InvalidOperationException">The property is set while the template is built.</exception>
    public string EndCodeBlockDelimiter
    {
        get;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            ThrowIfBuilt();
            field = value;
        }
    } = "%>";

    /// <summary>Gets the list of parsed blocks after loading a template.</summary>
    public BlockCollection Blocks { get; } = [];

    /// <summary>Gets a value indicating whether the template has been built.</summary>
    public bool IsBuilt => Volatile.Read(ref _runMethodInfo) is not null;

    /// <summary>Gets the generated C# source code after building the template.</summary>
    public string? SourceCode { get; private set; }

    /// <summary>Gets or sets the optional source file name used in compiler diagnostics.</summary>
    /// <exception cref="InvalidOperationException">The property is set while the template is built.</exception>
    public string? SourceFileName
    {
        get;
        set
        {
            ThrowIfBuilt();
            field = value;
        }
    }

    /// <summary>Gets the list of template arguments.</summary>
    public ArgumentCollection Arguments { get; } = [];

    /// <summary>Gets the list of using directives.</summary>
    public UsingCollection Usings { get; } = ["System", "System.Collections.Generic", "System.Linq", "System.Text", "System.Threading.Tasks"];

    /// <summary>Gets the list of interfaces implemented by the generated template class.</summary>
    public InterfaceCollection ImplementedInterfaces { get; } = [];

    /// <summary>Gets the list of assembly references used for template compilation.</summary>
    public AssemblyReferenceCollection AssemblyReferences { get; } = [];

    /// <summary>Gets the list of C# source files included in the template compilation.</summary>
    public FileReferenceCollection IncludedSourceFiles { get; } = [];

    /// <summary>Gets or sets a value indicating whether to compile the template in debug mode.</summary>
    /// <exception cref="InvalidOperationException">The property is set while the template is built.</exception>
    public bool Debug
    {
        get;
        set
        {
            ThrowIfBuilt();
            field = value;
        }
    }

    /// <summary>Gets or sets a value indicating whether running the template with named parameters throws when an argument has no value. When <see langword="false" /> (the default), a missing argument gets the default value of its type.</summary>
    public bool ThrowOnMissingArgument { get; set; }

    /// <summary>Loads the template from a string.</summary>
    /// <param name="text">The template text containing code blocks.</param>
    public void Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        LoadCore(text);
    }

    /// <summary>Loads the template from a <see cref="TextReader"/>.</summary>
    /// <param name="reader">The text reader containing the template.</param>
    public void Load(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        ThrowIfBuilt();
        LoadCore(reader.ReadToEnd());
    }

    private void ThrowIfBuilt()
    {
        if (IsBuilt)
            throw new InvalidOperationException("Template is already built.");
    }

    private void LoadCore(string text)
    {
        ThrowIfBuilt();

        var startCodeBlockDelimiter = StartCodeBlockDelimiter;
        var endCodeBlockDelimiter = EndCodeBlockDelimiter;
        var span = text.AsSpan();
        var blocks = new List<TemplateBlock>();
        var position = new TextPositionTracker();
        var blockIndex = 0;

        // Text read before escaped start delimiters, merged into the next text block
        StringBuilder? pendingText = null;
        var pendingTextStart = position.Current;

        // Whether the current line of the output holds more than spaces: some text, or a block that writes something
        var lineHasContent = false;

        while (true)
        {
            // Text up to the next start delimiter
            var remaining = span[position.Index..];
            var delimiterOffset = remaining.IndexOf(startCodeBlockDelimiter, StringComparison.Ordinal);
            if (delimiterOffset < 0)
                break;

            // A start delimiter written twice is an escape sequence: it writes one start delimiter
            var escapedTextLength = delimiterOffset + startCodeBlockDelimiter.Length;
            if (remaining[escapedTextLength..].StartsWith(startCodeBlockDelimiter, StringComparison.Ordinal))
            {
                if (pendingText is null)
                {
                    pendingText = new StringBuilder();
                    pendingTextStart = position.Current;
                }

                pendingText.Append(remaining[..escapedTextLength]);
                position.Advance(remaining[..(escapedTextLength + startCodeBlockDelimiter.Length)]);
                continue;
            }

            var blockText = AddTextBlock(blocks, span, ref position, delimiterOffset, ref blockIndex, ref pendingText, pendingTextStart);
            lineHasContent = HasContentOnLastLine(blockText, lineHasContent);

            // Code up to the next end delimiter. An unterminated block falls back to a text block. The end delimiter is
            // searched for before consuming the start delimiter, so that fallback keeps the start delimiter in the text.
            remaining = span[(position.Index + startCodeBlockDelimiter.Length)..];
            delimiterOffset = remaining.IndexOf(endCodeBlockDelimiter, StringComparison.Ordinal);
            if (delimiterOffset < 0)
                break;

            position.Advance(startCodeBlockDelimiter);

            var block = AddCodeBlock(blocks, span, ref position, delimiterOffset, ref blockIndex);
            position.Advance(endCodeBlockDelimiter);

            if (block.WritesOutput)
            {
                lineHasContent = true;
            }
            else if (!lineHasContent)
            {
                // A block that writes nothing and sits alone on its line swallows the end of that line
                var lineEndLength = GetLineOnlyBlockTrailingLength(span, position.Index);
                if (lineEndLength >= 0)
                {
                    position.Advance(span.Slice(position.Index, lineEndLength));
                }
            }
        }

        // Create final parsed block if needed
        if (position.Index < span.Length || pendingText is not null)
        {
            AddTextBlock(blocks, span, ref position, span.Length - position.Index, ref blockIndex, ref pendingText, pendingTextStart);
        }

        _endPosition = position.Current;
        blocks.Sort(TemplateBlockComparer.IndexComparer);
        Blocks.Clear();
        Blocks.AddRange(blocks);

        TemplateBlock AddCodeBlock(List<TemplateBlock> blocks, ReadOnlySpan<char> span, ref TextPositionTracker position, int length, ref int blockIndex)
        {
            var start = position.Current;
            var content = span.Slice(position.Index, length);
            position.Advance(content);
            var block = CreateBlock(codeBlock: true, content.ToString(), blockIndex++, start, position.Current);
            blocks.Add(block);
            return block;
        }

        string AddTextBlock(List<TemplateBlock> blocks, ReadOnlySpan<char> span, ref TextPositionTracker position, int length, ref int blockIndex, ref StringBuilder? pendingText, TextPosition pendingTextStart)
        {
            // The span covers the escape sequences of the source, while the text contains the delimiters they write
            var start = pendingText is null ? position.Current : pendingTextStart;
            var content = span.Slice(position.Index, length);
            position.Advance(content);
            var text = pendingText is null ? content.ToString() : pendingText.Append(content).ToString();
            pendingText = null;
            blocks.Add(CreateBlock(codeBlock: false, text, blockIndex++, start, position.Current));
            return text;
        }
    }

    private static bool HasContentOnLastLine(ReadOnlySpan<char> text, bool lineHasContent)
    {
        var newLineIndex = text.LastIndexOfAny('\r', '\n');
        if (newLineIndex >= 0)
        {
            lineHasContent = false;
            text = text[(newLineIndex + 1)..];
        }

        return lineHasContent || !text.IsWhiteSpace();
    }

    /// <summary>
    /// Gets the number of characters between <paramref name="index"/> and the end of the line (inclusive of the line
    /// terminator), or -1 when anything other than spaces and tabs remains on the line.
    /// </summary>
    private static int GetLineOnlyBlockTrailingLength(ReadOnlySpan<char> span, int index)
    {
        var current = index;
        while (current < span.Length && span[current] is ' ' or '\t')
        {
            current++;
        }

        if (current >= span.Length)
            return current - index;

        if (span[current] == '\r')
        {
            current++;
            if (current < span.Length && span[current] == '\n')
            {
                current++;
            }

            return current - index;
        }

        if (span[current] == '\n')
            return current - index + 1;

        return -1;
    }

    /// <summary>Tracks line, column and index while walking through the template text.</summary>
    private struct TextPositionTracker
    {
        private bool _previousIsCarriageReturn;

        public TextPositionTracker()
            : this(new TextPosition(line: 1, column: 1, index: 0))
        {
        }

        public TextPositionTracker(TextPosition start)
        {
            Line = start.Line;
            Column = start.Column;
            Index = start.Index;
        }

        public int Line { get; private set; }
        public int Column { get; private set; }
        public int Index { get; private set; }

        public readonly TextPosition Current => new(Line, Column, Index);

        public void Advance(ReadOnlySpan<char> text)
        {
            while (!text.IsEmpty)
            {
                var newLineIndex = text.IndexOfAny('\r', '\n');
                if (newLineIndex < 0)
                {
                    Column += text.Length;
                    Index += text.Length;
                    _previousIsCarriageReturn = false;
                    return;
                }

                if (newLineIndex > 0)
                {
                    Column += newLineIndex;
                    Index += newLineIndex;
                    _previousIsCarriageReturn = false;
                }

                Index++;
                if (text[newLineIndex] == '\r')
                {
                    Line++;
                    Column = 1;
                    _previousIsCarriageReturn = true;
                }
                else
                {
                    if (!_previousIsCarriageReturn)
                    {
                        Line++;
                        Column = 1;
                    }

                    _previousIsCarriageReturn = false;
                }

                text = text[(newLineIndex + 1)..];
            }
        }
    }

    private TemplateBlock CreateBlock(bool codeBlock, string text, int index, TextPosition start, TextPosition end)
    {
        TemplateBlock block;
        if (codeBlock && TryParseDirective(text, out var blockText, out var name, out var value))
        {
            block = CreateDirectiveBlock(blockText, name, value, index);
            start = MoveForward(start);
        }
        else if (codeBlock && TryRemovePrefix(text, '+', out blockText))
        {
            block = CreateClassMemberBlock(blockText, index);
            start = MoveForward(start);
        }
        else if (codeBlock && TryRemovePrefix(text, '=', out blockText))
        {
            block = CreateCodeExpressionBlock(blockText, index);
            start = MoveForward(start);
        }
        else
        {
            block = codeBlock ? CreateCodeBlock(text, index) : CreateTextBlock(text, index);
        }

        block.Span = new TextSpan(start, end);
        return block;
    }

    private static bool TryParseDirective(string text, [NotNullWhen(true)] out string? blockText, [NotNullWhen(true)] out string? name, [NotNullWhen(true)] out string? value)
    {
        if (!TryRemovePrefix(text, '@', out var directiveBlockText))
        {
            blockText = null;
            name = null;
            value = null;
            return false;
        }

        var directiveText = directiveBlockText.TrimStart();
        if (directiveText.Length == 0)
        {
            blockText = null;
            name = null;
            value = null;
            return false;
        }

        if (!char.IsLetter(directiveText[0]))
        {
            blockText = null;
            name = null;
            value = null;
            return false;
        }

        var nameLength = directiveText.AsSpan().IndexOfAny([' ', '\t', '\r', '\n']);
        if (nameLength < 0)
        {
            name = directiveText;
            value = string.Empty;
        }
        else
        {
            name = directiveText[..nameLength];
            value = directiveText[nameLength..].Trim();
        }

        if (name.Length == 0)
        {
            blockText = null;
            name = null;
            value = null;
            return false;
        }

        blockText = directiveBlockText;
        return true;
    }

    private static bool TryRemovePrefix(string text, char prefix, [NotNullWhen(true)] out string? value)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length > 0 && text[0] == prefix)
        {
            value = text[1..];
            return true;
        }

        value = null;
        return false;
    }

    private static TextPosition MoveForward(TextPosition position)
    {
        return new TextPosition(position.Line, position.Column + 1, position.Index + 1);
    }

    /// <summary>Compiles the template into executable code.</summary>
    /// <param name="cancellationToken">A cancellation token to observe.</param>
    /// <exception cref="ObjectDisposedException">The template is disposed.</exception>
    /// <exception cref="TemplateException">The template does not compile, a directive is not valid, or a file it references or includes cannot be read.</exception>
    public void Build(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        if (IsBuilt)
            return;

        lock (_buildLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (IsBuilt)
                return;

            // A failed build must not leave the directives applied. Build can be retried directly, or
            // after loading corrected content, and applying them twice adds duplicate usings,
            // interfaces and references, which reports errors that hide the real diagnostic.
            var directiveState = CaptureDirectiveState();
            _referencedFiles = new(StringComparer.Ordinal);
            try
            {
                BuildCore(cancellationToken);
            }
            catch
            {
                RestoreDirectiveState(directiveState);
                throw;
            }
            finally
            {
                // The load context has the ones it needs
                _referencedFiles = null;
            }
        }
    }

    private void BuildCore(CancellationToken cancellationToken)
    {
        ApplyDirectives();
        ValidateArguments();

        using var sw = new StringWriter();
        using (var tw = new IndentedTextWriter(sw))
        {
            WriteExternAliases(tw);
            WriteUsings(tw);
            WriteClassDeclaration(tw);
            tw.WriteLine("{");
            tw.Indent++;

            // The errors of the signature come from the types that the application set
            tw.WriteLineNoTabs(CreateLineDirective(new TextPosition(1, 1, 0), new TextPosition(1, 1, 0), MaxLineDirectiveColumn, "[Template.Arguments]"));
            tw.Write("public static void " + RunMethodName);
            tw.Write("(");
            tw.Write(OutputType is null ? "dynamic" : CSharpTypeName.Get(OutputType));
            tw.Write(" " + OutputParameterName);

            foreach (var argument in Arguments)
            {
                tw.Write(", ");
                tw.Write(argument.Type is null ? "dynamic" : CSharpTypeName.Get(argument.Type));
                tw.Write(" ");
                tw.Write(CSharpIdentifier.Escape(argument.Name));
            }

            tw.Write(")");
            tw.WriteLine();
            tw.WriteLineNoTabs("#line default");
            tw.WriteLine("{");
            tw.Indent++;

            foreach (var block in Blocks)
            {
                if (block is ClassMemberBlock)
                    continue;

                WriteBlock(tw, block);
            }

            tw.Indent--;
            WriteClosingBrace(tw);

            foreach (var block in Blocks)
            {
                if (block is not ClassMemberBlock)
                    continue;

                WriteBlock(tw, block);
            }

            tw.Indent--;
            WriteClosingBrace(tw);
        }

        var source = sw.ToString();
        SourceCode = source;
        Compile(source, cancellationToken);
        if (IsBuilt)
        {
            FreezeCollections();
        }
    }

    private void ValidateArguments()
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { _outputParameterMetadataName };
        foreach (var argument in Arguments)
        {
            if (names.Add(argument.MetadataName))
                continue;

            throw new TemplateException(string.Equals(argument.MetadataName, _outputParameterMetadataName, StringComparison.Ordinal)
                ? $"The argument '{argument.Name}' has the name of the output parameter."
                : $"The argument '{argument.Name}' is declared more than once.");
        }
    }

    // An assembly that has an alias is only visible through it, and C# requires its declaration before the using directives
    private void WriteExternAliases(IndentedTextWriter writer)
    {
        var aliases = AssemblyReferences
            .Select(reference => reference.Alias)
            .OfType<string>()
            .Where(alias => !string.Equals(alias, "global", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal);
        foreach (var alias in aliases)
        {
            writer.WriteLine("extern alias " + CSharpIdentifier.Escape(alias) + ";");
        }
    }

    private void WriteUsings(IndentedTextWriter writer)
    {
        // A namespace imported by default can also be imported explicitly; emitting it twice would raise CS0105
        var writtenUsings = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < Usings.Count; i++)
        {
            if (writtenUsings.Add(Usings[i]))
            {
                WriteSetting(writer, "using ", Usings[i], ";", _directiveOrigins.GetUsing(i), "[Template.Usings]", i);
            }
        }
    }

    private void WriteClassDeclaration(IndentedTextWriter writer)
    {
        var hasBaseClass = !string.IsNullOrEmpty(BaseClassFullTypeName);
        writer.WriteLine("public class " + ClassName + (hasBaseClass || ImplementedInterfaces.Count > 0 ? " :" : ""));
        writer.Indent++;
        if (hasBaseClass)
        {
            WriteSetting(writer, "", BaseClassFullTypeName!, ImplementedInterfaces.Count > 0 ? "," : "", _directiveOrigins.BaseClass, "[Template.BaseClassFullTypeName]", index: 0);
        }

        for (var i = 0; i < ImplementedInterfaces.Count; i++)
        {
            WriteSetting(writer, "", ImplementedInterfaces[i], i < ImplementedInterfaces.Count - 1 ? "," : "", _directiveOrigins.GetInterface(i), "[Template.ImplementedInterfaces]", i);
        }

        writer.Indent--;
    }

    /// <summary>
    /// Writes a line that holds a value of a directive or of the application. An error in this line is reported at the position
    /// of the value in the template, or in a file named after the property that the application set, on the line of its index.
    /// </summary>
    private void WriteSetting(IndentedTextWriter writer, string prefix, string value, string suffix, DirectiveValue? origin, string propertyName, int index)
    {
        var codeOffset = GetIndentLength(writer) + prefix.Length;
        if (origin is var (directive, textOffset))
        {
            writer.WriteLineNoTabs(CreateLineDirective(GetPosition(directive, textOffset), GetPosition(directive, textOffset + value.Length), codeOffset, GetLineDirectiveFileName()));
        }
        else
        {
            writer.WriteLineNoTabs(CreateLineDirective(new TextPosition(index + 1, 1, 0), new TextPosition(index + 1, value.Length + 1, value.Length), codeOffset, propertyName));
        }

        writer.WriteLine(prefix + value + suffix);
        writer.WriteLineNoTabs("#line default");
    }

    private void WriteBlock(IndentedTextWriter writer, TemplateBlock block)
    {
        var code = block.BuildCode();

        // A block that the application added to the list has no position
        if (code.Length > 0 && block.Start.Line > 0 && block.GetCodeMapping(code) is { } mapping)
        {
            var start = GetPosition(block, mapping.TextOffset);
            var end = GetPosition(block, mapping.TextOffset + mapping.Length);
            writer.WriteLineNoTabs(CreateLineDirective(start, end, GetIndentLength(writer) + mapping.CodeOffset, GetLineDirectiveFileName()));
            writer.WriteLine(code);
            writer.WriteLineNoTabs("#line default");
            return;
        }

        writer.WriteLine(code);
    }

    // When a block does not close a brace, the compiler reports it at the end of the code: map it to the end of the template
    private void WriteClosingBrace(IndentedTextWriter writer)
    {
        if (_endPosition.Line is 0)
        {
            writer.WriteLine("}");
            return;
        }

        writer.WriteLineNoTabs(CreateLineDirective(_endPosition, _endPosition, MaxLineDirectiveColumn, GetLineDirectiveFileName()));
        writer.WriteLine("}");
        writer.WriteLineNoTabs("#line default");
    }

    private static int GetIndentLength(IndentedTextWriter writer) => writer.Indent * IndentedTextWriter.DefaultTabString.Length;

    /// <summary>Creates a directive that maps the next line, from its character <paramref name="codeOffset"/>, to a span of a file. The characters before it are mapped to the whole span.</summary>
    private static string CreateLineDirective(TextPosition start, TextPosition end, int codeOffset, string fileName)
    {
        // A wrong column in a diagnostic is better than a template that cannot be compiled
        var startLine = Math.Min(start.Line, MaxLineDirectiveLine);
        var endLine = Math.Min(end.Line, MaxLineDirectiveLine);
        var startColumn = Math.Min(start.Column, MaxLineDirectiveColumn);
        var endColumn = Math.Min(startLine == endLine ? Math.Max(end.Column, start.Column + 1) : end.Column, MaxLineDirectiveColumn);

        // The compiler rejects 0, which is the default: the code starts at the beginning of the line
        var offset = codeOffset <= 0 ? "" : string.Create(CultureInfo.InvariantCulture, $" {Math.Min(codeOffset, MaxLineDirectiveColumn)}");
        return string.Create(CultureInfo.InvariantCulture, $"#line ({startLine}, {startColumn}) - ({endLine}, {endColumn}){offset} \"{fileName}\"");
    }

    /// <summary>
    /// Gets the file name of the <c>#line</c> directives. It has no escape sequence, so the characters that would end it are
    /// replaced. <see cref="FormatDiagnostic"/> restores them.
    /// </summary>
    private string GetLineDirectiveFileName()
    {
        const char Placeholder = '\uFFFD';
        var fileName = SourceFileName ?? string.Empty;
        return fileName.AsSpan().ContainsAny(LineDirectiveFileNameTerminators)
            ? string.Create(fileName.Length, fileName, static (span, fileName) => fileName.AsSpan().ReplaceAny(span, LineDirectiveFileNameTerminators, Placeholder))
            : fileName;
    }

    private string FormatDiagnostic(Diagnostic diagnostic)
    {
        var text = diagnostic.ToString();
        var fileName = GetLineDirectiveFileName();
        return !string.Equals(fileName, SourceFileName, StringComparison.Ordinal) && text.StartsWith(fileName + "(", StringComparison.Ordinal)
            ? SourceFileName + text[fileName.Length..]
            : text;
    }

    private static TextPosition GetPosition(TemplateBlock block, int textOffset)
    {
        // A derived template can create a block with another text than the one of the template
        if (textOffset <= 0 || block.Span.Length != block.Text.Length)
            return block.Start;

        if (textOffset >= block.Text.Length)
            return block.End;

        var tracker = new TextPositionTracker(block.Start);
        tracker.Advance(block.Text.AsSpan(0, textOffset));
        return tracker.Current;
    }

    /// <summary>Creates the exception of a setting that is not valid, with the position of the directive it comes from, if any, in the format of the C# compiler.</summary>
    private TemplateException CreateSettingException(DirectiveBlock? directive, string message, Exception innerException)
    {
        var prefix = SourceFileName;
        if (directive is { Start.Line: > 0 })
        {
            var position = GetPosition(directive, directive.Text.Length - directive.Text.AsSpan().TrimStart().Length);
            prefix = string.Create(CultureInfo.InvariantCulture, $"{prefix}({position.Line},{position.Column})");
        }

        return new TemplateException(string.IsNullOrEmpty(prefix) ? message : prefix + ": error: " + message, innerException);
    }

    private static bool IsFileException(Exception exception)
        => exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException;

    private void ApplyDirectives()
    {
        var origins = new DirectiveOrigins();
        _directiveOrigins = origins;
        foreach (var directive in Blocks.OfType<DirectiveBlock>())
        {
            var usingCount = Usings.Count;
            var interfaceCount = ImplementedInterfaces.Count;
            var assemblyReferenceCount = AssemblyReferences.Count;
            var includedSourceFileCount = IncludedSourceFiles.Count;
            var baseClass = BaseClassFullTypeName;

            try
            {
                directive.ApplyDirective();
            }
            catch (Exception ex) when (ex is ArgumentException or TemplateException)
            {
                throw CreateSettingException(directive, ex.Message, ex);
            }

            // The value comes last in the text of the directive, before spaces
            var valueOffset = Math.Max(directive.Text.LastIndexOf(directive.Value, StringComparison.Ordinal), 0);
            for (var i = usingCount; i < Usings.Count; i++)
            {
                origins.Usings[i] = FindValue(Usings[i], valueOffset);
            }

            // A directive adds its interfaces in the order of its text, and the name of one can start with the name of another
            var interfaceOffset = valueOffset;
            for (var i = interfaceCount; i < ImplementedInterfaces.Count; i++)
            {
                var value = FindValue(ImplementedInterfaces[i], interfaceOffset);
                origins.Interfaces[i] = value;
                interfaceOffset = Math.Min(value.TextOffset + ImplementedInterfaces[i].Length, directive.Text.Length);
            }

            foreach (var reference in AssemblyReferences.Skip(assemblyReferenceCount))
            {
                origins.Files[reference] = directive;
            }

            foreach (var file in IncludedSourceFiles.Skip(includedSourceFileCount))
            {
                origins.Files[file] = directive;
            }

            if (BaseClassFullTypeName is not null && !ReferenceEquals(baseClass, BaseClassFullTypeName))
            {
                origins.BaseClass = FindValue(BaseClassFullTypeName, valueOffset);
            }

            DirectiveValue FindValue(string value, int startIndex) => new(directive, Math.Max(directive.Text.IndexOf(value, startIndex, StringComparison.Ordinal), 0));
        }
    }

    /// <summary>A value that a directive adds to the settings of the template, at an offset of the text of the directive.</summary>
    private readonly record struct DirectiveValue(DirectiveBlock Directive, int TextOffset);

    /// <summary>The directives that the settings of the build come from. A setting that is not listed comes from the application.</summary>
    private sealed class DirectiveOrigins
    {
        public Dictionary<int, DirectiveValue> Usings { get; } = [];
        public Dictionary<int, DirectiveValue> Interfaces { get; } = [];
        public Dictionary<object, DirectiveBlock> Files { get; } = new(ReferenceEqualityComparer.Instance);
        public DirectiveValue? BaseClass { get; set; }

        public DirectiveValue? GetUsing(int index) => Usings.TryGetValue(index, out var value) ? value : null;
        public DirectiveValue? GetInterface(int index) => Interfaces.TryGetValue(index, out var value) ? value : null;
    }

    private DirectiveState CaptureDirectiveState()
    {
        return new DirectiveState
        {
            Usings = [.. Usings],
            ImplementedInterfaces = [.. ImplementedInterfaces],
            AssemblyReferences = [.. AssemblyReferences],
            IncludedSourceFiles = [.. IncludedSourceFiles],
            BaseClassFullTypeName = BaseClassFullTypeName,
        };
    }

    private void RestoreDirectiveState(DirectiveState state)
    {
        Usings.Clear();
        Usings.AddRange(state.Usings);

        ImplementedInterfaces.Clear();
        ImplementedInterfaces.AddRange(state.ImplementedInterfaces);

        AssemblyReferences.Clear();
        AssemblyReferences.AddRange(state.AssemblyReferences);

        IncludedSourceFiles.Clear();
        IncludedSourceFiles.AddRange(state.IncludedSourceFiles);

        // The field, not the property: an override of Compile can fail once the template is built
        _baseClassFullTypeName = state.BaseClassFullTypeName;
    }

    /// <summary>Snapshot of everything <see cref="ApplyDirectives"/> mutates, so a failed build can be rolled back.</summary>
    private sealed class DirectiveState
    {
        public required string[] Usings { get; init; }
        public required string[] ImplementedInterfaces { get; init; }
        public required AssemblyReference[] AssemblyReferences { get; init; }
        public required FileReference[] IncludedSourceFiles { get; init; }
        public required string? BaseClassFullTypeName { get; init; }
    }

    /// <summary>Creates a text block for text content.</summary>
    /// <param name="text">The text content.</param>
    /// <param name="index">The block index.</param>
    /// <returns>A new <see cref="TextBlock"/> instance.</returns>
    protected virtual TextBlock CreateTextBlock(string text, int index)
    {
        return new TextBlock(this, text, index);
    }

    /// <summary>Creates a code block for executable code.</summary>
    /// <param name="text">The code content.</param>
    /// <param name="index">The block index.</param>
    /// <returns>A new <see cref="CodeBlock"/> instance.</returns>
    protected virtual CodeBlock CreateCodeBlock(string text, int index)
    {
        return new CodeBlock(this, text, index);
    }

    /// <summary>Creates a code block for an evaluation expression.</summary>
    /// <param name="text">The expression content.</param>
    /// <param name="index">The block index.</param>
    /// <returns>A new <see cref="CodeBlock"/> instance.</returns>
    protected virtual CodeBlock CreateCodeExpressionBlock(string text, int index)
    {
        return new CodeBlock(this, text, index, isExpression: true);
    }

    /// <summary>Creates a class member block for class-level members.</summary>
    /// <param name="text">The member content.</param>
    /// <param name="index">The block index.</param>
    /// <returns>A new <see cref="ClassMemberBlock"/> instance.</returns>
    protected virtual ClassMemberBlock CreateClassMemberBlock(string text, int index)
    {
        return new ClassMemberBlock(this, text, index);
    }

    /// <summary>Creates a directive block.</summary>
    /// <param name="text">The directive content without the directive marker.</param>
    /// <param name="name">The directive name.</param>
    /// <param name="value">The directive value.</param>
    /// <param name="index">The block index.</param>
    /// <returns>A new <see cref="DirectiveBlock"/> instance.</returns>
    protected virtual DirectiveBlock CreateDirectiveBlock(string text, string name, string value, int index)
    {
        return new DirectiveBlock(this, text, index, name, value);
    }

    private void FreezeCollections()
    {
        Arguments.Freeze();
        Usings.Freeze();
        ImplementedInterfaces.Freeze();
        AssemblyReferences.Freeze();
        IncludedSourceFiles.Freeze();
        Blocks.Freeze();
    }

    protected virtual CSharpParseOptions CreateParseOptions()
    {
        return CSharpParseOptions.Default
            .WithLanguageVersion(LanguageVersion.Latest)
            .WithPreprocessorSymbols(Debug ? "DEBUG" : "RELEASE");
    }

    /// <summary>Creates a syntax tree from the generated source code.</summary>
    /// <param name="source">The C# source code.</param>
    /// <param name="cancellationToken">A cancellation token to observe.</param>
    /// <returns>A syntax tree for compilation.</returns>
    protected virtual SyntaxTree CreateSyntaxTree(string source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        return CSharpSyntaxTree.ParseText(source, CreateParseOptions(), cancellationToken: cancellationToken);
    }

    /// <summary>Creates a syntax tree from an included source file.</summary>
    /// <param name="sourcePath">The path to the C# source file.</param>
    /// <param name="cancellationToken">A cancellation token to observe.</param>
    /// <returns>A syntax tree for compilation.</returns>
    protected virtual SyntaxTree CreateIncludedSyntaxTree(string sourcePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var source = SourceText.From(File.ReadAllText(sourcePath), Encoding.UTF8);
        return CSharpSyntaxTree.ParseText(source, CreateParseOptions(), sourcePath, cancellationToken: cancellationToken);
    }

    /// <summary>Creates the list of assembly references for compilation.</summary>
    /// <returns>An array of metadata references.</returns>
    protected virtual MetadataReference[] CreateReferences()
    {
        var references = new List<AssemblyReference>();
        if (OutputType is not null)
        {
            references.AddRange(GetReferencedTypes(OutputType).Select(AssemblyReference.From));
        }

        references.AddRange(AssemblyReferences);

        var frameworkPaths = FrameworkReferences.Value.Select(reference => reference.Display).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. FrameworkReferences.Value,
            .. references
                .Where(reference => reference.Alias is not null || !frameworkPaths.Contains(reference.Path))
                .DistinctBy(reference => (reference.Path, reference.Alias))
                .Select(CreateMetadataReference),
        ];
    }

    private static MetadataReference[] CreateFrameworkReferences()
    {
        Assembly[] assemblies =
        [
            typeof(object).Assembly,
            typeof(Template).Assembly,
            // Require to use dynamic keyword
            typeof(DynamicAttribute).Assembly,
            typeof(Microsoft.CSharp.RuntimeBinder.CSharpArgumentInfo).Assembly,
            typeof(DynamicObject).Assembly,
            typeof(System.Linq.Expressions.ExpressionType).Assembly,
            // Types of the namespaces imported by default that are not defined in System.Private.CoreLib
            typeof(Enumerable).Assembly,
            Assembly.Load(new AssemblyName("System.Collections")),
            typeof(Uri).Assembly,
            typeof(Console).Assembly,
            Assembly.Load(new AssemblyName("mscorlib")),
            Assembly.Load(new AssemblyName("System.Runtime")),
            Assembly.Load(new AssemblyName("System.Dynamic.Runtime")),
            Assembly.Load(new AssemblyName("netstandard")),
        ];

        return [.. assemblies.Select(assembly => assembly.Location).Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path))];
    }

    /// <summary>Gets a type and its generic arguments, which can come from other assemblies than the type.</summary>
    private static IEnumerable<Type> GetReferencedTypes(Type type)
    {
        yield return type;

        var elementType = type;
        while (elementType.HasElementType)
        {
            elementType = elementType.GetElementType()!;
        }

        foreach (var genericArgument in elementType.GetGenericArguments())
        {
            foreach (var referencedType in GetReferencedTypes(genericArgument))
            {
                yield return referencedType;
            }
        }
    }

    // The file is read for each build, as it can change while the application runs
    private PortableExecutableReference CreateMetadataReference(AssemblyReference reference)
    {
        var properties = MetadataReferenceProperties.Assembly;
        if (reference.Alias is not null)
        {
            properties = properties.WithAliases([reference.Alias]);
        }

        try
        {
            if (reference.Assembly is not null || _referencedFiles is not { } files)
                return MetadataReference.CreateFromFile(reference.Path, properties);

            // The compiler and the load context must use the same content
            var path = Path.GetFullPath(reference.Path);
            if (!files.TryGetValue(path, out var file))
            {
                file = new ReferencedFile(path);
                file.Read();
                files.Add(path, file);
            }

            return MetadataReference.CreateFromImage(file.Image, properties, documentation: null, reference.Path);
        }
        catch (Exception ex) when (IsFileException(ex))
        {
            throw CreateSettingException(_directiveOrigins.Files.GetValueOrDefault(reference), $"The assembly '{reference.Path}' cannot be read: {ex.Message}", ex);
        }
    }

    private SyntaxTree CreateIncludedSyntaxTree(FileReference file, CancellationToken cancellationToken)
    {
        try
        {
            return CreateIncludedSyntaxTree(file.Path, cancellationToken);
        }
        catch (Exception ex) when (IsFileException(ex))
        {
            throw CreateSettingException(_directiveOrigins.Files.GetValueOrDefault(file), $"The file '{file.Path}' cannot be read: {ex.Message}", ex);
        }
    }

    /// <summary>Creates a C# compilation from the syntax tree.</summary>
    /// <param name="syntaxTree">The syntax tree to compile.</param>
    /// <returns>A C# compilation instance.</returns>
    protected virtual CSharpCompilation CreateCompilation(SyntaxTree syntaxTree)
    {
        ArgumentNullException.ThrowIfNull(syntaxTree);

        var assemblyName = "Template_" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N");
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithDeterministic(deterministic: true)
            .WithOptimizationLevel(Debug ? OptimizationLevel.Debug : OptimizationLevel.Release)
            .WithPlatform(Platform.AnyCpu);

        var compilation = CSharpCompilation.Create(assemblyName,
            [syntaxTree],
            CreateReferences(),
            options);

        return compilation;
    }

    /// <summary>Creates emit options for the compilation.</summary>
    /// <returns>Emit options for the compiler.</returns>
    protected virtual EmitOptions CreateEmitOptions()
    {
        return new EmitOptions()
            .WithDebugInformationFormat(DebugInformationFormat.PortablePdb);
    }

    /// <summary>Compiles the source code into an assembly.</summary>
    /// <param name="source">The C# source code to compile.</param>
    /// <param name="cancellationToken">A cancellation token to observe.</param>
    protected virtual void Compile(string source, CancellationToken cancellationToken)
    {
        var syntaxTree = CreateSyntaxTree(source, cancellationToken);
        var compilation = CreateCompilation(syntaxTree);
        if (IncludedSourceFiles.Count > 0)
        {
            compilation = compilation.AddSyntaxTrees(IncludedSourceFiles.Select(file => CreateIncludedSyntaxTree(file, cancellationToken)));
        }

        using var dllStream = new MemoryStream();
        using var pdbStream = new MemoryStream();
        var emitResult = compilation.Emit(dllStream, pdbStream, options: CreateEmitOptions(), cancellationToken: cancellationToken);
        if (!emitResult.Success)
        {
            throw new TemplateException("Template file is not valid." + Environment.NewLine + string.Join(Environment.NewLine, emitResult.Diagnostics.Select(FormatDiagnostic)));
        }

        dllStream.Seek(0, SeekOrigin.Begin);
        pdbStream.Seek(0, SeekOrigin.Begin);

        var assembly = LoadAssembly(dllStream, pdbStream);
        var runMethodInfo = FindMethod(assembly);
        if (runMethodInfo is null)
        {
            throw new TemplateException("Run method not found in the generated assembly.");
        }

        // Publish last: a thread observing IsBuilt must also observe everything written above.
        Volatile.Write(ref _runMethodInfo, runMethodInfo);
    }

    /// <summary>Creates the load context the compiled template is loaded into.</summary>
    /// <returns>A new load context. It should be collectible, otherwise the compiled template can never be unloaded.</returns>
    /// <remarks>
    /// The default context finds the assemblies of <see cref="AssemblyReferences"/>: the loaded assemblies that the application added,
    /// or the files of the other references when nothing else provides the assembly, <see cref="AppDomain.AssemblyResolve"/> included.
    /// </remarks>
    protected virtual AssemblyLoadContext CreateAssemblyLoadContext()
    {
        // The types of the arguments must be the types of the application, even when it references their assembly by path
        var types = Arguments.Select(argument => argument.Type).Append(OutputType).OfType<Type>().SelectMany(GetReferencedTypes);
        var assemblies = AssemblyReferences.Select(reference => reference.Assembly).OfType<Assembly>()
            .Concat(types.Select(type => type.Assembly))
            .Append(typeof(Template).Assembly)
            .Distinct();

        // The compiler does not read a file when a derived class creates the references, or when the framework provides it.
        // The current directory can change between the build and the first use of an assembly.
        var files = AssemblyReferences
            .Where(reference => reference.Assembly is null)
            .Select(reference => Path.GetFullPath(reference.Path))
            .Distinct(StringComparer.Ordinal)
            .Select(path => _referencedFiles?.GetValueOrDefault(path) ?? new ReferencedFile(path));
        return new TemplateAssemblyLoadContext(GetAssemblyLoadContextName(), [.. assemblies], [.. files]);
    }

    private string GetAssemblyLoadContextName()
    {
        var name = "Meziantou.Framework.Templating." + ClassName;
        return SourceFileName is null ? name : name + " (" + SourceFileName + ")";
    }

    /// <summary>Loads an assembly from memory streams.</summary>
    /// <param name="peStream">The stream containing the assembly.</param>
    /// <param name="pdbStream">The stream containing debug symbols.</param>
    /// <returns>The loaded assembly.</returns>
    /// <remarks>
    /// The assembly is loaded in the load context created by <see cref="CreateAssemblyLoadContext"/>, so that
    /// <see cref="Dispose()"/> can unload it. Loading it in the default context instead, for instance with
    /// <see cref="Assembly.Load(byte[], byte[])"/>, keeps it in memory for the lifetime of the process.
    /// </remarks>
    protected virtual Assembly LoadAssembly(MemoryStream peStream, MemoryStream pdbStream)
    {
        var loadContext = _assemblyLoadContext ??= CreateAssemblyLoadContext();
        return loadContext.LoadFromStream(peStream, pdbStream);
    }

    /// <summary>Finds the Run method in the compiled assembly.</summary>
    /// <param name="assembly">The compiled assembly.</param>
    /// <returns>The Run method information.</returns>
    protected virtual MethodInfo FindMethod(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var type = assembly.GetType(ClassName)
            ?? throw new TemplateException($"Type '{ClassName}' was not found in the generated assembly.");

        // A class member block can declare its own overload of the run method, which makes
        // Type.GetMethod(name) throw AmbiguousMatchException. Identify the generated one by its
        // first parameter instead: it is always the output parameter.
        var methodInfo = Array.Find(
            type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly),
            IsRunMethod)
            ?? throw new TemplateException($"Method '{RunMethodName}' was not found in the generated assembly.");

        return methodInfo;

        bool IsRunMethod(MethodInfo method)
        {
            if (!string.Equals(method.Name, RunMethodName, StringComparison.Ordinal))
                return false;

            var parameters = method.GetParameters();
            return parameters.Length > 0 && string.Equals(parameters[0].Name, _outputParameterMetadataName, StringComparison.Ordinal);
        }
    }

    /// <summary>Creates a string writer for capturing template output.</summary>
    /// <returns>A new string writer instance.</returns>
    protected virtual StringWriter CreateStringWriter()
    {
        return new StringWriter();
    }

    /// <summary>Creates an output object for the template.</summary>
    /// <param name="writer">The text writer to write output to.</param>
    /// <returns>An output object.</returns>
    protected virtual object CreateOutput(TextWriter writer)
    {
        return new Output(this, writer);
    }

    /// <summary>Executes the template with the specified parameters and returns the result.</summary>
    /// <param name="parameters">The parameter values to pass to the template.</param>
    /// <returns>The generated text from the template.</returns>
    public string Run(params object?[] parameters)
    {
        using var writer = CreateStringWriter();
        Run(writer, parameters);
        return writer.ToString();
    }

    /// <summary>Executes the template with the specified parameters and writes the result to a text writer.</summary>
    /// <param name="writer">The text writer to write the output to.</param>
    /// <param name="parameters">The parameter values to pass to the template.</param>
    public virtual void Run(TextWriter writer, params object?[] parameters)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (!IsBuilt)
        {
            Build(CancellationToken.None);
        }

        var p = CreateMethodParameters(writer, parameters);
        InvokeRunMethod(p);
    }

    /// <summary>Creates the method parameters for template execution.</summary>
    /// <param name="writer">The text writer for output.</param>
    /// <param name="parameters">The template parameter values.</param>
    /// <returns>An array of method parameters.</returns>
    protected virtual object[] CreateMethodParameters(TextWriter writer, object?[]? parameters)
    {
        var p = new object[parameters?.Length + 1 ?? 1];
        p[0] = CreateOutput(writer);
        parameters?.CopyTo(p, 1);
        return p;
    }

    /// <summary>Executes the template with named parameters and returns the result.</summary>
    /// <param name="parameters">A dictionary of parameter names and values.</param>
    /// <returns>The generated text from the template.</returns>
    [OverloadResolutionPriority(1)] // Dictionary<,> implements the two interfaces
    public string Run(IReadOnlyDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        using var writer = CreateStringWriter();
        Run(writer, parameters);
        return writer.ToString();
    }

    /// <summary>Executes the template with named parameters and writes the result to a text writer.</summary>
    /// <param name="writer">The text writer to write the output to.</param>
    /// <param name="parameters">A dictionary of parameter names and values.</param>
    [OverloadResolutionPriority(1)]
    public virtual void Run(TextWriter writer, IReadOnlyDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(writer);

        ArgumentNullException.ThrowIfNull(parameters);

        var p = CreateMethodParameters(writer, parameters);
        InvokeRunMethod(p);
    }

    /// <summary>Executes the template with named parameters and returns the result.</summary>
    /// <param name="parameters">A dictionary of parameter names and values.</param>
    /// <returns>The generated text from the template.</returns>
    public string Run(IDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        // The wrapper keeps the comparer of the dictionary, which a copy would not
        return Run(new ReadOnlyDictionary<string, object?>(parameters));
    }

    /// <summary>Executes the template with named parameters and writes the result to a text writer.</summary>
    /// <param name="writer">The text writer to write the output to.</param>
    /// <param name="parameters">A dictionary of parameter names and values.</param>
    public void Run(TextWriter writer, IDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        Run(writer, new ReadOnlyDictionary<string, object?>(parameters));
    }

    // The runtime binder ignores OverloadResolutionPriorityAttribute: without the overloads that take a Dictionary<,>, a call that
    // has a dynamic argument is ambiguous

    /// <summary>Executes the template with named parameters and returns the result.</summary>
    /// <param name="parameters">A dictionary of parameter names and values.</param>
    /// <returns>The generated text from the template.</returns>
    public string Run(Dictionary<string, object?> parameters)
        => Run((IReadOnlyDictionary<string, object?>)parameters);

    /// <summary>Executes the template with named parameters and writes the result to a text writer.</summary>
    /// <param name="writer">The text writer to write the output to.</param>
    /// <param name="parameters">A dictionary of parameter names and values.</param>
    public void Run(TextWriter writer, Dictionary<string, object?> parameters)
        => Run(writer, (IReadOnlyDictionary<string, object?>)parameters);

    /// <summary>Executes the template with an object as its only positional parameter and returns the result.</summary>
    /// <param name="parameter">The value of the first argument of the template. To use its members as named parameters, convert it to <see cref="IDictionary{TKey, TValue}"/>.</param>
    /// <returns>The generated text from the template.</returns>
    public string Run(ExpandoObject? parameter)
        => Run([parameter]);

    /// <summary>Executes the template with an object as its only positional parameter and writes the result to a text writer.</summary>
    /// <param name="writer">The text writer to write the output to.</param>
    /// <param name="parameter">The value of the first argument of the template. To use its members as named parameters, convert it to <see cref="IDictionary{TKey, TValue}"/>.</param>
    public void Run(TextWriter writer, ExpandoObject? parameter)
        => Run(writer, [parameter]);

    /// <summary>Creates the method parameters for template execution with named parameters.</summary>
    /// <param name="writer">The text writer for output.</param>
    /// <param name="parameters">A dictionary of parameter names and values.</param>
    /// <returns>An array of method parameters.</returns>
    /// <exception cref="TemplateException"><see cref="ThrowOnMissingArgument" /> is <see langword="true" /> and an argument has no value in <paramref name="parameters" />.</exception>
    protected virtual object?[] CreateMethodParameters(TextWriter writer, IReadOnlyDictionary<string, object?> parameters)
    {
        if (!IsBuilt)
        {
            Build(CancellationToken.None);
        }

        var parameterInfos = Volatile.Read(ref _runMethodInfo)!.GetParameters();
        var p = new object?[parameterInfos.Length];
        foreach (var pi in parameterInfos)
        {
            if (string.Equals(pi.Name, _outputParameterMetadataName, StringComparison.Ordinal))
            {
                p[pi.Position] = CreateOutput(writer);
            }
            else if (TryGetValue(parameters, pi.Name!, out var value))
            {
                p[pi.Position] = value;
            }
            else if (ThrowOnMissingArgument)
            {
                throw new TemplateException($"No value was provided for the argument '{pi.Name}'.");
            }
        }

        return p;
    }

    private bool TryGetValue(IReadOnlyDictionary<string, object?> parameters, string metadataName, out object? value)
    {
        if (parameters.TryGetValue(metadataName, out value) || parameters.TryGetValue("@" + metadataName, out value))
            return true;

        // C# ignores the formatting characters of the names
        var argument = Arguments.FirstOrDefault(argument => string.Equals(argument.MetadataName, metadataName, StringComparison.Ordinal));
        return argument is not null && !string.Equals(argument.Name, metadataName, StringComparison.Ordinal) && parameters.TryGetValue(argument.Name, out value);
    }

    /// <summary>Invokes the compiled Run method with the specified parameters.</summary>
    /// <param name="p">The method parameters.</param>
    protected virtual void InvokeRunMethod(object?[] p)
    {
        if (!IsBuilt)
        {
            Build(CancellationToken.None);
        }

        Volatile.Read(ref _runMethodInfo)!.Invoke(null, p);
    }

    /// <summary>Unloads the assembly the template was compiled into.</summary>
    /// <remarks>
    /// The assembly is unloaded once nothing references it anymore, which includes any object the
    /// template created. A disposed template cannot be built or run again.
    /// </remarks>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the resources used by the template.</summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
            return;

        // Take the build lock so the assembly is not unloaded while a concurrent build is loading it.
        lock (_buildLock)
        {
            if (_disposed)
                return;

            Volatile.Write(ref _runMethodInfo, null);
            Volatile.Write(ref _disposed, true);

            var loadContext = _assemblyLoadContext;
            _assemblyLoadContext = null;
            if (loadContext?.IsCollectible is true)
            {
                loadContext.Unload();
            }
        }
    }
}
