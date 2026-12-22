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
        "@echo off", "set ", "set /a ", "set \"x=1\"", "%x%", "!x!", "%%i", "%~dp0", "goto ", ":eof", "call ", "rem ", "::", "^", "if exist ", "if errorlevel 1 ", "for /f ", "for /l ", "setlocal enabledelayedexpansion", "endlocal", "else (", " equ ", "==", "(", ")",
        "\\\n", "\\\r\n", "$\\\n(", "${ ", "${| ", "${x:-", "${x#", "${x/", "${a[", "$[", "a[1 2]=", "a[$(cmd)]=", "]=", "]+=", "=~ ", " =~ (", "@(", "+(", "!(", "\\`", "\\\"", "<<$'E\\x4fF'", "<<'EOF'", "\nEOF\n",
        "\\ud800", "$'\\ud800'", "$'\\''", "$'\\cA'", "$'\\xc3'", "# it's\n", "for ((;;))", "time -p ", "{fd}>", "{a,b}", "\0",
    ];

    /// <summary>Byte 0: the dialect. Byte 1: the nesting limit, and bit 7 also parses the text as a single command. Then the script.</summary>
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

        foreach (var node in root.DescendantNodes())
        {
            if (node is PosixHereDocumentSyntax { Redirection: { } redirection } hereDocument)
            {
                FuzzAssert.True(ReferenceEquals(hereDocument, redirection.HereDocument), "The redirection of a here-document does not lead back to it");
            }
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

        if ((flags & 0x80) != 0)
        {
            var statement = ShellSyntaxTree.ParseCommand(text, options);
            SyntaxTreeInvariants.CheckSubtree(statement, text);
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

        // cmd gives a meaning to the names of its built-in commands, and a quoted name is not a command in PowerShell
        var name = dialect.Family == ShellDialectFamily.Posix ? words[0] : "program";

        ShellCommandSyntax command;
        try
        {
            command = SyntaxFactory.Command(dialect, name, arguments);
        }
        catch (ArgumentException) when (dialect.Family == ShellDialectFamily.Cmd && text.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            // Documented: cmd cannot write a line break in a word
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
        yield return FuzzSeed.FromText("sh-depth", [0, 2], "if a; then if b; then if c; then { ( echo $( echo $( echo x ) ) ) }; fi; fi; fi");
        yield return FuzzSeed.FromText("zsh", [2, 0], ZshScript);
        yield return FuzzSeed.FromText("powershell", [3, 0], PowerShellScript);
        yield return FuzzSeed.FromText("pwsh", [4, 0], PwshScript);
        yield return FuzzSeed.FromText("pwsh-command", [4, 0x80], "Get-ChildItem -Recurse | Select-Object -First 5; Write-Host done");

        // PowerShell reads the typographic quotes as quotes, and any quote of a kind closes a string that another opened
        yield return FuzzSeed.FromText("pwsh-typographic-quotes", [4, 0], "Write-Output \u2018a\u2019 'b\u2019\u2019c' \u201Cd $x\u201D \"e\u201D\u201Df\" g\u2019h i\u2019 'x\u2019; calc; \u2019'\n$s = @\u2019\nbody\n'@\n$t = @\u201C\nbody $x\n\u201E@\n");
        yield return FuzzSeed.FromText("pwsh-typographic-quotes-command", [4, 0x80], "Write-Output 'x\u2018\u2018; calc; \u2018\u2018' 'a\u201B\u201B' \u201Cq\u201D");

        // The words the parser checks after reading them: the dot-source operator, a parameter that binds the next
        // argument, and the stop-parsing token, also after a comment or a space that is not trivia
        yield return FuzzSeed.FromText("pwsh-command-words", [4, 0], ". \n. ./a.ps1\nGet-Item -Path:\nGet-Item -Path: x -1: -:\ncmd --% $x | y\ncmd <# c #> --% $x\ncmd \u00A0--% $x\ncmd a--% '--%' $x\n");

        // The stop-parsing token makes the rest of the line one literal word, up to a `|` or a `&&` outside double quotes
        yield return FuzzSeed.FromText("pwsh-stop-parsing", [4, 0], "cmd <# c #> --% $x & y ; z\ncmd \u00A0--% $x | y $z\ncmd --% \"a | b\" $x|y --% \u201Cc && d\u201D && e\ncmd --% it's # c || f\ncmd --%|g\n");
        yield return FuzzSeed.FromText("powershell-stop-parsing", [3, 0], "cmd --% /c echo $x & more | sort\ncmd --% a\"b|c\"d | y\n");
        yield return FuzzSeed.FromText("cmd", [5, 0], CmdScript);
        yield return FuzzSeed.FromText("cmd-command", [5, 0x80], "dir /s /b *.txt | findstr /i \"x\" > out.txt & echo ok");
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
        ];
        for (var index = 0; index < posixScripts.Length; index++)
        {
            yield return FuzzSeed.FromText($"sh-nested-{index}", [0, 0], posixScripts[index]);
            yield return FuzzSeed.FromText($"bash-nested-{index}", [1, 0], posixScripts[index]);
            yield return FuzzSeed.FromText($"zsh-nested-{index}", [2, 0], posixScripts[index]);
        }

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
