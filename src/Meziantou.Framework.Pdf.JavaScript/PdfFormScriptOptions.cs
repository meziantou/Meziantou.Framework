namespace Meziantou.Framework.Pdf.JavaScript;

/// <summary>The options of <see cref="PdfFormScriptSession"/>: the limits of the scripts and the callbacks of the host.</summary>
public sealed class PdfFormScriptOptions
{
    /// <summary>Gets the default options.</summary>
    public static PdfFormScriptOptions Default { get; } = new();

    /// <summary>Gets the time a script may run, each time it runs. The default is one second.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Gets the number of statements a script may run, each time it runs. The default is 1,000,000.</summary>
    public long MaxStatements { get; init; } = 1_000_000;

    /// <summary>Gets the bytes a script may allocate, each time it runs. The default is 64 MB.</summary>
    public long MemoryLimit { get; init; } = 64L * 1024 * 1024;

    /// <summary>
    /// Gets the time all the scripts of an operation may run together: the document-level scripts, when the session is
    /// created, then the scripts of each call to <see cref="PdfFormScriptSession.SetValue"/>,
    /// <see cref="PdfFormScriptSession.SetValues"/> or <see cref="PdfFormScriptSession.Recalculate"/>. The scripts that
    /// follow do not run. The default, <see langword="null"/>, is 10 times <see cref="Timeout"/>: 10 seconds.
    /// </summary>
    public TimeSpan? OperationTimeout { get; init; }

    /// <summary>Gets the number of statements all the scripts of an operation may run together, as <see cref="OperationTimeout"/>. The default, <see langword="null"/>, is 10 times <see cref="MaxStatements"/>: 10,000,000.</summary>
    public long? MaxOperationStatements { get; init; }

    /// <summary>Gets the bytes all the scripts of an operation may allocate together, as <see cref="OperationTimeout"/>. The default, <see langword="null"/>, is 4 times <see cref="MemoryLimit"/>: 256 MB.</summary>
    public long? OperationMemoryLimit { get; init; }

    /// <summary>Gets the depth of the calls of a script. The default is 1,000.</summary>
    public int RecursionLimit { get; init; } = 1_000;

    /// <summary>Gets the callback of <c>app.alert</c>, or <see langword="null"/> (the default) to ignore the alerts. The alerts are reported in the diagnostics either way.</summary>
    /// <remarks>
    /// The callback runs while the session runs a script: <see cref="PdfFormScriptSession.SetValue"/>,
    /// <see cref="PdfFormScriptSession.SetValues"/> and <see cref="PdfFormScriptSession.Recalculate"/> throw
    /// <see cref="InvalidOperationException"/> when it calls them. Set the other values when the call that ran the script
    /// returns. An exception of the callback ends that call.
    /// </remarks>
    public Action<string>? Alert { get; init; }

    /// <summary>
    /// Gets a value indicating whether an error of a script throws <see cref="PdfFormScriptException"/>. The default is
    /// <see langword="false"/>: the error is reported in the diagnostics and the other scripts run, as viewers do.
    /// </summary>
    public bool ThrowOnScriptError { get; init; }

    /// <summary>Gets the token that cancels the scripts.</summary>
    public CancellationToken CancellationToken { get; init; }
}
