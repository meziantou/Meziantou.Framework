namespace Meziantou.Framework.Email.Internals;

/// <summary>The state of the parser of a message: its options, and the number of parts read, shared by the embedded messages.</summary>
internal sealed class MimeParseContext(MimeReadOptions options)
{
    private int _partCount;

    public MimeReadOptions Options { get; } = options;

    /// <summary>Counts a part of a multipart or an embedded message.</summary>
    /// <exception cref="EmailResourceLimitException">The message has more than <see cref="MimeReadOptions.MaxTotalParts"/> parts.</exception>
    public void AddPart()
    {
        if (_partCount >= Options.MaxTotalParts)
        {
            throw new EmailResourceLimitException($"A message has more than {Options.MaxTotalParts} parts, including the parts of its embedded messages.");
        }

        _partCount++;
    }
}
