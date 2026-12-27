---
title: Untrusted files
description: Read untrusted files safely with the limits of the reader, and check the structures of a file.
---

The reader checks every structure it reads: the checksums of the pages and the blocks, the bounds of the references and the levels of the trees. It reports a malformed file with an [InvalidEmailDataException](cref:Meziantou.Framework.Email.InvalidEmailDataException), and a feature it does not support with an [UnsupportedEmailFeatureException](cref:Meziantou.Framework.Email.UnsupportedEmailFeatureException). Both derive from [EmailException](cref:Meziantou.Framework.Email.EmailException).

## Limits

[PstReadOptions](cref:Meziantou.Framework.Email.Storage.PstReadOptions) limits the memory and the time a file can use: the size of a value loaded in memory, the depth of the trees, of the folders and of the embedded messages, the number of embedded messages of an item, the size of the content of an item, and the number of pages and blocks kept in a cache. A file that exceeds them throws an [EmailResourceLimitException](cref:Meziantou.Framework.Email.EmailResourceLimitException):

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/PstFileTests.cs;region=PstReadOptions_Limits;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new PstReadOptions
{
    MaxPropertySize = 16 * 1024 * 1024,
    MaxEmbeddedMessageDepth = 4,
};

try
{
    using var file = PstFile.Open(path, options);
    Assert.NotEmpty(file.RootFolder.Folders);
}
catch (EmailException)
{
    // InvalidEmailDataException, EmailResourceLimitException or UnsupportedEmailFeatureException
}
```
<!-- endref -->

The embedded messages of an item are counted at all levels ([MaxEmbeddedMessageCount](cref:Meziantou.Framework.Email.Storage.PstReadOptions.MaxEmbeddedMessageCount)): in a malformed file, the attachments can share their content, so that a small file has billions of messages. [EmailMessage.FromMapi](cref:Meziantou.Framework.Email.EmailMessage.FromMapi) loads the bodies and the attachments of an item in memory: their total size, with the ones of the embedded messages, is limited by [MaxItemContentSize](cref:Meziantou.Framework.Email.Storage.PstReadOptions.MaxItemContentSize) (1 GB by default). The attachments of a message that refer to the same data of the file share it in memory, but each one counts.

The names of the named properties longer than 4,096 characters are ignored.

The content of an attachment read with [OpenRead](cref:Meziantou.Framework.Email.Mapi.MapiAttachment.OpenRead) is not limited: it is read block by block, and the attachments can refer to the same data. Limit the total size you write when you save all the attachments of an item.

## Names of the attachments

The [FileName](cref:Meziantou.Framework.Email.EmailAttachment.FileName) of an attachment is the one its sender wrote. It can contain directory separators, `..` or a drive: do not combine it with a path to save the attachment. Choose the name of the file yourself, or keep only valid characters and check that the full path is in the folder you expect.

## Checking a file

[PstFile.Validate](cref:Meziantou.Framework.Email.Storage.PstFile.Validate) checks the whole file without stopping at the first problem: the header, the B-trees, every block and every node, the heaps and the tables, the tree of the folders, and the allocation maps. It returns the problems it finds, such as a block that refers to itself or a folder that is in several folders:

<!-- ref:../../../tests/Meziantou.Framework.Email.Tests/PstFileTests.cs;region=PstFile_Validate;format=md-fenced-code-block;dedent=true -->
```csharp
using var file = PstFile.Open(path);
var issues = file.Validate();
Assert.Empty(issues);
```
<!-- endref -->

[VerifyChecksums](cref:Meziantou.Framework.Email.Storage.PstReadOptions.VerifyChecksums) turns off the checksums, to read what a damaged file still contains.
