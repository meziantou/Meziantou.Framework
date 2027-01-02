---
title: Limitations
description: What the library does not do, so you can plan around it.
---

- **No BitTorrent client features.** The library does not hash the content of a torrent for you (neither the SHA-1 pieces nor the SHA-256 merkle trees of BitTorrent v2), talk to trackers or peers, or read magnet links. It does not check that the `piece layers` of a v2 torrent match its `file tree`.
- **Strings are read whole.** A [BencodeReader](cref:Meziantou.Framework.Bencode.BencodeReader) token holds all its bytes.
- **A value of your own type is written from memory.** When [WriteToAsync](cref:Meziantou.Framework.Bencode.BencodeDocument.WriteToAsync) writes a type deriving from [BencodeValue](cref:Meziantou.Framework.Bencode.BencodeValue) that is not one of the library, it buffers its whole encoding.
- **The `name.utf-8` and `path.utf-8` keys are not used.** Some clients add them next to text in a code page. They are in `AdditionalKeys`.
- **Nesting depth of 64.** Deeper lists and dictionaries are refused with a `FormatException`.
- **Integers have at most 4096 digits.** Longer bencode integers are refused with a `FormatException` when reading. They are still written, because they are valid bencode that other readers can accept: check the size of your values when this library must read them back.
