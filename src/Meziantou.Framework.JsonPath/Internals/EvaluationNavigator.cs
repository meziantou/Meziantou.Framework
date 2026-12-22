namespace Meziantou.Framework.Json.Internals;

// All nested queries and equality walks use this same navigator, so they share the evaluation's budget.
internal sealed class EvaluationNavigator<TValue> : JsonPathNavigator<TValue>
{
    private readonly JsonPathNavigator<TValue> _inner;
    private readonly CancellationToken _cancellationToken;
    private readonly long? _maximumWork;
    private readonly bool _hasLimits;
    private long _work;

    public EvaluationNavigator(JsonPathNavigator<TValue> inner, JsonPathEvaluationOptions? options)
    {
        _inner = inner.CreateEvaluationNavigator();
        _cancellationToken = options?.CancellationToken ?? default;
        _maximumWork = options?.MaximumWork;
        MaximumResults = options?.MaximumResults;
        MaximumIntermediateResults = options?.MaximumIntermediateResults;
        _hasLimits = _cancellationToken.CanBeCanceled || _maximumWork is not null;
        ValidateOptions(options);
        Check();
    }

    /// <exception cref="ArgumentOutOfRangeException">A limit is negative.</exception>
    public static void ValidateOptions(JsonPathEvaluationOptions? options)
    {
        if (options is not null && (options.MaximumWork < 0 || options.MaximumResults < 0 || options.MaximumIntermediateResults < 0))
            throw new ArgumentOutOfRangeException(nameof(options), "Evaluation limits must not be negative.");
    }

    public int? MaximumResults { get; }

    public int? MaximumIntermediateResults { get; }

    /// <summary>Gets the navigator of <see cref="System.Text.Json.JsonElement"/>, whose arrays and objects are read with their own enumerators.</summary>
    public JsonElementNavigator? ElementNavigator => _inner as JsonElementNavigator;

    /// <summary>The results of the <c>count()</c> calls over a query that only depends on the root.</summary>
    public Dictionary<FunctionCallExpression, double> Counts => field ??= [];

    /// <summary>The nodes of the singular queries that start from the root.</summary>
    public Dictionary<SingularQuery, (bool Found, TValue? Node)> SingularQueries => field ??= [];

    /// <summary>The results of the <c>value()</c> calls over a query that only depends on the root.</summary>
    public Dictionary<FunctionCallExpression, (bool Found, TValue? Node)> Values => field ??= [];

    /// <summary>The results of the existence tests of a query that only depends on the root.</summary>
    public Dictionary<ExistenceTestExpression, bool> Existences => field ??= [];

    public override bool IsPure => _inner.IsPure;

    internal override JsonPathNavigator<TValue> CreateEvaluationNavigator()
    {
        return _inner.CreateEvaluationNavigator();
    }

    public void Check(long work = 1)
    {
        // Called for almost every step of the evaluation, so the common case of no limit stays a single test
        if (_hasLimits)
            CheckLimits(work);
    }

    public void ThrowIfCancellationRequested() => _cancellationToken.ThrowIfCancellationRequested();

    private void CheckLimits(long work)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_maximumWork is { } maximum)
        {
            if (work > maximum - _work)
                throw new JsonPathEvaluationException("The maximum evaluation work budget was exceeded.");

            _work += work;
        }
    }

    public override JsonPathNodeKind GetKind(TValue? value)
    {
        Check();
        return _inner.GetKind(value);
    }

    public override bool TryGetPropertyValue(TValue? value, string name, out TValue? result)
    {
        Check();
        return _inner.TryGetPropertyValue(value, name, out result);
    }

    public override IEnumerable<JsonPathProperty<TValue>> GetProperties(TValue? value)
    {
        // Without a limit, a check does nothing, so the properties do not need another enumerator to be checked
        return _hasLimits ? GetCheckedProperties(value) : _inner.GetProperties(value);
    }

    private IEnumerable<JsonPathProperty<TValue>> GetCheckedProperties(TValue? value)
    {
        Check();
        foreach (var property in _inner.GetProperties(value))
        {
            Check();
            yield return property;
        }
    }

    internal override bool HasIndexedProperties(TValue? value)
    {
        // Counts as the check GetProperties makes before the first property
        Check();
        return _inner.HasIndexedProperties(value);
    }

    internal override bool TryGetPropertyAt(TValue? value, int index, out JsonPathProperty<TValue> property)
    {
        // Checked once per property, as GetProperties does
        if (!_inner.TryGetPropertyAt(value, index, out property))
            return false;

        Check();
        return true;
    }

    internal override bool TryGetPropertyCount(TValue? value, out int count)
    {
        if (!_inner.TryGetPropertyCount(value, out count))
            return false;

        // Costs as much as enumerating the properties
        Check(count + 1L);
        return true;
    }

    internal override bool IsSameInstance(TValue? left, TValue? right) => _inner.IsSameInstance(left, right);

    public override int GetArrayLength(TValue? value)
    {
        Check();
        return _inner.GetArrayLength(value);
    }

    public override bool TryGetElement(TValue? value, int index, out TValue? result)
    {
        Check();
        return _inner.TryGetElement(value, index, out result);
    }

    public override bool TryGetString(TValue? value, out string? result)
    {
        Check();
        return _inner.TryGetString(value, out result);
    }

    public override bool TryGetNumber(TValue? value, out double result)
    {
        Check();
        return _inner.TryGetNumber(value, out result);
    }

    public override bool TryGetNumberText(TValue? value, [NotNullWhen(true)] out string? result)
    {
        Check();
        return _inner.TryGetNumberText(value, out result);
    }

    internal override bool TryGetNumberUtf8(TValue? value, Span<byte> buffer, out ReadOnlySpan<byte> result)
    {
        Check();
        return _inner.TryGetNumberUtf8(value, buffer, out result);
    }

    internal override bool TryStringEquals(TValue? value, ReadOnlySpan<byte> utf8, out bool equals)
    {
        Check();
        return _inner.TryStringEquals(value, utf8, out equals);
    }

    public override bool TryGetBoolean(TValue? value, out bool result)
    {
        Check();
        return _inner.TryGetBoolean(value, out result);
    }

    public override bool HasConstantTimeElementAccess => _inner.HasConstantTimeElementAccess;

    public override bool HasConstantTimePropertyLookup => _inner.HasConstantTimePropertyLookup;

    internal override bool PropertyLookupMatchesEnumeration => _inner.PropertyLookupMatchesEnumeration;

    public override void CopyElements(TValue? value, TValue?[] destination)
    {
        Check(_inner.GetArrayLength(value));
        _inner.CopyElements(value, destination);
        Check();
    }
}
