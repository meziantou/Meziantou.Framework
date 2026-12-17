using System.Globalization;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>The result of the preprocessing of a shader.</summary>
internal sealed class GlslPreprocessedShader
{
    public required List<GlslToken> Tokens { get; init; }

    public required int Version { get; init; }

    /// <summary>The extensions enabled by <c>#extension</c> directives (GLSL names).</summary>
    public required HashSet<string> EnabledExtensions { get; init; }

    public bool InvariantAll { get; init; }
}

/// <summary>
/// The GLSL ES preprocessor: comments, line continuations, the directives (<c>#version</c>, <c>#define</c>, conditionals,
/// <c>#extension</c>, <c>#line</c>, <c>#pragma</c>, <c>#error</c>) and the expansion of the macros. It also checks the character
/// set of WebGL.
/// </summary>
internal sealed class GlslPreprocessor
{
    private const int MaxExpandedTokens = 1_000_000;
    private const int MaxExpansionDepth = 64;
    private const int MaxExpressionDepth = 256;

    private static readonly string[] ThreeCharPunctuators = ["<<=", ">>="];
    private static readonly string[] TwoCharPunctuators = ["<<", ">>", "<=", ">=", "==", "!=", "&&", "||", "^^", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "##"];

    private readonly GlslDiagnostics _diagnostics;
    private readonly GlslShaderStage _stage;
    private readonly GlslCompileOptions _options;
    private readonly Dictionary<string, Macro> _macros = new(StringComparer.Ordinal);
    private readonly List<GlslToken> _output = [];
    private readonly HashSet<string> _extensions = new(StringComparer.Ordinal);
    private readonly List<ConditionalState> _conditionals = [];
    private List<List<GlslToken>> _lines = [];
    private int _lineIndex;
    private int _lineDelta;
    private int _fileNumber;
    private int _version;
    private bool _versionDecided;
    private bool _sawNonPreprocessorToken;
    private bool _invariantAll;
    private int _expandedTokens;
    private int _expansionDepth;

    private GlslPreprocessor(GlslShaderStage stage, GlslCompileOptions options, GlslDiagnostics diagnostics)
    {
        _stage = stage;
        _options = options;
        _diagnostics = diagnostics;
    }

    private bool IsActive => _conditionals.Count == 0 || _conditionals[^1].Active;

    /// <summary>Preprocesses a shader; stops at the first error (<see cref="GlslCompileException"/>).</summary>
    public static GlslPreprocessedShader Run(string source, GlslShaderStage stage, GlslCompileOptions options, GlslDiagnostics diagnostics)
    {
        var preprocessor = new GlslPreprocessor(stage, options, diagnostics);
        return preprocessor.Process(source);
    }

    private GlslPreprocessedShader Process(string source)
    {
        _lines = Tokenize(source);
        while (_lineIndex < _lines.Count)
        {
            var line = MapLine(_lines[_lineIndex++]);
            if (line.Count > 0 && line[0].Is("#"))
            {
                HandleDirective(line);
                continue;
            }

            if (!IsActive || line.Count == 0)
                continue;

            DecideVersion();
            _sawNonPreprocessorToken = true;
            ExpandLine(line);
        }

        if (_conditionals.Count > 0)
            _diagnostics.Fail(_fileNumber, _conditionals[^1].Line, "#if", "unexpected end of file found in conditional block");

        DecideVersion();
        return new GlslPreprocessedShader
        {
            Tokens = _output,
            Version = _version,
            EnabledExtensions = _extensions,
            InvariantAll = _invariantAll,
        };
    }

    private List<GlslToken> MapLine(List<GlslToken> line)
    {
        if (_lineDelta == 0 && _fileNumber == 0)
            return line;

        var result = new List<GlslToken>(line.Count);
        foreach (var token in line)
        {
            var copy = token;
            copy.Line += _lineDelta;
            copy.File = _fileNumber;
            result.Add(copy);
        }

        return result;
    }

    private void DecideVersion()
    {
        if (_versionDecided)
            return;

        _versionDecided = true;
        if (_version == 0)
            _version = 100;

        DefinePredefined("GL_ES", "1");
        if (_stage == GlslShaderStage.Fragment || _version == 300)
            DefinePredefined("GL_FRAGMENT_PRECISION_HIGH", "1");

        if (_version == 100)
        {
            foreach (var extension in GlslCompiler.Version100Extensions)
            {
                if (_options.IsExtensionEnabled(extension))
                    DefinePredefined(extension, "1");
            }
        }

        _macros["__LINE__"] = new Macro("__LINE__") { Predefined = true, Special = true };
        _macros["__FILE__"] = new Macro("__FILE__") { Predefined = true, Special = true };
        _macros["__VERSION__"] = new Macro("__VERSION__") { Predefined = true, Special = true };
    }

    private void DefinePredefined(string name, string value)
    {
        var macro = new Macro(name) { Predefined = true };
        macro.Body.Add(new GlslToken(GlslTokenKind.Number, value, 0, 0, leadingSpace: false));
        _macros[name] = macro;
    }

    private List<List<GlslToken>> Tokenize(string source)
    {
        var lines = new List<List<GlslToken>>();
        var current = new List<GlslToken>();
        var line = 1;
        var leadingSpace = false;
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '\\')
            {
                if (i + 1 < source.Length && source[i + 1] == '\n')
                {
                    i += 2;
                    line++;
                    continue;
                }

                if (i + 1 < source.Length && source[i + 1] == '\r')
                {
                    i += i + 2 < source.Length && source[i + 2] == '\n' ? 3 : 2;
                    line++;
                    continue;
                }

                _diagnostics.Fail(0, line, "\\", "invalid character");
            }

            if (c is '\n' or '\r')
            {
                i += c == '\r' && i + 1 < source.Length && source[i + 1] == '\n' ? 2 : 1;
                lines.Add(current);
                current = [];
                line++;
                leadingSpace = false;
                continue;
            }

            if (c is ' ' or '\t' or '\v' or '\f')
            {
                leadingSpace = true;
                i++;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] is not '\n' and not '\r')
                    i++;

                leadingSpace = true;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var start = line;
                i += 2;
                var closed = false;
                while (i < source.Length)
                {
                    if (source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/')
                    {
                        i += 2;
                        closed = true;
                        break;
                    }

                    if (source[i] == '\n' || (source[i] == '\r' && (i + 1 >= source.Length || source[i + 1] != '\n')))
                        line++;

                    i++;
                }

                if (!closed)
                    _diagnostics.Fail(0, start, "/*", "unexpected end of file found in comment");

                leadingSpace = true;
                continue;
            }

            int end;
            GlslTokenKind kind;
            if (char.IsAsciiLetter(c) || c == '_')
            {
                end = i + 1;
                while (end < source.Length && (char.IsAsciiLetterOrDigit(source[end]) || source[end] == '_'))
                    end++;

                kind = GlslTokenKind.Identifier;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < source.Length && char.IsAsciiDigit(source[i + 1])))
            {
                end = ScanNumber(source, i);
                kind = GlslTokenKind.Number;
            }
            else
            {
                end = ScanPunctuator(source, i);
                if (end == i)
                {
                    _diagnostics.Fail(0, line, c.ToString(), "invalid character");
                }

                kind = GlslTokenKind.Punctuator;
            }

            current.Add(new GlslToken(kind, kind == GlslTokenKind.Punctuator ? InternPunctuator(source.AsSpan(i, end - i)) : source[i..end], line, 0, leadingSpace));
            leadingSpace = false;
            i = end;
        }

        lines.Add(current);
        return lines;
    }

    private static int ScanNumber(string source, int start)
    {
        var i = start;
        if (source[i] == '0' && i + 1 < source.Length && source[i + 1] is 'x' or 'X')
        {
            i += 2;
            while (i < source.Length && (char.IsAsciiLetterOrDigit(source[i]) || source[i] == '_'))
                i++;

            return i;
        }

        while (i < source.Length)
        {
            var c = source[i];
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '.')
            {
                i++;
                if (c is 'e' or 'E' && i < source.Length && source[i] is '+' or '-' && i + 1 < source.Length && char.IsAsciiDigit(source[i + 1]))
                    i++;

                continue;
            }

            break;
        }

        return i;
    }

    private static int ScanPunctuator(string source, int start)
    {
        var remaining = source.AsSpan(start);
        foreach (var p in ThreeCharPunctuators)
        {
            if (remaining.StartsWith(p, StringComparison.Ordinal))
                return start + 3;
        }

        foreach (var p in TwoCharPunctuators)
        {
            if (remaining.StartsWith(p, StringComparison.Ordinal))
                return start + 2;
        }

        return remaining[0] switch
        {
            '.' or '+' or '-' or '/' or '*' or '%' or '<' or '>' or '[' or ']' or '(' or ')' or '{' or '}' or '^' or '|' or '&' or '~' or '=' or '!' or ':' or ';' or ',' or '?' or '#' => start + 1,
            _ => start,
        };
    }

    private static string InternPunctuator(ReadOnlySpan<char> text)
    {
        foreach (var p in ThreeCharPunctuators)
        {
            if (text.SequenceEqual(p))
                return p;
        }

        foreach (var p in TwoCharPunctuators)
        {
            if (text.SequenceEqual(p))
                return p;
        }

        return text[0] switch
        {
            '.' => ".",
            '+' => "+",
            '-' => "-",
            '/' => "/",
            '*' => "*",
            '%' => "%",
            '<' => "<",
            '>' => ">",
            '[' => "[",
            ']' => "]",
            '(' => "(",
            ')' => ")",
            '{' => "{",
            '}' => "}",
            '^' => "^",
            '|' => "|",
            '&' => "&",
            '~' => "~",
            '=' => "=",
            '!' => "!",
            ':' => ":",
            ';' => ";",
            ',' => ",",
            '?' => "?",
            _ => "#",
        };
    }

    private void HandleDirective(List<GlslToken> line)
    {
        var hash = line[0];
        if (line.Count == 1)
            return;

        var name = line[1];
        if (name.Kind != GlslTokenKind.Identifier)
        {
            if (IsActive)
                _diagnostics.Fail(hash.File, hash.Line, name.Text, "invalid directive name");

            return;
        }

        switch (name.Text)
        {
            case "if":
            case "ifdef":
            case "ifndef":
                {
                    var parentActive = IsActive;
                    var value = false;
                    if (parentActive)
                    {
                        DecideVersion();
                        if (line.Count < 3)
                            _diagnostics.Fail(hash.File, hash.Line, name.Text, "invalid expression");

                        if (name.Text == "if")
                        {
                            value = EvaluateCondition(line, 2);
                        }
                        else
                        {
                            if (line[2].Kind != GlslTokenKind.Identifier)
                                _diagnostics.Fail(hash.File, hash.Line, line[2].Text, "unexpected token");

                            if (line.Count > 3)
                                _diagnostics.Fail(hash.File, hash.Line, line[3].Text, "unexpected token after conditional expression");

                            value = _macros.ContainsKey(line[2].Text) == (name.Text == "ifdef");
                        }
                    }

                    _conditionals.Add(new ConditionalState { ParentActive = parentActive, Active = parentActive && value, Taken = value, Line = hash.Line });
                    return;
                }

            case "elif":
                {
                    if (_conditionals.Count == 0)
                        _diagnostics.Fail(hash.File, hash.Line, "#elif", "#elif without #if");

                    var state = _conditionals[^1];
                    if (state.SawElse)
                        _diagnostics.Fail(hash.File, hash.Line, "#elif", "#elif after #else");

                    if (state.ParentActive && !state.Taken)
                    {
                        if (line.Count < 3)
                            _diagnostics.Fail(hash.File, hash.Line, "#elif", "invalid expression");

                        var value = EvaluateCondition(line, 2);
                        state.Active = value;
                        state.Taken = value;
                    }
                    else
                    {
                        state.Active = false;
                    }

                    return;
                }

            case "else":
                {
                    if (_conditionals.Count == 0)
                        _diagnostics.Fail(hash.File, hash.Line, "#else", "#else without #if");

                    var state = _conditionals[^1];
                    if (state.SawElse)
                        _diagnostics.Fail(hash.File, hash.Line, "#else", "#else after #else");

                    state.SawElse = true;
                    state.Active = state.ParentActive && !state.Taken;
                    state.Taken = true;
                    return;
                }

            case "endif":
                if (_conditionals.Count == 0)
                    _diagnostics.Fail(hash.File, hash.Line, "#endif", "#endif without #if");

                _conditionals.RemoveAt(_conditionals.Count - 1);
                return;
        }

        if (!IsActive)
            return;

        if (name.Text == "version")
        {
            HandleVersion(line);
            return;
        }

        DecideVersion();
        switch (name.Text)
        {
            case "define":
                HandleDefine(line);
                break;

            case "undef":
                if (line.Count < 3 || line[2].Kind != GlslTokenKind.Identifier)
                    _diagnostics.Fail(hash.File, hash.Line, "#undef", "invalid macro name");

                if (_macros.TryGetValue(line[2].Text, out var existing) && existing.Predefined)
                    _diagnostics.Fail(hash.File, hash.Line, line[2].Text, "predefined macro undefined");

                if (line[2].Text.StartsWith("GL_", StringComparison.Ordinal))
                    _diagnostics.Fail(hash.File, hash.Line, line[2].Text, "macro name is reserved");

                if (line.Count > 3)
                    _diagnostics.Fail(hash.File, hash.Line, line[3].Text, "unexpected token after #undef");

                _macros.Remove(line[2].Text);
                break;

            case "line":
                HandleLine(line);
                break;

            case "pragma":
                if (line.Count >= 6 && line[2].Text == "STDGL" && line[3].Text == "invariant" && line[4].Is("(") && line[5].Text == "all")
                    _invariantAll = true;

                break;

            case "extension":
                HandleExtension(line);
                break;

            case "error":
                _diagnostics.Fail(hash.File, hash.Line, "#error", string.Join(' ', line.Skip(2).Select(t => t.Text)));
                break;

            default:
                _diagnostics.Fail(hash.File, hash.Line, name.Text, "invalid directive name");
                break;
        }
    }

    private void HandleVersion(List<GlslToken> line)
    {
        var hash = line[0];
        if (_versionDecided || _output.Count > 0 || _lines.Take(_lineIndex - 1).Any(l => l.Count > 0))
            _diagnostics.Fail(hash.File, hash.Line, "version", "#version directive must occur before anything else, except for comments and white space");

        if (line.Count < 3 || line[2].Kind != GlslTokenKind.Number)
            _diagnostics.Fail(hash.File, hash.Line, "version", "invalid version directive");

        var number = line[2].Text;
        if (number == "100")
        {
            if (line.Count > 3)
                _diagnostics.Fail(hash.File, hash.Line, line[3].Text, "unexpected token after version number");

            _version = 100;
        }
        else if (number == "300")
        {
            if (line.Count < 4 || line[3].Text != "es")
                _diagnostics.Fail(hash.File, hash.Line, number, "invalid version directive: expected 'es'");

            if (line.Count > 4)
                _diagnostics.Fail(hash.File, hash.Line, line[4].Text, "unexpected token after version number");

            if (!_options.IsWebGL2)
                _diagnostics.Fail(hash.File, hash.Line, number, "version number not supported");

            _version = 300;
        }
        else
        {
            _diagnostics.Fail(hash.File, hash.Line, number, "version number not supported");
        }

        DecideVersion();
    }

    private void HandleDefine(List<GlslToken> line)
    {
        var hash = line[0];
        if (line.Count < 3 || line[2].Kind != GlslTokenKind.Identifier)
            _diagnostics.Fail(hash.File, hash.Line, "#define", "invalid macro name");

        var nameToken = line[2];
        var name = nameToken.Text;
        if (_macros.TryGetValue(name, out var existing) && existing.Predefined)
            _diagnostics.Fail(hash.File, hash.Line, name, "predefined macro redefined");

        if (name == "defined" || name.StartsWith("GL_", StringComparison.Ordinal))
            _diagnostics.Fail(hash.File, hash.Line, name, "macro name is reserved");

        if (name.Contains("__", StringComparison.Ordinal))
            _diagnostics.Warning(hash.File, hash.Line, name, "macro name with a double underscore is reserved - unintented behavior is possible");

        var macro = new Macro(name);
        var index = 3;
        if (index < line.Count && line[index].Is("(") && !line[index].LeadingSpace)
        {
            macro.FunctionLike = true;
            index++;
            if (index < line.Count && line[index].Is(")"))
            {
                index++;
            }
            else
            {
                var parameterNames = new HashSet<string>(StringComparer.Ordinal);
                while (true)
                {
                    if (index >= line.Count || line[index].Kind != GlslTokenKind.Identifier)
                        _diagnostics.Fail(hash.File, hash.Line, index < line.Count ? line[index].Text : name, "invalid macro parameter");

                    if (!parameterNames.Add(line[index].Text))
                        _diagnostics.Fail(hash.File, hash.Line, line[index].Text, "macro has duplicate parameter names");

                    macro.Parameters.Add(line[index].Text);
                    index++;
                    if (index < line.Count && line[index].Is(","))
                    {
                        index++;
                        continue;
                    }

                    if (index < line.Count && line[index].Is(")"))
                    {
                        index++;
                        break;
                    }

                    _diagnostics.Fail(hash.File, hash.Line, index < line.Count ? line[index].Text : name, "invalid macro parameter list");
                }
            }
        }

        for (var i = index; i < line.Count; i++)
        {
            var token = line[i];
            if (i == index)
                token.LeadingSpace = false;

            macro.Body.Add(token);
        }

        if (existing is not null && !existing.IsEquivalent(macro))
            _diagnostics.Fail(hash.File, hash.Line, name, "macro redefined");

        _macros[name] = macro;
    }

    private void HandleLine(List<GlslToken> line)
    {
        var hash = line[0];
        var expanded = ExpandIsolated(line.Skip(2).ToList());
        if (expanded.Count is 0 or > 2)
            _diagnostics.Fail(hash.File, hash.Line, "#line", "invalid line directive");

        if (!TryParseInteger(expanded[0].Text, out var lineNumber) || lineNumber < 0 || lineNumber > int.MaxValue / 2)
            _diagnostics.Fail(hash.File, hash.Line, expanded[0].Text, "invalid line number");

        long fileNumber = _fileNumber;
        if (expanded.Count == 2 && (!TryParseInteger(expanded[1].Text, out fileNumber) || fileNumber < 0 || fileNumber > int.MaxValue / 2))
            _diagnostics.Fail(hash.File, hash.Line, expanded[1].Text, "invalid file number");

        // The next line has the given number
        var physicalLine = hash.Line - _lineDelta;
        _lineDelta = (int)lineNumber - (physicalLine + 1);
        _fileNumber = (int)fileNumber;
    }

    private void HandleExtension(List<GlslToken> line)
    {
        var hash = line[0];
        if (line.Count != 5 || line[2].Kind != GlslTokenKind.Identifier || !line[3].Is(":") || line[4].Kind != GlslTokenKind.Identifier)
            _diagnostics.Fail(hash.File, hash.Line, "#extension", "invalid extension directive");

        if (_sawNonPreprocessorToken && _version == 300)
            _diagnostics.Fail(hash.File, hash.Line, "#extension", "extension directive must occur before any non-preprocessor tokens in ESSL3");

        var name = line[2].Text;
        var behavior = line[4].Text;
        if (behavior is not ("require" or "enable" or "warn" or "disable"))
            _diagnostics.Fail(hash.File, hash.Line, behavior, "invalid extension behavior");

        if (name == "all")
        {
            if (behavior is "require" or "enable")
                _diagnostics.Fail(hash.File, hash.Line, behavior, "extension 'all' cannot have 'require' or 'enable' behavior");

            if (behavior == "disable")
                _extensions.Clear();

            return;
        }

        var supported = _version == 100 && Array.IndexOf(GlslCompiler.Version100Extensions, name) >= 0 && _options.IsExtensionEnabled(name);
        if (!supported)
        {
            if (behavior == "require")
                _diagnostics.Fail(hash.File, hash.Line, name, "extension is not supported");

            if (behavior != "disable")
                _diagnostics.Warning(hash.File, hash.Line, name, "extension is not supported");

            return;
        }

        if (behavior == "disable")
            _extensions.Remove(name);
        else
            _extensions.Add(name);
    }

    private void ExpandLine(List<GlslToken> line)
    {
        var expander = new Expander(this, line, pullLines: true);
        expander.ExpandAll(_output);
    }

    private List<GlslToken> ExpandIsolated(List<GlslToken> tokens)
    {
        var result = new List<GlslToken>();
        var expander = new Expander(this, tokens, pullLines: false);
        expander.ExpandAll(result);
        return result;
    }

    /// <summary>Gets the next line of text for a macro invocation that spans several lines (null at a directive or at the end).</summary>
    private List<GlslToken>? PullLine()
    {
        while (_lineIndex < _lines.Count)
        {
            var line = _lines[_lineIndex];
            if (line.Count > 0 && line[0].Is("#"))
                return null;

            _lineIndex++;
            if (line.Count > 0)
                return MapLine(line);
        }

        return null;
    }

    private bool EvaluateCondition(List<GlslToken> line, int start)
    {
        var hash = line[0];

        // Replace the defined operators before the expansion
        var tokens = new List<GlslToken>();
        for (var i = start; i < line.Count; i++)
        {
            var token = line[i];
            if (token.Kind == GlslTokenKind.Identifier && token.Text == "defined")
            {
                string? name = null;
                if (i + 1 < line.Count && line[i + 1].Kind == GlslTokenKind.Identifier)
                {
                    name = line[i + 1].Text;
                    i++;
                }
                else if (i + 3 < line.Count && line[i + 1].Is("(") && line[i + 2].Kind == GlslTokenKind.Identifier && line[i + 3].Is(")"))
                {
                    name = line[i + 2].Text;
                    i += 3;
                }

                if (name is null)
                    _diagnostics.Fail(hash.File, hash.Line, "defined", "invalid use of the defined operator");

                tokens.Add(new GlslToken(GlslTokenKind.Number, _macros.ContainsKey(name) ? "1" : "0", token.Line, token.File, token.LeadingSpace));
                continue;
            }

            tokens.Add(token);
        }

        var expanded = ExpandIsolated(tokens);
        var parser = new ConditionParser(this, expanded, hash);
        var value = parser.Parse();
        return value != 0;
    }

    private static bool TryParseInteger(string text, out long value)
    {
        value = 0;
        if (text.EndsWith("u", StringComparison.OrdinalIgnoreCase))
            text = text[..^1];

        if (text.Length == 0)
            return false;

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return text.Length > 2 && long.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) && value <= uint.MaxValue;

        if (text.Length > 1 && text[0] == '0')
        {
            foreach (var c in text)
            {
                if (c is < '0' or > '7')
                    return false;

                value = (value * 8) + (c - '0');
                if (value > uint.MaxValue)
                    return false;
            }

            return true;
        }

        foreach (var c in text)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= uint.MaxValue;
    }

    private sealed class Macro(string name)
    {
        private int[]? _bodyParameterIndexes;

        public string Name { get; } = name;

        public bool FunctionLike { get; set; }

        public bool Predefined { get; init; }

        public bool Special { get; init; }

        public List<string> Parameters { get; } = [];

        public List<GlslToken> Body { get; } = [];

        /// <summary>The index of the parameter of each token of the body (-1 for a token that is not a parameter), computed once.</summary>
        public int[] GetBodyParameterIndexes()
        {
            if (_bodyParameterIndexes is not null)
                return _bodyParameterIndexes;

            var parameters = new Dictionary<string, int>(Parameters.Count, StringComparer.Ordinal);
            for (var i = 0; i < Parameters.Count; i++)
            {
                parameters.TryAdd(Parameters[i], i);
            }

            var indexes = new int[Body.Count];
            for (var i = 0; i < Body.Count; i++)
            {
                indexes[i] = Body[i].Kind == GlslTokenKind.Identifier && parameters.TryGetValue(Body[i].Text, out var index) ? index : -1;
            }

            _bodyParameterIndexes = indexes;
            return indexes;
        }

        /// <summary>The number of expansions of the macro in progress (the macro is not expanded again inside them).</summary>
        public int Disabled { get; set; }

        public bool IsEquivalent(Macro other)
        {
            if (FunctionLike != other.FunctionLike || !Parameters.SequenceEqual(other.Parameters, StringComparer.Ordinal) || Body.Count != other.Body.Count)
                return false;

            for (var i = 0; i < Body.Count; i++)
            {
                if (Body[i].Text != other.Body[i].Text || (i > 0 && Body[i].LeadingSpace != other.Body[i].LeadingSpace))
                    return false;
            }

            return true;
        }
    }

    private sealed class ConditionalState
    {
        public bool ParentActive { get; init; }

        public bool Active { get; set; }

        public bool Taken { get; set; }

        public bool SawElse { get; set; }

        public int Line { get; init; }
    }

    /// <summary>Expands the macros of a sequence of tokens (and of the following lines, for the invocations that span lines).</summary>
    private sealed class Expander(GlslPreprocessor preprocessor, List<GlslToken> tokens, bool pullLines)
    {
        private readonly List<Context> _contexts = [];
        private readonly Stack<GlslToken> _pushedBack = new();
        private List<GlslToken> _base = tokens;
        private int _basePosition;

        public void ExpandAll(List<GlslToken> output)
        {
            while (TryNext(out var token))
            {
                if (token.Kind != GlslTokenKind.Identifier || token.NoExpand || !preprocessor._macros.TryGetValue(token.Text, out var macro))
                {
                    output.Add(token);
                    continue;
                }

                if (macro.Disabled > 0)
                {
                    token.NoExpand = true;
                    output.Add(token);
                    continue;
                }

                if (macro.Special)
                {
                    var value = macro.Name switch
                    {
                        "__LINE__" => token.Line,
                        "__FILE__" => token.File,
                        _ => preprocessor._version,
                    };

                    output.Add(new GlslToken(GlslTokenKind.Number, value.ToString(CultureInfo.InvariantCulture), token.Line, token.File, token.LeadingSpace));
                    continue;
                }

                if (!macro.FunctionLike)
                {
                    Push(macro, Relocate(macro.Body, token), token);
                    continue;
                }

                if (!TryNext(out var next))
                {
                    output.Add(token);
                    continue;
                }

                if (!next.Is("("))
                {
                    _pushedBack.Push(next);
                    output.Add(token);
                    continue;
                }

                var arguments = CollectArguments(macro, token);
                var body = new List<GlslToken>();
                for (var i = 0; i < macro.Body.Count; i++)
                {
                    var bodyToken = macro.Body[i];
                    var parameterIndex = macro.GetBodyParameterIndexes()[i];
                    if (parameterIndex < 0)
                    {
                        bodyToken.Line = token.Line;
                        bodyToken.File = token.File;
                        body.Add(bodyToken);
                        continue;
                    }

                    // Each use of a parameter copies the whole argument: check the budget before the copy, so that a large
                    // argument used many times fails before the body is built (Push checks the same total).
                    if (preprocessor._expandedTokens + body.Count + arguments[parameterIndex].Count >= MaxExpandedTokens)
                        preprocessor._diagnostics.Fail(token.File, token.Line, macro.Name, "macro expansion is too large");

                    var first = true;
                    foreach (var argumentToken in arguments[parameterIndex])
                    {
                        var copy = argumentToken;
                        if (first)
                            copy.LeadingSpace = bodyToken.LeadingSpace;

                        copy.Line = token.Line;
                        copy.File = token.File;
                        body.Add(copy);
                        first = false;
                    }
                }

                Push(macro, body, token);
            }
        }

        private static List<GlslToken> Relocate(List<GlslToken> body, GlslToken at)
        {
            var result = new List<GlslToken>(body.Count);
            for (var i = 0; i < body.Count; i++)
            {
                var token = body[i];
                token.Line = at.Line;
                token.File = at.File;
                if (i == 0)
                    token.LeadingSpace = at.LeadingSpace;

                result.Add(token);
            }

            return result;
        }

        private void Push(Macro macro, List<GlslToken> body, GlslToken at)
        {
            preprocessor._expandedTokens += body.Count + 1;
            if (preprocessor._expandedTokens > MaxExpandedTokens)
                preprocessor._diagnostics.Fail(at.File, at.Line, macro.Name, "macro expansion is too large");

            if (_contexts.Count > 10_000)
                preprocessor._diagnostics.Fail(at.File, at.Line, macro.Name, "macro expansion is too deep");

            macro.Disabled++;
            _contexts.Add(new Context(macro, body));
        }

        private List<GlslToken>[] CollectArguments(Macro macro, GlslToken at)
        {
            var arguments = new List<List<GlslToken>> { new() };
            var depth = 0;
            while (true)
            {
                if (!TryNext(out var token))
                    preprocessor._diagnostics.Fail(at.File, at.Line, macro.Name, "unexpected end of input in macro invocation");

                if (token.Is("("))
                {
                    depth++;
                }
                else if (token.Is(")"))
                {
                    if (depth == 0)
                        break;

                    depth--;
                }
                else if (token.Is(",") && depth == 0)
                {
                    arguments.Add([]);
                    continue;
                }

                arguments[^1].Add(token);
            }

            if (macro.Parameters.Count == 0 && arguments.Count == 1 && arguments[0].Count == 0)
                arguments.Clear();

            if (arguments.Count != macro.Parameters.Count)
            {
                preprocessor._diagnostics.Fail(at.File, at.Line, macro.Name, arguments.Count < macro.Parameters.Count ? "macro has too few arguments" : "macro has too many arguments");
            }

            var result = new List<GlslToken>[arguments.Count];
            preprocessor._expansionDepth++;
            if (preprocessor._expansionDepth > MaxExpansionDepth)
                preprocessor._diagnostics.Fail(at.File, at.Line, macro.Name, "macro invocations are nested too deeply");

            for (var i = 0; i < arguments.Count; i++)
            {
                var expanded = new List<GlslToken>();
                new Expander(preprocessor, arguments[i], pullLines: false).ExpandAll(expanded);
                result[i] = expanded;
            }

            preprocessor._expansionDepth--;
            return result;
        }

        private bool TryNext(out GlslToken token)
        {
            if (_pushedBack.Count > 0)
            {
                token = _pushedBack.Pop();
                return true;
            }

            while (_contexts.Count > 0)
            {
                var context = _contexts[^1];
                if (context.Position < context.Tokens.Count)
                {
                    token = context.Tokens[context.Position++];
                    return true;
                }

                context.Macro.Disabled--;
                _contexts.RemoveAt(_contexts.Count - 1);
            }

            while (true)
            {
                if (_basePosition < _base.Count)
                {
                    token = _base[_basePosition++];
                    return true;
                }

                var next = pullLines ? preprocessor.PullLine() : null;
                if (next is null)
                {
                    token = default;
                    return false;
                }

                _base = next;
                _basePosition = 0;
            }
        }

        private sealed class Context(Macro macro, List<GlslToken> tokens)
        {
            public Macro Macro { get; } = macro;

            public List<GlslToken> Tokens { get; } = tokens;

            public int Position { get; set; }
        }
    }

    /// <summary>Evaluates the integer expression of a <c>#if</c> or <c>#elif</c> directive.</summary>
    private sealed class ConditionParser(GlslPreprocessor preprocessor, List<GlslToken> tokens, GlslToken directive)
    {
        private int _position;
        private int _depth;

        public long Parse()
        {
            if (tokens.Count == 0)
                Fail(directive.Text, "invalid expression");

            var value = ParseBinary(0, evaluate: true);
            if (_position < tokens.Count)
                Fail(tokens[_position].Text, "unexpected token after conditional expression");

            return value;
        }

        private static int GetPrecedence(string op) => op switch
        {
            "||" => 1,
            "&&" => 2,
            "|" => 3,
            "^" => 4,
            "&" => 5,
            "==" or "!=" => 6,
            "<" or ">" or "<=" or ">=" => 7,
            "<<" or ">>" => 8,
            "+" or "-" => 9,
            "*" or "/" or "%" => 10,
            _ => 0,
        };

        private long ParseBinary(int minPrecedence, bool evaluate)
        {
            var left = ParseUnary(evaluate);
            while (_position < tokens.Count && tokens[_position].Kind == GlslTokenKind.Punctuator)
            {
                var op = tokens[_position].Text;
                var precedence = GetPrecedence(op);
                if (precedence == 0 || precedence <= minPrecedence)
                    break;

                _position++;
                var evaluateRight = evaluate && !(op == "&&" && left == 0) && !(op == "||" && left != 0);
                var right = ParseBinary(precedence, evaluateRight);
                if (!evaluate)
                    continue;

                left = op switch
                {
                    "||" => (left != 0 || right != 0) ? 1 : 0,
                    "&&" => (left != 0 && right != 0) ? 1 : 0,
                    "|" => left | right,
                    "^" => left ^ right,
                    "&" => left & right,
                    "==" => left == right ? 1 : 0,
                    "!=" => left != right ? 1 : 0,
                    "<" => left < right ? 1 : 0,
                    ">" => left > right ? 1 : 0,
                    "<=" => left <= right ? 1 : 0,
                    ">=" => left >= right ? 1 : 0,
                    "<<" => Shift(left, right, isLeft: true),
                    ">>" => Shift(left, right, isLeft: false),
                    "+" => (int)(left + right),
                    "-" => (int)(left - right),
                    "*" => (int)(left * right),
                    "/" => Divide(left, right, modulo: false),
                    _ => Divide(left, right, modulo: true),
                };
            }

            return left;
        }

        private long Shift(long left, long right, bool isLeft)
        {
            if (right is < 0 or > 31)
                Fail(isLeft ? "<<" : ">>", "invalid shift amount");

            return isLeft ? (int)(left << (int)right) : (int)left >> (int)right;
        }

        private long Divide(long left, long right, bool modulo)
        {
            if (right == 0)
                Fail(modulo ? "%" : "/", "division by zero");

            return modulo ? (int)(left % right) : (int)(left / right);
        }

        private long ParseUnary(bool evaluate)
        {
            if (_position >= tokens.Count)
                Fail(directive.Text, "unexpected end of expression");

            var token = tokens[_position++];
            if (token.Kind == GlslTokenKind.Punctuator)
            {
                switch (token.Text)
                {
                    case "+":
                        return Nested(() => ParseUnary(evaluate));
                    case "-":
                        return Nested(() => (int)-ParseUnary(evaluate));
                    case "~":
                        return Nested(() => ~ParseUnary(evaluate));
                    case "!":
                        return Nested(() => ParseUnary(evaluate) == 0 ? 1 : 0);
                    case "(":
                        {
                            var value = Nested(() => ParseBinary(0, evaluate));
                            if (_position >= tokens.Count || !tokens[_position].Is(")"))
                                Fail(token.Text, "missing ')'");

                            _position++;
                            return value;
                        }
                }
            }

            if (token.Kind == GlslTokenKind.Number)
            {
                if (!TryParseInteger(token.Text, out var value))
                    Fail(token.Text, "invalid integer constant in preprocessor expression");

                return (int)value;
            }

            if (token.Kind == GlslTokenKind.Identifier)
                Fail(token.Text, "undefined identifier in preprocessor expression");

            Fail(token.Text, "unexpected token in preprocessor expression");
            return 0;
        }

        private long Nested(Func<long> parse)
        {
            _depth++;
            if (_depth > MaxExpressionDepth)
                Fail(directive.Text, "preprocessor expression is too complex");

            var result = parse();
            _depth--;
            return result;
        }

        private void Fail(string token, string message) => preprocessor._diagnostics.Fail(directive.File, directive.Line, token, message);
    }
}
