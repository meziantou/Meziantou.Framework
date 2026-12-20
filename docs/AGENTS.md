# Documentation

This folder holds the content of the documentation site of the libraries of this repository. It is written for the
people who use the libraries: how to do things with them, not how they are implemented.

[Meziantou.DocumentationGenerator](https://github.com/meziantou/Meziantou.DocumentationGenerator) generates the site
(`docgen.json`), and `.github/workflows/documentation.yml` deploys it to <https://framework.meziantou.net> on every push
to `main`. The site is hosted on
[Cloudflare Workers Static Assets](https://developers.cloudflare.com/workers/static-assets/), in the `meziantou-framework`
Worker that `eng/cloudflare/wrangler.jsonc` configures. Pull requests only build the site and run
`wrangler deploy --dry-run`. The deployment requires the `CLOUDFLARE_API_TOKEN` repository secret, a Cloudflare API token
created from the "Edit Cloudflare Workers" template, with access to the `meziantou.net` zone. To test the hosting
configuration locally, build the site, then run `npm ci` and `npm run wrangler -- dev` in `eng/cloudflare`.

These instructions complete the repository-level `AGENTS.md`.

## Layout

```
docs/
  index.md
  PackageDependencies.md
  <Library>/
    _folder.yml
    <nn>-<Page>.md
    <nn>-<Group>/
      _folder.yml
      01-Overview.md
      <nn>-<Page>.md
      images/<Example>.png
```

- A library is one section, named after the library in PascalCase with no number (`Imaging/`): the sections are
  ordered by name. A new library gets a new section that starts with `01-Introduction.md` and `02-GettingStarted.md`.
- Inside a section, the number prefix sets the order of the groups and pages; the name after it is PascalCase
  (`02-GettingStarted.md`, `05-LoadingAndSaving/`). Numbers have two digits (`01`, `02`, ... `10`), start at `01` and
  have no gaps.
- A group folder opens with `01-Overview.md`, which introduces the group and links to its pages.
- Renumbering or renaming a page or a folder changes its links: update every link to it in the same change.
- `AGENTS.md` files are instructions, not pages.
- The menu sorts the entries of a folder by their `sortOrder` (front matter of a page, `_folder.yml` of a folder;
  default `0`, lower values first), then by file or folder name. `PackageDependencies.md` sets `sortOrder: 1` to come
  after the sections.
- `index.md` is the home page. It introduces the collection, and its `<SectionList />` element lists the sections,
  which the generator fills in when it builds the site, so a new section needs no edit there. The `site.homeTitle`
  of `docgen.json` names its menu entry "Introduction", the first one.
- `PackageDependencies.md` is the one page outside the sections. Its `<DependencyGraph Packages="..." />` elements are
  drawn by the documentation generator from the dependencies of the packed packages, so they stay current without
  edits. `Packages` takes package ids where `*` matches any characters; `External="true"` also draws the packages
  that are not part of this repository.
- `WebPlatform/10-WptCoverage/` is generated, `_folder.yml` files included: never edit it, run the `wpt-coverage`
  command of `tools/Meziantou.Framework.WebPlatform.SpecUpdate`. Its section pages keep the names of the WPT
  directories (`css/css-align.md`), so they are not numbered.
- The command reference of a .NET tool (a project of `src/` that references `System.CommandLine`) is generated from its
  `--help` output by `dotnet run ./eng/update-all.cs` (or `-- --step readme`): one page per command, with its synopsis
  and the tables of its arguments, options and subcommands. Never edit these pages. For a new tool, create its slot as
  the last entry of the deepest folder whose `_folder.yml` lists the package, and run the script:
  - a tool with subcommands: a `<nn>-CommandReference/` folder with a `_folder.yml` (`title: Command reference` and a
    `description`, no `packageIds`). The script writes `01-Overview.md` for the root command and a page per subcommand.
  - a tool without subcommands: a `<nn>-CommandReference.md` page, which the script overwrites.

  The hand-written page of the tool links to its command reference.

## Folder names

The folder names are not shown on the site. Every section and group folder has a `_folder.yml` file that gives its
display name in `title` (required) and a one-sentence `description` (recommended), like the front matter of a page:

```yaml
title: Loading and saving
description: Load images from files, streams and memory, identify them, save them, and protect your application.
```

Quote a value that contains `: ` (`description: "Read Outlook data files: folders, emails and contacts."`). Otherwise the
file is not valid YAML: the site ignores all of it, and uses the folder name for the display name and the URL.

The `images` folders have none: they are not shown.

`packageIds` lists the NuGet packages the folder documents, as a block list sorted ordinally, after `description`:

```yaml
title: DNS
description: Query DNS servers over UDP, TCP, TLS, HTTPS and QUIC, serve your own records, filter domains with block lists, and run a filtering DNS proxy.
packageIds:
- Meziantou.DnsProxy
- Meziantou.Framework.DnsClient
- Meziantou.Framework.DnsFilter
- Meziantou.Framework.DnsServer
```

- A section requires it. Every package of `src/` (the projects that are not `IsPackable=false`; the id is the project
  file name) is listed by exactly one section, so a new package is added to the list of its section. The generated
  projects whose file sets `IncludeInRepositoryReadme=false`, the map packages of `src/Meziantou.Framework.Geo.Maps.Data`,
  are not listed: `GeoMaps` documents them as a family.
- A group may have it when its pages are about some of the packages of its section, for instance
  `Dns/03-DnsClient/` lists `Meziantou.Framework.DnsClient`. It can only list packages of its parent. Without it,
  the group covers the packages of its parent.
- Third-party packages the pages install (`Npgsql`) are not listed.
- `dotnet run ./eng/update-all.cs` (or `-- --step docs`) checks the lists and writes `eng/PackageProjectUrls.props`:
  the project URL of a package, shown on nuget.org, is the URL of the deepest folder that lists it, such as
  `https://framework.meziantou.net/http/hsts/` (the site redirects a folder URL to its first page). The
  map packages use the URL of `GeoMaps`. The package table of the root `README.md` links to the same URL. Renaming the `title` or `slug` of a listed folder changes the URL, and the
  published packages keep the old one: avoid it.

## Front matter

Every page starts with a YAML front matter. `title` is required, `description` (one sentence, shown in lists and search
results) is recommended. Quote a value that contains `: `, as in `_folder.yml`: the build of the site fails on a front
matter or a `_folder.yml` file that is not valid YAML:

```yaml
---
title: Resizing images
description: Resize an image or an animation, keep the aspect ratio, letterbox or crop to fill.
---
```

The page body does not repeat the title as a `#` heading: the site shows the `title`. Sections of a page start at `##`.

## Writing

- Task first: start with what the reader wants to do and the code that does it, then the options, then the details
  and pitfalls. One topic per page; split a page that covers two.
- Do not wrap the text of a page: write each paragraph, list item and blockquote on a single line, however long, and
  start a new line only where Markdown needs one (a new paragraph, list item, heading, table row or code block).
  Soft line breaks make diffs noisy when a sentence changes.
- Facts must match the library. The library's `readme.md` (for Imaging, `src/Meziantou.Framework.Imaging/readme.md`)
  and its XML documentation are the reference: check every statement against them, and never promise more than they
  do. When the behavior of a library changes, its pages change in the same change.
- Link to other pages with relative paths, including the number prefixes:
  `[resource limits](../05-LoadingAndSaving/07-ResourceLimits.md)`. Do not link to the library readme for things a page
  covers.
- Link a namespace, a type or a member of the libraries with a cref link, not inline code. The link text is what the
  sentence would show as code, without backticks; the target is the full name of the symbol:
  - namespace: `[Meziantou.Framework.Csv](cref:Meziantou.Framework.Csv)`
  - type: `[CsvReader](cref:Meziantou.Framework.Csv.CsvReader)`; a nested type is `Namespace.Outer.Inner`; a generic type
    has its declared type parameters in braces: `[SortedList\<T\>](cref:Meziantou.Framework.Collections.SortedList{T})`
  - member (method, property, field, event, enum value, extension method) on the type that declares it, without
    parameters, for all its overloads: `[ReadRowAsync](cref:Meziantou.Framework.Csv.CsvReader.ReadRowAsync)`,
    `[MetadataHandling.Strip](cref:Meziantou.Framework.Imaging.Formats.MetadataHandling.Strip)`
  - a namespace, a type or a member that several packages define: qualify it with the package the page is about and
    the kind of the symbol (`N:`, `T:`, `M:`, `P:`, `F:`, `E:`), like
    `cref:Meziantou.Framework.TypeConverter!T:Meziantou.Framework.DictionaryExtensions`. The documentation generator
    reports the unqualified target as ambiguous.

  Escape `<`, `>`, `[`, `]`, `*` and `_` in the link text with a backslash, and `|` in a table. The target must be part
  of the public API (the `ref/` files); build the site to check that the generator resolves it. The generator reads
  the packages from `artifacts/package/release`, so pack them first: `dotnet pack eng/packages.proj --configuration
  Release`, then `dotnet Meziantou.DocumentationGenerator build`. The members of a C# 14 extension block (extension properties) cannot be linked: they
  stay inline code. A package
  name stays inline code (`` `Meziantou.Framework.Csv` ``), even when a namespace or a type has the same name. So do the
  symbols that are not part of a public API (.NET symbols such as `System.Text.Json` or `HttpClient`, source-only
  packages, code generated by a source generator), expressions (`new CsvReader(reader)`, `options.Quote = null`), and
  names that only look like a symbol: command-line options and values, keys of a file format, HTML, CSS and JavaScript
  names, terms of a specification.
- No benchmark numbers or comparisons with other libraries: they go stale. Give guidance instead.

## Code examples

C# code is never written by hand. As in the readme files of `src/`, every example is copied from code that compiles by
[Meziantou.FileReferencer](/src/Meziantou.FileReferencer). Write
`<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Letterbox;format=md-fenced-code-block;dedent=true -->`
and `<!-- endref -->` on two lines, each alone on its line, with nothing between them; the path is relative to the page.
(They are inline code here so that the tool does not process this file.)

- Imaging examples are `#region Imaging_<Scenario>` blocks of `samples/Meziantou.Framework.Imaging.Samples/*.cs`.
  Reuse the regions of the readme; add a new region to the `<Area>Examples.cs` file of the group (for instance
  `DrawingExamples.cs`). These files are linked into `tests/Meziantou.Framework.Imaging.Tests`, where
  `Documentation/DocumentationExampleTests.cs` runs every example and checks what the page says about it.
- A region is self-contained: it is read as a standalone snippet.
- `Documentation/DocumentationSnippetTests.cs` fails on a C# block that is not generated from a region, on a page
  without a `title`, with a broken relative link or with a missing image, on a name without a two-digit prefix, and on
  a folder without a `_folder.yml` that has a `title`.
- Shell commands (`dotnet add package …`) are the only code written inline.
- Run `git add -N docs samples` (the tool only sees files Git tracks) then `dotnet run ./eng/update-all.cs` (or
  `-- --step snippets`) to fill the blocks. Never edit the generated content.

## Images

A drawing or text example is followed by the image it produces, so the reader sees what the code does:

```markdown
![A sky gradient, a sun and an outlined hill in a frame](images/DrawLandscape.png)
```

- Images are generated by `tests/Meziantou.Framework.Imaging.Tests/Documentation/DocumentationImageTests.cs`, which
  runs the example and compares its pixels with the committed PNG. Never edit an image by hand.
- To add an image, add a test to that class, then run it with `MEZIANTOU_IMAGING_UPDATE_DOCS_IMAGES=1` to write the PNG
  (the same command refreshes the images after a change of the rendering), and run it again without the variable:

  ```bash
  MEZIANTOU_IMAGING_UPDATE_DOCS_IMAGES=1 dotnet test --project tests/Meziantou.Framework.Imaging.Tests -- --filter-class "*DocumentationImageTests"
  ```

- Look at every new or changed image: it must show what the page says.
- The alt text describes what the image shows, not the code.
- Keep images small (a few hundred pixels wide). Examples that depend on the machine (installed fonts) get no image.
