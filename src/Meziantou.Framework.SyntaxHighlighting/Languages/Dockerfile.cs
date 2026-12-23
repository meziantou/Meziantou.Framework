using Meziantou.Framework.SyntaxHighlighting.Engine;
using Meziantou.Framework.SyntaxHighlighting.Languages.Common;

namespace Meziantou.Framework.SyntaxHighlighting.Languages;

internal static class Dockerfile
{
    public static CompiledMode Instance { get; } = Compiler.Compile(CreateMode());

    private static Mode CreateMode()
    {
        var root = new Mode { Illegal = "</", CaseInsensitive = true, Keywords = Keywords.FromMap(new Dictionary<string, string[]>(StringComparer.Ordinal) { ["keyword"] = ["from", "maintainer", "expose", "env", "arg", "user", "onbuild", "stopsignal"] }) };
        var comment = new Mode { Scope = "comment", Begin = "#", End = "$" };
        var docTag = CommonModes.DocTag;
        var commentSentence = new Mode { Begin = "[ ]+((?:I|a|is|so|us|to|at|if|in|it|on|[A-Za-z]+['](d|ve|re|ll|t|s|n)|[A-Za-z]+[-][a-z]+|[A-Za-z][a-z]{2,})[.]?[:]?([.][ ]|[ ])){3}" };
        var singleQuotedString = new Mode { Scope = "string", Begin = "'", End = "'", Illegal = "\\n" };
        var escapeSequence = new Mode { Begin = "\\\\[\\s\\S]" };
        var doubleQuotedString = new Mode { Scope = "string", Begin = "\"", End = "\"", Illegal = "\\n" };
        var number = new Mode { Scope = "number", Begin = "\\b\\d+(\\.\\d+)?" };
        var shellInstruction = new Mode { BeginKeywords = ["run", "cmd", "entrypoint", "volume", "add", "copy", "workdir", "label", "healthcheck", "shell"] };

        // Deviation from highlight.js, whose instructions end with their line: the heredoc of a `RUN`, `COPY` or `ADD`
        // instruction (`RUN <<EOF`) goes up to the line that only has its delimiter. As in BuildKit, `<<` starts a word and
        // directly precedes the delimiter. The delimiter of the last line is left to the instruction, which ends after it.
        var heredoc = new Mode
        {
            Skip = true,
            Begin = "(?<=\\s)\\d*<<-?(?!\\d)" + Bash.HeredocDelimiterRe,
            End = "^[ \\t]*(?=(\\w[\\w.-]*)$)",
            EndSameAsBegin = true,
        };
        var shellBody = new Mode { End = "[^\\\\]$", SubLanguage = "bash", Contains = [heredoc] };

        root.Contains = [comment, singleQuotedString, doubleQuotedString, number, shellInstruction];
        comment.Contains = [docTag, commentSentence];
        singleQuotedString.Contains = [escapeSequence];
        doubleQuotedString.Contains = [escapeSequence];
        shellInstruction.Starts = shellBody;

        return root;
    }
}
