using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>Generates documents that look like the ones people write: indented, commented, and mostly valid.</summary>
/// <remarks>The default counts give documents of about 100 KB; the size grows linearly with the count.</remarks>
internal static class BenchmarkCorpus
{
    public static string CreateJson(int count = 400)
    {
        var builder = new StringBuilder();
        builder.Append("""
            {
              "name": "benchmark",
              "version": "1.0.0",
              "description": "A document with \"escaped\" quotes, a tab\tand a unicode escape \u00e9",
              "items": [

            """);
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                builder.Append(",\n");
            }

            builder.Append(CultureInfo.InvariantCulture, $$"""
                    {
                      "id": {{i}},
                      "name": "item-{{i}}",
                      "enabled": {{(i % 2 == 0 ? "true" : "false")}},
                      "price": {{i}}.{{i % 100:D2}},
                      "ratio": -1.5e-{{i % 10}},
                      "tags": ["alpha", "beta", "gamma"],
                      "owner": null,
                      "address": {
                        "street": "{{i}} Main Street",
                        "city": "Springfield",
                        "zip": "0{{i % 10}}123"
                      }
                    }
                """);
        }

        builder.Append("\n  ]\n}\n");
        return builder.ToString();
    }

    public static string CreateCss(int count = 400)
    {
        var builder = new StringBuilder();
        builder.Append("""
            @charset "utf-8";
            @import url("theme.css");

            :root {
              --primary-color: #3366ff;
              --spacing: 8px;
            }

            """);
        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $$"""
                /* Component {{i}} */
                .component-{{i}} > .header, .component-{{i}}:hover a[href^="https"] {
                  display: flex;
                  margin: 0 auto;
                  padding: calc(var(--spacing) * 2) 4px;
                  color: rgba({{i % 256}}, 128, 64, 0.5);
                  font-family: "Segoe UI", sans-serif;
                  background: url(images/background-{{i}}.png) no-repeat;
                }

                @media (max-width: {{600 + i}}px) {
                  #item-{{i}} { width: 100%; }
                }


                """);
        }

        return builder.ToString();
    }

    public static string CreateIni(int count = 600)
    {
        var builder = new StringBuilder();
        builder.Append("""
            ; Configuration file
            [general]
            name = benchmark
            version = 1.0.0


            """);
        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $$"""
                # Section {{i}}
                [section-{{i}}]
                key = value-{{i}}
                path = C:\Program Files\Application {{i}}\bin
                enabled = {{(i % 2 == 0 ? "true" : "false")}}
                  timeout = {{i * 10}}
                description = "A quoted value for section {{i}}"


                """);
        }

        return builder.ToString();
    }

    public static string CreateXml(int count = 400)
    {
        var builder = new StringBuilder();
        builder.Append("""
            <?xml version="1.0" encoding="utf-8"?>
            <!-- A catalog of items -->
            <catalog xmlns="urn:example:catalog" version="1.0">

            """);
        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $$"""
                  <item id="{{i}}" enabled="{{(i % 2 == 0 ? "true" : "false")}}">
                    <!-- Item {{i}} -->
                    <name>Item {{i}} &amp; friends</name>
                    <price currency="EUR">{{i}}.{{i % 100:D2}}</price>
                    <tags>
                      <tag>alpha</tag>
                      <tag>beta</tag>
                    </tags>
                    <description><![CDATA[A <b>description</b> for item {{i}}]]></description>
                  </item>

                """);
        }

        builder.Append("</catalog>\n");
        return builder.ToString();
    }

    public static string CreateToml(int count = 300)
    {
        var builder = new StringBuilder();
        builder.Append("""
            # Configuration file
            title = "benchmark"
            version = "1.0.0"


            """);
        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $$"""
                # Server {{i}}
                [servers.server-{{i}}]
                  # The address the server listens on
                  ip = "10.0.{{i % 256}}.{{i % 100}}" # private network
                  port = {{8000 + i}}
                  enabled = {{(i % 2 == 0 ? "true" : "false")}}
                  ratio = 1.5e-{{i % 10}}
                  created = 1979-05-27T07:32:00Z
                  tags = [
                    "alpha", # first
                    "beta",  # second
                  ]
                  owner = { name = "user-{{i}}", id = {{i}} }


                """);
        }

        return builder.ToString();
    }

    /// <summary>Generates a lock file in the style of Cargo.lock, with comments, escapes and multi-line strings.</summary>
    /// <remarks>Half of the packages use CRLF line breaks and the other half LF, as in a file edited on several systems.</remarks>
    public static string CreateTomlLockFile(int count = 170)
    {
        var builder = new StringBuilder();
        builder.Append("""
            # This file is automatically generated.
            # It is not intended for manual editing.
            version = 4

            [metadata]
            generator = "benchmark"
            description = "Packages with \"escaped\" quotes, a tab\tand a unicode escape \u00e9"


            """);
        for (var i = 0; i < count; i++)
        {
            var package = string.Create(CultureInfo.InvariantCulture, $$""""
                # Package {{i}}
                [[package]]
                name = "crate-{{i}}"
                version = "1.{{i % 17}}.{{i % 5}}"
                source = "registry+https://github.com/rust-lang/crates.io-index"
                checksum = "{{i:x8}}a0b1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d7"
                license = 'MIT OR Apache-2.0'
                path = '''C:\src\crates\crate-{{i}}'''
                dependencies = [
                    "serde",
                    "serde_json", # json support
                    "crate-{{i + 1}} 1.{{(i + 1) % 17}}.0",
                ]
                features = { default = ["std"], std = [], alloc = [] }
                readme = """
                Crate {{i}} parses "quoted" text,\tescapes \\ and \u00e9.
                It has a second line, and a line that \
                    continues on the next one."""
                yanked = {{(i % 2 == 0 ? "true" : "false")}}
                downloads = {{i * 1_000}}
                published = 2024-01-{{(i % 28) + 1:D2}}T10:00:00Z


                """");
            builder.Append(i % 2 == 0 ? package : package.ReplaceLineEndings("\r\n"));
        }

        return builder.ToString();
    }
}
