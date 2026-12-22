using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Json.Internals;

namespace Meziantou.Framework.Json;

/// <summary>
/// Represents a parsed JSONPath expression that can be evaluated against JSON values.
/// This class is immutable and thread-safe; a single instance can be reused to evaluate
/// multiple JSON documents.
/// </summary>
/// <remarks>Custom function implementations are shared and must also be thread-safe.</remarks>
public sealed class JsonPath : IParsable<JsonPath>, ISpanParsable<JsonPath>
{
    private readonly string _expression;
    private readonly JsonPathExpression _ast;

    private JsonPath(string expression, JsonPathExpression ast)
    {
        _expression = expression;
        _ast = ast;
    }

    /// <summary>Parses a JSONPath expression.</summary>
    /// <param name="expression">A valid JSONPath expression string (must start with <c>$</c>).</param>
    /// <returns>A parsed <see cref="JsonPath"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="expression"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The expression is not a well-formed or valid JSONPath query.</exception>
    public static JsonPath Parse(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return Parse(expression.AsSpan(), expression);
    }

    /// <summary>Parses a JSONPath expression from a character span.</summary>
    /// <param name="expression">A valid JSONPath expression (must start with <c>$</c>).</param>
    /// <returns>A parsed <see cref="JsonPath"/> instance.</returns>
    /// <exception cref="FormatException">The expression is not a well-formed or valid JSONPath query.</exception>
    public static JsonPath Parse(ReadOnlySpan<char> expression)
    {
        return Parse(expression, originalString: null);
    }

    /// <summary>Parses an expression using an immutable opt-in custom function registry.</summary>
    public static JsonPath Parse(string expression, JsonPathFunctionRegistry functions)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(functions);
        return Parse(expression.AsSpan(), expression, functions);
    }

    /// <summary>Parses an expression span using an immutable opt-in custom function registry.</summary>
    public static JsonPath Parse(ReadOnlySpan<char> expression, JsonPathFunctionRegistry functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        return Parse(expression, originalString: null, functions);
    }

    /// <summary>Parses an expression with options, such as the validation of the regular expressions.</summary>
    /// <param name="expression">A valid JSONPath expression string (must start with <c>$</c>).</param>
    /// <param name="options">The options.</param>
    /// <returns>A parsed <see cref="JsonPath"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="expression"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The expression is not a well-formed or valid JSONPath query, or a validation of the options fails.</exception>
    public static JsonPath Parse(string expression, JsonPathParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(options);
        return Parse(expression.AsSpan(), expression, options.Functions, options.ValidatePatterns);
    }

    /// <summary>Parses an expression span with options, such as the validation of the regular expressions.</summary>
    /// <param name="expression">A valid JSONPath expression (must start with <c>$</c>).</param>
    /// <param name="options">The options.</param>
    /// <returns>A parsed <see cref="JsonPath"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The expression is not a well-formed or valid JSONPath query, or a validation of the options fails.</exception>
    public static JsonPath Parse(ReadOnlySpan<char> expression, JsonPathParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Parse(expression, originalString: null, options.Functions, options.ValidatePatterns);
    }

    /// <summary>Tries to parse an expression with options, such as the validation of the regular expressions.</summary>
    /// <param name="expression">A JSONPath expression string.</param>
    /// <param name="options">The options.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="JsonPath"/> if parsing succeeded, or <see langword="null"/> if it failed.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static bool TryParse(string? expression, JsonPathParseOptions options, [NotNullWhen(true)] out JsonPath? result)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (expression is null)
        {
            result = null;
            return false;
        }

        return TryParse(expression.AsSpan(), expression, out result, options.Functions, options.ValidatePatterns);
    }

    /// <summary>Tries to parse an expression span with options, such as the validation of the regular expressions.</summary>
    /// <param name="expression">A JSONPath expression.</param>
    /// <param name="options">The options.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="JsonPath"/> if parsing succeeded, or <see langword="null"/> if it failed.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static bool TryParse(ReadOnlySpan<char> expression, JsonPathParseOptions options, [NotNullWhen(true)] out JsonPath? result)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TryParse(expression, originalString: null, out result, options.Functions, options.ValidatePatterns);
    }

    /// <summary>Tries to parse an expression using an immutable opt-in custom function registry.</summary>
    public static bool TryParse(string? expression, JsonPathFunctionRegistry functions, [NotNullWhen(true)] out JsonPath? result)
    {
        ArgumentNullException.ThrowIfNull(functions);
        if (expression is null)
        {
            result = null;
            return false;
        }

        return TryParse(expression.AsSpan(), expression, out result, functions);
    }

    /// <summary>Tries to parse an expression span using an immutable opt-in custom function registry.</summary>
    public static bool TryParse(ReadOnlySpan<char> expression, JsonPathFunctionRegistry functions, [NotNullWhen(true)] out JsonPath? result)
    {
        ArgumentNullException.ThrowIfNull(functions);
        return TryParse(expression, originalString: null, out result, functions);
    }

    /// <summary>Tries to parse a JSONPath expression.</summary>
    /// <param name="expression">A JSONPath expression string.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="JsonPath"/> if parsing succeeded, or <see langword="null"/> if it failed.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? expression, [NotNullWhen(true)] out JsonPath? result)
    {
        if (expression is null)
        {
            result = null;
            return false;
        }

        return TryParse(expression.AsSpan(), expression, out result);
    }

    /// <summary>Tries to parse a JSONPath expression from a character span.</summary>
    /// <param name="expression">A JSONPath expression.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="JsonPath"/> if parsing succeeded, or <see langword="null"/> if it failed.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> expression, [NotNullWhen(true)] out JsonPath? result)
    {
        return TryParse(expression, originalString: null, out result);
    }

    /// <summary>Evaluates this JSONPath expression against a custom object model.</summary>
    /// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
    /// <param name="root">The root value to query. May be <see langword="null"/> when the root value is JSON <c language="json">null</c>.</param>
    /// <param name="navigator">The navigator used to inspect values.</param>
    /// <returns>A <see cref="JsonPathResult{TValue}"/> containing all matched nodes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="navigator"/> is <see langword="null"/>.</exception>
    public JsonPathResult<TValue> Evaluate<TValue>(TValue? root, JsonPathNavigator<TValue> navigator)
    {
        return Evaluate(root, navigator, JsonPathEvaluationMode.Lax);
    }

    /// <summary>Evaluates this JSONPath expression against a custom object model.</summary>
    /// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
    /// <param name="root">The root value to query. May be <see langword="null"/> when the root value is JSON <c language="json">null</c>.</param>
    /// <param name="navigator">The navigator used to inspect values.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>A <see cref="JsonPathResult{TValue}"/> containing all matched nodes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="navigator"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public JsonPathResult<TValue> Evaluate<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, JsonPathEvaluationMode mode)
    {
        ArgumentNullException.ThrowIfNull(navigator);

        return JsonPathEvaluator.Evaluate(_ast, root, navigator, mode);
    }

    /// <summary>Evaluates with cooperative cancellation and resource limits. Exceeding a limit throws; no partial result is returned.</summary>
    public JsonPathResult<TValue> Evaluate<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        ArgumentNullException.ThrowIfNull(options);
        return JsonPathEvaluator.Evaluate(_ast, root, navigator, mode, options);
    }

    /// <summary>Evaluates with cooperative cancellation and resource limits. Exceeding a limit throws; no partial result is returned.</summary>
    public JsonPathResult Evaluate(JsonNode? root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonPathEvaluator.Evaluate(_ast, root, mode, options);
    }

    /// <summary>Evaluates with cooperative cancellation and resource limits. Exceeding a limit throws; no partial result is returned.</summary>
    public JsonPathResult<JsonElement> Evaluate(JsonDocument? root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonPathEvaluator.Evaluate(_ast, GetRootElement(root), JsonElementNavigator.Instance, mode, options);
    }

    /// <summary>Evaluates with cooperative cancellation and resource limits. Exceeding a limit throws; no partial result is returned.</summary>
    public JsonPathResult<JsonElement> Evaluate(JsonElement root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonPathEvaluator.Evaluate(_ast, root, JsonElementNavigator.Instance, mode, options);
    }

    /// <summary>Evaluates this JSONPath expression against a JSON value.</summary>
    /// <param name="root">The root JSON value to query. May be <see langword="null"/>.</param>
    /// <returns>A <see cref="JsonPathResult"/> containing all matched nodes.</returns>
    public JsonPathResult Evaluate(JsonNode? root)
    {
        return Evaluate(root, JsonPathEvaluationMode.Lax);
    }

    /// <summary>Evaluates this JSONPath expression against a JSON value.</summary>
    /// <param name="root">The root JSON value to query. May be <see langword="null"/>.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>A <see cref="JsonPathResult"/> containing all matched nodes.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public JsonPathResult Evaluate(JsonNode? root, JsonPathEvaluationMode mode)
    {
        return JsonPathEvaluator.Evaluate(_ast, root, mode);
    }

    /// <summary>Evaluates this JSONPath expression against a JSON document.</summary>
    /// <param name="root">The root JSON document to query. May be <see langword="null"/>.</param>
    /// <returns>A <see cref="JsonPathResult{TValue}"/> containing all matched nodes.</returns>
    public JsonPathResult<JsonElement> Evaluate(JsonDocument? root)
    {
        return Evaluate(root, JsonPathEvaluationMode.Lax);
    }

    /// <summary>Evaluates this JSONPath expression against a JSON document.</summary>
    /// <param name="root">The root JSON document to query. May be <see langword="null"/>.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>A <see cref="JsonPathResult{TValue}"/> containing all matched nodes.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public JsonPathResult<JsonElement> Evaluate(JsonDocument? root, JsonPathEvaluationMode mode)
    {
        var element = GetRootElement(root);
        return JsonPathEvaluator.Evaluate(_ast, element, JsonElementNavigator.Instance, mode);
    }

    /// <summary>Evaluates this JSONPath expression against a JSON element.</summary>
    /// <param name="root">The root JSON element to query.</param>
    /// <returns>A <see cref="JsonPathResult{TValue}"/> containing all matched nodes.</returns>
    public JsonPathResult<JsonElement> Evaluate(JsonElement root)
    {
        return Evaluate(root, JsonPathEvaluationMode.Lax);
    }

    /// <summary>Evaluates this JSONPath expression against a JSON element.</summary>
    /// <param name="root">The root JSON element to query.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>A <see cref="JsonPathResult{TValue}"/> containing all matched nodes.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public JsonPathResult<JsonElement> Evaluate(JsonElement root, JsonPathEvaluationMode mode)
    {
        return JsonPathEvaluator.Evaluate(_ast, root, JsonElementNavigator.Instance, mode);
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched custom value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
    /// <param name="root">The root value to query. May be <see langword="null"/> when the root value is JSON <c language="json">null</c>.</param>
    /// <param name="navigator">The navigator used to inspect values.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="navigator"/> is <see langword="null"/>.</exception>
    public TValue? EvaluateValue<TValue>(TValue? root, JsonPathNavigator<TValue> navigator)
    {
        return EvaluateValue(root, navigator, JsonPathEvaluationMode.Lax);
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched custom value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
    /// <param name="root">The root value to query. May be <see langword="null"/> when the root value is JSON <c language="json">null</c>.</param>
    /// <param name="navigator">The navigator used to inspect values.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="navigator"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public TValue? EvaluateValue<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, JsonPathEvaluationMode mode)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        return JsonPathEvaluator.EvaluateFirst(_ast, root, navigator, mode).Value;
    }

    /// <summary>Returns the first value with cooperative cancellation and resource limits. Strict mode validates later branches too.</summary>
    public TValue? EvaluateValue<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        ArgumentNullException.ThrowIfNull(options);
        return JsonPathEvaluator.EvaluateFirst(_ast, root, navigator, mode, options).Value;
    }

    /// <summary>Returns the first value with cooperative cancellation and resource limits. Strict mode validates later branches too.</summary>
    public JsonNode? EvaluateValue(JsonNode? root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonPathEvaluator.EvaluateFirst(_ast, root, JsonNodeNavigator.Instance, mode, options).Value;
    }

    /// <summary>Returns the first value with cooperative cancellation and resource limits. Strict mode validates later branches too.</summary>
    public JsonElement? EvaluateValue(JsonDocument? root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = JsonPathEvaluator.EvaluateFirst(_ast, GetRootElement(root), JsonElementNavigator.Instance, mode, options);
        return result.Found ? result.Value : null;
    }

    /// <summary>Returns the first value with cooperative cancellation and resource limits. Strict mode validates later branches too.</summary>
    public JsonElement? EvaluateValue(JsonElement root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode = JsonPathEvaluationMode.Lax)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = JsonPathEvaluator.EvaluateFirst(_ast, root, JsonElementNavigator.Instance, mode, options);
        return result.Found ? result.Value : null;
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <param name="root">The root JSON value to query. May be <see langword="null"/>.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    public JsonNode? EvaluateValue(JsonNode? root)
    {
        return EvaluateValue(root, JsonPathEvaluationMode.Lax);
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <param name="root">The root JSON value to query. May be <see langword="null"/>.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public JsonNode? EvaluateValue(JsonNode? root, JsonPathEvaluationMode mode)
    {
        return JsonPathEvaluator.EvaluateFirst(_ast, root, JsonNodeNavigator.Instance, mode).Value;
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <param name="root">The root JSON document to query. May be <see langword="null"/>.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    public JsonElement? EvaluateValue(JsonDocument? root)
    {
        return EvaluateValue(root, JsonPathEvaluationMode.Lax);
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <param name="root">The root JSON document to query. May be <see langword="null"/>.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public JsonElement? EvaluateValue(JsonDocument? root, JsonPathEvaluationMode mode)
    {
        var result = JsonPathEvaluator.EvaluateFirst(_ast, GetRootElement(root), JsonElementNavigator.Instance, mode);
        return result.Found ? result.Value : null;
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <param name="root">The root JSON element to query.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    public JsonElement? EvaluateValue(JsonElement root)
    {
        return EvaluateValue(root, JsonPathEvaluationMode.Lax);
    }

    /// <summary>
    /// Evaluates this JSONPath expression and returns the first matched value, or <see langword="null"/> when there is no match.
    /// </summary>
    /// <param name="root">The root JSON element to query.</param>
    /// <param name="mode">The evaluation mode.</param>
    /// <returns>The first matched value, or <see langword="null"/> when there is no match.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public JsonElement? EvaluateValue(JsonElement root, JsonPathEvaluationMode mode)
    {
        var result = JsonPathEvaluator.EvaluateFirst(_ast, root, JsonElementNavigator.Instance, mode);
        return result.Found ? result.Value : null;
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <param name="root">The root JSON value to query. May be <see langword="null"/>.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <remarks>The evaluation stops at the first match, unlike <see cref="Evaluate(JsonNode?)"/>.</remarks>
    public bool TryEvaluateFirst(JsonNode? root, out JsonPathMatch match)
    {
        return TryEvaluateFirst(root, JsonPathEvaluationMode.Lax, out match);
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <param name="root">The root JSON value to query. May be <see langword="null"/>.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst(JsonNode? root, JsonPathEvaluationMode mode, out JsonPathMatch match)
    {
        return TryEvaluateFirst(root, JsonNodeNavigator.Instance, mode, options: null, out match);
    }

    /// <summary>Finds the first match with cooperative cancellation and resource limits.</summary>
    /// <param name="root">The root JSON value to query. May be <see langword="null"/>.</param>
    /// <param name="options">The limits.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit, or the path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst(JsonNode? root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode, out JsonPathMatch match)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TryEvaluateFirst(root, JsonNodeNavigator.Instance, mode, options, out match);
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <param name="root">The root JSON document to query. May be <see langword="null"/>.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <remarks>The evaluation stops at the first match, unlike <see cref="Evaluate(JsonNode?)"/>.</remarks>
    public bool TryEvaluateFirst(JsonDocument? root, out JsonPathMatch<JsonElement> match)
    {
        return TryEvaluateFirst(root, JsonPathEvaluationMode.Lax, out match);
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <param name="root">The root JSON document to query. May be <see langword="null"/>.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst(JsonDocument? root, JsonPathEvaluationMode mode, out JsonPathMatch<JsonElement> match)
    {
        return TryEvaluateFirst(GetRootElement(root), JsonElementNavigator.Instance, mode, options: null, out match);
    }

    /// <summary>Finds the first match with cooperative cancellation and resource limits.</summary>
    /// <param name="root">The root JSON document to query. May be <see langword="null"/>.</param>
    /// <param name="options">The limits.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit, or the path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst(JsonDocument? root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode, out JsonPathMatch<JsonElement> match)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TryEvaluateFirst(GetRootElement(root), JsonElementNavigator.Instance, mode, options, out match);
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <param name="root">The root JSON element to query.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <remarks>The evaluation stops at the first match, unlike <see cref="Evaluate(JsonNode?)"/>.</remarks>
    public bool TryEvaluateFirst(JsonElement root, out JsonPathMatch<JsonElement> match)
    {
        return TryEvaluateFirst(root, JsonPathEvaluationMode.Lax, out match);
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <param name="root">The root JSON element to query.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst(JsonElement root, JsonPathEvaluationMode mode, out JsonPathMatch<JsonElement> match)
    {
        return TryEvaluateFirst(root, JsonElementNavigator.Instance, mode, options: null, out match);
    }

    /// <summary>Finds the first match with cooperative cancellation and resource limits.</summary>
    /// <param name="root">The root JSON element to query.</param>
    /// <param name="options">The limits.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit, or the path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst(JsonElement root, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode, out JsonPathMatch<JsonElement> match)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TryEvaluateFirst(root, JsonElementNavigator.Instance, mode, options, out match);
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
    /// <param name="root">The root value to query. May be <see langword="null"/> when the root value is JSON <c language="json">null</c>.</param>
    /// <param name="navigator">The navigator used to inspect values.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <remarks>The evaluation stops at the first match, unlike <see cref="Evaluate(JsonNode?)"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="navigator"/> is <see langword="null"/>.</exception>
    public bool TryEvaluateFirst<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, out JsonPathMatch<TValue> match)
    {
        return TryEvaluateFirst(root, navigator, JsonPathEvaluationMode.Lax, out match);
    }

    /// <summary>Finds the first match of this JSONPath expression, with its path, and tells whether there is one.</summary>
    /// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
    /// <param name="root">The root value to query. May be <see langword="null"/> when the root value is JSON <c language="json">null</c>.</param>
    /// <param name="navigator">The navigator used to inspect values.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="navigator"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonPathEvaluationException">The path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, JsonPathEvaluationMode mode, out JsonPathMatch<TValue> match)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        return TryEvaluateFirst(root, navigator, mode, options: null, out match);
    }

    /// <summary>Finds the first match with cooperative cancellation and resource limits.</summary>
    /// <typeparam name="TValue">The node type used by the JSONPath navigator.</typeparam>
    /// <param name="root">The root value to query. May be <see langword="null"/> when the root value is JSON <c language="json">null</c>.</param>
    /// <param name="navigator">The navigator used to inspect values.</param>
    /// <param name="options">The limits.</param>
    /// <param name="mode">The evaluation mode. <see cref="JsonPathEvaluationMode.Strict"/> evaluates the whole query to find the path errors.</param>
    /// <param name="match">When this method returns <see langword="true"/>, contains the first match, whose value can be JSON <c language="json">null</c>.</param>
    /// <returns><see langword="true"/> when the query selects a value; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="navigator"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit, or the path cannot be evaluated in <see cref="JsonPathEvaluationMode.Strict"/> mode.</exception>
    public bool TryEvaluateFirst<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, JsonPathEvaluationOptions options, JsonPathEvaluationMode mode, out JsonPathMatch<TValue> match)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        ArgumentNullException.ThrowIfNull(options);
        return TryEvaluateFirst(root, navigator, mode, options, out match);
    }

    private bool TryEvaluateFirst(JsonNode? root, JsonNodeNavigator navigator, JsonPathEvaluationMode mode, JsonPathEvaluationOptions? options, out JsonPathMatch match)
    {
        var (found, value, path) = JsonPathEvaluator.EvaluateFirst(_ast, root, navigator, mode, options, trackPath: true);
        match = found ? new JsonPathMatch(value, path) : default;
        return found;
    }

    private bool TryEvaluateFirst<TValue>(TValue? root, JsonPathNavigator<TValue> navigator, JsonPathEvaluationMode mode, JsonPathEvaluationOptions? options, out JsonPathMatch<TValue> match)
    {
        var (found, value, path) = JsonPathEvaluator.EvaluateFirst(_ast, root, navigator, mode, options, trackPath: true);
        match = found ? new JsonPathMatch<TValue>(value, path) : default;
        return found;
    }

    /// <summary>Evaluates this JSONPath expression on the JSON value that a reader holds, reading it once from start to end.</summary>
    /// <param name="reader">
    /// A reader that holds a complete JSON value. When it is positioned on a value, the evaluation starts from that value;
    /// otherwise it reads the next one. When the method returns, the reader is positioned on the last token of the value.
    /// </param>
    /// <returns>The matches, in document order.</returns>
    /// <remarks>
    /// Only the selected values, and the values that a filter tests, are parsed into <see cref="JsonNode"/> instances, so the
    /// document does not have to be loaded in memory. The matches are the ones of
    /// <see cref="Evaluate(JsonNode?)"/>, in document order rather than in the order of the selectors. A query whose filters
    /// use <c>$</c> parses the whole document.
    /// </remarks>
    /// <exception cref="ArgumentException">The reader uses <see cref="JsonCommentHandling.Allow"/>. Use <see cref="JsonCommentHandling.Skip"/> instead.</exception>
    /// <exception cref="JsonException">The data is not valid JSON, or the reader does not hold a complete value.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a depth limit, or an object has several selected members with the same name.</exception>
    public JsonPathResult Evaluate(ref Utf8JsonReader reader)
    {
        var evaluator = new StreamingEvaluator(_ast);
        evaluator.ProcessValue(ref reader);
        return new JsonPathResult(evaluator.Matches);
    }

    /// <summary>Evaluates on the JSON value that a reader holds, with cooperative cancellation and resource limits.</summary>
    /// <param name="reader">A reader that holds a complete JSON value, as for <see cref="Evaluate(ref Utf8JsonReader)"/>.</param>
    /// <param name="options">
    /// The limits. <see cref="JsonPathEvaluationOptions.MaximumIntermediateResults"/> only applies to the queries inside
    /// filters, as the segments of the query do not collect their nodes.
    /// </param>
    /// <returns>The matches, in document order.</returns>
    /// <inheritdoc cref="Evaluate(ref Utf8JsonReader)" path="/remarks"/>
    /// <exception cref="ArgumentException">The reader uses <see cref="JsonCommentHandling.Allow"/>. Use <see cref="JsonCommentHandling.Skip"/> instead.</exception>
    /// <exception cref="JsonException">The data is not valid JSON, or the reader does not hold a complete value.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit, or an object has several selected members with the same name.</exception>
    public JsonPathResult Evaluate(ref Utf8JsonReader reader, JsonPathEvaluationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var evaluator = new StreamingEvaluator(_ast, options);
        evaluator.ProcessValue(ref reader);
        return new JsonPathResult(evaluator.Matches);
    }

    /// <summary>Evaluates this JSONPath expression on a JSON document read from a stream, without loading it in memory.</summary>
    /// <param name="utf8Json">The UTF-8 JSON data. The stream is read up to its end, and is not disposed.</param>
    /// <param name="readerOptions">The options of the reader, such as the maximum depth or whether comments are allowed.</param>
    /// <returns>The matches, in document order. They are returned as soon as they are read, and the stream is read as they are enumerated.</returns>
    /// <remarks>
    /// Only the selected values, and the values that a filter tests, are parsed into <see cref="JsonNode"/> instances. The
    /// matches are the ones of <see cref="Evaluate(JsonNode?)"/>, in document order rather than in the order of the
    /// selectors. A query whose filters use <c>$</c> parses the whole document.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Json"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The data is not valid JSON. It is thrown during the enumeration.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a depth limit, or an object has several selected members with the same name. It is thrown during the enumeration.</exception>
    public IEnumerable<JsonPathMatch> EvaluateStream(Stream utf8Json, JsonReaderOptions readerOptions = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        return StreamingEvaluation.Evaluate(_ast, utf8Json, readerOptions);
    }

    /// <summary>Evaluates on a JSON document read from a stream, with cooperative cancellation and resource limits.</summary>
    /// <param name="utf8Json">The UTF-8 JSON data. The stream is read up to its end, and is not disposed.</param>
    /// <param name="readerOptions">The options of the reader, such as the maximum depth or whether comments are allowed.</param>
    /// <param name="options">
    /// The limits, which apply to the whole enumeration. The matches found before a limit is exceeded are returned.
    /// <see cref="JsonPathEvaluationOptions.MaximumIntermediateResults"/> only applies to the queries inside filters, as the
    /// segments of the query do not collect their nodes.
    /// </param>
    /// <returns>The matches, in document order. They are returned as soon as they are read, and the stream is read as they are enumerated.</returns>
    /// <inheritdoc cref="EvaluateStream(Stream, JsonReaderOptions)" path="/remarks"/>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Json"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The data is not valid JSON. It is thrown during the enumeration.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit, or an object has several selected members with the same name. It is thrown during the enumeration.</exception>
    public IEnumerable<JsonPathMatch> EvaluateStream(Stream utf8Json, JsonReaderOptions readerOptions, JsonPathEvaluationOptions options)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        ArgumentNullException.ThrowIfNull(options);
        EvaluationNavigator<JsonNode>.ValidateOptions(options);
        return StreamingEvaluation.Evaluate(_ast, utf8Json, readerOptions, options);
    }

    /// <summary>Evaluates this JSONPath expression on a JSON document read asynchronously from a stream, without loading it in memory.</summary>
    /// <param name="utf8Json">The UTF-8 JSON data. The stream is read up to its end, and is not disposed.</param>
    /// <param name="readerOptions">The options of the reader, such as the maximum depth or whether comments are allowed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The matches, in document order. They are returned as soon as they are read, and the stream is read as they are enumerated.</returns>
    /// <inheritdoc cref="EvaluateStream(Stream, JsonReaderOptions)" path="/remarks"/>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Json"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The data is not valid JSON. It is thrown during the enumeration.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a depth limit, or an object has several selected members with the same name. It is thrown during the enumeration.</exception>
    public IAsyncEnumerable<JsonPathMatch> EvaluateStreamAsync(Stream utf8Json, JsonReaderOptions readerOptions = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        return StreamingEvaluation.EvaluateAsync(_ast, utf8Json, readerOptions, cancellationToken: cancellationToken);
    }

    /// <summary>Evaluates on a JSON document read asynchronously from a stream, with cooperative cancellation and resource limits.</summary>
    /// <param name="utf8Json">The UTF-8 JSON data. The stream is read up to its end, and is not disposed.</param>
    /// <param name="readerOptions">The options of the reader, such as the maximum depth or whether comments are allowed.</param>
    /// <param name="options"><inheritdoc cref="EvaluateStream(Stream, JsonReaderOptions, JsonPathEvaluationOptions)" path="/param[@name='options']/node()"/></param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests, in addition to the one of <paramref name="options"/>. Only this one cancels a pending read.</param>
    /// <returns>The matches, in document order. They are returned as soon as they are read, and the stream is read as they are enumerated.</returns>
    /// <inheritdoc cref="EvaluateStream(Stream, JsonReaderOptions)" path="/remarks"/>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Json"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The data is not valid JSON. It is thrown during the enumeration.</exception>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit, or an object has several selected members with the same name. It is thrown during the enumeration.</exception>
    public IAsyncEnumerable<JsonPathMatch> EvaluateStreamAsync(Stream utf8Json, JsonReaderOptions readerOptions, JsonPathEvaluationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        ArgumentNullException.ThrowIfNull(options);
        EvaluationNavigator<JsonNode>.ValidateOptions(options);
        return StreamingEvaluation.EvaluateAsync(_ast, utf8Json, readerOptions, options, cancellationToken);
    }

    /// <summary>Replaces the values that this query selects in a JSON value.</summary>
    /// <param name="root">The root JSON value to change. May be <see langword="null"/>.</param>
    /// <param name="value">The new value. Each location receives a copy, so <paramref name="value"/> is never attached to <paramref name="root"/>.</param>
    /// <returns>The number of locations set.</returns>
    /// <remarks>
    /// <para>
    /// When the query ends with a name, such as <c>$.users[*].active</c>, the member is set on every object the rest of the
    /// query selects, whether the member exists or not. When the query is a path of names and indexes, such as
    /// <c>$.logging.level</c>, the objects missing on the path are created too. Indexes out of range are never created.
    /// </para>
    /// <para>The query is evaluated in <see cref="JsonPathEvaluationMode.Lax"/> mode before anything changes.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The query selects the root value, a location is part of a <see cref="JsonValue"/> that wraps an object or an array, or
    /// an object that ignores the case of names has a member whose name differs from the one to set only by case.
    /// </exception>
    public int Set(JsonNode? root, JsonNode? value)
    {
        return JsonNodeModifier.Set(_ast, root, value);
    }

    /// <summary>Replaces the values that this query selects in a JSON value, with cooperative cancellation and resource limits.</summary>
    /// <param name="root">The root JSON value to change. May be <see langword="null"/>.</param>
    /// <param name="value">The new value. Each location receives a copy, so <paramref name="value"/> is never attached to <paramref name="root"/>.</param>
    /// <param name="options">The limits of the evaluation of the query. Nothing changes when one is exceeded.</param>
    /// <returns>The number of locations set.</returns>
    /// <inheritdoc cref="Set(JsonNode?, JsonNode?)" path="/remarks"/>
    /// <inheritdoc cref="Set(JsonNode?, JsonNode?)" path="/exception"/>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit.</exception>
    public int Set(JsonNode? root, JsonNode? value, JsonPathEvaluationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonNodeModifier.Set(_ast, root, value, options);
    }

    /// <summary>Appends a value to the arrays that this query selects in a JSON value.</summary>
    /// <param name="root">The root JSON value to change. May be <see langword="null"/>.</param>
    /// <param name="value">The value to append. Each array receives a copy, so <paramref name="value"/> is never attached to <paramref name="root"/>.</param>
    /// <returns>The number of arrays changed. Selected values that are not arrays are ignored.</returns>
    /// <remarks>The query is evaluated in <see cref="JsonPathEvaluationMode.Lax"/> mode before anything changes.</remarks>
    /// <exception cref="InvalidOperationException">A location is part of a <see cref="JsonValue"/> that wraps an object or an array.</exception>
    public int Add(JsonNode? root, JsonNode? value)
    {
        return JsonNodeModifier.Add(_ast, root, value);
    }

    /// <summary>Appends a value to the arrays that this query selects in a JSON value, with cooperative cancellation and resource limits.</summary>
    /// <param name="root">The root JSON value to change. May be <see langword="null"/>.</param>
    /// <param name="value">The value to append. Each array receives a copy, so <paramref name="value"/> is never attached to <paramref name="root"/>.</param>
    /// <param name="options">The limits of the evaluation of the query. Nothing changes when one is exceeded.</param>
    /// <returns>The number of arrays changed. Selected values that are not arrays are ignored.</returns>
    /// <inheritdoc cref="Add(JsonNode?, JsonNode?)" path="/remarks"/>
    /// <inheritdoc cref="Add(JsonNode?, JsonNode?)" path="/exception"/>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit.</exception>
    public int Add(JsonNode? root, JsonNode? value, JsonPathEvaluationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonNodeModifier.Add(_ast, root, value, options);
    }

    /// <summary>Removes the values that this query selects from a JSON value.</summary>
    /// <param name="root">The root JSON value to change. May be <see langword="null"/>.</param>
    /// <returns>The number of values removed.</returns>
    /// <remarks>
    /// The query is evaluated in <see cref="JsonPathEvaluationMode.Lax"/> mode before anything changes, so removing an
    /// array element does not change which elements the other indexes of the query select.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The query selects the root value, or a location is part of a <see cref="JsonValue"/> that wraps an object or an array.
    /// </exception>
    public int Remove(JsonNode? root)
    {
        return JsonNodeModifier.Remove(_ast, root);
    }

    /// <summary>Removes the values that this query selects from a JSON value, with cooperative cancellation and resource limits.</summary>
    /// <param name="root">The root JSON value to change. May be <see langword="null"/>.</param>
    /// <param name="options">The limits of the evaluation of the query. Nothing changes when one is exceeded.</param>
    /// <returns>The number of values removed.</returns>
    /// <inheritdoc cref="Remove(JsonNode?)" path="/remarks"/>
    /// <inheritdoc cref="Remove(JsonNode?)" path="/exception"/>
    /// <exception cref="JsonPathEvaluationException">The evaluation exceeds a limit.</exception>
    public int Remove(JsonNode? root, JsonPathEvaluationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonNodeModifier.Remove(_ast, root, options);
    }

    /// <summary>Returns the original JSONPath expression string.</summary>
    public override string ToString() => _expression;

    static JsonPath IParsable<JsonPath>.Parse(string s, IFormatProvider? provider)
    {
        return Parse(s);
    }

    static bool IParsable<JsonPath>.TryParse(string? s, IFormatProvider? provider, [NotNullWhen(true)] out JsonPath? result)
    {
        return TryParse(s, out result);
    }

    static JsonPath ISpanParsable<JsonPath>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider)
    {
        return Parse(s);
    }

    static bool ISpanParsable<JsonPath>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, [NotNullWhen(true)] out JsonPath? result)
    {
        return TryParse(s, out result);
    }

    // A missing document stands for JSON null, as a null JsonNode does
    private static JsonElement GetRootElement(JsonDocument? document) => document is null ? JsonElementNavigator.NullElement : document.RootElement;

    private static JsonPath Parse(ReadOnlySpan<char> expression, string? originalString, JsonPathFunctionRegistry? functions = null, bool validatePatterns = false)
    {
        var ast = JsonPathParser.Parse(expression, functions, validatePatterns);
        return new JsonPath(originalString ?? expression.ToString(), ast);
    }

    private static bool TryParse(ReadOnlySpan<char> expression, string? originalString, [NotNullWhen(true)] out JsonPath? result, JsonPathFunctionRegistry? functions = null, bool validatePatterns = false)
    {
        if (!JsonPathParser.TryParse(expression, out var ast, functions, validatePatterns))
        {
            result = null;
            return false;
        }

        result = new JsonPath(originalString ?? expression.ToString(), ast);
        return true;
    }
}
