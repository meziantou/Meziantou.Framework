---
title: Output format and encoding
description: How the tool writes the files it updates, documents and fragments, and how it keeps their encoding.
---

## The markup is re-serialized

The tool does not edit the text of a file: it parses the file, changes the nodes, and writes the whole tree again, in the same form as the `outerHTML` of a browser. The content is the same, but the formatting of the markup is not preserved:

- the attribute values are written between double quotes: `href='a.css'` becomes `href="a.css"`;
- the void elements have no slash: `<link />` becomes `<link>`;
- the character references that do not need escaping are written as characters, and the ones that do are written in their standard form (`&amp;`, `&lt;`...);
- the name of the doctype is in lowercase, and its public and system identifiers are kept, since browsers select the rendering mode from them;
- the XML declaration at the start of the file (`<?xml version="1.0"?>`) is kept, and the other ones become comments, as in a browser;
- a line break is added before a processing instruction whose name starts with `xml`, such as `<?xmlfoo?>`, when it becomes the start of the file because the parser ignored what precedes it: browsers would read the encoding of the file from it;
- a `pre`, `textarea` or `listing` element whose content starts with an empty line keeps it, but the single line break that a browser ignores after the start tag is removed;
- the elements that the parser adds are written, such as a missing `tbody` of a table;
- the whitespace between the elements stays, except where the parser moves it: the line break after the doctype is removed, and the whitespace after `</body>` moves into the body.

[Replacing values](04-ReplacingValues.md) shows a page before and after. To format the output, such as to indent or minify it, run your formatter after the tool. [Serializing and formatting](../WebPlatform/03-HtmlAndDom/05-SerializingAndFormatting.md) describes the serialization of WebPlatform.

## Documents and fragments

A file that contains a doctype, or an `html`, `head` or `body` tag, is a document: it is written with its `html`, `head` and `body` elements, which the parser adds when one of them is missing. Any other file, such as a partial view or a template part, is a fragment: it is written without them, so a fragment stays a fragment. A tag in a comment, a script or a style sheet does not count.

A fragment is parsed as the content of a `template` element, so it can start with the parts of a table: `<tr><td>a</td></tr>` keeps its tags. As in a browser, the tags that are not valid where they are, such as a `tr` after a `div`, are removed when the file is written.

When a fragment starts with a `col` element that is not in a table, the parser ignores what follows the `col` elements, such as `{{/each}}` in `{{#each}}<col>{{/each}}`. The command gives an error instead of removing this content, and the file is not changed.

## Encoding

The tool reads each file with the encoding that the HTML parser finds, as a browser does: from the byte order mark, the `<meta charset>` element, or the content itself (see [Parse bytes and streams](../WebPlatform/03-HtmlAndDom/02-ParsingDocuments.md#parse-bytes-and-streams)). It writes the file back with the same encoding. A UTF-8 file keeps its byte order mark when it had one, and gets none otherwise.

A character that the encoding cannot represent, such as a Japanese character in a `windows-1252` page, is written as a character reference (`&#26085;`), which browsers display as the character. The character references are not decoded in scripts, style sheets and comments: when the new content has such a character there, the command gives an error and the file is not changed. [Inlining resources](06-InliningResources.md#scripts) avoids this error.

A file that declares an encoding that browsers do not support, such as `iso-2022-kr`, gives an error and is not changed.

## When files are written

| Command | The file is written |
| --- | --- |
| `replace-value` | When the expression selects at least one node |
| `append-version` | When at least one URL gets a version |
| `inline-resources` | When at least one reference is inlined |

A file that is written is re-serialized as a whole, so even a file whose values did not change can get a different markup the first time.
