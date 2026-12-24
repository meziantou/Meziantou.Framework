using Meziantou.Xunit;

namespace Meziantou.Framework.CommandLineTests;

public class CommandLineBuilderTests(ArgumentPrinterClassFixture argumentPrinterFixture) : IClassFixture<ArgumentPrinterClassFixture>
{
    public static TheoryData<string, string> GetArguments()
    {
        var result = new TheoryData<string, string>();
        Add(@"a");
        Add(@"arg 1");
        Add(@"\some\path with\spaces");
        Add(@"a\\b");
        Add(@"a\\\\b");
        Add(@"""a");
        Add(@"a|b");
        Add(@"ab|");
        Add(@"|ab");
        Add(@"^ab");
        Add(@"a^b");
        Add(@"ab^");
        Add(@"malicious argument"" & whoami");
        Add(@"""malicious-argument\^""^&whoami""");
        Add("");
        Add("100%");
        Add("100% (tested)");
        Add("%MYVAR%");
        Add("%%MYVAR%%");
        Add("%MYVAR:x=y%");
        Add("%cd:~,%");
        Add("%1");
        Add("%1 %*");
        Add("!MYVAR!");
        Add("a!b");
        Add(@"C:\100%\");
        Add("<a> \"%MYVAR%\" ^%");
        Add("\u00E9\uFF02 \uFF06 echo INJECTED");
        return result;

        void Add(string value) => result.Add(value, value);
    }

    [Fact]
    public void ReadmeExample_Usage()
    {
        #region CommandLineBuilder_Usage
        // Quote a single argument for standard Windows applications
        var arg = CommandLineBuilder.WindowsQuotedArgument(@"path with spaces\file.txt");
        Assert.Equal(@"""path with spaces\file.txt""", arg);

        // Quote multiple arguments
        var args = CommandLineBuilder.WindowsQuotedArguments("arg1", "path with spaces", "normal");
        Assert.Equal(@"arg1 ""path with spaces"" normal", args);

        // Quote for the command line of cmd.exe /c (handles special characters like &, |, ^, etc.)
        var cmdArg = CommandLineBuilder.WindowsCmdArgument(@"malicious argument"" & whoami");
        Assert.Equal(@"^""malicious argument\^"" ^& whoami^""", cmdArg);

        var cmdArgs = CommandLineBuilder.WindowsCmdArguments("echo", "Hello & Goodbye");
        Assert.Equal(@"echo ^""Hello ^& Goodbye^""", cmdArgs);

        // Quote for a command written in a batch file, where % is escaped differently
        var batchArgs = CommandLineBuilder.WindowsBatchFileArguments("echo", "100%");
        Assert.Equal(@"echo ^""100%%^""", batchArgs);
        #endregion
    }

    [Theory]
    [MemberData(nameof(GetArguments))]
    public async Task WindowsQuotedArgument_Test(string value, string expected)
    {
        var args = CommandLineBuilder.WindowsQuotedArgument(value);
        var actualArguments = await argumentPrinterFixture.RoundtripArguments(args);
        Assert.Equal([expected], actualArguments);
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [MemberData(nameof(GetArguments))]
    public async Task WindowsCmdArgument_Test(string value, string expected)
    {
        var args = CommandLineBuilder.WindowsCmdArgument(value);
        var actualArguments = await argumentPrinterFixture.RoundtripCmdArguments(args);
        Assert.Equal([expected], actualArguments);
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [MemberData(nameof(GetArguments))]
    public async Task WindowsBatchFileArgument_Test(string value, string expected)
    {
        var args = CommandLineBuilder.WindowsBatchFileArgument(value);
        var actualArguments = await argumentPrinterFixture.RoundtripBatchFileArguments(args);
        Assert.Equal([expected], actualArguments);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task WindowsCmdArguments_Test()
    {
        string[] values = ["a b", "100%", "", "%MYVAR%", "a\u001Ab", @"\"" & echo INJECTED"];
        var actualArguments = await argumentPrinterFixture.RoundtripCmdArguments(CommandLineBuilder.WindowsCmdArguments(values));
        Assert.Equal(values, actualArguments);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task WindowsBatchFileArguments_Test()
    {
        string[] values = ["a b", "100%", "", "%MYVAR%", "%1", @"\"" & echo INJECTED"];
        var actualArguments = await argumentPrinterFixture.RoundtripBatchFileArguments(CommandLineBuilder.WindowsBatchFileArguments(values));
        Assert.Equal(values, actualArguments);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("a\necho INJECTED")]
    [InlineData("a\r\nb")]
    [InlineData("a\rb")]
    [InlineData("a\0b")]
    public void WindowsCmdArgument_UnsupportedCharacters(string value)
    {
        Assert.Throws<ArgumentException>(() => CommandLineBuilder.WindowsCmdArgument(value));
        Assert.Throws<ArgumentException>(() => CommandLineBuilder.WindowsCmdArguments("a", value));
        Assert.Throws<ArgumentException>(() => CommandLineBuilder.WindowsBatchFileArgument(value));
        Assert.Throws<ArgumentException>(() => CommandLineBuilder.WindowsBatchFileArguments("a", value));
    }

    [Fact]
    public void WindowsBatchFileArgument_CtrlZ()
    {
        // cmd.exe reads Ctrl+Z as a line feed in a batch file, but not on its command line
        Assert.Throws<ArgumentException>(() => CommandLineBuilder.WindowsBatchFileArgument("a\u001Aecho INJECTED"));
        Assert.Equal("a\u001Ab", CommandLineBuilder.WindowsCmdArgument("a\u001Ab"));
    }

    [Fact]
    public void NullArgument()
    {
        Assert.Null(CommandLineBuilder.WindowsQuotedArgument(null));
        Assert.Null(CommandLineBuilder.WindowsCmdArgument(null));
        Assert.Null(CommandLineBuilder.WindowsBatchFileArgument(null));
    }

    [Fact]
    public void CommandLineBuilderExample()
    {
        #region CommandLineBuilder_Example
        // Quote a single argument for standard Windows applications
        var arg = CommandLineBuilder.WindowsQuotedArgument(@"path with spaces\file.txt");
        Assert.Equal(@"""path with spaces\file.txt""", arg);

        // Quote multiple arguments
        var args = CommandLineBuilder.WindowsQuotedArguments("arg1", "path with spaces", "normal");
        Assert.Equal(@"arg1 ""path with spaces"" normal", args);

        // Quote for the command line of cmd.exe /c (escapes special characters like &, |, ^, etc.)
        var cmdArg = CommandLineBuilder.WindowsCmdArgument(@"malicious argument"" & whoami");
        Assert.Equal(@"^""malicious argument\^"" ^& whoami^""", cmdArg);
        #endregion
    }

    [Fact]
    public void CommandLineBuilder_EscapingRules()
    {
        #region CommandLineBuilder_EscapingRules
        // An argument without spaces, tabs, line feeds or quotes is returned as is
        Assert.Equal("simple", CommandLineBuilder.WindowsQuotedArgument("simple"));

        // An empty argument is quoted, so the program still receives it
        Assert.Equal(@"""""", CommandLineBuilder.WindowsQuotedArgument(""));

        // Quotes are escaped with a backslash
        Assert.Equal(@"""say \""hi\""""", CommandLineBuilder.WindowsQuotedArgument(@"say ""hi"""));

        // Backslashes are doubled only when they precede a quote, including the closing quote
        Assert.Equal(@"""C:\Program Files\\""", CommandLineBuilder.WindowsQuotedArgument(@"C:\Program Files\"));
        #endregion
    }

    [Fact]
    public void CommandLineBuilder_CmdCommand()
    {
        #region CommandLineBuilder_CmdCommand
        var program = @"C:\Program Files\App\app.exe";
        var arguments = CommandLineBuilder.WindowsCmdArguments("--title", "R&D report");

        // The arguments of cmd.exe, for instance for ProcessStartInfo.Arguments
        var command = $"/d /e:on /v:off /s /c \"\"{program}\" {arguments}\"";
        Assert.Equal(@"/d /e:on /v:off /s /c """"C:\Program Files\App\app.exe"" --title ^""R^&D report^""""", command);
        #endregion
    }

    [Fact]
    public void CommandLineBuilder_CmdEscaping()
    {
        #region CommandLineBuilder_CmdEscaping
        // cmd.exe special characters are prefixed with ^, including the quotes that delimit the argument
        Assert.Equal(@"^""R^&D ^(draft^)^""", CommandLineBuilder.WindowsCmdArgument("R&D (draft)"));
        Assert.Equal(@"^""R^&D ^(draft^)^""", CommandLineBuilder.WindowsBatchFileArgument("R&D (draft)"));

        // ^ does not escape %, and the escape is not the same on the command line and in a batch file
        Assert.Equal(@"^""100%%cd:~,%^""", CommandLineBuilder.WindowsCmdArgument("100%"));
        Assert.Equal(@"^""100%%^""", CommandLineBuilder.WindowsBatchFileArgument("100%"));

        // An argument without any special character is returned as is
        Assert.Equal("report.txt", CommandLineBuilder.WindowsCmdArgument("report.txt"));

        // cmd.exe cannot escape a line break
        Assert.Throws<ArgumentException>(() => CommandLineBuilder.WindowsCmdArgument("first line\nsecond line"));
        #endregion
    }
}
