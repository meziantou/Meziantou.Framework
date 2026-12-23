using System.Collections.ObjectModel;
using System.Dynamic;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Templating;

/// <summary>Provides a templating engine specialized for generating HTML email content with automatic encoding and metadata extraction.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Templating.Html.Tests/EmailTemplateTest.cs" ref:region="HtmlEmailTemplate_Example" ref:dedent="true">
/// using var template = new HtmlEmailTemplate();
/// template.Load("&lt;title&gt;{{@begin_section title}}Welcome{{@end_section}}&lt;/title&gt;&lt;h1&gt;Hello {{#html userName}}!&lt;/h1&gt;");
/// template.Arguments.Add(new TemplateArgument("userName", typeof(string)));
///
/// var result = template.Run(out var metadata, new Dictionary&lt;string, object?&gt; { ["userName"] = "John" });
/// Assert.Equal("&lt;title&gt;Welcome&lt;/title&gt;&lt;h1&gt;Hello John!&lt;/h1&gt;", result);
/// Assert.NotNull(metadata);
/// Assert.Equal("Welcome", metadata.Title);
/// </code>
/// </example>
public class HtmlEmailTemplate : Template
{
    public HtmlEmailTemplate()
    {
        StartCodeBlockDelimiter = "{{";
        EndCodeBlockDelimiter = "}}";
    }

    /// <summary>Creates an HTML-specific code block that supports HTML encoding, URL encoding, sections, and content identifiers.</summary>
    protected override CodeBlock CreateCodeBlock(string text, int index)
    {
        return new HtmlEmailCodeBlock(this, text, index);
    }

    protected override DirectiveBlock CreateDirectiveBlock(string text, string name, string value, int index)
    {
        if (string.Equals(name, "begin_section", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "end_section", StringComparison.OrdinalIgnoreCase))
        {
            return new HtmlEmailDirectiveBlock(this, text, index, name, value);
        }

        return base.CreateDirectiveBlock(text, name, value, index);
    }

    /// <summary>Creates an HTML email output writer with encoding capabilities and section support.</summary>
    protected override object CreateOutput(TextWriter writer)
    {
        return new HtmlEmailOutput(this, writer);
    }

    /// <summary>Runs the template with named parameters and returns the generated HTML along with extracted metadata.</summary>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Named parameters to pass to the template.</param>
    /// <returns>The generated HTML content.</returns>
    [OverloadResolutionPriority(1)] // Dictionary<,> implements the two interfaces
    public virtual string Run(out HtmlEmailMetadata? metadata, IDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        using var writer = CreateStringWriter();

        // Wrapped, not passed as-is: IDictionary<,> does not derive from IReadOnlyDictionary<,>, so
        // the call would bind to the params overload and pass the whole dictionary as the first
        // positional argument instead of matching the parameters by name. The wrapper keeps the
        // comparer of the original dictionary, which a copy would not.
        Run(writer, out metadata, new ReadOnlyDictionary<string, object?>(parameters));
        return writer.ToString();
    }

    /// <summary>Runs the template with named parameters and returns the generated HTML along with extracted metadata.</summary>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Named parameters to pass to the template.</param>
    /// <returns>The generated HTML content.</returns>
    public virtual string Run(out HtmlEmailMetadata? metadata, IReadOnlyDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        using var writer = CreateStringWriter();
        Run(writer, out metadata, parameters);
        return writer.ToString();
    }

    // The runtime binder ignores OverloadResolutionPriorityAttribute: without the overloads that take a Dictionary<,>, a call that
    // has a dynamic argument is ambiguous

    /// <summary>Runs the template with named parameters and returns the generated HTML along with extracted metadata.</summary>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Named parameters to pass to the template.</param>
    /// <returns>The generated HTML content.</returns>
    public string Run(out HtmlEmailMetadata? metadata, Dictionary<string, object?> parameters)
        => Run(out metadata, (IDictionary<string, object?>)parameters);

    /// <summary>Runs the template with positional parameters and returns the generated HTML along with extracted metadata.</summary>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Positional parameters to pass to the template.</param>
    /// <returns>The generated HTML content.</returns>
    public virtual string Run(out HtmlEmailMetadata? metadata, params object?[] parameters)
    {
        using var writer = CreateStringWriter();
        Run(writer, out metadata, parameters);
        return writer.ToString();
    }

    /// <summary>Runs the template without parameters and returns the generated HTML along with extracted metadata.</summary>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <returns>The generated HTML content.</returns>
    public virtual string Run(out HtmlEmailMetadata? metadata)
    {
        using var writer = CreateStringWriter();
        Run(writer, out metadata);
        return writer.ToString();
    }

    /// <summary>Runs the template with named parameters and writes the generated HTML to the specified writer.</summary>
    /// <param name="writer">The text writer to write the generated HTML to.</param>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Named parameters to pass to the template.</param>
    [OverloadResolutionPriority(1)]
    public virtual void Run(TextWriter writer, out HtmlEmailMetadata? metadata, IReadOnlyDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(parameters);

        var p = CreateMethodParameters(writer, parameters);
        InvokeRunMethod(p);
        metadata = GetMetadata(p);
    }

    /// <summary>Runs the template with named parameters and writes the generated HTML to the specified writer.</summary>
    /// <param name="writer">The text writer to write the generated HTML to.</param>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Named parameters to pass to the template.</param>
    public virtual void Run(TextWriter writer, out HtmlEmailMetadata? metadata, IDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        Run(writer, out metadata, new ReadOnlyDictionary<string, object?>(parameters));
    }

    /// <summary>Runs the template with named parameters and writes the generated HTML to the specified writer.</summary>
    /// <param name="writer">The text writer to write the generated HTML to.</param>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Named parameters to pass to the template.</param>
    public void Run(TextWriter writer, out HtmlEmailMetadata? metadata, Dictionary<string, object?> parameters)
        => Run(writer, out metadata, (IReadOnlyDictionary<string, object?>)parameters);

    /// <summary>Runs the template with an object as its only positional parameter and writes the generated HTML to the specified writer.</summary>
    /// <param name="writer">The text writer to write the generated HTML to.</param>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameter">The value of the first argument of the template. To use its members as named parameters, convert it to <see cref="IDictionary{TKey, TValue}"/>.</param>
    public void Run(TextWriter writer, out HtmlEmailMetadata? metadata, ExpandoObject? parameter)
        => Run(writer, out metadata, [parameter]);

    /// <summary>Runs the template with positional parameters and writes the generated HTML to the specified writer.</summary>
    /// <param name="writer">The text writer to write the generated HTML to.</param>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    /// <param name="parameters">Positional parameters to pass to the template.</param>
    public virtual void Run(TextWriter writer, out HtmlEmailMetadata? metadata, params object?[] parameters)
    {
        ArgumentNullException.ThrowIfNull(writer);

        var p = CreateMethodParameters(writer, parameters);
        InvokeRunMethod(p);
        metadata = GetMetadata(p);
    }

    /// <summary>Runs the template without parameters and writes the generated HTML to the specified writer.</summary>
    /// <param name="writer">The text writer to write the generated HTML to.</param>
    /// <param name="metadata">Receives metadata extracted from the template, including title and content identifiers.</param>
    public virtual void Run(TextWriter writer, out HtmlEmailMetadata? metadata)
    {
        ArgumentNullException.ThrowIfNull(writer);

        var p = CreateMethodParameters(writer, (object[]?)null);
        InvokeRunMethod(p);
        metadata = GetMetadata(p);
    }

    /// <summary>Runs the template, then rejects it if its sections are not balanced.</summary>
    /// <exception cref="TemplateException">The template started a section but never ended it, or ended a section that it never started.</exception>
    protected override void InvokeRunMethod(object?[] p)
    {
        base.InvokeRunMethod(p);

        // Checked here rather than while building the metadata so that every Run overload validates,
        // including the inherited ones that never produce an HtmlEmailMetadata.
        foreach (var htmlEmailOutput in p.OfType<HtmlEmailOutput>())
        {
            htmlEmailOutput.ThrowIfSectionsAreNotBalanced();
        }
    }

    private static HtmlEmailMetadata? GetMetadata(object?[] parameters)
    {
        var htmlEmailOutput = parameters.OfType<HtmlEmailOutput>().FirstOrDefault();
        if (htmlEmailOutput is not null)
        {
            return new HtmlEmailMetadata
            {
                Title = GetSingleLine(htmlEmailOutput.GetSection(HtmlEmailOutput.TitleSectionName)),
                ContentIdentifiers = htmlEmailOutput.ContentIdentifiers,
            };
        }

        return null;
    }

    /// <summary>
    /// Replaces each run of spaces and control characters by one space, as a browser shows a title. The subject of a message is a
    /// header: a line break could add other headers to the message.
    /// </summary>
    [return: NotNullIfNotNull(nameof(title))]
    private static string? GetSingleLine(string? title)
    {
        if (title is null)
            return null;

        var result = new StringBuilder(title.Length);
        var pendingSpace = false;
        foreach (var c in title)
        {
            if (c is ' ' or '\u2028' or '\u2029' || char.IsControl(c))
            {
                pendingSpace = result.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                result.Append(' ');
                pendingSpace = false;
            }

            result.Append(c);
        }

        return result.ToString();
    }
}
