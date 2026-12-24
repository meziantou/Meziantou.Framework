namespace Meziantou.Framework.WasmEngine;

/// <summary>The limits and the cancellation of the compilation of a module or of a component.</summary>
internal sealed class CompilationContext(WasmRuntimeOptions options, CancellationToken cancellationToken)
{
    public WasmRuntimeOptions Options { get; } = options;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public void ThrowIfCancellationRequested() => CancellationToken.ThrowIfCancellationRequested();
}
