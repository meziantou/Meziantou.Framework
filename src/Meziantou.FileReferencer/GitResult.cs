namespace Meziantou.FileReferencer;

internal sealed record GitResult(int ExitCode, string Output, string Error);
