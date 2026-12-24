namespace Meziantou.Framework.ChromiumTracing.Fuzz;

/// <summary>An argument that the writer only knows when it is given <see cref="FuzzJsonContext"/>.</summary>
internal sealed record FuzzPayload(double Value);
