using Meziantou.Framework.Tds.Handler;

namespace Meziantou.Framework.Tds.Protocol;

internal sealed class TdsRpcRequest
{
    public string? ProcedureName { get; init; }

    public required List<TdsQueryParameter> Parameters { get; init; }

    public bool HasCompleteParameters { get; init; } = true;

    /// <summary>Gets a value indicating whether the request has more parameters than <see cref="TdsQueryRequestParser.MaxParameterCount"/>.</summary>
    public bool HasTooManyParameters { get; init; }
}
