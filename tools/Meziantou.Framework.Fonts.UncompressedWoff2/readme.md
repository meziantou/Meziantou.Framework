# Meziantou.Framework.Fonts.UncompressedWoff2

Rewrites WOFF2 files in place with their Brotli stream stored uncompressed: the same table directory and the same
(transformed) tables, in Brotli meta-blocks that are copies of the data. The files stay standard WOFF2 files that any
WOFF2 decoder reads, and they expand to the same font: the tool checks that the rewritten file expands to the bytes of
the original one.

The libraries use it for the fonts they bundle as embedded resources:

- `src/Meziantou.Framework.Pdf/Rendering/Fonts/Substitution/*.woff2` (also embedded by
  `Meziantou.Framework.Imaging.VectorGraphics`), written by `eng/pdf/update-substitution-fonts.cs`;
- `src/Meziantou.Framework.WebPlatform/Css/Fonts/Bundled/*.woff2`, written by `eng/webplatform/update-fonts.sh`.

Both scripts run the tool after they write the fonts. The browser (WebAssembly) has no Brotli decoder:
`Meziantou.Framework.Fonts` expands a stream of uncompressed meta-blocks without one, so the bundled fonts load on every
platform. The build compresses the resources with Deflate (`Compression="Deflate"`, see
`eng/CompressedEmbeddedResources.targets`), which keeps the WOFF2 transforms of the glyphs: the assemblies grow by about
9% compared with the Brotli-compressed files, against 33% for TrueType or WOFF 1.0 files.

```bash
dotnet run --project tools/Meziantou.Framework.Fonts.UncompressedWoff2 -- <file.woff2 | folder>...
```

The tool rewrites a file that is stored already to the same bytes. It does not support font collections nor files that
have a metadata or a private data block.
