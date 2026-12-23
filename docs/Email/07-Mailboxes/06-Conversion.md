---
title: Convert mailboxes
description: Convert a mailbox with its folders between Outlook data files, the mbox files of Thunderbird and Maildir folders, or export its messages to .eml and .msg files.
---

[MailboxConverter.Convert](cref:Meziantou.Framework.Email.Storage.MailboxConverter.Convert) converts a mailbox, with its tree of folders, to another [format](cref:Meziantou.Framework.Email.Storage.MailboxFormat): to migrate from Outlook to Thunderbird, to archive a Maildir folder in an Outlook data file...

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/MailboxConverterTests.cs;region=MailboxConverter_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
// An Outlook data file to the folders of Thunderbird, then to a Maildir folder
var result = MailboxConverter.Convert(pstPath, mboxPath, MailboxFormat.Mbox);
Assert.Empty(result.Errors);
Assert.True(File.Exists(Path.Combine(mboxPath, "Inbox")));

var copy = MailboxConverter.Convert(mboxPath, maildirPath, MailboxFormat.Maildir);
Assert.Equal(result.MessageCount, copy.MessageCount);
Assert.Equal(MailboxFormat.Maildir, MailboxConverter.DetectFormat(maildirPath));
```
<!-- endref -->

| Format | Source | Folders |
| --- | --- | --- |
| Outlook data file | A `.pst` or `.ost` file | The folders under the top of the personal folders; the search folders are skipped |
| mbox | A directory, or a single mbox file | A file per folder, and the subfolders of a folder in a directory `<name>.sbd`, as Thunderbird stores them; the summaries (`.msf`) and the other files are skipped |
| Maildir | A directory with `cur`, `new` and `tmp` | The root is the inbox, and the subfolders are Maildir++ folders: `.Archive.2026` is the subfolder `2026` of `Archive` |

[DetectFormat](cref:Meziantou.Framework.Email.Storage.MailboxConverter.DetectFormat) gives the format of the source. When the content of the source is not recognized, such as an mbox file that starts with an empty line, set its format with [SourceFormat](cref:Meziantou.Framework.Email.Storage.MailboxConversionOptions.SourceFormat). The destination must not exist, or be an empty directory.

[Convert](cref:Meziantou.Framework.Email.Storage.MailboxConverter.Convert) also takes a `CancellationToken`, which cancels the conversion between two messages. The destination of a canceled conversion is partial: delete it.

## Export the messages to files

Two more formats are only destinations. They export a mailbox to a directory of message files, with one subdirectory per folder (`Inbox`, `Archive/2026`):

| Format | Files |
| --- | --- |
| [MailboxFormat.Eml](cref:Meziantou.Framework.Email.Storage.MailboxFormat.Eml) | An email message (`.eml`) per message. The messages of mbox and Maildir folders are copied as they are |
| [MailboxFormat.Msg](cref:Meziantou.Framework.Email.Storage.MailboxFormat.Msg) | An Outlook item (`.msg`) per item. As in an Outlook data file, the contacts, appointments and other items are kept, and a message keeps its read state |

A file is named after the subject of its message, with the characters a file name cannot have replaced with `_`. A message without a subject is named `Message`, and two messages of a folder with the same name get `_2`, `_3`...: `Hello.eml`, `Hello_2.eml`. A long subject is cut. An `.eml` file has no read state.

## What is kept

- The messages of mbox and Maildir folders are copied as they are between these formats, with the LF line breaks of the mbox files. They are converted to and from the items of an Outlook data file through [EmailMessage](cref:Meziantou.Framework.Email.EmailMessage): what one of the formats cannot store is lost (see [Getting started](../02-GettingStarted.md)).
- The read state is kept: the `Seen` flag of Maildir, the read flag of Outlook, and in mbox files the `X-Mozilla-Status` header of Thunderbird or the `Status` header (`Status: RO`), which the converter adds to the messages that are read. An mbox message with neither header is read in an Outlook data file, and unread in a Maildir folder.
- The messages deleted in Thunderbird that are still in an mbox file (see [Thunderbird](05-Thunderbird.md)) are skipped, and counted in [DeletedMessageCount](cref:Meziantou.Framework.Email.Storage.MailboxConversionResult.DeletedMessageCount). [IncludeDeletedMessages](cref:Meziantou.Framework.Email.Storage.MailboxConversionOptions.IncludeDeletedMessages) converts them, with the headers that say they are deleted.
- An Outlook data file has items that are not emails: contacts, appointments, tasks, notes... An Outlook data file destination keeps them; an mbox or Maildir destination skips them and counts them in [SkippedItemCount](cref:Meziantou.Framework.Email.Storage.MailboxConversionResult.SkippedItemCount), unless [IncludeNonMailItems](cref:Meziantou.Framework.Email.Storage.MailboxConversionOptions.IncludeNonMailItems) writes them as email messages. Meeting requests are emails.
- A message that cannot be read or written is skipped, and the next messages are converted. It is reported in [Errors](cref:Meziantou.Framework.Email.Storage.MailboxConversionResult.Errors) with its folder. So is a folder whose path is too long for the file system.
- An Outlook data file the converter writes has the folders Outlook requires, such as Deleted Items. Its folders keep the type of the folders of a source Outlook data file (calendar, contacts, tasks...), and are folders of emails otherwise.
- The folders of mbox and Maildir destinations have valid file names: the characters a file name or a Maildir++ name cannot have, such as `.` and `/`, are replaced with `_`. Two folders that would get the same name, such as `Project.A` and `Project_A`, or names that differ only in case, get different names: `Project_A` and `Project_A_2`. So do names that the file system does not tell apart, such as `é` written as one or two characters on macOS. A long name is cut to 200 bytes in UTF-8, as most file systems limit a name to 255 bytes; the name of a Maildir++ folder, which has all its parents, is cut to 240 bytes, without its last parents when they are too long. The names of the devices of Windows, such as `CON` or `NUL`, get a leading `_`.
- The names of the folders of a Maildir folder are read and written in modified UTF-7, as most mail servers do (see [Maildir folders](03-Maildir.md)). Set [MaildirFolderNameEncoding](cref:Meziantou.Framework.Email.Storage.MailboxConversionOptions.MaildirFolderNameEncoding) to [Utf8](cref:Meziantou.Framework.Email.Storage.MaildirFolderNameEncoding.Utf8) for a server configured to use UTF-8 names.
