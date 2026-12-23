namespace Meziantou.Framework.Email.Storage;

/// <summary>The options of <see cref="MailboxConverter"/>.</summary>
public sealed class MailboxConversionOptions
{
    /// <summary>
    /// Gets or sets the format of the mailbox the converter reads, or <see langword="null"/>, the default, to detect it (see
    /// <see cref="MailboxConverter.DetectFormat"/>). Set it to read a file whose content is not recognized, such as an mbox file
    /// that starts with an empty line.
    /// </summary>
    public MailboxFormat? SourceFormat { get; set; }

    /// <summary>Gets or sets the variant of the mbox files the converter reads and writes.</summary>
    public MboxFormat MboxFormat { get; set; } = MboxFormat.Mboxrd;

    /// <summary>Gets or sets the options of the Outlook data file the converter writes, or <see langword="null"/> for the default options.</summary>
    public PstWriterOptions? PstWriterOptions { get; set; }

    /// <summary>Gets or sets the options of the Outlook data file the converter reads, or <see langword="null"/> for the default options.</summary>
    public PstReadOptions? PstReadOptions { get; set; }

    /// <summary>Gets or sets the options of the messages the converter reads, or <see langword="null"/> for the default options.</summary>
    public MimeReadOptions? MimeReadOptions { get; set; }

    /// <summary>
    /// Gets or sets whether the items of an Outlook data file that are not emails (contacts, appointments, tasks, notes...) are
    /// written as email messages to an mbox or a Maildir destination. When <see langword="false"/>, the default, they are skipped
    /// and counted in <see cref="MailboxConversionResult.SkippedItemCount"/>. An Outlook data file destination keeps them as they are.
    /// </summary>
    public bool IncludeNonMailItems { get; set; }

    /// <summary>
    /// Gets or sets whether the deleted messages of the mbox files of Thunderbird are converted. Thunderbird keeps a deleted
    /// message in the file of its folder, with a flag, until the folder is compacted. When <see langword="false"/>, the default,
    /// these messages are skipped and counted in <see cref="MailboxConversionResult.DeletedMessageCount"/>.
    /// </summary>
    public bool IncludeDeletedMessages { get; set; }

    /// <summary>Gets or sets the encoding of the names of the subfolders of the Maildir folders the converter reads and writes. A name that is not valid in modified UTF-7 is read as it is.</summary>
    public MaildirFolderNameEncoding MaildirFolderNameEncoding { get; set; } = MaildirFolderNameEncoding.ModifiedUtf7;
}
