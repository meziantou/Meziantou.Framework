using System.Text;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email;

/// <summary>The value of a Content-Disposition header ([RFC 2183]): <c>inline</c> or <c>attachment</c>, and parameters such as the file name.</summary>
public sealed class MimeContentDisposition
{
    /// <summary>The disposition of a part shown in the body of the message.</summary>
    public const string Inline = "inline";

    /// <summary>The disposition of a part the user saves or opens.</summary>
    public const string Attachment = "attachment";

    private string _disposition;

    /// <summary>Initializes a new instance of the <see cref="MimeContentDisposition"/> class.</summary>
    /// <param name="disposition">The disposition, such as <see cref="Attachment"/>.</param>
    /// <exception cref="ArgumentException">The disposition is not a token: it is empty, or has a space, a semicolon...</exception>
    public MimeContentDisposition(string disposition)
        : this(disposition, new MimeParameterCollection())
    {
        ArgumentNullException.ThrowIfNull(disposition);
        Disposition = disposition;
    }

    /// <summary>Initializes a new instance of the <see cref="MimeContentDisposition"/> class with a disposition that is a valid token.</summary>
    private MimeContentDisposition(string disposition, MimeParameterCollection parameters)
    {
        _disposition = disposition;
        Parameters = parameters;
    }

    /// <summary>Gets or sets the disposition, such as <c>inline</c> or <c>attachment</c>.</summary>
    public string Disposition
    {
        get => _disposition;
        set
        {
            MimeParameters.ValidateToken(value, "", nameof(value));
            _disposition = value;
        }
    }

    /// <summary>Gets whether the disposition is <c>attachment</c>.</summary>
    public bool IsAttachment => Disposition.Equals(Attachment, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the parameters, with case-insensitive names. Adding a parameter whose name is not a token, such as a name with a space or a semicolon, throws an <see cref="ArgumentException"/>.</summary>
    public IDictionary<string, string> Parameters { get; }

    /// <summary>Gets or sets the file name.</summary>
    public string? FileName
    {
        get => Parameters.TryGetValue("filename", out var value) ? value : null;
        set
        {
            if (value is null)
            {
                Parameters.Remove("filename");
            }
            else
            {
                Parameters["filename"] = value;
            }
        }
    }

    /// <summary>Parses the value of a Content-Disposition header.</summary>
    /// <param name="value">The value of the header.</param>
    /// <returns>The disposition.</returns>
    public static MimeContentDisposition Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var tokenizer = new MimeTokenizer(value);
        var disposition = tokenizer.ReadToken(";");
        return new MimeContentDisposition(disposition.Length == 0 ? Attachment : disposition, new MimeParameterCollection(MimeParameters.Parse(ref tokenizer)));
    }

    /// <summary>Returns a copy of a disposition that was parsed and not modified.</summary>
    internal MimeContentDisposition Clone() => new(_disposition, ((MimeParameterCollection)Parameters).Clone());

    /// <summary>Returns the value of the header.</summary>
    /// <returns>The value of the header.</returns>
    public override string ToString()
    {
        var builder = new StringBuilder(Disposition);
        MimeParameters.Format(builder, Parameters);
        return builder.ToString();
    }
}
