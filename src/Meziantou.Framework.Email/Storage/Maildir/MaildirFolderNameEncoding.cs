namespace Meziantou.Framework.Email.Storage;

/// <summary>The encoding of the names of the subfolders of a Maildir folder (Maildir++).</summary>
public enum MaildirFolderNameEncoding
{
    /// <summary>Modified UTF-7 ([RFC 3501] 5.1.3), the default of the mail servers: the folder <c>Été</c> is the directory <c>.&amp;AMk-t&amp;AOk-</c>.</summary>
    ModifiedUtf7,

    /// <summary>UTF-8: the folder <c>Été</c> is the directory <c>.Été</c>.</summary>
    Utf8,
}
