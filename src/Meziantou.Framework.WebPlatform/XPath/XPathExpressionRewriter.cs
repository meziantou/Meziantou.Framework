using System.Text;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.XPath;

/// <param name="Expression">The expression to evaluate.</param>
/// <param name="HtmlPrefix">The prefix of the HTML namespace.</param>
/// <param name="FunctionPrefix">The prefix of the custom functions.</param>
/// <param name="Constants">The parts of the expression that have the same value for all the nodes (see <see cref="XPathConstants"/>).</param>
internal sealed record RewrittenXPathExpression(string Expression, string HtmlPrefix, string FunctionPrefix, IReadOnlyList<string> Constants);

/// <summary>
/// Rewrites an XPath 1.0 expression before System.Xml.XPath compiles it. The string functions that System.Xml.XPath cannot stop
/// are replaced by the ones of <see cref="XPathStringFunction"/>, and the steps that select a sibling by its position by
/// <see cref="XPathSiblingFunction"/>. The absolute paths in the predicates are evaluated once instead of once for each node (see
/// <see cref="XPathConstants"/>). The name tests of an expression evaluated against an HTML document are changed too, as required by
/// https://html.spec.whatwg.org/multipage/infrastructure.html#interactions-with-xpath-and-xslt: unprefixed element name
/// tests use the HTML namespace as the default element namespace (matched ASCII case-insensitively, as HTML element names
/// are lowercase), and unprefixed attribute name tests match the attributes of HTML elements ASCII case-insensitively.
/// Only the lexical structure is analyzed (https://www.w3.org/TR/xpath-10/#exprlex); System.Xml.XPath does the rest.
/// </summary>
internal static class XPathExpressionRewriter
{
    /// <summary>The prefix bound to the HTML namespace for the rewritten element name tests.</summary>
    public const string HtmlPrefix = "_html-default-element-ns";

    /// <summary>The prefix of the custom functions of the rewritten expressions.</summary>
    public const string FunctionPrefix = "_html-xpath-fn";

    public const string AttributeFunctionName = "attribute-name-matches";

    // Each replaced step nests the preceding ones in the arguments of a function, and System.Xml.XPath limits the nesting
    private const int MaxSiblingFunctions = 16;

    // Each one is an expression to compile and to clone for each evaluation
    private const int MaxConstants = 16;

    public static string Rewrite(string expression, bool isHtml = true, bool replaceSiblingSteps = true) => RewriteWithNamespaces(expression, isHtml, replaceSiblingSteps).Expression;

    /// <param name="isHtml">Whether the expression is evaluated against an HTML document.</param>
    /// <param name="replaceSiblingSteps">Whether the location steps can be replaced by functions, which a pattern of XSLT does not allow.</param>
    /// <param name="replaceConstants">Whether the absolute paths in the predicates can be replaced by constants. The absolute paths of XSLT depend on the document of the context node.</param>
    public static RewrittenXPathExpression RewriteWithNamespaces(string expression, bool isHtml, bool replaceSiblingSteps = true, bool replaceConstants = false)
    {
        var htmlPrefix = GetUnusedPrefix(expression, HtmlPrefix);
        var functionPrefix = GetUnusedPrefix(expression, FunctionPrefix);
        var constants = new List<string>();
        return new RewrittenXPathExpression(RewriteCore(expression, isHtml ? htmlPrefix : null, functionPrefix, replaceSiblingSteps, replaceConstants ? constants : null), htmlPrefix, functionPrefix, constants);
    }

    private enum TokenType
    {
        Other,
        Operator,
        Slash,
        LeftParenthesis,
        LeftBracket,
        Comma,
        At,
        DoubleColon,
        Name,
        Star,
    }

    /// <summary>What contains the current operand: the whole expression or parentheses, a predicate, or the arguments of a function.</summary>
    private enum ScopeKind
    {
        Expression,
        Predicate,

        /// <summary>A core function whose value only depends on its single argument.</summary>
        SingleArgumentFunction,

        /// <summary>A core function with several arguments, which are converted to strings.</summary>
        StringFunction,
    }

    /// <summary>What precedes an operand.</summary>
    private enum OperandContext
    {
        Other,

        /// <summary>The start of a predicate, or a boolean operator.</summary>
        Boolean,

        /// <summary>The start of an argument, or of an expression in parentheses.</summary>
        Argument,
    }

    private static string RewriteCore(string expression, string? htmlPrefix, string functionPrefix, bool replaceSiblingSteps, List<string>? constants)
    {
        var output = new StringBuilder(expression.Length + 16);
        var previous = TokenType.Operator; // the start of the expression behaves like after an operator
        string? pendingAxis = null;
        var index = 0;

        // The start, in the output, of the current operand (the location path that contains the current step), and the ones of
        // the expressions that contain the current one, with the text that follows their closing parenthesis
        var operandStart = 0;
        var parents = new Stack<(int OperandStart, string Suffix, ScopeKind Scope, int ConstantStart, OperandContext Context)>();
        var suffix = "";
        var scope = ScopeKind.Expression;
        var functionScope = ScopeKind.Expression;
        var predicateDepth = 0;

        // The start, in the output, of the current operand when it has the same value for all the nodes, or -1
        var constantStart = -1;
        var operandContext = OperandContext.Other;
        var previousIsBooleanOperator = false;
        var siblingFunctionCount = 0;
        while (index < expression.Length)
        {
            var c = expression[index];
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                output.Append(c);
                index++;
                continue;
            }

            // System.Xml.XPath ignores what follows a NULL character that is not in a literal
            if (c == '\0')
                break;

            if (previous is TokenType.Operator or TokenType.LeftParenthesis or TokenType.LeftBracket or TokenType.Comma)
            {
                operandStart = output.Length;
                constantStart = c is '/' && predicateDepth > 0 && constants is { Count: < MaxConstants } ? operandStart : -1;
                operandContext = previous switch
                {
                    TokenType.LeftBracket => OperandContext.Boolean,
                    TokenType.LeftParenthesis or TokenType.Comma => OperandContext.Argument,
                    _ => previousIsBooleanOperator ? OperandContext.Boolean : OperandContext.Other,
                };
                previousIsBooleanOperator = false;
            }

            // Literals
            if (c is '"' or '\'')
            {
                var end = expression.IndexOf(c, index + 1, StringComparison.Ordinal);
                end = end < 0 ? expression.Length : end + 1;
                output.Append(expression, index, end - index);
                index = end;
                previous = TokenType.Other;
                pendingAxis = null;
                continue;
            }

            // Numbers
            if (char.IsAsciiDigit(c) || (c == '.' && index + 1 < expression.Length && char.IsAsciiDigit(expression[index + 1])))
            {
                var start = index;
                while (index < expression.Length && (char.IsAsciiDigit(expression[index]) || expression[index] == '.'))
                {
                    index++;
                }

                output.Append(expression, start, index - start);
                previous = TokenType.Other;
                continue;
            }

            // Variable references
            if (c == '$')
            {
                var start = index++;
                index = ReadQName(expression, index);
                output.Append(expression, start, index - start);
                previous = TokenType.Other;
                continue;
            }

            if (c == '@')
            {
                output.Append(c);
                index++;
                previous = TokenType.At;
                pendingAxis = "attribute";
                continue;
            }

            if (c == ':' && index + 1 < expression.Length && expression[index + 1] == ':')
            {
                output.Append("::");
                index += 2;
                previous = TokenType.DoubleColon;
                continue;
            }

            if (c is '(' or '[' or ',')
            {
                if (c is ',')
                {
                    ReplaceConstant(isBooleanEnd: false, isArgumentEnd: true);
                }
                else
                {
                    parents.Push((operandStart, suffix, scope, constantStart, operandContext));
                    suffix = "";
                    scope = c is '[' ? ScopeKind.Predicate : previous is TokenType.Other ? functionScope : ScopeKind.Expression;
                    functionScope = ScopeKind.Expression;
                    constantStart = -1;
                    predicateDepth += c is '[' ? 1 : 0;
                }

                output.Append(c);
                index++;

                previous = c switch { '(' => TokenType.LeftParenthesis, '[' => TokenType.LeftBracket, _ => TokenType.Comma };
                pendingAxis = null;
                continue;
            }

            if (c is ')' or ']')
            {
                // The call of a function whose argument is a constant is a constant
                var isConstantCall = scope is ScopeKind.SingleArgumentFunction && constantStart >= 0 && operandContext is OperandContext.Argument;
                if (!isConstantCall)
                {
                    ReplaceConstant(isBooleanEnd: c is ']', isArgumentEnd: c is ')');
                }

                output.Append(c);
                if (parents.TryPop(out var parent))
                {
                    operandStart = parent.OperandStart;
                    output.Append(parent.Suffix);
                    suffix = "";
                    predicateDepth -= scope is ScopeKind.Predicate ? 1 : 0;
                    scope = parent.Scope;
                    constantStart = isConstantCall ? operandStart : parent.ConstantStart;
                    operandContext = parent.Context;
                }

                index++;
                previous = TokenType.Other;
                pendingAxis = null;
                continue;
            }

            if (c == '.')
            {
                var length = index + 1 < expression.Length && expression[index + 1] == '.' ? 2 : 1;
                output.Append(expression, index, length);
                index += length;
                previous = TokenType.Other;
                pendingAxis = null;
                continue;
            }

            var operatorContext = previous is TokenType.Operator or TokenType.Slash or TokenType.LeftParenthesis or TokenType.LeftBracket or TokenType.Comma or TokenType.At or TokenType.DoubleColon;
            if (c == '*')
            {
                if (!operatorContext)
                {
                    ReplaceConstant(isBooleanEnd: false, isArgumentEnd: false);
                }

                output.Append(c);
                index++;

                // A '*' is a name test when it cannot be the multiply operator
                previous = operatorContext ? TokenType.Star : TokenType.Operator;
                pendingAxis = null;
                continue;
            }

            if (c is '/' or '|' or '+' or '-' or '=' or '!' or '<' or '>')
            {
                var length = (c is '/' && index + 1 < expression.Length && expression[index + 1] == '/') || (c is '!' or '<' or '>' && index + 1 < expression.Length && expression[index + 1] == '=') ? 2 : 1;
                if (c is not '/')
                {
                    ReplaceConstant(isBooleanEnd: false, isArgumentEnd: false);
                }

                output.Append(expression, index, length);
                index += length;
                previous = c is '/' ? TokenType.Slash : TokenType.Operator;
                pendingAxis = null;
                continue;
            }

            if (IsNameStart(c))
            {
                var start = index;
                var end = ReadQName(expression, index);
                var name = expression[start..end];
                index = end;

                // An NCName after an operand is an operator name (and, or, mod, div)
                if (!operatorContext)
                {
                    previousIsBooleanOperator = name is "and" or "or";
                    ReplaceConstant(isBooleanEnd: previousIsBooleanOperator, isArgumentEnd: false);
                    output.Append(name);
                    previous = TokenType.Operator;
                    continue;
                }

                var next = SkipWhitespace(expression, index);
                if (next + 1 < expression.Length && expression[next] == ':' && expression[next + 1] == ':')
                {
                    // Axis name
                    if (replaceSiblingSteps && name is "following-sibling" or "preceding-sibling" && siblingFunctionCount < MaxSiblingFunctions && TryReadPositionStep(expression, next + 2, out var nodeTest, out var position, out var stepEnd))
                    {
                        // The input is the path that precedes the step, or the context node; the root node has no sibling
                        var inputLength = output.Length;
                        while (inputLength > operandStart && output[inputLength - 1] is ' ' or '\t' or '\r' or '\n')
                        {
                            inputLength--;
                        }

                        var isRoot = inputLength == operandStart + 1;
                        if (!isRoot)
                        {
                            if (inputLength == operandStart || output[inputLength - 2] == '/')
                            {
                                output.Append('.');
                            }
                            else
                            {
                                output.Length = inputLength - 1;
                            }

                            siblingFunctionCount++;
                            var isHtmlName = htmlPrefix is not null && IsNameStart(nodeTest[0]) && nodeTest is not [.., ')'];
                            var functionName = (name, isHtmlName) switch
                            {
                                ("following-sibling", false) => XPathSiblingFunction.FollowingName,
                                ("following-sibling", true) => XPathSiblingFunction.HtmlFollowingName,
                                (_, false) => XPathSiblingFunction.PrecedingName,
                                _ => XPathSiblingFunction.HtmlPrecedingName,
                            };

                            // The step after the function sees a single node for each node of the input, as the next predicates
                            // (an operator name can be followed by a path that starts with '/')
                            var separator = operandStart > 0 && IsNameChar(output[operandStart - 1]) ? " " : "";
                            output.Insert(operandStart, separator + functionPrefix + ":" + functionName + "(");
                            output.Append(System.Globalization.CultureInfo.InvariantCulture, $",{position},'{(isHtmlName ? InfraAscii.ToAsciiLowercase(nodeTest) : nodeTest)}')/self::node()");
                            index = stepEnd;
                            previous = TokenType.Other;
                            pendingAxis = null;
                            continue;
                        }
                    }

                    output.Append(name);
                    pendingAxis = name;
                    previous = TokenType.Other;
                    continue;
                }

                if (next < expression.Length && expression[next] == '(')
                {
                    // Function name or node type
                    if (XPathStringFunction.Get(name) is { } function && previous is not (TokenType.At or TokenType.DoubleColon or TokenType.Slash))
                    {
                        // System.Xml.XPath does not know the type of the custom functions when it compiles the expression, and
                        // the predicates that can be numbers are slower: the type is given by a core function
                        if (previous is TokenType.LeftBracket)
                        {
                            output.Append(function.ReturnType is System.Xml.XPath.XPathResultType.Boolean ? "boolean(" : "string(");
                            suffix = ")";
                        }

                        output.Append(functionPrefix).Append(':');
                    }

                    output.Append(name);
                    functionScope = name switch
                    {
                        "boolean" or "count" or "id" or "local-name" or "name" or "namespace-uri" or "normalize-space" or "not" or "number" or "string" or "string-length" or "sum" => ScopeKind.SingleArgumentFunction,
                        "concat" or "contains" or "starts-with" or "substring" or "substring-after" or "substring-before" or "translate" => ScopeKind.StringFunction,
                        _ => ScopeKind.Expression,
                    };
                    previous = TokenType.Other;
                    pendingAxis = null;
                    continue;
                }

                // "prefix:*" is a name test with a prefix
                if (index < expression.Length && expression[index] == ':' && index + 1 < expression.Length && expression[index + 1] == '*')
                {
                    output.Append(name).Append(":*");
                    index += 2;
                    previous = TokenType.Other;
                    pendingAxis = null;
                    continue;
                }

                output.Append(RewriteNameTest(name, pendingAxis ?? "child", htmlPrefix, functionPrefix));
                previous = TokenType.Other;
                pendingAxis = null;
                continue;
            }

            output.Append(c);
            index++;
            previous = TokenType.Other;
        }

        return output.ToString();

        // Replaces the operand that ends the output when it is a constant
        void ReplaceConstant(bool isBooleanEnd, bool isArgumentEnd)
        {
            if (constantStart < 0)
                return;

            var start = constantStart;
            constantStart = -1;
            var text = output.ToString(start, output.Length - start).TrimEnd(' ', '\t', '\r', '\n');
            var isCall = text[0] is not '/';
            var isBoolean = operandContext is OperandContext.Boolean && isBooleanEnd && (!isCall || text.StartsWith("not", StringComparison.Ordinal) || text.StartsWith("boolean", StringComparison.Ordinal));
            if (isBoolean && !isCall)
            {
                // (the value of a predicate that only contains a path is whether the path selects a node)
                text = "boolean(" + text + ")";
            }
            else if (scope is ScopeKind.StringFunction && operandContext is OperandContext.Argument && isArgumentEnd && !isCall)
            {
                text = "string(" + text + ")";
            }
            else if (!isCall && !text.Contains("last", StringComparison.Ordinal) && !text.Contains("position", StringComparison.Ordinal))
            {
                // System.Xml.XPath copies the node-sets returned by the functions each time. It only copies the nodes of a path
                // when their number is needed.
                return;
            }

            output.Length = start;
            if (start > 0 && IsNameChar(output[start - 1]))
            {
                output.Append(' ');
            }

            // (the predicates that can be numbers are slower)
            output.Append(isBoolean ? "boolean(" : "").Append(functionPrefix).Append(':').Append(XPathConstants.FunctionName);
            output.Append(System.Globalization.CultureInfo.InvariantCulture, $"({constants!.Count})").Append(isBoolean ? ")" : "");
            constants.Add(text);
        }
    }

    private static string GetUnusedPrefix(string expression, string prefix)
    {
        var candidate = prefix;
        var suffix = 0;
        while (expression.Contains(candidate, StringComparison.Ordinal))
        {
            suffix++;
            candidate = prefix + "-" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return candidate;
    }

    /// <summary>
    /// Reads the end of a step whose first predicate is a position (<c>p[1]</c>, <c>node()[2]</c>). The name tests with a
    /// prefix are not supported: the namespaces are resolved when the expression is compiled.
    /// </summary>
    private static bool TryReadPositionStep(string expression, int index, out string nodeTest, out int position, out int end)
    {
        nodeTest = "";
        position = 0;
        end = 0;
        index = SkipWhitespace(expression, index);
        if (index >= expression.Length)
            return false;

        if (expression[index] == '*')
        {
            nodeTest = "*";
            index++;
        }
        else if (IsNameStart(expression[index]))
        {
            var start = index;
            index = ReadQName(expression, index);
            nodeTest = expression[start..index];
            if (nodeTest.Contains(':', StringComparison.Ordinal) || (index < expression.Length && expression[index] == ':'))
                return false;
        }
        else
        {
            return false;
        }

        index = SkipWhitespace(expression, index);
        if (index < expression.Length && expression[index] == '(')
        {
            index = SkipWhitespace(expression, index + 1);
            if (nodeTest is not ("node" or "text" or "comment" or "processing-instruction") || index >= expression.Length || expression[index] != ')')
                return false;

            nodeTest += "()";
            index = SkipWhitespace(expression, index + 1);
        }

        if (index >= expression.Length || expression[index] != '[')
            return false;

        index = SkipWhitespace(expression, index + 1);
        var digitStart = index;
        while (index < expression.Length && char.IsAsciiDigit(expression[index]))
        {
            index++;
        }

        if (index == digitStart || !int.TryParse(expression.AsSpan(digitStart, index - digitStart), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out position))
            return false;

        index = SkipWhitespace(expression, index);
        if (index >= expression.Length || expression[index] != ']')
            return false;

        end = index + 1;
        return true;
    }

    private static string RewriteNameTest(string name, string axis, string? htmlPrefix, string functionPrefix)
    {
        if (htmlPrefix is null)
            return name;

        if (name.Contains(':', StringComparison.Ordinal))
            return name; // Prefixed name tests are not affected

        if (axis == "namespace")
            return name;

        if (axis == "attribute")
        {
            // Attribute names of HTML elements are lowercase: a name without uppercase ASCII letters has the same meaning
            if (name.AsSpan().IndexOfAnyInRange('A', 'Z') < 0)
                return name;

            return "*[" + functionPrefix + ":" + AttributeFunctionName + "('" + name + "')]";
        }

        // The principal node type of the other axes is element
        return htmlPrefix + ":" + InfraAscii.ToAsciiLowercase(name);
    }

    private static int SkipWhitespace(string expression, int index)
    {
        while (index < expression.Length && expression[index] is ' ' or '\t' or '\r' or '\n')
        {
            index++;
        }

        return index;
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_' || c > 0x7F;

    private static bool IsNameChar(char c) => IsNameStart(c) || char.IsAsciiDigit(c) || c is '-' or '.' || c > 0x7F;

    /// <summary>Reads a QName (NCName, optionally followed by ':' NCName).</summary>
    private static int ReadQName(string expression, int index)
    {
        while (index < expression.Length && IsNameChar(expression[index]))
        {
            index++;
        }

        if (index + 1 < expression.Length && expression[index] == ':' && expression[index + 1] != ':' && IsNameStart(expression[index + 1]))
        {
            index++;
            while (index < expression.Length && IsNameChar(expression[index]))
            {
                index++;
            }
        }

        return index;
    }
}
