using System.Dynamic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Meziantou.Framework.Templating.Tests;

public class TemplateTest
{
    [Fact]
    public void ReadmeExample_Basic()
    {
        #region Template_Basic
        using var template = new Template();
        template.Load("Hello World!");
        var result = template.Run();
        Assert.Equal("Hello World!", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Parameters()
    {
        #region Template_Parameters
        using var template = new Template();
        template.Load("Hello <%=Name%>!");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        var result = template.Run("Meziantou");
        Assert.Equal("Hello Meziantou!", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_NamedParameters()
    {
        #region Template_NamedParameters
        using var template = new Template();
        template.Load("Hello <%=Name%>!");
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            { "Name", "Meziantou" },
        };
        foreach (var argument in arguments)
        {
            template.Arguments.Add(new TemplateArgument(argument.Key, argument.Value?.GetType()));
        }

        var result = template.Run(arguments);
        Assert.Equal("Hello Meziantou!", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ThrowOnMissingArgument()
    {
        #region Template_ThrowOnMissingArgument
        using var template = new Template { ThrowOnMissingArgument = true };
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        template.Load("Hello <%=Name%>!");

        var exception = Assert.Throws<TemplateException>(() => template.Run(new Dictionary<string, object?>(StringComparer.Ordinal)));
        Assert.Equal("No value was provided for the argument 'Name'.", exception.Message);
        #endregion
    }

    [Fact]
    public void ReadmeExample_EvaluationBlock()
    {
        #region Template_EvaluationBlock
        using var template = new Template();
        template.Load("2 + 2 = <%= 2 + 2 %>");
        var result = template.Run();
        Assert.Equal("2 + 2 = 4", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_StatementBlock()
    {
        #region Template_StatementBlock
        using var template = new Template();
        template.Load("Numbers: <% for(int i = 1; i <= 5; i++) { %><%= i %><% } %>");
        var result = template.Run();
        Assert.Equal("Numbers: 12345", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ClassMemberBlock()
    {
        #region Template_ClassMemberBlock
        using var template = new Template();
        template.Load("""
            <%+private static string Prefix() => "Item"; %>
            <%= Prefix() %> 1
            """);
        var result = template.Run();
        Assert.Equal("Item 1", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_MixedContent()
    {
        #region Template_MixedContent
        using var template = new Template();
        template.Load("""
            <% for(int i = 1; i <= 3; i++) { %>
              Item <%= i %>: <%= i * 10 %>
            <% } %>
            """);
        var result = template.Run();
        Assert.Equal("""
              Item 1: 10
              Item 2: 20
              Item 3: 30

            """, result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Directives()
    {
        #region Template_Directives
        using var template = new Template();
        template.Load("""
            <%@ reference alias=MyAlias c:\libs\my-library.dll %>
            <%@ include c:\templates\shared-helpers.cs %>
            """);

        var directives = template.Blocks.OfType<DirectiveBlock>().ToList();
        Assert.Equal("reference", directives[0].Name);
        Assert.Equal(@"alias=MyAlias c:\libs\my-library.dll", directives[0].Value);
        Assert.Equal("include", directives[1].Name);
        Assert.Equal(@"c:\templates\shared-helpers.cs", directives[1].Value);
        #endregion
    }

    [Fact]
    public void ReadmeExample_AssemblyReferences()
    {
        #region Template_AssemblyReferences
        using var template = new Template();
        template.AssemblyReferences.Add(typeof(string));
        template.AssemblyReferences.Add(typeof(Template).Assembly, "TemplatingAlias");
        template.AssemblyReferences.Add(typeof(Template).Module);
        template.AssemblyReferences.Add(@"c:\libs\other-library.dll");
        template.IncludedSourceFiles.Add(@"c:\templates\shared-helpers.cs");
        #endregion

        Assert.HasCount(4, template.AssemblyReferences);
        Assert.Single(template.IncludedSourceFiles);
    }

    [Fact]
    public void ReadmeExample_CustomDelimiters()
    {
        #region Template_CustomDelimiters
        using var template = new Template
        {
            StartCodeBlockDelimiter = "{{",
            EndCodeBlockDelimiter = "}}",
        };
        template.Load("Hello {{=Name}}!");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        var result = template.Run("World");
        Assert.Equal("Hello World!", result);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EscapeDelimiter()
    {
        #region Template_EscapeDelimiter
        using var template = new Template();
        template.Load("<%<%= Name %> writes <%= 1 + 1 %>");

        var result = template.Run();
        Assert.Equal("<%= Name %> writes 2", result);
        #endregion
    }

    [Fact]
    public void DocumentationExample_EscapeCustomDelimiter()
    {
        #region Template_EscapeCustomDelimiter
        using var template = new Template
        {
            StartCodeBlockDelimiter = "{{",
            EndCodeBlockDelimiter = "}}",
        };
        template.Load("{{{{Name}} is {{=Name}}");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));

        var result = template.Run("John");
        Assert.Equal("{{Name}} is John", result);
        #endregion
    }

    [Theory]
    [InlineData("<%<%", "<%")]
    [InlineData("<%<%a", "<%a")]
    [InlineData("a<%<%", "a<%")]
    [InlineData("a<%<%b", "a<%b")]
    [InlineData("<%<%<%<%", "<%<%")]
    [InlineData("a<%<%b<%<%c", "a<%b<%c")]
    [InlineData("<%<%<%=1%>", "<%1")]
    [InlineData("<%=1%><%<%", "1<%")]
    [InlineData("<%<%<%<%<%=1%><%<%", "<%<%1<%")]
    [InlineData("a%>b", "a%>b")]
    [InlineData("%><%<%%>", "%><%%>")]
    [InlineData("<%<%%>", "<%%>")]
    [InlineData("<%<%<% unterminated", "<%<% unterminated")]
    [InlineData("<%<%<%", "<%<%")]
    [InlineData("<%=\"<%<%\"%>", "<%<%")]
    [InlineData("<<%<%>", "<<%>")]
    public void Template_EscapedStartDelimiter(string text, string expected)
    {
        using var template = new Template();
        template.Load(text);

        Assert.Equal(expected, template.Run());
    }

    [Theory]
    [InlineData("{{", "}}", "{{{{a}}", "{{a}}")]
    [InlineData("{{", "}}", "{{{{{{{{", "{{{{")]
    [InlineData("{{", "}}", "{{{{{{=1}}}", "{{1}")]
    [InlineData("<#", "#>", "<#<#= x #>", "<#= x #>")]
    [InlineData("%", "%", "100%% <%=1%", "100% <1")]
    [InlineData("$$", "$$", "$$$$$$=1$$", "$$1")]
    public void Template_EscapedStartDelimiter_CustomDelimiters(string startDelimiter, string endDelimiter, string text, string expected)
    {
        using var template = new Template
        {
            StartCodeBlockDelimiter = startDelimiter,
            EndCodeBlockDelimiter = endDelimiter,
        };
        template.Load(text);

        Assert.Equal(expected, template.Run());
    }

    [Fact]
    public void Template_EscapedStartDelimiter_IsMergedIntoOneTextBlock()
    {
        using var template = new Template();
        template.Load("a\n<%<%b<%<%c<%=1%>");

        var textBlock = Assert.Single(template.Blocks.OfType<TextBlock>());
        Assert.Equal("a\n<%b<%c", textBlock.Text);
        Assert.Equal(new TextPosition(1, 1, 0), textBlock.Start);
        Assert.Equal(new TextPosition(2, 11, 12), textBlock.End);

        var codeBlock = Assert.Single(template.Blocks.OfType<CodeBlock>());
        Assert.Equal(new TextPosition(2, 14, 15), codeBlock.Start);
    }

    [Fact]
    public void Template_EscapedStartDelimiter_LineOnlyStatementBlockStillSwallowsItsLine()
    {
        using var template = new Template();
        template.Load("<%<%\n<% var x = 1; %>\nb");

        Assert.Equal("<%\nb", template.Run());
    }

    [Fact]
    public void ReadmeExample_DefaultUsings()
    {
        #region Template_DefaultUsings
        using var template = new Template();
        template.Load("<%= Enumerable.Range(1, 5).Sum() %>");
        var result = template.Run();
        Assert.Equal("15", result);
        #endregion
    }

    [Fact]
    public void Template_DefaultUsings_TypesOutsideCoreLibAreAvailable()
    {
        using var template = new Template();
        template.Load("""
            <%
            var queue = new Queue<int>([1, 2]);
            var stack = new Stack<int>([3]);
            var uri = new Uri("https://example.com/path");
            var writer = Console.Out;
            %><%= queue.Sum() + stack.Peek() %>|<%= uri.AbsolutePath %>|<%= writer is not null %>
            """);

        var result = template.Run();
        Assert.Equal("6|/path|True", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Template_DefaultUsing_CanBeImportedExplicitly(bool useDirective)
    {
        using var template = new Template();
        if (useDirective)
        {
            template.Load("<%@ using System.Linq %><%= Enumerable.Range(1, 5).Sum() %>");
        }
        else
        {
            template.Usings.Add("System.Linq");
            template.Load("<%= Enumerable.Range(1, 5).Sum() %>");
        }

        var result = template.Run();
        Assert.Equal("15", result);
        Assert.Single(template.SourceCode!.Split('\n'), line => string.Equals(line.Trim(), "using System.Linq;", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadmeExample_Usings()
    {
        #region Template_Usings
        using var template = new Template();
        template.Usings.Add("System.IO");
        template.Load("<%= Path.GetExtension(\"report.txt\") %>");
        var result = template.Run();
        Assert.Equal(".txt", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_UsingAlias()
    {
        #region Template_UsingAlias
        using var template = new Template();
        template.Usings.Add("SB = System.Text.StringBuilder");
        template.Load("<% var sb = new SB(); sb.Append(\"Hello\"); %><%= sb.ToString() %>");
        var result = template.Run();
        Assert.Equal("Hello", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_CustomOutputType()
    {
        #region Template_CustomOutputType
        using var template = new Template();
        template.OutputType = typeof(Output);
        template.Load("<%__output__.Write(\"Custom output\");%>");
        var result = template.Run();
        Assert.Equal("Custom output", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_DynamicParameters()
    {
        #region Template_DynamicParameters
        using var template = new Template();
        template.Load("Value: <%=Value%>");
        template.Arguments.Add(new TemplateArgument("Value", type: null)); // No type specified = dynamic
        var result = template.Run(42);
        Assert.Equal("Value: 42", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Build()
    {
        #region Template_Build
        using var template = new Template();
        template.Load("Hello <%=Name%>");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));

        // Compile the template
        template.Build(CancellationToken.None);

        // Run multiple times (compiled code is reused)
        var result1 = template.Run("Alice");
        var result2 = template.Run("Bob");
        Assert.Equal("Hello Alice", result1);
        Assert.Equal("Hello Bob", result2);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Debug()
    {
        #region Template_Debug
        using var template = new Template
        {
            Debug = true,
        };
        template.Load("<%=Value%>");
        template.Arguments.Add(new TemplateArgument("Value", typeof(int)));
        var result = template.Run(42);
        Assert.Equal("42", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_SourceCode()
    {
        #region Template_SourceCode
        using var template = new Template();
        template.Load("Hello <%=Name%>");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        template.Build(CancellationToken.None);

        // The generated C# class
        var sourceCode = template.SourceCode;
        Assert.Contains("public static void Run(dynamic __output__, global::System.String Name)", sourceCode);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Dispose()
    {
        #region Template_Dispose
        using var template = new Template { OutputType = typeof(Output) };
        template.Load("Hello <%=Name%>!");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        var result = template.Run("Meziantou");
        Assert.Equal("Hello Meziantou!", result);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Unloadable()
    {
        #region Template_Unloadable
        using var template = new Template { OutputType = typeof(Output) };
        template.Load("Hello <%=Name%>!");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        #endregion

        Assert.Equal("Hello Meziantou!", template.Run("Meziantou"));
    }

    [Fact]
    public void ReadmeExample_ErrorHandling()
    {
        #region Template_ErrorHandling
        using var template = new Template();
        template.Load("<%=InvalidExpression%>");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains("InvalidExpression", exception.Message);
        #endregion
    }

    [Fact]
    public void Template_Example()
    {
        #region Template_Example
        using var template = new Template();
        template.Load("Hello <%=Name%>!");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        var result = template.Run("Meziantou");
        Assert.Equal("Hello Meziantou!", result);
        #endregion
    }

    [Fact]
    public void DocumentationExample_LineOnlyBlocks()
    {
        #region Template_LineOnlyBlocks
        using var template = new Template();
        template.Load("""
            <ul>
            <% foreach (var item in new[] { "Apples", "Pears" }) { %>
              <li><%= item %></li>
            <% } %>
            </ul>
            """);

        var result = template.Run();
        Assert.Equal("""
            <ul>
              <li>Apples</li>
              <li>Pears</li>
            </ul>
            """, result);
        #endregion
    }

    [Fact]
    public void DocumentationExample_RunWithWriter()
    {
        #region Template_RunWithWriter
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Total", typeof(decimal)));
        template.Load("Total: <%= Total %>");

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        template.Run(writer, 1234.5m);
        Assert.Equal("Total: 1234.5", writer.ToString());
        #endregion
    }

    [Fact]
    public void DocumentationExample_ModelArgument()
    {
        #region Template_ModelArgument
        using var template = new Template();
        template.AssemblyReferences.Add(typeof(Invoice));
        template.Arguments.Add(new TemplateArgument("Invoice", typeof(Invoice)));
        template.Load("Invoice for <%= Invoice.Customer %>: <%= Invoice.ItemCount %> items");

        var result = template.Run(new Invoice("Contoso", 3));
        Assert.Equal("Invoice for Contoso: 3 items", result);
        #endregion
    }

    [Fact]
    public void DocumentationExample_UsingDirective()
    {
        #region Template_UsingDirective
        using var template = new Template();
        template.Load("""
            <%@ using System.IO %>
            <%= Path.GetFileNameWithoutExtension("report.txt") %>
            """);

        var result = template.Run();
        Assert.Equal("report", result);
        #endregion
    }

    [Fact]
    public void DocumentationExample_CustomDirective()
    {
        #region Template_CustomDirective
        using var template = new Template();
        template.Load("""
            <%@ outputextension .cs %>
            public class Generated { }
            """);

        var directive = template.Blocks.OfType<DirectiveBlock>()
            .Single(block => string.Equals(block.Name, "outputextension", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(".cs", directive.Value);
        Assert.Equal("public class Generated { }", template.Run());
        #endregion
    }

    [Fact]
    public void DocumentationExample_BaseClass()
    {
        #region Template_BaseClass
        using var template = new Template();
        template.AssemblyReferences.Add(typeof(ReportTemplateBase));
        template.BaseClassFullTypeName = typeof(ReportTemplateBase).FullName;
        template.Load("<%= Bullet(\"Apples\") %>");

        var result = template.Run();
        Assert.Equal("- Apples", result);
        #endregion
    }

    [Fact]
    public void DocumentationExample_SourceFileName()
    {
        #region Template_SourceFileName
        using var template = new Template { SourceFileName = "welcome.txt" };
        template.Load("""
            Hello
            <%= Nmae %>
            """);

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains("welcome.txt(2,5)", exception.Message);
        Assert.Contains("CS0103", exception.Message);
        #endregion
    }

    [Fact]
    public void DocumentationExample_RuntimeError()
    {
        #region Template_RuntimeError
        using var template = new Template();
        template.Load("<% throw new InvalidOperationException(\"Out of stock\"); %>");

        var exception = Assert.Throws<TargetInvocationException>(() => template.Run());
        var innerException = Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Equal("Out of stock", innerException.Message);
        #endregion
    }

    [Fact]
    public void Template_TextOnly()
    {
        // Arrange
        using var template = new Template();
        template.Load("Sample");
        template.OutputType = typeof(Output);

        // Act
        var result = template.Run();
        Assert.Equal("Sample", result);
    }

    [Fact]
    public void Template_CodeOnly()
    {
        // Arrange
        using var template = new Template();
        template.Load("<% " + template.OutputParameterName + ".Write(\"Sample\"); %>");

        // Act
        var result = template.Run();
        Assert.Equal("Sample", result);
    }

    [Fact]
    public void Template_CodeEval()
    {
        // Arrange
        using var template = new Template();
        template.Load("<%= \"Sample\" %>");

        // Act
        var result = template.Run();
        Assert.Equal("Sample", result);
    }

    [Fact]
    public void Template_CodeEval_VerbatimString()
    {
        using var template = new Template();
        template.Load("<%= @\"Sample\" %>");

        var result = template.Run();

        Assert.Equal("Sample", result);
    }

    [Fact]
    public void Template_CodeEvalParameter01()
    {
        // Arrange
        using var template = new Template();
        template.Load("Hello <%=Name%>!");
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));

        // Act
        var result = template.Run("Meziantou");
        Assert.Equal("Hello Meziantou!", result);
    }

    [Fact]
    public void Template_CodeEvalParameter02()
    {
        // Arrange
        using var template = new Template();
        template.Load("Hello <%=Name%>!");
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            { "Name", "Meziantou" },
        };
        foreach (var argument in arguments)
        {
            template.Arguments.Add(new TemplateArgument(argument.Key, argument.Value?.GetType()));
        }

        // Act
        var result = template.Run(arguments);
        Assert.Equal("Hello Meziantou!", result);
    }

    [Fact]
    public void Template_Loop01()
    {
        // Arrange
        using var template = new Template();
        template.Load("Hello <% for(int i = 1; i <= 5; i++ ) { %><%= i %><% } %>!");

        // Act
        var result = template.Run();
        Assert.Equal("Hello 12345!", result);
    }

    [Fact]
    public void Template_ClassMemberBlock_IsParsed()
    {
        using var template = new Template();
        template.Load("<%+ private static string Sample() => \"Sample\"; %>");

        var block = Assert.Single(template.Blocks.OfType<ClassMemberBlock>());
        Assert.StartsWith(" private static string Sample()", block.Text);
    }

    [Fact]
    public void Template_CodeEvalBlock_IsParsedWithoutPrefix()
    {
        using var template = new Template();
        template.Load("<%= 1 %>");

        var block = Assert.Single(template.Blocks.OfType<CodeBlock>(), codeBlock => codeBlock.IsExpression);
        Assert.StartsWith(" 1", block.Text);
    }

    [Fact]
    public void Template_DirectiveBlock_IsParsedWithoutPrefix()
    {
        using var template = new Template();
        template.Load("<%@ outputextension .cs %>");

        var block = Assert.Single(template.Blocks.OfType<DirectiveBlock>());
        Assert.StartsWith(" outputextension .cs", block.Text);
    }

    [Fact]
    public void Template_ClassMemberBlock_CanBeInvokedFromTemplate()
    {
        using var template = new Template();
        template.Load("""
            <%+ private static string Sample() => "Sample"; %>
            <%= Sample() %>
            """);

        var result = template.Run();

        Assert.Equal("Sample", result.Trim());
    }

    [Fact]
    public void Template_ClassMemberBlock_StrictSyntaxOnly()
    {
        using var template = new Template();
        template.Load("<% + private static string Sample() => \"Sample\"; %>");

        Assert.Empty(template.Blocks.OfType<ClassMemberBlock>());
        Assert.Single(template.Blocks.OfType<CodeBlock>());
    }

    [Fact]
    public void Template_ClassMemberBlock_IsGeneratedAtClassScope()
    {
        using var template = new TemplateWithoutCompilation();
        template.Load("""
            <%+private static string Sample() => "Sample"; %>
            <%= Sample() %>
            """);

        template.Build(CancellationToken.None);

        Assert.Contains("private static string Sample() => \"Sample\";", template.SourceCode);
        Assert.Contains("}" + Environment.NewLine + "#line ", template.SourceCode);
    }

    [Fact]
    public void Template_OverlappingStartDelimiter_ExpressionBlockIsParsed()
    {
        using var template = new Template
        {
            StartCodeBlockDelimiter = "<#",
            EndCodeBlockDelimiter = "#>",
        };
        template.Load("ValueTuple<<#= 1 #>>");

        var result = template.Run();

        Assert.Equal("ValueTuple<1>", result);
    }

    [Fact]
    public void Template_LineOnlyCodeBlock_DoesNotCreateTrailingTextNewLineBlock()
    {
        using var template = new Template
        {
            StartCodeBlockDelimiter = "<#",
            EndCodeBlockDelimiter = "#>",
        };
        template.Load("a\n<# var x = 0; #>\nb");

        var textBlocks = template.Blocks.OfType<TextBlock>().ToArray();

        Assert.Equal("a\nb", template.Run());
        Assert.HasCount(2, textBlocks);
        Assert.Equal("a\n", textBlocks[0].Text);
        Assert.Equal("b", textBlocks[1].Text);
    }

    [Fact]
    public void Template_LineOnlyDirective_DoesNotCreateTrailingTextNewLineBlock()
    {
        using var template = new Template
        {
            StartCodeBlockDelimiter = "<#",
            EndCodeBlockDelimiter = "#>",
        };
        template.Load("a\n<#@ using System.Text #>\nb");

        var textBlocks = template.Blocks.OfType<TextBlock>().ToArray();

        Assert.Equal("a\nb", template.Run());
        Assert.HasCount(2, textBlocks);
        Assert.Equal("a\n", textBlocks[0].Text);
        Assert.Equal("b", textBlocks[1].Text);
    }

    [Fact]
    public void Template_UntypedArgument()
    {
        // Arrange
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Name", type: null));
        template.Load("Hello <%= Name %>!");

        // Act
        var result = template.Run("John");
        Assert.Equal("Hello John!", result);
    }

    [Fact]
    public void Template_Debug()
    {
        // Arrange
        using var template = new Template
        {
            Debug = true,
        };
        template.Load("Hello <%= \n" +
                      "#if DEBUG\n" +
                      "\"debug\"\n" +
                      "#elif RELEASE\n" +
                      "\"release\"\n" +
                      "#else\n" +
                      "#error Error\n" +
                      "#endif\n" +
                      "%>!");

        // Act
        var result = template.Run();
        Assert.Equal("Hello debug!", result);
    }

    [Fact]
    public void Template_Release()
    {
        // Arrange
        using var template = new Template
        {
            Debug = false,
        };
        template.Load("Hello <%= \n" +
                      "#if DEBUG\n" +
                      "\"debug\"\n" +
                      "#elif RELEASE\n" +
                      "\"release\"\n" +
                      "#else\n" +
                      "#error Error\n" +
                      "#endif\n" +
                      "%>!");

        // Act
        var result = template.Run();
        Assert.Equal("Hello release!", result);
    }

    [Fact]
    public void Template_Directives_AreParsed_AndWellKnownDirectivesAreApplied()
    {
        using var template = new TemplateWithoutCompilation();
        template.Load("""
            <%@ USING System.Linq %>
            <%@ InHeRiTs CustomBase %>
            <%@implements IFoo, IBar %>
            <%@ ReFeReNcE /tmp/folder/assembly with spaces.dll %>
            <%@ reference alias=MyAlias /tmp/folder/assembly.dll %>
            <%@ Include /tmp/folder/Included.cs %>
            <%@ outputextension .cs %>
            """);

        var directives = template.Blocks.OfType<DirectiveBlock>().ToList();
        Assert.Collection(directives,
            directive =>
            {
                Assert.Equal("USING", directive.Name);
                Assert.Equal("System.Linq", directive.Value);
            },
            directive =>
            {
                Assert.Equal("InHeRiTs", directive.Name);
                Assert.Equal("CustomBase", directive.Value);
            },
            directive =>
            {
                Assert.Equal("implements", directive.Name);
                Assert.Equal("IFoo, IBar", directive.Value);
            },
            directive =>
            {
                Assert.Equal("ReFeReNcE", directive.Name);
                Assert.Equal("/tmp/folder/assembly with spaces.dll", directive.Value);
            },
            directive =>
            {
                Assert.Equal("reference", directive.Name);
                Assert.Equal("alias=MyAlias /tmp/folder/assembly.dll", directive.Value);
            },
            directive =>
            {
                Assert.Equal("Include", directive.Name);
                Assert.Equal("/tmp/folder/Included.cs", directive.Value);
            },
            directive =>
            {
                Assert.Equal("outputextension", directive.Name);
                Assert.Equal(".cs", directive.Value);
            });

        template.Build(CancellationToken.None);

        Assert.Equal("CustomBase", template.BaseClassFullTypeName);
        Assert.Contains("System.Linq", template.Usings);
        Assert.Equal(["IFoo", "IBar"], template.ImplementedInterfaces);
        Assert.Contains(template.AssemblyReferences, reference => string.Equals(reference.Path, "/tmp/folder/assembly with spaces.dll", StringComparison.Ordinal));
        Assert.Contains(template.AssemblyReferences, reference => string.Equals(reference.Path, "/tmp/folder/assembly.dll", StringComparison.Ordinal) && string.Equals(reference.Alias, "MyAlias", StringComparison.Ordinal));
        Assert.Contains(template.IncludedSourceFiles, fileReference => string.Equals(fileReference.Path, "/tmp/folder/Included.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Template_IncludeDirective_IncludesSourceFileInCompilation()
    {
        var sourceFilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(sourceFilePath, """
            public static class IncludedHelper
            {
                public static string GetValue() => "included";
            }
            """);

        try
        {
            using var template = new Template();
            template.Load($"""
                <%@ include {sourceFilePath} %>
                <%= IncludedHelper.GetValue() %>
                """);

            var result = template.Run();

            Assert.Equal("included", result.Trim());
        }
        finally
        {
            File.Delete(sourceFilePath);
        }
    }

    [Fact]
    public void Template_Directives_HavePositionMetadata()
    {
        const string Source = """
            line1
            <%@ outputextension .cs %>
            line3
            """;
        using var template = new Template();
        template.Load(Source);

        var directive = Assert.Single(template.Blocks!.OfType<DirectiveBlock>());
        Assert.Equal(2, directive.Start.Line);
        Assert.Equal(4, directive.Start.Column);
        Assert.Equal(Source.IndexOf(directive.Text, StringComparison.Ordinal), directive.Start.Index);
        Assert.Equal(2, directive.End.Line);
        Assert.True(directive.End.Column > directive.Start.Column);
        Assert.Equal(directive.Text.Length, directive.Span.Length);
        Assert.Equal(directive.Text, Source.AsSpan(directive.Start.Index, directive.Span.Length).ToString());
    }

    [Fact]
    public void Template_UnknownDirective_DoesNotEmitCode()
    {
        using var template = new Template();
        template.Load("Hello <%@ outputextension .cs %> World");

        var result = template.Run();

        Assert.Equal("Hello  World", result);
        Assert.Contains(template.Blocks!.OfType<DirectiveBlock>(), directive => string.Equals(directive.Name, "outputextension", StringComparison.Ordinal));
    }

    [Fact]
    public void Template_Blocks_HaveSpanMatchingOriginalText()
    {
        const string Source = "A<%= 1 %>B";
        using var template = new Template();
        template.Load(Source);

        foreach (var block in template.Blocks!)
        {
            Assert.Equal(block.Text.Length, block.Span.Length);
            Assert.Equal(block.Text, Source.AsSpan(block.Start.Index, block.Span.Length).ToString());
        }
    }

    [Fact]
    public void Template_Blocks_HaveCorrectSpanWithCRLF()
    {
        const string Source = "line1\r\n<%= 1 %>\r\nline3";
        using var template = new Template();
        template.Load(Source);

        var codeBlock = Assert.Single(template.Blocks!.OfType<CodeBlock>(), codeBlock => codeBlock.IsExpression);
        Assert.Equal(2, codeBlock.Start.Line);
        Assert.Equal(4, codeBlock.Start.Column);
        Assert.Equal(codeBlock.Text.Length, codeBlock.Span.Length);
        Assert.Equal(codeBlock.Text, Source.AsSpan(codeBlock.Start.Index, codeBlock.Span.Length).ToString());
    }

    [Fact]
    public void Template_CodeBlocks_EmitLineDirectivesWithoutFileName()
    {
        using var template = new TemplateWithoutCompilation();
        template.Load("<% var value = 0; %>");

        template.Build(CancellationToken.None);

        Assert.Contains("#line (1, 3) - (1, 19) 8 \"\"" + Environment.NewLine, template.SourceCode);
        Assert.Contains("#line default", template.SourceCode);
    }

    [Fact]
    public void Template_ExpressionAndClassMemberBlocks_EmitLineDirectivesWithFileName()
    {
        using var template = new TemplateWithoutCompilation
        {
            SourceFileName = "template.cs",
        };
        template.Load("<%= value %><%+ private int value; %>");

        template.Build(CancellationToken.None);

        Assert.Contains("#line (1, 4) - (1, 11) 25 \"template.cs\"", template.SourceCode);
        Assert.Contains("#line (1, 16) - (1, 36) 4 \"template.cs\"", template.SourceCode);
    }

    [Theory]
    [InlineData("line1\n    <% Missing(); %>")]
    [InlineData("line1\n    <%= Missing %>")]
    [InlineData("line1\n    <%+ private static string Value => Missing; %>")]
    [InlineData("line1\n<%\nvar value = 0;\nMissing();\n%>")]
    public void Template_LineDirectives_MapCompilerDiagnosticToTemplate(string source)
    {
        const string SourceFileName = "template.cs";
        using var template = new Template
        {
            SourceFileName = SourceFileName,
        };
        template.Load(source);
        var missingIndex = source.IndexOf("Missing", StringComparison.Ordinal);
        var lineStartIndex = source.LastIndexOf('\n', missingIndex, StringComparison.Ordinal) + 1;
        var expectedLine = source.AsSpan(0, missingIndex).Count('\n') + 1;
        var expectedColumn = missingIndex - lineStartIndex + 1;

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));

        Assert.Contains($"{SourceFileName}({expectedLine},{expectedColumn}", exception.Message);
    }

    [Fact]
    public void TextPosition_HasValueSemantics()
    {
        var position1 = new TextPosition(1, 1, 0);
        var position2 = new TextPosition(1, 1, 0);
        var position3 = new TextPosition(1, 2, 1);

        Assert.Equal(position1, position2);
        Assert.True(position1 == position2);
        Assert.True(position1 != position3);
        Assert.True(position1 < position3);
        Assert.True(position3 > position1);
        Assert.Equal(0, position1.CompareTo((object)position2));
        Assert.Contains("L1", position1.ToString());
    }

    [Fact]
    public void TextSpan_HasValueSemantics()
    {
        var start = new TextPosition(1, 1, 0);
        var middle = new TextPosition(1, 3, 2);
        var end = new TextPosition(1, 5, 4);
        var span1 = new TextSpan(start, middle);
        var span2 = new TextSpan(start, middle);
        var span3 = new TextSpan(start, end);

        Assert.Equal(span1, span2);
        Assert.True(span1 == span2);
        Assert.True(span1 != span3);
        Assert.True(span1 < span3);
        Assert.True(span3 > span1);
        Assert.Equal(2, span1.Length);
        Assert.Contains("..", span1.ToString());
    }

    [Fact]
    public void Template_Collections_CanBeModifiedBeforeBuild()
    {
        using var template = new Template();
        var argument = new TemplateArgument("Value", typeof(int));
        template.Arguments.Add(argument);
        template.Usings.Add("System");
        template.AssemblyReferences.Add("path/to/assembly.dll");
        template.IncludedSourceFiles.Add("path/to/include.cs");
        template.ImplementedInterfaces.Add("IFoo");
        template.Load("Hello");

        var customBlock = new TextBlock(template, "!", index: 10);
        template.Blocks.Add(customBlock);

        Assert.Contains(argument, template.Arguments);
        Assert.Contains("System", template.Usings);
        Assert.Contains(template.AssemblyReferences, reference => string.Equals(reference.Path, "path/to/assembly.dll", StringComparison.Ordinal));
        Assert.Contains(template.IncludedSourceFiles, fileReference => string.Equals(fileReference.Path, "path/to/include.cs", StringComparison.Ordinal));
        Assert.Contains("IFoo", template.ImplementedInterfaces);
        Assert.Contains(customBlock, template.Blocks);

        Assert.True(template.Arguments.Remove(argument));
        Assert.True(template.Usings.Remove("System"));
        Assert.True(template.AssemblyReferences.Remove(new AssemblyReference("path/to/assembly.dll")));
        Assert.True(template.IncludedSourceFiles.Remove(new FileReference("path/to/include.cs")));
        Assert.True(template.ImplementedInterfaces.Remove("IFoo"));
        Assert.True(template.Blocks.Remove(customBlock));
    }

    [Fact]
    public void AssemblyReferenceCollection_AddHelpers_CreateReferences()
    {
        var templateAssemblyPath = typeof(Template).Assembly.Location;
        var modulePath = typeof(Template).Module.Assembly.Location;
        var collection = new AssemblyReferenceCollection();
        collection.Add(typeof(Template));
        collection.Add(typeof(Template).Assembly);
        collection.Add(typeof(Template).Module);
        collection.Add("path/to/assembly.dll");
        collection.Add("path/to/aliased.dll", "AliasedReference");

        Assert.Contains(collection, reference => string.Equals(reference.Path, templateAssemblyPath, StringComparison.Ordinal) && reference.Alias is null);
        Assert.Contains(collection, reference => string.Equals(reference.Path, modulePath, StringComparison.Ordinal) && reference.Alias is null);
        Assert.Contains(collection, reference => string.Equals(reference.Path, "path/to/assembly.dll", StringComparison.Ordinal) && reference.Alias is null);
        Assert.Contains(collection, reference => string.Equals(reference.Path, "path/to/aliased.dll", StringComparison.Ordinal) && string.Equals(reference.Alias, "AliasedReference", StringComparison.Ordinal));
    }

    [Fact]
    public void Template_Load_ThrowsOnceBuilt()
    {
        using var template = new Template();
        template.Load("text");
        template.Build(CancellationToken.None);

        Assert.Throws<InvalidOperationException>(() => template.Load("another text"));
    }

    [Fact]
    public void Template_Collections_ValidateNullAndEmptyItems()
    {
        using var template = new Template();

        Assert.Throws<ArgumentNullException>(() => template.Arguments.Add(null!));
        Assert.Throws<ArgumentNullException>(() => template.Usings.Add(null!));
        Assert.Throws<ArgumentNullException>(() => template.AssemblyReferences.Add((AssemblyReference)null!));
        Assert.Throws<ArgumentNullException>(() => template.IncludedSourceFiles.Add((FileReference)null!));
        Assert.Throws<ArgumentNullException>(() => template.ImplementedInterfaces.Add(null!));
        Assert.Throws<ArgumentNullException>(() => template.Blocks.Add(null!));

        Assert.Throws<ArgumentException>(() => template.Arguments.Add(new TemplateArgument(string.Empty, typeof(int))));
        Assert.Throws<ArgumentException>(() => template.Usings.Add(string.Empty));
        Assert.Throws<ArgumentException>(() => template.AssemblyReferences.Add(string.Empty));
        Assert.Throws<ArgumentException>(() => template.IncludedSourceFiles.Add(string.Empty));
        Assert.Throws<ArgumentException>(() => template.ImplementedInterfaces.Add(string.Empty));
        Assert.Throws<ArgumentException>(() => new AssemblyReference("path/to/assembly.dll", " "));
    }

    [Fact]
    public void Template_Collections_AreFrozenAfterBuild()
    {
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Name", typeof(string)));
        template.Load("Hello <%= Name %>!");

        template.Build(CancellationToken.None);

        Assert.True(template.Arguments.IsFrozen);
        Assert.True(template.Usings.IsFrozen);
        Assert.True(template.AssemblyReferences.IsFrozen);
        Assert.True(template.IncludedSourceFiles.IsFrozen);
        Assert.True(template.ImplementedInterfaces.IsFrozen);
        Assert.True(template.Blocks.IsFrozen);

        Assert.Throws<InvalidOperationException>(() => template.Arguments.Add(new TemplateArgument("Other", typeof(string))));
        Assert.Throws<InvalidOperationException>(() => template.Usings.Add("System"));
        Assert.Throws<InvalidOperationException>(() => template.AssemblyReferences.Add("path/to/assembly.dll"));
        Assert.Throws<InvalidOperationException>(() => template.IncludedSourceFiles.Add("path/to/include.cs"));
        Assert.Throws<InvalidOperationException>(() => template.ImplementedInterfaces.Add("IFoo"));
        Assert.Throws<InvalidOperationException>(() => template.Blocks.Add(new TextBlock(template, "!", index: 10)));
    }

    [Fact]
    public void Template_Configuration_IsFrozenAfterBuild()
    {
        using var template = new Template();
        template.Load("Hello");
        template.Build(CancellationToken.None);

        Assert.Throws<InvalidOperationException>(() => template.OutputParameterName = "changed");
        Assert.Throws<InvalidOperationException>(() => template.OutputType = typeof(Output));
        Assert.Throws<InvalidOperationException>(() => template.BaseClassFullTypeName = "System.Object");
        Assert.Throws<InvalidOperationException>(() => template.StartCodeBlockDelimiter = "{{");
        Assert.Throws<InvalidOperationException>(() => template.EndCodeBlockDelimiter = "}}");
        Assert.Throws<InvalidOperationException>(() => template.SourceFileName = "template.txt");
        Assert.Throws<InvalidOperationException>(() => template.Debug = true);

        template.ThrowOnMissingArgument = true;
        Assert.Equal("Hello", template.Run(new Dictionary<string, object?>()));
    }

    [Fact]
    public void Template_Configuration_CanBeModifiedAfterFailedBuild()
    {
        using var template = new Template();
        template.Load("<%= unknown %>");
        Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));

        template.OutputParameterName = "changed";
        template.Load("<% changed.Write(\"Hello\"); %>");
        Assert.Equal("Hello", template.Run(new Dictionary<string, object?>()));
    }

    [Fact]
    public void Template_CompileFailingOnceBuilt_ReportsTheOriginalException()
    {
        using var template = new TemplateFailingOnceCompiled();
        template.Load("Hello");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Equal("Failed once compiled", exception.Message);
    }

    [Fact]
    public void Template_EmptyDelimiter_Throws()
    {
        using var template = new Template();

        Assert.Throws<ArgumentException>(() => template.StartCodeBlockDelimiter = "");
        Assert.Throws<ArgumentException>(() => template.EndCodeBlockDelimiter = "");
        Assert.Throws<ArgumentNullException>(() => template.StartCodeBlockDelimiter = null!);
        Assert.Throws<ArgumentNullException>(() => template.EndCodeBlockDelimiter = null!);

        template.Load("<%= 1 %>");
        Assert.Equal("1", template.Run());
    }

    [Fact]
    public void DocumentationExample_GenericArgument()
    {
        #region Template_GenericArgument
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Prices", typeof(Dictionary<string, List<int>>)));
        template.Load("<%= Prices[\"Apples\"].Count %>");

        var result = template.Run(new Dictionary<string, List<int>> { ["Apples"] = [1, 2] });
        Assert.Equal("2", result);
        #endregion
    }

    public static TheoryData<Type> ArgumentTypes =>
    [
        typeof(int),
        typeof(List<string>),
        typeof(Dictionary<string, List<int?>>),
        typeof(KeyValuePair<int, string>),
        typeof((int, string)),
        typeof(int?),
        typeof(int[][,]),
        typeof(int[,][]),
        typeof(List<int[][,]>[]),
        typeof(Dictionary<int, string>.KeyCollection),
        typeof(Dictionary<int, string>.KeyCollection.Enumerator),
        typeof(GenericTemplateModel<int>),
        typeof(GenericTemplateModel<int>.Nested),
        typeof(GenericTemplateModel<int>.Nested.Generic<string, List<int>>),
        typeof(GenericTemplateModel<int>.Nested.Generic<string, List<int>>[]),
        typeof(GenericTemplateModel<int>.@class),
        typeof(@namespace.@event),
        typeof(NestedTemplateModel),
    ];

    [Theory]
    [MemberData(nameof(ArgumentTypes))]
    public void Template_ArgumentType_IsTheDeclaredType(Type type)
    {
        using var template = new TemplateExposingItsRunMethod();
        template.AssemblyReferences.Add(typeof(TemplateTest));
        template.Arguments.Add(new TemplateArgument("Value", type));
        template.Load("<%= Value %>");
        template.Build(CancellationToken.None);

        Assert.Equal(type, template.RunMethod!.GetParameters()[1].ParameterType);
    }

    [Fact]
    public void Template_ArgumentType_IsNotHiddenByTheMembersOfTheTemplate()
    {
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Value", typeof(List<int>)));
        template.Load("<%+ private class System { } %><%= Value.Count %>");

        Assert.Equal("1", template.Run([new List<int> { 1 }]));
    }

    [Fact]
    public void Template_ArgumentType_OpenGenericTypeThrows()
    {
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Value", typeof(List<>)));
        template.Load("text");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains("generic arguments are not specified", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Template_OutputType_CanBeGenericAndNested()
    {
        // The type and its generic argument come from different assemblies, both referenced by the template
        using var template = new TemplateWithGenericOutput { OutputType = typeof(GenericTemplateModel<int>.NestedOutput<System.Text.Json.JsonElement>) };
        template.Load("Hello <%= 1 + 1 %>");

        Assert.Equal("Hello 2", template.Run(new Dictionary<string, object?>()));
    }

    [Fact]
    public void Template_OutputType_ReferencesTheAssembliesOfItsGenericArguments()
    {
        using var template = new TemplateExposingItsReferences { OutputType = typeof(Dictionary<int, List<TemplateTest>[]>) };

        Assert.Contains(typeof(TemplateTest).Assembly.Location, template.GetReferencePaths());
    }

    [Fact]
    public void IndentedTextWriter_WriteLineNoTabs_IndentsTheNextLine()
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var writer = new IndentedTextWriter(output) { Indent = 1 };
        writer.Write("before");
        writer.WriteLineNoTabs(" line");
        writer.WriteLine("after");
        writer.WriteLineNoTabs("raw");
        writer.Write("end");

        Assert.Equal("before line\n    after\nraw\n    end", output.ToString());
    }

    [Fact]
    public void Template_ManualInterfaces_AreNotClearedByDirectiveApplication()
    {
        using var template = new TemplateWithoutCompilation();
        template.ImplementedInterfaces.Add("IManual");
        template.Load("<%@implements IDirective %>");

        template.Build(CancellationToken.None);

        Assert.Equal(["IManual", "IDirective"], template.ImplementedInterfaces);
    }

    [Fact]
    public void Template_ImplementsDirective_IsAddedToClassSignature()
    {
        using var template = new TemplateWithoutCompilation
        {
            BaseClassFullTypeName = "BaseClass",
        };
        template.Load("<%@implements IFoo, IBar %>");

        template.Build(CancellationToken.None);

        var sourceCode = string.Join(' ', template.SourceCode!.ReplaceLineEndings("\n").Split('\n').Where(line => line is not ['#', ..]).Select(line => line.Trim()));
        Assert.Contains("public class Template : BaseClass, IFoo, IBar {", sourceCode);
    }

    [Fact]
    public async Task Template_DifferentInstances_CanBuildConcurrently()
    {
        const int TemplateCount = 8;

        var templates = new Template[TemplateCount];
        try
        {
            for (var i = 0; i < templates.Length; i++)
            {
                var template = new Template();
                template.Load($"value: <%= {i} %>");
                templates[i] = template;
            }

            var results = await Task.WhenAll(templates.Select(template => Task.Run(() =>
            {
                template.Build(CancellationToken.None);
                return template.Run();
            })));

            for (var i = 0; i < results.Length; i++)
            {
                Assert.Equal($"value: {i}", results[i]);
            }
        }
        finally
        {
            foreach (var template in templates)
            {
                template?.Dispose();
            }
        }
    }

    [Fact]
    public async Task Template_SameInstance_BuiltOnceWhenRunConcurrently()
    {
        using var template = new Template();
        template.Load("Hello <%= 1 + 1 %>");

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => template.Run())));

        Assert.All(results, result => Assert.Equal("Hello 2", result));
        Assert.True(template.IsBuilt);
    }

    [Fact]
    public void Template_LoadFromTextReader_ProducesSameBlocksAsLoadFromString()
    {
        const string Source = "line1\r\n  <% var a = 0; %>  \r\ntext <%= a %>\ntail";

        using var fromString = new Template();
        fromString.Load(Source);

        using var fromReader = new Template();
        using (var reader = new StringReader(Source))
        {
            fromReader.Load(reader);
        }

        var expected = fromString.Blocks.Select(block => $"{block.GetType().Name}|{block.Text}|{block.Span}");
        var actual = fromReader.Blocks.Select(block => $"{block.GetType().Name}|{block.Text}|{block.Span}");
        Assert.Equal(expected, actual);
    }

    // The indentation in front of the block is kept; only the whitespace and the line break after it are swallowed.
    [Theory]
    [InlineData("a\n  <% var x = 0; %>  \nb", "a\n  b")]
    [InlineData("a\r\n  <% var x = 0; %>  \r\nb", "a\r\n  b")]
    [InlineData("a\r  <% var x = 0; %>  \rb", "a\r  b")]
    [InlineData("a\n  <% var x = 0; %>  ", "a\n  ")]
    [InlineData("a\n  <% var x = 0; %>", "a\n  ")]
    [InlineData("a\n<%@ using System.Text %>\nb", "a\nb")]
    [InlineData("a\n<%+ private int _f; %>\nb", "a\nb")]
    public void Template_LineOnlyCodeBlock_SwallowsRestOfItsLine(string source, string expected)
    {
        using var template = new Template();
        template.Load(source);

        Assert.Equal(expected, template.Run());
    }

    [Fact]
    public void Template_LineOnlyCodeBlock_KeepsWhitespaceWhenTextFollowsOnTheSameLine()
    {
        using var template = new Template();
        template.Load("a\n  <% var x = 0; %>  b\n");

        Assert.Equal("a\n    b\n", template.Run());
    }

    [Fact]
    public void Template_ExpressionBlockAloneOnLine_DoesNotSwallowItsLine()
    {
        using var template = new Template();
        template.Load("a\n  <%= 1 %>  \nb");

        Assert.Equal("a\n  1  \nb", template.Run());
    }

    [Fact]
    public void Template_UnterminatedCodeBlock_IsParsedAsTextKeepingTheStartDelimiter()
    {
        using var template = new Template();
        template.Load("a<% var x = 0;");

        Assert.Collection(
            template.Blocks,
            block => Assert.Equal("a", Assert.IsType<TextBlock>(block).Text),
            block => Assert.Equal("<% var x = 0;", Assert.IsType<TextBlock>(block).Text));

        Assert.Equal("a<% var x = 0;", template.Run());
    }

    [Fact]
    public void Template_UnterminatedCodeBlockAfterATerminatedOne_KeepsTheStartDelimiter()
    {
        using var template = new Template();
        template.Load("a<%= 1 %>b<% var x = 0;");

        Assert.Equal("a1b<% var x = 0;", template.Run());
    }

    [Fact]
    public void Template_UnterminatedCodeBlock_ReportsThePositionOfTheStartDelimiter()
    {
        using var template = new Template();
        template.Load("a\n<% var x = 0;");

        var block = Assert.IsType<TextBlock>(template.Blocks[^1]);
        Assert.Equal(new TextPosition(line: 2, column: 1, index: 2), block.Start);
    }

    [Fact]
    public void Template_SelfOverlappingDelimiter_IsMatched()
    {
        using var template = new Template
        {
            StartCodeBlockDelimiter = "aab",
            EndCodeBlockDelimiter = "zzy",
        };
        template.Load("Xaaab= 1 zzzy!");

        Assert.Collection(
            template.Blocks,
            block => Assert.Equal("Xa", Assert.IsType<TextBlock>(block).Text),
            block => Assert.Equal(" 1 z", Assert.IsType<CodeBlock>(block).Text),
            block => Assert.Equal("!", Assert.IsType<TextBlock>(block).Text));
    }

    private sealed class TemplateWithoutCompilation : Template
    {
        protected override void Compile(string source, CancellationToken cancellationToken)
        {
        }
    }
    [Fact]
    public void Template_ExpressionBlock_WritesNullAsEmptyString()
    {
        using var template = new Template();
        template.Load("a<%= null %>b");

        Assert.Equal("ab", template.Run());
    }

    [Fact]
    public void Template_ExpressionBlock_FormatsFormattableValueUsingWriterFormatProvider()
    {
        using var template = new Template();
        template.Load("<%= 1.5 %>|<%= 42 %>|<%= new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc) %>");

        var expected = string.Create(CultureInfo.CurrentCulture, $"{1.5}|{42}|{new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc)}");
        Assert.Equal(expected, template.Run());
    }

    [Fact]
    public void Template_ExpressionBlock_WritesArrayValueWithoutTreatingItAsFormatArguments()
    {
        using var template = new Template();
        template.Load("<%= new object[] { 1, 2 } %>");

        Assert.Equal(new object[] { 1, 2 }.ToString(), template.Run());
    }

    [Fact]
    public void Template_FailedBuild_ProducesTheSameDiagnosticsWhenRetried()
    {
        using var template = new Template();
        template.Load("<%@ implements System.IDisposable %><%= Missing %>");

        var first = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        var second = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));

        Assert.Equal(first.Message, second.Message);
        Assert.DoesNotContain("CS0528", second.Message, ignoreCase: false);
    }

    [Fact]
    public void Template_FailedBuild_RollsBackTheDirectivesItApplied()
    {
        using var template = new Template();
        template.Load("<%@ using System.Globalization %><%@ implements System.IDisposable %><%= Missing %>");

        Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));

        Assert.DoesNotContain("System.Globalization", template.Usings);
        Assert.Empty(template.ImplementedInterfaces);
    }

    [Fact]
    public void Template_LoadAfterFailedBuild_AppliesOnlyTheNewDirectives()
    {
        using var template = new Template();
        template.Load("<%@ implements System.IDisposable %><%= Missing %>");
        Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));

        template.Load("<%= \"ok\" %>");

        Assert.Equal("ok", template.Run());
        Assert.Empty(template.ImplementedInterfaces);
    }

    [Fact]
    public void Template_ClassMemberBlockDeclaringARunOverload_DoesNotBreakTheMethodLookup()
    {
        using var template = new Template();
        template.Load("<%+ public static void Run(int value) { } %>hi");

        Assert.Equal("hi", template.Run());
    }

    [Fact]
    public void Template_ClassMemberBlockDeclaringARunOverload_StillInvokesTheGeneratedMethod()
    {
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("value", typeof(int)));
        template.Load("<%+ public static void Run(int value) { } %><%= value %>");

        Assert.Equal("42", template.Run(42));
    }

    // "__output__" also occurs in the generated "__output__.Write(" prefix, so searching forwards
    // pointed the #line directive at the prefix instead of at the expression.
    [Fact]
    public void Template_ExpressionBlockMatchingTheGeneratedPrefix_EmitsTheColumnOfTheExpression()
    {
        using var template = new Template();
        template.Load("<%=__output__%>");
        template.Build(CancellationToken.None);

        var lines = template.SourceCode!.ReplaceLineEndings("\n").Split('\n');
        var directiveIndex = Array.FindIndex(lines, line => line.StartsWith("#line (1, 4)", StringComparison.Ordinal));
        Assert.True(directiveIndex >= 0, "No #line directive was emitted");

        var columnOffset = int.Parse(lines[directiveIndex].Split(' ')[^2], CultureInfo.InvariantCulture);
        Assert.Equal("__output__);", lines[directiveIndex + 1][columnOffset..]);
    }

    [Theory]
    [InlineData("Items: <% foreach (var i in new[] { 1, 2 }) { %><%= i %><% } %>\nNext", "Items: 12\nNext")]
    [InlineData("X <%= 1 %> <% /* c */ %>\nB", "X 1 \nB")]
    [InlineData("X <% /* c */ %>\nB", "X \nB")]
    [InlineData("<%= 1 %><%@ using System.IO %>\nB", "1\nB")]
    [InlineData("<%= 1 %><%+ static int M() => 1; %>\r\nB", "1\r\nB")]
    [InlineData("X <% /* c */ %> <% /* c */ %>\nB", "X  \nB")]
    [InlineData("<%= 1 %>\n<% /* c */ %>\nB", "1\nB")]
    [InlineData("<%= 1 %>\n  <% /* c */ %> <% /* c */ %> \nB", "1\n   B")]
    [InlineData("<%@ using System.IO %><%@ using System.Net %>\nB", "B")]
    [InlineData("<%@ using System.IO %>\n<%@ using System.Net %>\nB", "B")]
    [InlineData("<% /*\n*/ %>\nB", "B")]
    [InlineData("<%<% <% /* c */ %>\nB", "<% \nB")]
    public void Template_BlockThatWritesNothing_KeepsTheLineBreakOfALineThatHasContent(string source, string expected)
    {
        using var template = new Template();
        template.Load(source);

        Assert.Equal(expected, template.Run());
    }

    [Fact]
    public void Template_CustomBlock_ChoosesWhetherItsLineIsRemoved()
    {
        using var template = new TemplateWithCustomBlocks();
        template.Load("a\n<% write %>\n<% skip %>\nb");

        Assert.Equal("a\nwritten\nb", template.Run());
    }

    [Theory]
    [InlineData("a\n<%= Nmae %>\nx", "/t/a.txt(2,5): error CS0103")]
    [InlineData("<%@ using Foo.Bar %>\nx", "/t/a.txt(1,11): error CS0246")]
    [InlineData("a\n<%@ using   Foo.Bar;  %>\nx", "/t/a.txt(2,13): error CS0246")]
    [InlineData("a\n<%@ inherits Foo.Bar %>\nx", "/t/a.txt(2,14): error CS0246")]
    [InlineData("a\n<%@ implements System.IDisposable, IFooBar, IFoo %>\nx", "/t/a.txt(2,36): error CS0246: The type or namespace name 'IFooBar'")]
    [InlineData("a\n<%@ implements System.IDisposable, IFooBar, IFoo %>\nx", "/t/a.txt(2,45): error CS0246: The type or namespace name 'IFoo'")]
    [InlineData("a\n<%= string.Concat(\"http:--a\" %>\nx", "/t/a.txt(2,31): error CS1026")]
    [InlineData("a\n<%= string.Concat(\"http://a\" %>\nx", "/t/a.txt(2,31): error CS1026")]
    [InlineData("a\n<%= string.Concat(/* // */ \"a\" %>\nx", "/t/a.txt(2,33): error CS1026")]
    [InlineData("a\n<%= string.Concat(1 /// one\n%>\nx", "/t/a.txt(3,2): error CS1026")]
    [InlineData("a\n<% if (true) { %>\nx", "/t/a.txt(3,2): error CS1513")]
    [InlineData("a\n<%+ static void M() { %>\nx", "/t/a.txt(3,2): error CS1513")]
    [InlineData("a\n<%@ using %>\nx", "/t/a.txt(2,5): error: The directive 'using' must have a value.")]
    [InlineData("a\n<%@ reference alias=a-b /a.dll %>\nx", "/t/a.txt(2,5): error: The alias 'a-b' is not a valid C# identifier.")]
    [InlineData("a\n<%@ reference alias= /a.dll %>\nx", "/t/a.txt(2,5): error: The alias of a reference directive must have a value")]
    [InlineData("a\n<%@ reference /missing/a.dll %>\nx", "/t/a.txt(2,5): error: The assembly '/missing/a.dll' cannot be read")]
    [InlineData("a\n<%@ include /missing/a.cs %>\nx", "/t/a.txt(2,5): error: The file '/missing/a.cs' cannot be read")]
    public void Template_InvalidTemplate_ReportsThePositionInTheTemplate(string source, string expected)
    {
        using var template = new Template { SourceFileName = "/t/a.txt" };
        template.Load(source);

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains(expected, exception.Message);
    }

    [Fact]
    public void Template_InvalidSettingsOfTheApplication_ReportTheNameOfTheProperty()
    {
        using var template = new Template
        {
            SourceFileName = "/t/a.txt",
            BaseClassFullTypeName = "Missing.Base",
        };
        template.Usings.Add("Missing.Using");
        template.ImplementedInterfaces.Add("System.IDisposable");
        template.ImplementedInterfaces.Add("Missing.IInterface");
        template.Load("<%@ using System.IO %>\nx");
        var usingIndex = template.Usings.IndexOf("Missing.Using") + 1;

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains($"[Template.Usings]({usingIndex},1): error CS0246", exception.Message);
        Assert.Contains("[Template.BaseClassFullTypeName](1,1): error CS0246", exception.Message);
        Assert.Contains("[Template.ImplementedInterfaces](2,1): error CS0246", exception.Message);
        Assert.DoesNotContain("/t/a.txt", exception.Message);
    }

    [Fact]
    public void Template_InaccessibleArgumentType_ReportsTheArguments()
    {
        using var template = new Template { SourceFileName = "/t/a.txt" };
        template.AssemblyReferences.Add(typeof(InaccessibleModel));
        template.Arguments.Add(new TemplateArgument("value", typeof(InaccessibleModel)));
        template.Load("x");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains("[Template.Arguments](1,1): error CS0122", exception.Message);
    }

    [Fact]
    public void Template_MissingFileOfTheApplication_ThrowsATemplateException()
    {
        using var template = new Template();
        template.AssemblyReferences.Add("/missing/a.dll");
        template.Load("x");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.StartsWith("The assembly '/missing/a.dll' cannot be read", exception.Message);
        Assert.IsAssignableTo<IOException>(exception.InnerException);
    }

    [Fact]
    public void Template_CodeBlockAfterTheLastColumnOfALineDirective_Renders()
    {
        var text = new string('x', 70_000);
        using var template = new Template();
        template.Load("a\n" + text + "<%= 1 %>" + text + "<%= 2 %>");

        Assert.Equal("a\n" + text + "1" + text + "2", template.Run());
    }

    [Theory]
    [InlineData(70_000)]
    [InlineData(65_530)]
    public void Template_CodeBlockAfterTheLastColumnOfALineDirective_ReportsTheLine(int length)
    {
        using var template = new Template { SourceFileName = "/t/a.txt" };
        template.Load("a\n" + new string('x', length) + "<%= Missing_0123456789 %>");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains("/t/a.txt(2,", exception.Message);
        Assert.Contains("error CS0103", exception.Message);
        Assert.DoesNotContain("CS8938", exception.Message);
    }

    [Fact]
    public void Template_CodeBlockAcrossTheLastColumnOfALineDirective_Renders()
    {
        var text = new string('x', 65_530);
        using var template = new Template();
        template.Load(text + "<%= 1 + 2 + 3 + 4 + 5 %>");

        Assert.Equal(text + "15", template.Run());
    }

    [Theory]
    [InlineData("C:\\temp\\a.txt")]
    [InlineData("a\"b.txt")]
    [InlineData("a\r\nb.txt")]
    [InlineData("a\u0085b\u2028c\u2029d.txt")]
    [InlineData("a\"\nstatic class Injected { }//.txt")]
    [InlineData("{0} {{a}}.txt")]
    public void Template_SourceFileName_IsReportedUnchanged(string fileName)
    {
        using var template = new Template { SourceFileName = fileName };
        template.Load("<%= Nope %>");
        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains(fileName + "(1,5): error CS0103", exception.Message);

        using var validTemplate = new Template { SourceFileName = fileName };
        validTemplate.Load("<%= typeof(Template).Assembly.GetTypes().Count(type => !type.IsNested && type.Namespace is null) %>");
        Assert.Equal("1", validTemplate.Run());
    }

    [Fact]
    public void Template_SourceFileName_IsUnchangedInTheStackTrace()
    {
        using var template = new Template
        {
            Debug = true,
            SourceFileName = @"C:\temp\a.txt",
        };
        template.Load("a\n<% throw new System.InvalidOperationException(); %>");

        var exception = Assert.Throws<TargetInvocationException>(() => template.Run());
        Assert.Contains(@"C:\temp\a.txt:line 2", exception.InnerException!.StackTrace!);
    }

    [Theory]
    [InlineData("a-b")]
    [InlineData("1a")]
    [InlineData("a b")]
    [InlineData("@")]
    [InlineData("@@a")]
    [InlineData("Name = null) { } public static void Other(dynamic __output__, string Name")]
    public void Template_InvalidNames_AreRejected(string name)
    {
        using var template = new Template();
        var exception = Assert.Throws<ArgumentException>(() => template.Arguments.Add(new TemplateArgument(name, type: null)));
        Assert.Contains($"'{name}'", exception.Message);

        exception = Assert.Throws<ArgumentException>(() => template.OutputParameterName = name);
        Assert.Contains($"'{name}'", exception.Message);
    }

    [Theory]
    [InlineData("class", "class")]
    [InlineData("class", "@class")]
    [InlineData("@class", "class")]
    [InlineData("@class", "@class")]
    [InlineData("@value", "value")]
    [InlineData("value", "@value")]
    public void Template_ArgumentName_CanBeEscaped(string argumentName, string key)
    {
        using var template = new Template { ThrowOnMissingArgument = true };
        template.Arguments.Add(new TemplateArgument(argumentName, typeof(string)));
        template.Load(argumentName.EndsWith("class", StringComparison.Ordinal) ? "[<%= @class %>]" : "[<%= value %>]");

        Assert.Equal("[v]", template.Run(new Dictionary<string, object?>(StringComparer.Ordinal) { [key] = "v" }));
    }

    [Fact]
    public void Template_ArgumentName_CanContainFormattingCharacters()
    {
        const string Name = "va\u200Dlue";
        using var template = new Template { ThrowOnMissingArgument = true };
        template.Arguments.Add(new TemplateArgument(Name, typeof(string)));
        template.Load("[<%= value %>]");

        Assert.Equal("[v]", template.Run(new Dictionary<string, object?>(StringComparer.Ordinal) { [Name] = "v" }));
    }

    [Theory]
    [InlineData("class")]
    [InlineData("@output")]
    public void Template_OutputParameterName_CanBeEscaped(string name)
    {
        using var template = new Template { OutputParameterName = name };
        template.Arguments.Add(new TemplateArgument("value", typeof(int)));
        template.Load("<%= value %><% @" + name.TrimStart('@') + ".Write(\"!\"); %>");

        Assert.Equal("1!", template.Run(new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = 1 }));
    }

    [Theory]
    [InlineData("name", "@name", "The argument '@name' is declared more than once.")]
    [InlineData("name", "__output__", "The argument '__output__' has the name of the output parameter.")]
    public void Template_DuplicateNames_AreRejected(string name1, string name2, string expected)
    {
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument(name1, type: null));
        template.Arguments.Add(new TemplateArgument(name2, type: null));
        template.Load("x");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Equal(expected, exception.Message);
    }

    [Theory]
    [InlineData("<%= 1 // one %>|", "1|")]
    [InlineData("<%= \"http://a\" %>|", "http://a|")]
    [InlineData("<%= \"http://a\" // one %>|", "http://a|")]
    [InlineData("<%= 1 /// one %>|", "1|")]
    [InlineData("<%= 1 //%>|", "1|")]
    [InlineData("<%= 1\n#pragma warning disable CS0168 // one%>|", "1|")]
    [InlineData("<%= // one\n1 %>|", "1|")]
    [InlineData("<%= 1 // one\n// two%>|", "1|")]
    [InlineData("<%= $\"{1 /* // */}//\" %>|", "1//|")]
    [InlineData("<%@ using System.IO; %>\n<%= Path.GetFileName(\"a/b\") %>", "b")]
    [InlineData("<%@ using IO = System.IO ; %>\n<%= IO.Path.GetFileName(\"a/b\") %>", "b")]
    public void Template_TolerantSyntax(string source, string expected)
    {
        using var template = new Template();
        template.Load(source);

        Assert.Equal(expected, template.Run());
    }

    [Fact]
    public void Template_RunWithNamedParameters_AcceptsTheDictionaryTypes()
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["NAME"] = "John" };
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("name", type: null));
        template.Load("Hello <%= name %>");

        Assert.Equal("Hello John", template.Run(values));
        Assert.Equal("Hello John", template.Run((IDictionary<string, object?>)values));
        Assert.Equal("Hello John", template.Run((IReadOnlyDictionary<string, object?>)values));

        using var writer = new StringWriter();
        template.Run(writer, values);
        template.Run(writer, (IDictionary<string, object?>)values);
        template.Run(writer, (IReadOnlyDictionary<string, object?>)values);
        Assert.Equal("Hello JohnHello JohnHello John", writer.ToString());
    }

    [Fact]
    public void Template_RunWithADynamicArgument_AcceptsADictionary()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "John" };
        dynamic dynamicValues = values;
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("name", type: null));
        template.Load("Hello <%= name %>");

        Assert.Equal("Hello John", (string)template.Run(dynamicValues));

        using var writer = new StringWriter();
        dynamic dynamicWriter = writer;
        template.Run(dynamicWriter, values);
        template.Run(writer, dynamicValues);
        Assert.Equal("Hello JohnHello John", writer.ToString());
    }

    [Fact]
    public void Template_RunWithAnExpandoObject_IsTheValueOfTheArgument()
    {
        var model = new ExpandoObject();
        ((IDictionary<string, object?>)model)["Name"] = "John";
        dynamic dynamicModel = model;
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Model", type: null));
        template.Load("Hello <%= Model.Name %>");

        Assert.Equal("Hello John", template.Run(model));
        Assert.Equal("Hello John", (string)template.Run(dynamicModel));

        using var writer = new StringWriter();
        template.Run(writer, model);
        template.Run(writer, dynamicModel);
        Assert.Equal("Hello JohnHello John", writer.ToString());
    }

    [Fact]
    public void Template_RunWithAnExpandoObject_CanBeConvertedToADictionary()
    {
        IDictionary<string, object?> values = new ExpandoObject();
        values["Name"] = "John";
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("Name", type: null));
        template.Load("Hello <%= Name %>");

        Assert.Equal("Hello John", template.Run(values));
    }

    [Fact]
    public void DocumentationExample_ReferenceAlias()
    {
        using var directory = TemporaryDirectory.Create();
        string libraryPath = CompileLibrary(directory, "hello");

        #region Template_ReferenceAlias
        using var template = new Template();
        template.Load($"""
            <%@ reference alias=Contoso {libraryPath} %>
            <%= Contoso::Contoso.Ext.Hello() %>
            """);

        var result = template.Run();
        Assert.Equal("hello", result);
        #endregion
    }

    [Theory]
    [InlineData("<%@ reference {0} %>\n<%= Contoso.Ext.Hello() %>")]
    [InlineData("<%@ reference alias=Foo {0} %>\n<%= Foo::Contoso.Ext.Hello() %>")]
    [InlineData("<%@ reference alias=Foo {0} %>\n<%@ using E = Foo::Contoso.Ext %>\n<%= E.Hello() %>")]
    [InlineData("<%@ reference alias=Foo {0} %>\n<%@ reference alias=Foo {0} %>\n<%@ reference alias=@class {0} %>\n<%= Foo::Contoso.Ext.Hello() %>")]
    public void Template_ReferenceDirective_RunsTheAssembly(string source)
    {
        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "hello");

        using var template = new Template();
        template.Load(source.Replace("{0}", path, StringComparison.Ordinal));

        Assert.Equal("hello", template.Run());
    }

    [Theory]
    [InlineData(null, "<%= Contoso.Ext.Hello() %>")]
    [InlineData("global", "<%= Contoso.Ext.Hello() %>")]
    [InlineData("Foo", "<%= Foo::Contoso.Ext.Hello() %>")]
    public void Template_AssemblyReferences_RunTheAssembly(string? alias, string source)
    {
        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "hello");

        using var template = new Template();
        template.AssemblyReferences.Add(new AssemblyReference(path, alias));
        template.Load(source);

        Assert.Equal("hello", template.Run());
    }

    [Fact]
    public void Template_AssemblyReferences_ReadTheFileAgain()
    {
        using var directory = TemporaryDirectory.Create();
        using var template1 = new Template();
        using var template2 = new Template();

        // The first template is still loaded when the file changes
        Assert.Equal("one,one", Render(template1, "one"));
        Assert.Equal("another,another", Render(template2, "another"));

        string Render(Template template, string message)
        {
            template.AssemblyReferences.Add(CompileLibrary(directory, message));
            template.Load("<%= Contoso.Ext.Const %>,<%= Contoso.Ext.Hello() %>");
            return template.Run();
        }
    }

    [Fact]
    public void Template_CreateReferences_OutsideOfABuild_DoesNotKeepTheContentOfTheFiles()
    {
        using var directory = TemporaryDirectory.Create();
        using var template = new TemplateExposingItsReferences();
        template.AssemblyReferences.Add(CompileLibrary(directory, "one"));
        template.Load("<%= Contoso.Ext.Const %>,<%= Contoso.Ext.Hello() %>");
        template.GetReferences();
        CompileLibrary(directory, "two");

        Assert.Equal("two,two", template.Run());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Template_AssemblyReferences_UseTheFileThatTheCompilerRead(bool deleteFile)
    {
        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "one");
        using var template = new Template();
        template.AssemblyReferences.Add(path);
        template.Load("<%= Contoso.Ext.Const %>,<%= Contoso.Ext.Hello() %>");
        template.Build(CancellationToken.None);

        if (deleteFile)
        {
            File.Delete(path);
        }
        else
        {
            CompileLibrary(directory, "two");
        }

        Assert.Equal("one,one", template.Run());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an assembly")]
    public void Template_AssemblyReferences_InvalidFile_IsReportedByTheCompiler(string content)
    {
        using var directory = TemporaryDirectory.Create();
        string path = directory.GetFullPath("Contoso.Ext.dll");
        File.WriteAllText(path, content);
        using var template = new Template();
        template.AssemblyReferences.Add(path);
        template.Load("x");

        var exception = Assert.Throws<TemplateException>(() => template.Build(CancellationToken.None));
        Assert.Contains("Contoso.Ext.dll", exception.Message);
    }

    [Fact]
    public void Template_AssemblyReferences_AreNotUsedWhenTheApplicationResolvesTheAssembly()
    {
        // Nothing else uses this name: the event is shared by all the tests
        const string LibraryName = "Contoso.Resolved";
        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "hello", LibraryName);
        var requestCount = 0;
        var assembly = Assembly.Load(File.ReadAllBytes(path));
        AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;
        try
        {
            using var template = new Template();
            template.Arguments.Add(new TemplateArgument("item", typeof(object)));
            template.AssemblyReferences.Add(path);
            template.Load("<%= item is Contoso.Item %>");

            Assert.Equal("True", template.Run(assembly.CreateInstance("Contoso.Item")));
            Assert.Equal(1, requestCount);
        }
        finally
        {
            AppDomain.CurrentDomain.AssemblyResolve -= ResolveAssembly;
        }

        Assembly? ResolveAssembly(object? sender, ResolveEventArgs args)
        {
            if (new AssemblyName(args.Name).Name is not LibraryName)
                return null;

            requestCount++;
            return assembly;
        }
    }

    [Fact]
    public void Template_AssemblyReferences_CanBeNewerThanTheAssemblyOfTheApplication()
    {
        const string LibraryName = "Microsoft.CodeAnalysis.CSharp";
        Assert.Equal(LibraryName, typeof(CSharpCompilation).Assembly.GetName().Name);

        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "unused", LibraryName, """[assembly: System.Reflection.AssemblyVersion("999.0.0.0")] public static class Newer { public static string Get() => "newer"; }""");
        using var template = new Template();
        template.AssemblyReferences.Add(path);
        template.Load("<%= Newer.Get() %>");

        Assert.Equal("newer", template.Run());
    }

    [Fact]
    public void Template_AssemblyReferences_FindTheDependenciesAndTheAssembliesLoadedByName()
    {
        using var directory = TemporaryDirectory.Create();
        var dependencyPath = CompileLibrary(directory, "hello");
        var path = CompileLibrary(directory, "unused", "Contoso.Dependent", "public static class Dependent { public static string Get() => Contoso.Ext.Hello(); }", dependencyPath);
        using var template = new Template();
        template.AssemblyReferences.Add(path);
        template.AssemblyReferences.Add(dependencyPath);
        template.Load("""<%= Dependent.Get() %>,<%= System.Reflection.Assembly.Load("Contoso.Ext").GetName().Name %>,<%= System.Type.GetType("Dependent, Contoso.Dependent").Name %>""");

        Assert.Equal("hello,Contoso.Ext,Dependent", template.Run());
    }

    [Fact]
    public async Task Template_AssemblyReferences_ConcurrentRuns()
    {
        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "hello");
        for (var i = 0; i < 10; i++)
        {
            using var template = new Template { OutputType = typeof(Output) };
            template.AssemblyReferences.Add(path);
            template.Load("<%= Contoso.Ext.Hello() %>");
            template.Build(CancellationToken.None);

            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => template.Run(), TestContext.Current.CancellationToken)));
            Assert.All(results, result => Assert.Equal("hello", result));
        }
    }

    [Fact]
    public void Template_AssemblyReferences_ReadTheSymbols()
    {
        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "unused", "Contoso.Symbols", "public static class Failing {\npublic static string Get()\n=> throw new System.InvalidOperationException(); }");

        Assert.Contains("Contoso.cs:line 3", GetStackTrace(path));

        // The symbols of another build have other lines
        CompileLibrary(directory, "unused", "Contoso.Symbols", "\n\n\npublic static class Failing {\npublic static string Get()\n=> throw new System.InvalidOperationException(); }");
        var otherSymbols = File.ReadAllBytes(Path.ChangeExtension(path, ".pdb"));
        CompileLibrary(directory, "unused", "Contoso.Symbols", "public static class Failing {\npublic static string Get()\n=> throw new System.InvalidOperationException(); }");
        File.WriteAllBytes(Path.ChangeExtension(path, ".pdb"), otherSymbols);
        Assert.DoesNotContain("Contoso.cs", GetStackTrace(path));

        using (new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.DoesNotContain("Contoso.cs", GetStackTrace(path));
        }

        static string GetStackTrace(string path)
        {
            using var template = new Template();
            template.AssemblyReferences.Add(path);
            template.Load("<%= Failing.Get() %>");
            var exception = Assert.Throws<TargetInvocationException>(() => template.Run());
            return Assert.IsType<InvalidOperationException>(exception.InnerException).StackTrace!;
        }
    }

    [Fact]
    public void Template_AssemblyOfAnotherLoadContext_CanBeTheTypeOfAnArgument()
    {
        // The default context has an assembly of the same name, whose types are not the ones of the plugin
        var context = new AssemblyLoadContext("plugin", isCollectible: true);
        try
        {
            var type = context.LoadFromAssemblyPath(typeof(Invoice).Assembly.Location).GetType(typeof(Invoice).FullName!, throwOnError: true)!;
            var listType = typeof(List<>).MakeGenericType(type);
            Assert.NotEqual(typeof(Invoice), type);

            using var template = new Template();
            template.Arguments.Add(new TemplateArgument("invoice", type));
            template.Arguments.Add(new TemplateArgument("invoices", listType));
            template.AssemblyReferences.Add(type);
            template.Load("<%= invoice.Customer %>,<%= invoices.Count %>,<%= new Meziantou.Framework.Templating.Tests.Invoice(\"b\", 3).ItemCount %>");

            Assert.Equal("a,0,3", template.Run(Activator.CreateInstance(type, "a", 1), Activator.CreateInstance(listType)));
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void Template_WithAReferencedAssembly_IsUnloaded()
    {
        using var directory = TemporaryDirectory.Create();
        var path = CompileLibrary(directory, "hello");
        AssertUnloaded(RunWithReferenceAndGetLoadContext(path));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference RunWithReferenceAndGetLoadContext(string path)
        {
            using var template = new TemplateTrackingItsLoadContext { OutputType = typeof(Output) };
            template.AssemblyReferences.Add(path);
            template.Load("<%= Contoso.Ext.Hello() %>");
            Assert.Equal("hello", template.Run());
            return template.LoadContext!;
        }
    }

    [Fact]
    public void Template_CreateReferences_ReusesTheFrameworkReferences()
    {
        using var template1 = new TemplateExposingItsReferences();
        using var template2 = new TemplateExposingItsReferences();
        template1.AssemblyReferences.Add(typeof(FactAttribute));
        template2.AssemblyReferences.Add(typeof(FactAttribute));

        var references1 = template1.GetReferences();
        var references2 = template2.GetReferences();
        Assert.NotSame(references1, references2);
        Assert.HasCount(references1.Length, references2);
        for (var i = 0; i < references1.Length - 1; i++)
        {
            Assert.Same(references1[i], references2[i]);
        }

        Assert.NotSame(references1[^1], references2[^1]);
    }

    [Fact]
    public async Task IndentedTextWriter_WriteLineAsync_IndentsTheNextLine()
    {
        await using var output = new StringWriter { NewLine = "\n" };
        await using var writer = new IndentedTextWriter(output, "\t") { Indent = 1 };
        await writer.WriteLineAsync("a");
        await writer.WriteLineAsync(new StringBuilder("b"), TestContext.Current.CancellationToken);
        await writer.WriteLineAsync("c".AsMemory(), TestContext.Current.CancellationToken);
        await writer.WriteLineAsync('d');
        await writer.WriteLineAsync();
        await writer.WriteLineAsync("e");

        Assert.Equal("a\n\tb\n\tc\n\td\n\t\n\te\n", output.ToString());
    }

    [Fact]
    public void Template_RunWithPositionalParameters_UsesCreateStringWriter()
    {
        using var template = new TemplateWithCountingStringWriter();
        template.Load("a");

        Assert.Equal("a", template.Run());
        Assert.Equal(1, template.CreateStringWriterCallCount);
    }

    [Fact]
    public void Template_RunWithNamedParameters_UsesCreateStringWriter()
    {
        using var template = new TemplateWithCountingStringWriter();
        template.Load("a");

        Assert.Equal("a", template.Run(new Dictionary<string, object?>()));
        Assert.Equal(1, template.CreateStringWriterCallCount);
    }

    [Fact]
    public void Template_RunWithPositionalParameters_ThrowsOnNullWriterWithoutBuilding()
    {
        using var template = new Template();
        template.Load("a");

        Assert.Throws<ArgumentNullException>(() => template.Run(writer: null!));
        Assert.False(template.IsBuilt);
    }

    [Fact]
    public void Template_RunWithNamedParameters_ThrowsOnNullWriterWithoutBuilding()
    {
        using var template = new Template();
        template.Load("a");

        Assert.Throws<ArgumentNullException>(() => template.Run(writer: null!, new Dictionary<string, object?>()));
        Assert.False(template.IsBuilt);
    }

    [Fact]
    public void Template_RunWithNamedParameters_MissingArgumentUsesDefaultValue()
    {
        using var template = new Template();
        template.Arguments.Add(new TemplateArgument("n", typeof(int)));
        template.Load("<%= n %>");

        Assert.Equal("0", template.Run(new Dictionary<string, object?>(StringComparer.Ordinal)));
    }

    [Fact]
    public void Template_RunWithNamedParameters_MissingArgumentThrowsWhenEnabled()
    {
        using var template = new Template { ThrowOnMissingArgument = true };
        template.Arguments.Add(new TemplateArgument("n", typeof(int)));
        template.Load("<%= n %>");

        var exception = Assert.Throws<TemplateException>(() => template.Run(new Dictionary<string, object?>(StringComparer.Ordinal)));
        Assert.Contains("'n'", exception.Message);
    }

    [Fact]
    public void Template_RunWithNamedParameters_ProvidedArgumentDoesNotThrowWhenEnabled()
    {
        using var template = new Template { ThrowOnMissingArgument = true };
        template.Arguments.Add(new TemplateArgument("n", typeof(int)));
        template.Load("<%= n %>");

        Assert.Equal("42", template.Run(new Dictionary<string, object?>(StringComparer.Ordinal) { { "n", 42 } }));
    }

    [Fact]
    public void Template_RunWithNamedParameters_NullArgumentValueDoesNotThrowWhenEnabled()
    {
        using var template = new Template { ThrowOnMissingArgument = true };
        template.Arguments.Add(new TemplateArgument("name", typeof(string)));
        template.Load("<%= name is null ? \"<null>\" : name %>");

        Assert.Equal("<null>", template.Run(new Dictionary<string, object?>(StringComparer.Ordinal) { { "name", null } }));
    }

    [Fact]
    public void Template_Dispose_UnloadsTheCompiledAssembly()
    {
        var loadContext = BuildAndDisposeTemplate(typeof(Output));
        AssertUnloaded(loadContext);
    }

    [Fact]
    public void Template_UnloadsTheCompiledAssembly_WhenNotDisposed()
    {
        var loadContext = BuildAndAbandonTemplate(typeof(Output));
        AssertUnloaded(loadContext);
    }

    [Fact]
    public void Template_DynamicTemplate_IsNeverUnloaded()
    {
        // Known limitation, documented in the readme: executing a dynamic call site registers the
        // type that contains it in a process-wide cache held by the C# runtime binder, which roots
        // the generated assembly for good. A template only unloads when it declares its types.
        // If this test starts failing, the runtime has fixed the leak and the readme is stale.
        var loadContext = BuildAndDisposeTemplate(outputType: null);

        for (var i = 0; i < 20; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.True(loadContext.IsAlive, "A dynamic template is now unloadable");
    }

    [Fact]
    public void Template_Build_ThrowsWhenDisposed()
    {
        var template = new Template();
        template.Load("a");
        template.Dispose();

        Assert.Throws<ObjectDisposedException>(() => template.Build(CancellationToken.None));
        Assert.Throws<ObjectDisposedException>(() => template.Run());
        Assert.Throws<ObjectDisposedException>(() => template.Run(new Dictionary<string, object?>()));
    }

    [Fact]
    public void Template_Dispose_IsIdempotent()
    {
        var template = new Template();
        template.Load("a");
        Assert.Equal("a", template.Run());

        template.Dispose();
        template.Dispose();

        Assert.False(template.IsBuilt);
    }

    // The template must not be reachable from the caller frame when the collection runs, so keep it
    // in a non-inlined method and only return a weak reference to the load context it created.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference BuildAndDisposeTemplate(Type? outputType)
    {
        using var template = new TemplateTrackingItsLoadContext { OutputType = outputType };
        return RunAndGetLoadContext(template);
    }

    // The template is deliberately left undisposed: unloading must also happen once it becomes unreachable.
#pragma warning disable CA2000
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference BuildAndAbandonTemplate(Type? outputType)
    {
        var template = new TemplateTrackingItsLoadContext { OutputType = outputType };
        return RunAndGetLoadContext(template);
    }
#pragma warning restore CA2000

    private static WeakReference RunAndGetLoadContext(TemplateTrackingItsLoadContext template)
    {
        template.Load("Hello <%= 40 + 2 %>");
        Assert.Equal("Hello 42", template.Run());

        var loadContext = template.LoadContext!;
        Assert.True(loadContext.IsAlive, "The template was not loaded in its own load context");
        return loadContext;
    }

    private static void AssertUnloaded(WeakReference loadContext)
    {
        // Unloading is not synchronous: it completes on a later collection, once the runtime has
        // finished walking everything that referenced the assembly.
        for (var i = 0; i < 20 && loadContext.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(loadContext.IsAlive, "The compiled assembly was not unloaded");
    }

    private sealed class TemplateTrackingItsLoadContext : Template
    {
        public WeakReference? LoadContext { get; private set; }

        protected override Assembly LoadAssembly(MemoryStream peStream, MemoryStream pdbStream)
        {
            var assembly = base.LoadAssembly(peStream, pdbStream);
            LoadContext = new WeakReference(AssemblyLoadContext.GetLoadContext(assembly));
            return assembly;
        }
    }

    private sealed class TemplateFailingOnceCompiled : Template
    {
        protected override void Compile(string source, CancellationToken cancellationToken)
        {
            base.Compile(source, cancellationToken);
            throw new TemplateException("Failed once compiled");
        }
    }

    private sealed class TemplateExposingItsRunMethod : Template
    {
        public MethodInfo? RunMethod { get; private set; }

        protected override MethodInfo FindMethod(Assembly assembly)
        {
            RunMethod = base.FindMethod(assembly);
            return RunMethod;
        }
    }

    /// <summary>Compiles a library that nothing else loads.</summary>
    private static string CompileLibrary(TemporaryDirectory directory, string message, string assemblyName = "Contoso.Ext", string? source = null, params string[] references)
    {
        var path = directory.GetFullPath(assemblyName + ".dll");
        source ??= $$"""
            namespace Contoso;
            public static class Ext
            {
                public const string Const = "{{message}}";
                public static string Hello() => Const;
            }

            public class Item;
            """;
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, path: "Contoso.cs", encoding: Encoding.UTF8)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location), .. references.Select(reference => MetadataReference.CreateFromFile(reference))],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var assembly = File.Create(path);
        using var symbols = File.Create(path.ChangeExtension(".pdb"));
        var result = compilation.Emit(assembly, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        return path;
    }

    private sealed class InaccessibleModel;

    private sealed class TemplateWithCustomBlocks : Template
    {
        protected override CodeBlock CreateCodeBlock(string text, int index) => new CustomBlock(this, text, index);

        private sealed class CustomBlock(Template template, string text, int index) : CodeBlock(template, text, index)
        {
            public override bool WritesOutput => Text.Trim() is "write";

            public override string BuildCode() => WritesOutput ? Template.OutputParameterName + ".Write(\"written\");" : "";
        }
    }

    private sealed class TemplateExposingItsReferences : Template
    {
        public MetadataReference[] GetReferences() => CreateReferences();

        public IEnumerable<string?> GetReferencePaths() => CreateReferences().Select(reference => reference.Display);
    }

    private sealed class TemplateWithGenericOutput : Template
    {
        protected override object CreateOutput(TextWriter writer) => new GenericTemplateModel<int>.NestedOutput<System.Text.Json.JsonElement>(this, writer);
    }

    public sealed class NestedTemplateModel;

#pragma warning disable IDE1006 // Naming Styles: the types named like keywords must be escaped in the generated code
    public sealed class GenericTemplateModel<T>
    {
        public sealed class Nested
        {
            public sealed class Generic<T1, T2>;
        }

        public sealed class @class;

        public sealed class NestedOutput<TOther>(Template template, TextWriter writer) : Output(template, writer);
    }

    public static class @namespace
    {
        public sealed class @event;
    }

#pragma warning restore IDE1006

    private sealed class TemplateWithCountingStringWriter : Template
    {
        public int CreateStringWriterCallCount { get; private set; }

        protected override StringWriter CreateStringWriter()
        {
            CreateStringWriterCallCount++;
            return base.CreateStringWriter();
        }
    }
}

// The types used by the templates of the documentation. They must be public, as the generated code references them. They
// stay next to the examples that use them.
#pragma warning disable MA0048 // File name must match type name
#region Template_InvoiceType
public sealed record Invoice(string Customer, int ItemCount);
#endregion

#region Template_ReportTemplateBase
public abstract class ReportTemplateBase
{
    protected static string Bullet(string text) => "- " + text;
}
#endregion
#pragma warning restore MA0048
