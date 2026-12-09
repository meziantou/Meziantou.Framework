namespace Meziantou.Framework.Pdf.TestHarness.ExternalTools;

/// <summary>The result of veraPDF for one file of a run: the rules the file fails, or why veraPDF did not validate it.</summary>
public sealed class VeraPdfReport
{
    private readonly IReadOnlyList<string>? _failures;
    private readonly string? _error;

    private VeraPdfReport(IReadOnlyList<string>? failures, string? error)
    {
        _failures = failures;
        _error = error;
    }

    internal static VeraPdfReport FromFailures(IReadOnlyList<string> failures) => new(failures, error: null);

    internal static VeraPdfReport FromError(string error) => new(failures: null, error);

    /// <summary>Gets the rules the file fails.</summary>
    /// <returns>The rules the file fails, as <c>clause-test: description</c>; empty when the file is valid.</returns>
    /// <exception cref="InvalidOperationException">veraPDF failed or did not validate the file.</exception>
    public IReadOnlyList<string> GetFailures() => _failures ?? throw new InvalidOperationException(_error);
}
