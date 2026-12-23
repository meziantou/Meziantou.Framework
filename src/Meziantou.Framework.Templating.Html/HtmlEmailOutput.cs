using System.Buffers;
using System.Net;
using System.Text.Encodings.Web;

namespace Meziantou.Framework.Templating;

/// <summary>Provides output writing capabilities for HTML email templates with support for HTML encoding, URL encoding, sections, and content identifiers.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Templating.Html.Tests/EmailTemplateTest.cs" ref:region="HtmlEmailOutput_Example" ref:dedent="true">
/// using var template = new HtmlEmailTemplate();
/// using var writer = new StringWriter();
/// var output = new HtmlEmailOutput(template, writer);
///
/// output.WriteHtmlEncode("&lt;b&gt;text&lt;/b&gt;");
/// Assert.Equal("&amp;lt;b&amp;gt;text&amp;lt;/b&amp;gt;", writer.ToString());
///
/// writer.GetStringBuilder().Clear();
/// output.WriteHtmlAttributeEncode("a b");
/// Assert.Equal("a&amp;#x20;b", writer.ToString());
///
/// writer.GetStringBuilder().Clear();
/// output.WriteUrlEncode("value&amp;param");
/// Assert.Equal("value%26param", writer.ToString());
///
/// writer.GetStringBuilder().Clear();
/// output.WriteContentIdentifier("logo.png");
/// Assert.Equal("cid:logo.png", writer.ToString());
/// </code>
/// </example>
public class HtmlEmailOutput(Template template, TextWriter writer) : Output(template, writer)
{
    /// <summary>The name of the section used for the email title.</summary>
    public const string TitleSectionName = "title";

    // What the browsers do for a link that is not valid
    private const string InvalidUrl = "about:invalid";

    private static readonly SearchValues<char> UrlPathOrSchemeEnd = SearchValues.Create(":/?#\\");
    private static readonly HtmlEncoder HtmlAttributeEncoder = CreateHtmlAttributeEncoder();

    private readonly HtmlEncoder _htmlEncoder = HtmlEncoder.Default;
    private readonly UrlEncoder _urlEncoder = UrlEncoder.Default;

    private readonly Dictionary<string, string> _sections = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<HtmlEmailSection> _currentSections = [];
    private readonly List<string> _unmatchedEndSections = [];

    /// <summary>Gets the list of content identifiers (CIDs) referenced in the template.</summary>
    public IList<string> ContentIdentifiers { get; } = new List<string>();

    public override void Write(string? value)
    {
        foreach (var currentSection in _currentSections)
        {
            currentSection.Writer.Write(value);
        }

        base.Write(value);
    }

    public override void Write(object? value)
    {
        foreach (var currentSection in _currentSections)
        {
            currentSection.Writer.Write(value);
        }

        base.Write(value);
    }

    public override void Write(string format, params object?[] args)
    {
        foreach (var currentSection in _currentSections)
        {
            currentSection.Writer.Write(format, args);
        }

        base.Write(format, args);
    }

    /// <summary>Writes an HTML-encoded value to the output.</summary>
    public virtual void WriteHtmlEncode(object? value)
    {
        WriteHtmlEncode("{0}", value);
    }

    /// <summary>Writes an HTML-encoded string to the output.</summary>
    public virtual void WriteHtmlEncode(string? value)
    {
        WriteHtmlEncode("{0}", value);
    }

    /// <summary>Writes a formatted HTML-encoded string to the output.</summary>
    public virtual void WriteHtmlEncode(string format, params object?[] args)
    {
        Write(_htmlEncoder.Encode(string.Format(Writer.FormatProvider, format, args)));
    }

    /// <summary>Writes an HTML attribute-encoded value to the output.</summary>
    public virtual void WriteHtmlAttributeEncode(object? value)
    {
        WriteHtmlAttributeEncode("{0}", value);
    }

    /// <summary>Writes an HTML attribute-encoded string to the output.</summary>
    public virtual void WriteHtmlAttributeEncode(string? value)
    {
        WriteHtmlAttributeEncode("{0}", value);
    }

    /// <summary>Writes a formatted HTML attribute-encoded string to the output.</summary>
    public virtual void WriteHtmlAttributeEncode(string format, params object?[] args)
    {
        Write(HtmlAttributeEncoder.Encode(string.Format(Writer.FormatProvider, format, args)));
    }

    /// <summary>Creates an encoder that escapes every character outside <c>[0-9A-Za-z]</c>. Unlike <see cref="HtmlEncoder.Default"/>, it also escapes the characters that terminate an unquoted attribute value, such as the space, so the result is safe in quoted and unquoted HTML attributes alike.</summary>
    private static HtmlEncoder CreateHtmlAttributeEncoder()
    {
        var settings = new TextEncoderSettings();
        settings.AllowCodePoints(Enumerable.Range('0', count: 10));
        settings.AllowCodePoints(Enumerable.Range('A', count: 26));
        settings.AllowCodePoints(Enumerable.Range('a', count: 26));
        return HtmlEncoder.Create(settings);
    }

    /// <summary>Writes a URL-encoded value to the output.</summary>
    public virtual void WriteUrlEncode(object? value)
    {
        WriteUrlEncode("{0}", value);
    }

    /// <summary>Writes a URL-encoded string to the output.</summary>
    public virtual void WriteUrlEncode(string? value)
    {
        WriteUrlEncode("{0}", value);
    }

    /// <summary>Writes a formatted URL-encoded string to the output.</summary>
    public virtual void WriteUrlEncode(string format, params object?[] args)
    {
        var urlEncode = _urlEncoder.Encode(string.Format(Writer.FormatProvider, format, args));
        Write(urlEncode);
    }

    /// <summary>Writes a complete URL, encoded for an attribute such as <c>href</c> or <c>src</c>.</summary>
    /// <param name="value">The URL. See <see cref="WriteHref(string?)"/> for the accepted ones.</param>
    public virtual void WriteHref(object? value)
    {
        WriteHref(value is Uri uri ? uri.OriginalString : string.Format(Writer.FormatProvider, "{0}", value));
    }

    /// <summary>
    /// Writes a complete URL, encoded for an attribute such as <c>href</c> or <c>src</c>. A URL that is neither relative nor
    /// <c>http</c>, <c>https</c>, <c>mailto</c>, <c>tel</c> or <c>cid</c>, such as a <c>javascript</c> one, is replaced by <c>about:invalid</c>.
    /// </summary>
    /// <param name="value">The URL to write.</param>
    public virtual void WriteHref(string? value)
    {
        Write(HtmlAttributeEncoder.Encode(IsAllowedUrl(value) ? value ?? "" : InvalidUrl));
    }

    /// <summary>Determines whether a browser reads a URL as a relative one or as one of an allowed scheme.</summary>
    private static bool IsAllowedUrl(string? url)
    {
        // The browsers ignore the spaces and the control characters before the scheme, and the tabs and line breaks everywhere
        var start = url.AsSpan();
        while (start is [<= ' ', ..])
        {
            start = start[1..];
        }

        // Without a colon before the path, the URL has no scheme
        var schemeLength = start.IndexOfAny(UrlPathOrSchemeEnd);
        if (schemeLength < 0 || start[schemeLength] is not ':')
            return true;

        var scheme = start[..schemeLength].ToString()
            .Replace("\t", "", StringComparison.Ordinal)
            .Replace("\r", "", StringComparison.Ordinal)
            .Replace("\n", "", StringComparison.Ordinal);
        return scheme.ToUpperInvariant() is "HTTP" or "HTTPS" or "MAILTO" or "TEL" or "CID";
    }

    /// <summary>Writes a content identifier (CID) reference for embedding resources in emails.</summary>
    /// <param name="cid">The content identifier to write.</param>
    public virtual void WriteContentIdentifier(string cid)
    {
        ArgumentNullException.ThrowIfNull(cid);

        ContentIdentifiers.Add(cid);
        Write("cid:");
        WriteUrlEncode(cid);
    }

    /// <summary>Begins a named section for capturing output separately from the main content.</summary>
    /// <param name="name">The name of the section to begin.</param>
    public void BeginSection(string name)
    {
        _currentSections.Add(new HtmlEmailSection(name, new StringWriter(Writer.FormatProvider)));
    }

    /// <summary>Ends a named section and stores its captured content.</summary>
    /// <param name="name">The name of the section to end, whose case is ignored, or an empty string to end the last section.</param>
    public void EndSection(string name)
    {
        HtmlEmailSection? section;
        if (!string.IsNullOrEmpty(name))
        {
            section = _currentSections.LastOrDefault(_ => string.Equals(_.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            section = _currentSections.LastOrDefault();
        }

        if (section is not null)
        {
            _sections[section.Name] = section.Writer.ToString();
            _currentSections.Remove(section);
        }
        else
        {
            _unmatchedEndSections.Add(name);
        }
    }

    /// <summary>Throws when a <c>begin_section</c> or an <c>end_section</c> directive of the template has no counterpart.</summary>
    /// <exception cref="TemplateException">A section was started but never ended, or ended but never started.</exception>
    internal void ThrowIfSectionsAreNotBalanced()
    {
        if (_currentSections.Count == 0 && _unmatchedEndSections.Count == 0)
            return;

        // A name that is not the same in the two directives gives both errors
        var errors = new List<string>();
        if (_currentSections.Count > 0)
        {
            errors.Add("no end_section directive for " + string.Join(", ", _currentSections.Select(section => "'" + section.Name + "'")));
        }

        if (_unmatchedEndSections.Count > 0)
        {
            var names = _unmatchedEndSections.Distinct(StringComparer.OrdinalIgnoreCase).Select(name => string.IsNullOrEmpty(name) ? "an end_section directive without a name" : "'" + name + "'");
            errors.Add("no begin_section directive for " + string.Join(", ", names));
        }

        throw new TemplateException($"The template is invalid: {string.Join("; ", errors)}.");
    }

    /// <summary>Retrieves the content of a previously captured section.</summary>
    /// <param name="name">The name of the section to retrieve. The case is ignored.</param>
    /// <returns>The decoded content of the section, or <see langword="null"/> if the section does not exist.</returns>
    public string? GetSection(string name)
    {
        if (_sections.TryGetValue(name, out var value))
        {
            return HtmlDecode(value);
        }

        return null;
    }

    /// <summary>Decodes HTML-encoded text.</summary>
    protected virtual string? HtmlDecode(string html)
    {
        if (html is null)
            return null;

        return WebUtility.HtmlDecode(html);
    }
}
