---
title: Maildir folders
description: Enumerate the messages of a Maildir folder, add messages, change their flags, and use the Maildir++ subfolders.
---

A [Maildir] folder is a directory with three subdirectories: `tmp`, where a message is written, `new`, where it is delivered, and `cur`, where it goes once a client has seen it, with its flags at the end of the name of its file (`1767254400.M123456P4242Q1.host:2,RS`).

[MaildirFolder.Open](cref:Meziantou.Framework.Email.Storage.MaildirFolder.Open) opens a folder and [MaildirFolder.Create](cref:Meziantou.Framework.Email.Storage.MaildirFolder.Create) creates one:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/MboxTests.cs;region=MaildirFolder_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var folder = MaildirFolder.Create(path);
var message = new MimeMessage { Subject = "Hello" };
var body = new MimePart();
body.SetText("Hello from a Maildir folder.");
message.Body = body;

// A message without flags goes in "new", a message with flags in "cur" with the flags in its name
var added = folder.AddMessage(message);
Assert.True(added.IsNew);
var read = folder.SetFlags(added, MaildirFlags.Seen | MaildirFlags.Replied);
Assert.EndsWith("2,RS", read.FullPath, StringComparison.Ordinal);

var sent = folder.CreateFolder("Sent");
sent.AddMessage(message, MaildirFlags.Seen);
Assert.Equal(["Sent"], folder.EnumerateFolders().Select(subfolder => subfolder.Name));
Assert.Equal("Hello", folder.EnumerateMessages().Single().Load().Subject);
```
<!-- endref -->

- [EnumerateMessages](cref:Meziantou.Framework.Email.Storage.MaildirFolder.EnumerateMessages) returns the messages of `new` and `cur`, with their [Key](cref:Meziantou.Framework.Email.Storage.MaildirMessage.Key) (the unique name, without the flags) and their [Flags](cref:Meziantou.Framework.Email.Storage.MaildirMessage.Flags).
- [AddMessage](cref:Meziantou.Framework.Email.Storage.MaildirFolder.AddMessage) writes a message in `tmp`, then moves it to `new`, or to `cur` when it has flags, so that a reader never sees a partial file.
- [SetFlags](cref:Meziantou.Framework.Email.Storage.MaildirFolder.SetFlags) renames the file of a message in `cur` with its new flags, and keeps the other letters of its name, such as the keywords (`a` to `z`) of Dovecot. [Delete](cref:Meziantou.Framework.Email.Storage.MaildirFolder.Delete) deletes the file.
- [EnumerateFolders](cref:Meziantou.Framework.Email.Storage.MaildirFolder.EnumerateFolders) and [CreateFolder](cref:Meziantou.Framework.Email.Storage.MaildirFolder.CreateFolder) follow the Maildir++ convention: a subfolder is a subdirectory whose name starts with a dot (`.Sent`, `.Archive.2026`).

## Symbolic links

The messages and the subfolders that are symbolic links are enumerated when their target is in the folder that was opened. The links to something outside this folder are skipped: reading a mailbox does not read the other files of the computer.

Some search tools, such as mairix, write their results as a Maildir folder of links to the messages of other folders. Open such a folder with `followExternalLinks: true`:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/MboxTests.cs;region=MaildirFolder_FollowExternalLinks;format=md-fenced-code-block;dedent=true -->
```csharp
var results = MaildirFolder.Open(path, followExternalLinks: true);
Assert.Equal("Found", results.EnumerateMessages().Single().Load().Subject);
```
<!-- endref -->

## Names of the subfolders

Most mail servers write the names of the subfolders in modified UTF-7 ([RFC 3501]): the folder `Été` is the directory `.&AMk-t&AOk-`. [EnumerateFolders](cref:Meziantou.Framework.Email.Storage.MaildirFolder.EnumerateFolders) and [CreateFolder](cref:Meziantou.Framework.Email.Storage.MaildirFolder.CreateFolder) use the names of the directories as they are. [DecodeFolderName](cref:Meziantou.Framework.Email.Storage.MaildirFolder.DecodeFolderName) gives the text of a name, or the name itself when it is not encoded, such as a name in UTF-8, and [EncodeFolderName](cref:Meziantou.Framework.Email.Storage.MaildirFolder.EncodeFolderName) gives the name to create a folder. `&` is encoded too: `R&D` is `R&-D`.

## File names

A file name cannot contain `:` on Windows, so the folder writes `!` before the flags there ([InfoSeparator](cref:Meziantou.Framework.Email.Storage.MaildirFolder.InfoSeparator)), and reads `:`, `!` and `;`.

[Maildir]: https://cr.yp.to/proto/maildir.html
[RFC 3501]: https://www.rfc-editor.org/rfc/rfc3501#section-5.1.3
