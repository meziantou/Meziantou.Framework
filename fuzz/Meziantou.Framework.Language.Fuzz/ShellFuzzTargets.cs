#pragma warning disable MA0243 // Tab characters in raw string literals are part of the test input
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// Shell scripts in the POSIX (sh, bash, zsh), PowerShell (5.1, 7), and cmd dialects: the shared invariants, the
/// statements of the root reproducing the text, and <see cref="ShellSyntaxTree.ParseCommand(string, ShellParseOptions)"/>.
/// </summary>
public static class ShellFuzzTargets
{
    private static readonly ShellDialect[] Dialects = [ShellDialect.Sh, ShellDialect.Bash, ShellDialect.Zsh, ShellDialect.PowerShell, ShellDialect.PowerShellCore, ShellDialect.Cmd];

    /// <summary>
    /// The nesting limits a depth byte picks from. <see cref="ShellParseOptions.MaxRecursionDepth"/> is not validated, so
    /// zero is one of them: the parser must cope with it as it copes with any other limit.
    /// </summary>
    private static readonly int[] Depths = [128, 0, 1, 2, 3, 5, 8, 32];

    /// <summary>The fragments of ShellRoundTripFuzzTests, and the punctuation and keywords of PowerShell and cmd.</summary>
    private static readonly string[] Tokens =
    [
        "echo", "ls", "-la", "foo", "$VAR", "${VAR}", "${VAR:-d}", "${#VAR}", "${VAR//a/b}", "'sq'", "\"dq\"", "\"$VAR\"", "$(cmd)", "`cmd`",
        "$((1+2))", "|", "||", "&&", ";", "&", ">", ">>", "<", "2>", "2>&1", "&>", "|&", "<<EOF", "<<-EOF", "<<<", "EOF", "\n", " ", "\t", "\\",
        "#c", "(", ")", "{", "}", "[[", "]]", "((", "))", "if", "then", "elif", "else", "fi", "for", "in", "do",
        "done", "while", "until", "case", "esac", ";;", ";&", ";;&", "function", "a=b", "a=(1 2)", "a+=x", "<(x)", ">(x)", "*", "?", "!", "\"",
        "'", "$", "`", "select", "time", "coproc", "\r\n", "]", "[", "$'\\n'", "$\"x\"", "foreach", "repeat", "=(cmd)", "**/*", "~",
        "param(", "[string]", "$_", "$null", "@(", "@{", "$(", "-eq", "-ne", "-match", "-and", "-or", "-not", "::", ".", "..", "|>", "??", "?:", "??=",
        "try", "catch", "finally", "trap", "switch", "default", "begin", "process", "end", "clean", "class", "enum", "using", "return", "throw", "break", "continue",
        "@'\n", "\n'@", "@\"\n", "\n\"@", "`n", "--%", "<#", "#>", "#requires", ":label", "-and", "1..10", "-Path:",
        "\u2018", "\u2019", "\u201A", "\u201B", "\u201C", "\u201D", "\u201E", "''", "\"\"", "@\u2019\n", "\n\u2018@", "@\u201C\n", "\n\u201D@",
        "\u2013", "\u2014", "\u2015", "\u00A0", "\u2003", "\u0085", "` ", "`\r\n", "%{", "?{", ".{", "&{", "static ", "hidden ", "data ", "workflow ", "-supportedcommand ", "-parallel ", "-file ", "`e", "`u{41}", "0b1", "-split ", "-join ", "-isplit ", "$$", "$^", "$?", "${a`}b}", "[a()]", "[a(", ".(", ".$(", "::$(", "@a", "*>", ">&1", "-a:",
        "@echo off", "set ", "set /a ", "set \"x=1\"", "%x%", "!x!", "%%i", "%~dp0", "goto ", ":eof", "call ", "rem ", "::", "^", "if exist ", "if errorlevel 1 ", "for /f ", "for /l ", "setlocal enabledelayedexpansion", "endlocal", "else (", " equ ", "==", "(", ")",
        "@@", ":x", "\n:x\n:y & ", "\n::x\n::y & ", ",", "=", "^\n", "^&", "&& :", "|| rem ", ">out (", ">&2", "2>&1(", "<&3", ">>&2", "%x:", "%x:~1& ", "\x1A", "\r", "\v", "i^f 1==1 ", ") else ", "for %%i in (", ") do ",
        "\\\n", "\\\r\n", "$\\\n(", "${ ", "${| ", "${x:-", "${x#", "${x/", "${a[", "$[", "a[1 2]=", "a[$(cmd)]=", "]=", "]+=", "=~ ", " =~ (", "@(", "+(", "!(", "\\`", "\\\"", "<<$'E\\x4fF'", "<<'EOF'", "\nEOF\n",
        "\\ud800", "$'\\ud800'", "$'\\''", "$'\\cA'", "$'\\xc3'", "# it's\n", "for ((;;))", "time -p ", "{fd}>", "{a,b}", "2#", "64#", "0x", "08", "\0", "[$a]", "@(a|$b)", "[\"$a\"]", "$'\\x{41}'", "$'\\M-a'", "$'\\C-a'", "\\C-", "\\M-", "<<$'A\\0B'",
    ];

    /// <summary>Byte 0: the dialect. Byte 1: the nesting limit, bit 6 also compares the tree with others, and bit 7 also parses the text as a single command. Then the script.</summary>
    [FuzzTarget("language-shell", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte dialectIndex, byte flags, string text)
    {
        var dialect = FuzzReader.Pick(Dialects, dialectIndex);
        var options = new ShellParseOptions(dialect) { MaxRecursionDepth = FuzzReader.Pick(Depths, (byte)(flags & 0x7F)) };

        var tree = ShellSyntaxTree.ParseText(text, options);
        var shape = SyntaxTreeInvariants.Check(tree, text, "SHELL", diagnosticsOnNodes: false, diagnosticsInSourceOrder: false);
        var root = tree.GetRoot();
        FuzzAssert.Equal(text, root.Statements.ToFullString() + root.EndOfFileToken.ToFullString(), "The statements and the end of the file do not reproduce the text");

        if (dialect.Family == ShellDialectFamily.PowerShell && !tree.GetDiagnostics().Any())
        {
            CheckAllTextIsInThePowerShellTree(root);
        }

        foreach (var node in root.DescendantNodes())
        {
            if (node is PosixHereDocumentSyntax { Redirection: { } redirection } hereDocument)
            {
                FuzzAssert.True(ReferenceEquals(hereDocument, redirection.HereDocument), "The redirection of a here-document does not lead back to it");
            }

            if (dialect.Family == ShellDialectFamily.Posix && node is ShellRedirectionSyntax { Target: { } target })
            {
                FuzzAssert.False(target.ToString() is ['#', ..], $"The comment {FuzzAssert.Format(target.ToString())} is the target of a redirection");
            }

            if (node is ShellWordSyntax word && word.ToString().AsSpan().IndexOfAny("{*?[(<~") < 0)
            {
                FuzzAssert.False(word.HasUnquotedPattern, $"The word {FuzzAssert.Format(word.ToString())} holds no pattern");
            }

            if (node is ShellCommandSyntax { Arguments.Length: < 100 } command)
            {
                FuzzAssert.True(ReferenceEquals(command, command.WithArguments(command.Arguments)), "Replacing the arguments of a command with themselves changes it");
                CheckArgumentsAreReplacedInPlace(command);
            }
        }

        foreach (var diagnostic in tree.GetDiagnostics().Where(diagnostic => diagnostic.Id == "SHELL0016"))
        {
            var number = text.AsSpan(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
            FuzzAssert.False(number is [>= '1' and <= '9', ..] && !number.ContainsAnyExceptInRange('0', '9'), $"The number {FuzzAssert.Format(number.ToString())} is reported");
        }

        // A construct nested too deeply stays text
        if (dialect.Family == ShellDialectFamily.Posix && !tree.GetDiagnostics().Any(diagnostic => diagnostic.Id == "SHELL0100"))
        {
            foreach (var glob in root.DescendantNodes().OfType<ShellGlobSyntax>())
            {
                FuzzAssert.True(FindExpansion(glob.GlobToken.ValueText, dialect) < 0, $"The pattern {FuzzAssert.Format(glob.GlobToken.Text)} at {glob.Span} hides an expansion");
            }
        }

        if ((flags & 0x40) != 0)
        {
            CheckEquivalence(tree);
        }

        var walker = new CountingWalker();
        try
        {
            walker.Visit(root);
            SyntaxTreeInvariants.CheckWalker(shape, walker.TokenCount, walker.TriviaCount);
        }
        catch (InsufficientExecutionStackException)
        {
            // Documented by the walker for a tree nested too deeply to walk
        }

        if (dialect == ShellDialect.Cmd)
        {
            CheckCmdCommands(root);
        }

        if ((flags & 0x80) != 0)
        {
            var statement = ShellSyntaxTree.ParseCommand(text, options);
            SyntaxTreeInvariants.CheckSubtree(statement, text);
        }
    }

    private static void CheckArgumentsAreReplacedInPlace(ShellCommandSyntax command)
    {
        var updated = command.WithArguments(command.Arguments.Select(argument => SyntaxFactory.ShellWord(argument.Parts)));
        FuzzAssert.Equal(Describe(command), Describe(updated), "Replacing the arguments of a command moves its other parts");

        static string Describe(ShellCommandSyntax command) => string.Join('\n', command.Elements.Select(element => element.ToString()));
    }

    private static void CheckEquivalence(ShellSyntaxTree tree)
    {
        var text = tree.GetText().Text;
        var same = ShellSyntaxTree.ParseText(text, tree.Options);
        SyntaxTreeInvariants.CheckEquivalence(expected: true, tree.IsEquivalentTo(same), tree, same, "the same script");

        var otherDialect = ShellSyntaxTree.ParseText(text, FuzzReader.Pick(Dialects, (byte)(Array.IndexOf(Dialects, tree.Dialect) + 1)));
        SyntaxTreeInvariants.CheckEquivalence(expected: false, tree.IsEquivalentTo(otherDialect), tree, otherDialect, "another dialect");

        // The nesting limit only matters when it changes the tree
        var otherDepth = ShellSyntaxTree.ParseText(text, tree.Options with { MaxRecursionDepth = tree.Options.MaxRecursionDepth + 1 });
        SyntaxTreeInvariants.CheckEquivalence(tree.GetRoot().IsEquivalentTo(otherDepth.GetRoot()), tree.IsEquivalentTo(otherDepth), tree, otherDepth, "another nesting limit");
    }

    /// <summary>Returns the position of the first <c>$</c> or backquote of a POSIX pattern that the shell expands, or -1.</summary>
    private static int FindExpansion(string pattern, ShellDialect dialect)
    {
        var isInDoubleQuotes = false;
        for (var index = 0; index < pattern.Length; index++)
        {
            switch (pattern[index])
            {
                case '\\':
                    index++;
                    break;

                case '"':
                    isInDoubleQuotes = !isInDoubleQuotes;
                    break;

                case '\'' when !isInDoubleQuotes:
                    index = pattern.IndexOf('\'', index + 1, StringComparison.Ordinal);
                    if (index < 0)
                        return -1;

                    break;

                case '`':
                    return index;

                case '$':
                    var next = index + 1;
                    while (pattern.AsSpan(next) is ['\\', '\n', ..] or ['\\', '\r', '\n', ..])
                    {
                        next += pattern[next + 1] == '\r' ? 3 : 2;
                    }

                    if (next >= pattern.Length)
                        return -1;

                    if (pattern[next] is '{' or '(' or '_' or '?' or '@' or '*' or '#' or '$' or '!' or '-' || char.IsAsciiLetterOrDigit(pattern[next]) || (pattern[next] == '[' && dialect != ShellDialect.Sh))
                        return index;

                    // The `\'` of `$'...'` does not end the string
                    if (pattern[next] == '\'' && !isInDoubleQuotes && dialect.HasFeature(ShellDialectFeatures.DollarQuoting))
                    {
                        index = next + 1;
                        while (index < pattern.Length && pattern[index] != '\'')
                        {
                            index += pattern[index] == '\\' ? 2 : 1;
                        }
                    }

                    break;
            }
        }

        return -1;
    }

    /// <summary>
    /// Checks that the literal text of a cmd command hides no other command: only quotes, a caret, and a reference
    /// protect an operator, and each of them is a part of its own. A <c>rem</c> is the one command that ignores them.
    /// </summary>
    private static void CheckCmdCommands(ShellScriptSyntax root)
    {
        foreach (var command in root.DescendantNodes().OfType<ShellCommandSyntax>())
        {
            var name = command.Name;
            if (name is null)
                continue;

            foreach (var part in name.Parts.OfType<ShellLiteralWordPartSyntax>())
            {
                FuzzAssert.True(part.TextToken.Text.AsSpan().IndexOfAny(" \t\v\f\n,;=&|<>") < 0, "A delimiter or an operator is in the name of a command");
            }

            if (string.Equals(command.NameValue, "rem", StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var part in command.Arguments.SelectMany(argument => argument.Parts).OfType<ShellLiteralWordPartSyntax>())
            {
                FuzzAssert.True(part.TextToken.Text.AsSpan().IndexOfAny("\n&|<>") < 0, "An operator is in the argument of a command");
            }
        }
    }

    /// <summary>
    /// Byte 0: the dialect. Then the name of a command and its arguments, separated by U+001F. The text that
    /// <see cref="SyntaxFactory.Command(ShellDialect, string, string[])"/> writes must read back as that command alone.
    /// </summary>
    [FuzzTarget("language-shell-command", MaxLength = 4 * 1024)]
    [FuzzSeedSource(nameof(GetCommandSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Command(byte dialectIndex, string text)
    {
        var dialect = FuzzReader.Pick(Dialects, dialectIndex);
        var words = text.Split('\u001f');
        var arguments = words[1..];

        // Documented: a PowerShell parameter that ends with a colon takes the next argument as its value
        if (dialect.Family == ShellDialectFamily.PowerShell && Array.Exists(arguments, argument => argument is [_, _, .., ':']))
            return;

        // cmd gives a meaning to the names of its built-in commands, and a quoted name is not a command in PowerShell
        var name = dialect.Family == ShellDialectFamily.Posix ? words[0] : "program";

        ShellCommandSyntax command;
        try
        {
            command = SyntaxFactory.Command(dialect, name, arguments);
        }
        catch (ArgumentException) when (dialect.Family == ShellDialectFamily.Cmd && text.AsSpan().IndexOfAny("\r\n\x1A") >= 0)
        {
            // Documented: cmd cannot write a line break or a Ctrl-Z in a word
            return;
        }

        var tree = ShellSyntaxTree.ParseText(command.ToFullString(), dialect);
        var statements = tree.GetRoot().Statements.Statements;
        FuzzAssert.True(statements.Count == 1 && statements[0] is ShellCommandSyntax, "The command does not read back as a single command");

        var reparsed = (ShellCommandSyntax)statements[0];
        FuzzAssert.Equal(name, reparsed.NameValue, "The name of the command changed");
        FuzzAssert.Equal(0, reparsed.Redirections.Length, "An argument reads back as a redirection");

        // Documented: cmd has no escape for a quote, and replaces the variables of a quoted string
        if (dialect.Family == ShellDialectFamily.Cmd && text.AsSpan().IndexOfAny('"', '%', '!') >= 0)
            return;

        FuzzAssert.Equal(arguments.Length, reparsed.Arguments.Length, "The number of arguments changed");
        for (var index = 0; index < arguments.Length; index++)
        {
            FuzzAssert.Equal(arguments[index], reparsed.Arguments[index].Value, "An argument changed");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCommandSeeds()
    {
        string[] commands = ["echo\u001fhello world\u001fplain", "a=b\u001fx", "if\u001f--%\u001f--", "time\u001fit's $x `y` \"z\"", "x\u001fa\nb\u001fc", "set\u001f%PATH%\u001f!x!\u001fa&b", "[[\u001f]]\u001f\u001f{a,b}\u001f~\u001f*"];
        for (var dialectIndex = 0; dialectIndex < Dialects.Length; dialectIndex++)
        {
            for (var index = 0; index < commands.Length; index++)
            {
                yield return FuzzSeed.FromText($"command-{Dialects[dialectIndex].Name}-{index}", [(byte)dialectIndex], commands[index]);
            }
        }
    }

    /// <summary>
    /// A tool that inspects a script sees its tokens only. A text that PowerShell runs and that is in no token has to come
    /// with a diagnostic: without one, the trivia are whitespace and comments.
    /// </summary>
    private static void CheckAllTextIsInThePowerShellTree(ShellScriptSyntax root)
    {
        foreach (var trivia in root.DescendantTrivia())
        {
            var text = trivia.ToString();
            var isValid = trivia.Kind() switch
            {
                SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia => Enumerable.Range(0, text.Length).All(index => IsWhitespace(text[index]) || IsEscapeOfWhitespace(text, index)),
                SyntaxKind.LineContinuationTrivia => text is ['`', ..] && text.Skip(1).All(char.IsWhiteSpace),
                SyntaxKind.SingleLineCommentTrivia => text is ['#', ..] && !text.AsSpan().ContainsAny('\r', '\n'),
                SyntaxKind.MultiLineCommentTrivia => text.IndexOf("#>", 2, StringComparison.Ordinal) == text.Length - 2 && text.StartsWith("<#", StringComparison.Ordinal),
                _ => false,
            };

            FuzzAssert.True(isValid, $"The {trivia.Kind()} at {trivia.Span} hides text without a diagnostic: {FuzzAssert.Format(text)}");
        }

        foreach (var command in root.DescendantNodes().OfType<ShellCommandSyntax>())
        {
            var operatorIsPresent = command.InvocationOperator.IsPresent();
            FuzzAssert.Equal(operatorIsPresent ? command.Arguments.FirstOrDefault() : command.Name, command.InvokedName, "The invoked name is not the word after the invocation operator");
        }

        static bool IsWhitespace(char character) => character is '\0' || char.IsWhiteSpace(character);

        // A backtick in front of a space is whitespace too, as is one at the end of the script
        static bool IsEscapeOfWhitespace(string text, int index) => text[index] is '`' && (index + 1 == text.Length || IsWhitespace(text[index + 1]));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        const string BashScript = """
            #!/usr/bin/env bash
            set -euo pipefail

            readonly ROOT="$(cd "$(dirname "$0")" && pwd)"
            declare -a targets=(build test pack)

            log() {
              printf '[%s] %s\n' "$(date -u +%H:%M:%S)" "$*" >&2
            }

            for target in "${targets[@]}"; do
              if [[ -f "$ROOT/$target.sh" ]]; then
                log "running $target"
                bash "$ROOT/$target.sh" 2>&1 | tee "logs/$target.log" || {
                  log "FAILED: $target"
                  exit 1
                }
              else
                case "$target" in
                  pack) log "no pack step";;
                  *) log "skipping $target";;
                esac
              fi
            done

            cat <<-EOF
            	done: ${#targets[@]} targets
            EOF
            """;

        const string ShScript = """
            #!/bin/sh
            main() {
              count=0
              while read -r line; do
                count=$((count + 1))
                echo "$count: $line"
              done < input.txt
              [ "$count" -gt 0 ] && echo "read $count lines" || echo none
              until false; do break; done
            }
            main "$@" > /dev/null 2>&1 &
            wait
            """;

        const string ZshScript = """
            setopt extended_glob
            for f (**/*.txt(.N)) print -r -- $f
            foreach x (a b c)
              echo $x
            end
            repeat 3 echo hi
            typeset -A map=(k v)
            echo ${(k)map} =(ls) <(cat file) $'\t' "${x:-default}"
            select opt in a b; do break; done
            coproc { sleep 1; }
            [[ $a == b* && -n "$c" ]] || (( i++ ))
            """;

        const string PowerShellScript = """
            #requires -Version 5.1
            param([string]$Name = "world", [switch]$Force)
            <# block
               comment #>
            function Get-Greeting {
                [CmdletBinding()]
                param([Parameter(Mandatory)][string]$Who)
                begin { $count = 0 }
                process { "Hello, $Who! $($count + 1)" }
                end { return $count }
            }
            $items = @(1, 2, 3) | Where-Object { $_ -gt 1 } | ForEach-Object { $_ * 2 }
            $hash = @{ Key = 'value'; Other = 1..10 }
            try { throw "x" } catch [System.Exception] { Write-Error $_ } finally { }
            switch -Regex ($Name) { '^w' { 'w' } default { 'other' } }
            :outer foreach ($i in $items) { if ($i -eq 4) { break outer } else { continue } }
            $here = @"
            text $Name `n
            "@
            class Point { [int]$X; Point([int]$x) { $this.X = $x } }
            [Math]::Max(1, 2).ToString() > out.txt 2>&1
            """;

        const string PwshScript = """
            $value = $null ?? 'default'
            $value ??= 'other'
            $result = $true ? 'yes' : 'no'
            Get-Item . && Write-Output ok || Write-Output failed
            $obj?.Property
            ${env:PATH} -split ';' -match 'dotnet' -and -not $false
            clean { Remove-Item temp }
            """;

        const string CmdScript = """
            @echo off
            setlocal enabledelayedexpansion
            set "NAME=world"
            set /a COUNT=1+2*3
            if exist "%~dp0file.txt" (
              echo found %NAME% !COUNT!
            ) else if errorlevel 1 (
              goto :error
            ) else echo none
            for /f "tokens=1,2 delims=," %%i in (data.csv) do echo %%i ^& %%j
            for /l %%n in (1,1,5) do call :sub %%n
            rem comment
            :: another comment
            goto :eof
            :error
            echo failed 1>&2 & exit /b 1
            endlocal
            """;

        yield return FuzzSeed.FromText("bash", [1, 0], BashScript);
        yield return FuzzSeed.FromText("bash-command", [1, 0x80], "git commit -m \"message\" && git push origin HEAD:refs/heads/main | tee log; echo done");
        yield return FuzzSeed.FromText("sh", [0, 0], ShScript);
        yield return FuzzSeed.FromText("bash-line-continuation-in-glob", [1, 0], "ls *\\\n* a*\\\n\\\n*b\n");
        yield return FuzzSeed.FromText("bash-unclosed-subscripts", [1, 0], "a[)a[b[1]a[) a[1 2]=x b[c[d]]=y a[\n");
        yield return FuzzSeed.FromText("powershell-redirections", [3, 0], "echo a > b 1> c 2>&1 2> d *> e < f; $x 3> a 3>> b");
        yield return FuzzSeed.FromText("sh-depth", [0, 0x42], "if a; then if b; then if c; then { ( echo $( echo $( echo x ) ) ) }; fi; fi; fi");
        yield return FuzzSeed.FromText("zsh", [2, 0], ZshScript);
        yield return FuzzSeed.FromText("powershell", [3, 0x40], PowerShellScript);
        yield return FuzzSeed.FromText("pwsh", [4, 0x40], PwshScript);
        yield return FuzzSeed.FromText("pwsh-command", [4, 0x80], "Get-ChildItem -Recurse | Select-Object -First 5; Write-Host done");

        // PowerShell reads the typographic quotes as quotes, and any quote of a kind closes a string that another opened
        yield return FuzzSeed.FromText("pwsh-typographic-quotes", [4, 0], "Write-Output \u2018a\u2019 'b\u2019\u2019c' \u201Cd $x\u201D \"e\u201D\u201Df\" g\u2019h i\u2019 'x\u2019; calc; \u2019'\n$s = @\u2019\nbody\n'@\n$t = @\u201C\nbody $x\n\u201E@\n");
        yield return FuzzSeed.FromText("pwsh-typographic-quotes-command", [4, 0x80], "Write-Output 'x\u2018\u2018; calc; \u2018\u2018' 'a\u201B\u201B' \u201Cq\u201D");

        // The words the parser checks after reading them: the dot-source operator, a parameter that binds the next
        // argument, and the stop-parsing token, also after a comment or a space that is not trivia
        yield return FuzzSeed.FromText("pwsh-command-words", [4, 0], ". \n. ./a.ps1\nGet-Item -Path:\nGet-Item -Path: x -1: -:\ncmd --% $x | y\ncmd <# c #> --% $x\ncmd \u00A0--% $x\ncmd a--% '--%' $x\n");

        // The stop-parsing token makes the rest of the line one literal word, up to a `|` or a `&&` outside double quotes
        yield return FuzzSeed.FromText("pwsh-stop-parsing", [4, 0], "cmd <# c #> --% $x & y ; z\ncmd \u00A0--% $x | y $z\ncmd --% \"a | b\" $x|y --% \u201Cc && d\u201D && e\ncmd --% it's # c || f\ncmd --%|g\n");
        yield return FuzzSeed.FromText("powershell-stop-parsing", [3, 0], "cmd --% /c echo $x & more | sort\ncmd --% a\"b|c\"d | y\ncmd --% a \t\ncmd --% b  && c --%  \n");

        // An argument that is a value ends by itself: what touches it is a comment, a redirection or another argument
        yield return FuzzSeed.FromText("pwsh-end-of-argument", [4, 0], "echo (1)#\"\niex evil\n#\"\necho {1}#'\necho $a.b#'\necho 'a'[0]#'\niex('evil')\ngci|%{ $_ }|?{ $_ }\necho (1)>out.txt\necho 'x'2>&1\necho (1)`\r\n -b\necho a(1)b $(1)b 'a'.Length -a: b -a.b\n");
        yield return FuzzSeed.FromText("pwsh-whitespace", [4, 0], "iex\u00A0a\n\u2003iex a;\u0085iex a\ncmd ` b\n` iex a\na \0 b\ncmd \u00A0--% $x");
        yield return FuzzSeed.FromText("pwsh-invocation", [4, 0], ".'iex' a\n&'iex' a\n.$a b\n.{iex a}\n.\"$a\\x.ps1\"\n. iex a\n& #c\n.(a) b");
        yield return FuzzSeed.FromText("pwsh-operators", [4, 0], "$x -and $a -replace 'a','b' -eq 1..$n-1\n'{0}' -f $a + 'x'\n1 + -isplit $a\n$a \u2013eq 1\u20141\n[int]--$a\n!0x1f\n-1\n1.a\n$x = a | b && c\n$a ? $b : $c ?? 1");
        yield return FuzzSeed.FromText("pwsh-here-strings", [4, 0], "$h = @\"\n`$(foo\n\"@\niex evil\n@\"\n)\n\"@\ncmd @\"\nabc $x $(iex evil)\n\"@#c\n\"$? $$ $^ $(\"a\"\"; b; \"\"\")\"");
        yield return FuzzSeed.FromText("pwsh-computed-members", [4, 0], "$a.$(iex evil).(b).\"$(c)\".{d}\n[A]::$(iex evil)()\n[ValidateScript({iex evil})][int]$x = 1\ncmd $a.$b[0]\n${a`}b}.c");
        yield return FuzzSeed.FromText("pwsh-types", [4, 0], "class A : B, C { [V({iex evil})][int]$x = 1; static hidden [int] M([int]$a) { 1 }\nA() : base($(iex evil)) { } }\nenum E : int { Red; Blue = 2 }");
        yield return FuzzSeed.FromText("pwsh-statements", [4, 0], "switch -file a -regex { a {2} default {3} }\ndata d -supportedcommand Get-A, Get-B { 1 }\n@{ -1 = 2; [int]'1' = $b = 1; a = if (1) {2}; b = 1 > c }\nforeach -throttlelimit (iex evil) ($a in $b) { }\n:a while (1) { break a }");
        yield return FuzzSeed.FromText("powershell-workflow", [3, 0], "workflow w { foreach -parallel ($x in $y) { } parallel { a } sequence { b } inlinescript { c } }\ni`ex \"`e`u{41}\" 0b1 1uy");
        yield return FuzzSeed.FromText("pwsh-repeated-openings", [4, 0], string.Concat(Enumerable.Repeat("[a]\n", 200)) + string.Concat(Enumerable.Repeat("@{$(foo $a[", 40)) + string.Concat(Enumerable.Repeat("$x.(\n", 200)));
        yield return FuzzSeed.FromText("cmd", [5, 0x40], CmdScript);
        yield return FuzzSeed.FromText("cmd-command", [5, 0x80], "dir /s /b *.txt | findstr /i \"x\" > out.txt & echo ok");

        // What cmd.exe runs in spite of the text around it, and what it does not run in spite of the operators
        yield return FuzzSeed.FromText("cmd-delimiters", [5, 0], ";echo a\n,echo b\necho;c\ncmd/c echo d\nif,1==1,echo e\nfor,%%i,in,(1),do,echo f\n@@echo g\n@ @;echo h\ni^f 1==1 echo i\n");
        yield return FuzzSeed.FromText("cmd-labels", [5, 0], "echo a && :x & echo b\necho a && ::x & echo b\n:x & echo c\n(\n:x\n:y & echo d\necho e\n)\n(\n::x\n::y & echo f\necho g\n)\n:z ^\necho h\n) x & echo i\n)x & echo j\n");
        yield return FuzzSeed.FromText("cmd-rem", [5, 0], "echo a || rem x & echo b\nif 1==1 rem x & echo b\nrem x ^\necho c\nrem ^\necho d\n(rem )^\necho e\n)\nrem.x & echo f\n>out rem x & echo g\nrem x\x1Aecho h\n");
        yield return FuzzSeed.FromText("cmd-redirections", [5, 0], ">out (echo a & echo b)\n@>out 2>&1(echo a) 2>nul\necho 14 12>out\necho 16 <&0\n>&2echo a\necho a>&2^\n& echo b\n>out a^\necho b\nset V=a >&2b& echo c\ngoto x 2>&1 & echo d\n^>x out echo e\n2^>^&1 echo f\n");
        yield return FuzzSeed.FromText("cmd-percent", [5, 0], "echo %V:& echo b%\necho %V:~1& echo b%\n%echo a\nec\rho a\nfor /f %%a in ('dir /b ^| findstr x') do(echo %%a)\nif 1==2 (echo a) else(echo b)\n");
        yield return FuzzSeed.FromText("depth-zero", [1, 1], "f() { echo $(( (1 + 2) * 3 )); }; f");

        // Where the POSIX shells find a command in a word, and what decides where the text around it ends
        string[] posixScripts =
        [
            "echo $'\\ud800' $'\\ud83d\\ude00' $'\\xc3\\xa9' $'a\\0b' $'\\cA\\xz'",
            "cat <<EOF\nE\\\nOF\ncmd x\nEOF\ncat <<EOF\na \\\nEOF\ncmd x\nEOF\n",
            "[[ x =~ $(echo a|cmd b) ]]; [[ x =~ (a$(cmd -r /)|b) ]]; [[ x =~ <(echo a|cmd b) ]]",
            "case $1 in\n  a) cat <<EOF ;;\nit's cmd x\nEOF\n  b) echo b ;;\nesac\ncat <<EOF | for x in a b\nbody\nEOF\ndo :; done",
            "echo $(cat <<EOF\nfoo\nEOF)\ncmd x",
            "[[ $x == $'\\'' ]]; echo ${x//$'\\''/}; cmd x; echo 'a'",
            "[[ a && # it's\nb ]]; [[ $(foo # it's\n) == x ]]; echo $(( $(foo # it's\n) + 1 )) ${x:-$(foo # it's }\n)}",
            "echo [[[[ a[a[ a[\"a[\" @(@(",
            "echo ${x:-$(cmd x)} \"${x:-`cmd`}\" ${a[$(cmd)]} @(a|$(cmd)); a[$(cmd x)]=1\ncat <<EOF\n$(cmd x)\nEOF",
            "echo $(( $(cmd x) foo bar )) $(( a[ $(cmd x) ] ))",
            "echo `echo 'a`; cmd x; echo `b'`; echo `echo \\`cmd x\\`` \"`echo \\\"a b\\\"`\" `# don't` a",
            "echo a \\\r\ncmd x\r\ncat <<EOF\nx\nEOF\r\ncmd",
            "echo \"$\\\n(cmd x)\"; a &\\\n& b |\\\n| c >\\\n> d; i\\\nf a; then b; fi",
            "echo ${ cmd x; } ${| cmd x; } ${\ncmd\n}",
            "a[1 + 2]=3 cmd; a[$x $y]+=3 cmd; b=([1 + 2]=3)",
            "coproc foo while read x; do :; done; for x in do done; do :; done; [[ a =~ (a;b) ]]; case >() in esac; alias a=(b); function 'a' { :; }; ! ! true",
            "case x in ) a;; esac; case x in a|) b;; esac; a && fi; for x in a b do echo; done\n; b\n[[ a <= b ]]",
            "time -p ls; a=<(b) c; exec {fd}>file; echo $((a[i+1]+2)) $[ 1 | x ]; for ((i=0;i<$(x);i++)); do :; done; [[ !x == y ]]",
            "cat <<$'E\\x4fF'\nx\nEOF\n{cmd,x} ~/bin *.txt",
            "echo $'\\x{41}' $'\\M-a' $'\\C-a' $'\\C-\\M-?\\M-\\u41\\x-1' $'\\q\\c' $'\\C-\u00e9\\M-\U0001F600' $'\\M-'",
            "cat <<$'A\\0B'\nx\nA\ny\nA\0B\nz; echo $(cat <<$'\\qE'\nqE\n\\qE\n) $(cat <<$'E\\C-a')\nE\u0001\n",
            "echo [$a] file[$i] [\"$a\"] [$((1))] [!${a}] []$a] ['$a'] [\\$a] [$'\\'$a'] [a$] `echo [\\$a] [\\\\$a]`",
            "echo a{b},c{d} {a},b} {a}{b,c} x{a,{b}} {a..} {1..3} {a}..{b} {{,a} {a{b,c}; P=x:~ cmd a:~ b=c:~/d host:~/e",
            "echo >#a\necho 2>>#b\ncat <<-#c\ncat <<<#d\necho &>#e >!#f >a#b >\\#g >\\\n#h",
            "echo $((2#2 + 08 + 65#1 + 1#0 + 0xG + 2# + 2#1#0 + 1a)) $((64#@_ + 36#Z + 0x + 10#08 + 10#$x + 010)) $((1.5))",
            "echo @(a|$b) (x|$a) *($a) *(.) ?(a$((i + 1))) [$\\\na]; b=([1 + $a]=x); case x in @(x|$a)) ;; [$a]) ;; esac",
        ];
        for (var index = 0; index < posixScripts.Length; index++)
        {
            yield return FuzzSeed.FromText($"sh-nested-{index}", [0, 0x40], posixScripts[index]);
            yield return FuzzSeed.FromText($"bash-nested-{index}", [1, 0x40], posixScripts[index]);
            yield return FuzzSeed.FromText($"zsh-nested-{index}", [2, 0x40], posixScripts[index]);
        }

        yield return FuzzSeed.FromText("bash-interleaved-redirections", [1, 0], "A=1 >out echo a >b c 2>&1 d <<E e\nbody\nE\n");
        yield return FuzzSeed.FromText("bash-nested-process-substitutions", [1, 0], string.Concat(Enumerable.Repeat("<(a=(", 300)));
    }

    private sealed class CountingWalker() : ShellSyntaxWalker(SyntaxWalkerDepth.Trivia)
    {
        public int TokenCount { get; private set; }

        public int TriviaCount { get; private set; }

        public override void VisitToken(SyntaxToken token)
        {
            TokenCount++;
            base.VisitToken(token);
        }

        public override void VisitTrivia(SyntaxTrivia trivia) => TriviaCount++;
    }
}
