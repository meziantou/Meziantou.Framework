#pragma warning disable MA0243 // Tab characters in raw string literals are part of the test input
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Meziantou.Framework.DependencyScanning.Scanners;
using Meziantou.Framework.Globbing;
using Meziantou.Xunit;

namespace Meziantou.Framework.DependencyScanning.Tests;

public sealed partial class ScannerTests(ITestOutputHelper testOutputHelper) : IDisposable
{
    private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();

    [Fact]
    public async Task PythonProjectDependencies()
    {
        AddFile("pyproject.toml", """
            [project]
            name = "my-app"
            version = "0.1.0"
            dependencies = [
                "requests==2.31.0",
            ]

            [tool.poetry.dependencies]
            python = ">=3.12"
            httpx = "0.27.0"
            """);
        AddFile("poetry.lock", """
            [[package]]
            name = "requests"
            version = "2.31.0"
            """);

        var result = await GetDependencies<PythonProjectDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.PyPi, "requests", "2.31.0", 5, 16),
            (DependencyType.PyPi, "httpx", "0.27.0", 10, 10));
        Assert.HasCount(2, result);
        Assert.DoesNotContain(result, d => d.Name is "name" or "version");

        var lockResult = await GetDependencies<PythonLockFileDependencyScanner>();
        Assert.Single(lockResult, d => d.Name == "requests" && d.VersionLocation is { IsUpdatable: false } location && location.FilePath.EndsWith("poetry.lock", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PythonPipfileDependencies()
    {
        AddFile("Pipfile", """
            [[source]]
            url = "https://pypi.org/simple"
            verify_ssl = true
            name = "pypi"

            [packages]
            requests = "==2.31.0"

            [dev-packages]
            pytest = "8.0.0"

            [requires]
            python_version = "3.11"
            """);
        AddFile("Pipfile.lock", /*lang=json,strict*/ """
            {
              "default": {
                "requests": { "version": "==2.31.0" }
              }
            }
            """);

        var result = await GetDependencies<PythonProjectDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.PyPi, "requests", "2.31.0", 7, 15),
            (DependencyType.PyPi, "pytest", "8.0.0", 10, 11));
        Assert.HasCount(2, result);
        Assert.DoesNotContain(result, d => d.Version is not null && d.Version.StartsWith('=', StringComparison.Ordinal));
        Assert.DoesNotContain(result, d => d.Name is "url" or "verify_ssl" or "name" or "python_version");

        var lockResult = await GetDependencies<PythonLockFileDependencyScanner>();
        var locked = Assert.Single(lockResult);
        Assert.Equal("requests", locked.Name);
        Assert.Equal("2.31.0", locked.Version);
    }

    [Fact]
    public async Task PythonProjectDependencies_ArrayClosedOnLastElementLine()
    {
        const string Original = """
            [project]
            dependencies = [
              "flask==3.0.0"]

            [project.urls]
            Homepage = "https://example.com"
            """;
        const string Expected = """
            [project]
            dependencies = [
              "dummy1==9.9.9"]

            [project.urls]
            Homepage = "https://example.com"
            """;

        AddFile("pyproject.toml", Original);
        var result = await GetDependencies<PythonProjectDependencyScanner>();
        Assert.HasCount(1, result);
        AssertContainDependency(result, (DependencyType.PyPi, "flask", "3.0.0", 3, 11));

        await UpdateDependencies(result, "dummy", "9.9.9");
        AssertFileContentEqual("pyproject.toml", Expected, ignoreNewLines: false);
    }

    [Theory]
    [InlineData("[project]\ndependencies = [\n  \"flask==3.0.0\"\n\n[project.urls]\nHomepage = \"https://example.com\"\n")]
    [InlineData("[project]\ndependencies = [\"flask==3.0.0\n\n[project.urls]\nHomepage = \"https://example.com\"\n")]
    [InlineData("[project\ndependencies = [\"flask==3.0.0\"]\n[project.urls]\nHomepage = \"https://example.com\"\n")]
    [InlineData("[tool.poetry.dependencies]\nflask = \"3.0.0\n[project.urls]\nHomepage = \"https://example.com\"\n")]
    public async Task PythonProjectDependencies_MalformedToml(string content)
    {
        AddFile("pyproject.toml", content);

        var result = await GetDependencies<PythonProjectDependencyScanner>();
        Assert.DoesNotContain(result, d => d.Name is "Homepage");
        Assert.All(result, d => Assert.Equal("flask", d.Name));
    }

    [Fact]
    public async Task PythonProjectDependencies_Requirements()
    {
        const string Original = """"
            [build-system]
            requires = ["setuptools==69.0.0", "wheel"]

            [project]
            name = "my-app"
            dependencies = ["requests[socks]==2.31.0", "flask == 3.0.0",
              "django (==5.0.1)", 'attrs==23.2.0 ; python_version < "3.12"',
              "range>=1.0", "arbitrary===1.0", "multiple==1.0,!=1.1", "url @ https://example.com/url-1.0.tar.gz",
              "escaped\u003D=1.0.0", """multiline==1.0.0""", "prefix==1.2.*", "prefix (==1.*) ; python_version > '3.8'"]

            [project.optional-dependencies]
            dev = ["pytest==8.0.0"]

            [dependency-groups]
            test = [{ include-group = "dev" }, "coverage==7.4.0"]

            [tool.uv]
            dev-dependencies = ["ruff==0.3.0"]
            constraint-dependencies = ["urllib3==2.2.1"]

            [[tool.uv.index]]
            dependencies = ["index==1.0.0"]
            """";
        const string Expected = """"
            [build-system]
            requires = ["dummy1==9.9.9", "wheel"]

            [project]
            name = "my-app"
            dependencies = ["dummy2[socks]==9.9.9", "dummy3 == 9.9.9",
              "dummy4 (==9.9.9)", 'dummy5==9.9.9 ; python_version < "3.12"',
              "range>=1.0", "arbitrary===1.0", "multiple==1.0,!=1.1", "url @ https://example.com/url-1.0.tar.gz",
              "escaped\u003D=1.0.0", """multiline==1.0.0""", "prefix==1.2.*", "prefix (==1.*) ; python_version > '3.8'"]

            [project.optional-dependencies]
            dev = ["dummy6==9.9.9"]

            [dependency-groups]
            test = [{ include-group = "dev" }, "dummy7==9.9.9"]

            [tool.uv]
            dev-dependencies = ["dummy8==9.9.9"]
            constraint-dependencies = ["dummy9==9.9.9"]

            [[tool.uv.index]]
            dependencies = ["index==1.0.0"]
            """";

        AddFile("pyproject.toml", Original);
        var result = await GetDependencies<PythonProjectDependencyScanner>();
        Assert.HasCount(11, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "setuptools", "69.0.0", 2, 26),
            (DependencyType.PyPi, "requests", "2.31.0", 6, 35),
            (DependencyType.PyPi, "flask", "3.0.0", 6, 54),
            (DependencyType.PyPi, "django", "5.0.1", 7, 14),
            (DependencyType.PyPi, "attrs", "23.2.0", 7, 31),
            (DependencyType.PyPi, "pytest", "8.0.0", 12, 17),
            (DependencyType.PyPi, "coverage", "7.4.0", 15, 47),
            (DependencyType.PyPi, "ruff", "0.3.0", 18, 28),
            (DependencyType.PyPi, "urllib3", "2.2.1", 19, 38));

        // The raw text of these strings is not their value, so the value cannot be located
        Assert.Single(result, d => d.Name is "escaped" && d.Version is "1.0.0" && d.NameLocation is { IsUpdatable: false } && d.VersionLocation is { IsUpdatable: false });
        Assert.Single(result, d => d.Name is "multiline" && d.Version is "1.0.0" && d.NameLocation is { IsUpdatable: false } && d.VersionLocation is { IsUpdatable: false });

        await UpdateDependencies(result, "dummy", "9.9.9");
        AssertFileContentEqual("pyproject.toml", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task PythonProjectDependencies_Poetry()
    {
        const string Original = """
            [tool.poetry]
            name = "my-app"

            [tool.poetry.dependencies]
            python = "3.11"
            requests = { version = "2.31.0", extras = ["socks"] }
            flask = "==3.0.0"
            "quoted-name" = "1.0.0"
            range = "^1.0"
            arbitrary = "===1.0"
            multiple = [{ version = "1.0", python = "<3.12" }]
            dotted.version = "2.0.0"

            [tool.poetry.dependencies.table]
            version = "3.0.0"

            [tool.poetry.group.dev.dependencies]
            pytest = "8.0.0"

            [tool.poetry.dev-dependencies]
            black = '24.1.0'
            prefix = "1.2.*"
            pinned-prefix = "==1.2.*"
            any = "*"

            [project.urls]
            Homepage = "https://example.com"
            """;
        const string Expected = """
            [tool.poetry]
            name = "my-app"

            [tool.poetry.dependencies]
            python = "3.11"
            dummy1 = { version = "9.9.9", extras = ["socks"] }
            dummy2 = "==9.9.9"
            "dummy3" = "9.9.9"
            range = "^1.0"
            arbitrary = "===1.0"
            multiple = [{ version = "9.9.9", python = "<3.12" }]
            dummy4.version = "9.9.9"

            [tool.poetry.dependencies.dummy5]
            version = "9.9.9"

            [tool.poetry.group.dev.dependencies]
            dummy6 = "9.9.9"

            [tool.poetry.dev-dependencies]
            dummy7 = '9.9.9'
            prefix = "1.2.*"
            pinned-prefix = "==1.2.*"
            any = "*"

            [project.urls]
            Homepage = "https://example.com"
            """;

        AddFile("pyproject.toml", Original);
        var result = await GetDependencies<PythonProjectDependencyScanner>();
        Assert.HasCount(8, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "requests", "2.31.0", 6, 25),
            (DependencyType.PyPi, "flask", "3.0.0", 7, 12),
            (DependencyType.PyPi, "quoted-name", "1.0.0", 8, 18),
            (DependencyType.PyPi, "multiple", "1.0", 11, 26),
            (DependencyType.PyPi, "dotted", "2.0.0", 12, 19),
            (DependencyType.PyPi, "table", "3.0.0", 15, 12),
            (DependencyType.PyPi, "pytest", "8.0.0", 18, 11),
            (DependencyType.PyPi, "black", "24.1.0", 21, 10));
        Assert.DoesNotContain(result, d => d.Name is "python" or "name" or "Homepage");

        await UpdateDependencies(result, "dummy", "9.9.9");
        AssertFileContentEqual("pyproject.toml", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task PythonProjectDependencies_PoetryMultipleConstraintsAndUvBuildConstraints()
    {
        const string Original = """
            [tool.poetry.dependencies]
            a = "1.0"
            python = [{ version = "3.11" }]
            foo = [
                {version = "1.9", python = ">=3.6,<3.8"},
                {version = "2.0", python = ">=3.8"},
                {version = "^3.0", python = ">=3.12"},
                {git = "https://example.com/foo.git", tag = "4.0"}
            ]
            bar = [{ version = "1.9" }, { version = "2.0" }, "==3.0"]

            [[tool.poetry.group.dev.dependencies.baz]]
            version = "5.1"
            python = "<3.8"

            [[tool.poetry.group.dev.dependencies.baz]]
            version = "5.2"
            python = ">=3.8"

            [[tool.poetry.source]]
            name = "private"

            [tool.uv]
            build-constraint-dependencies = ["setuptools==60.0.0"]
            constraint-dependencies = ["grpcio==1.65"]

            [[tool.uv.index]]
            name = "1.0"
            """;

        AddFile("pyproject.toml", Original);
        var result = await GetDependencies<PythonProjectDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.PyPi, "a", "1.0", 2, 6),
            (DependencyType.PyPi, "foo", "1.9", 5, 17),
            (DependencyType.PyPi, "foo", "2.0", 6, 17),
            (DependencyType.PyPi, "bar", "1.9", 10, 21),
            (DependencyType.PyPi, "bar", "2.0", 10, 42),
            (DependencyType.PyPi, "bar", "3.0", 10, 53),
            (DependencyType.PyPi, "baz", "5.1", 13, 12),
            (DependencyType.PyPi, "baz", "5.2", 17, 12),
            (DependencyType.PyPi, "setuptools", "60.0.0", 24, 47),
            (DependencyType.PyPi, "grpcio", "1.65", 25, 37));
        Assert.HasCount(10, result);

        // The constraints of an array share the name of the package
        Assert.All(result.Where(d => d.Name is "foo" or "bar"), d => Assert.False(d.NameLocation!.IsUpdatable));

        await Assert.Single(result, d => d.Name == "foo" && d.Version == "1.9").UpdateVersionAsync("1.10.1");
        await Assert.Single(result, d => d.Name == "bar" && d.Version == "1.9").UpdateVersionAsync("1.10.1");
        await Assert.Single(result, d => d.Name == "bar" && d.Version == "3.0").UpdateVersionAsync("3.1");
        await Assert.Single(result, d => d.Name == "baz" && d.Version == "5.2").UpdateVersionAsync("5.3");
        await Assert.Single(result, d => d.Name == "setuptools").UpdateVersionAsync("61.0.0");
        AssertFileContentEqual("pyproject.toml", Original
            .Replace("\"1.9\"", "\"1.10.1\"", StringComparison.Ordinal)
            .Replace("==3.0", "==3.1", StringComparison.Ordinal)
            .Replace("5.2", "5.3", StringComparison.Ordinal)
            .Replace("60.0.0", "61.0.0", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Fact]
    public async Task PythonPipfileDependencies_InlineTables()
    {
        const string Original = """
            [packages]
            requests = { version = "==2.31.0", extras = ["socks"] }
            flask = "*"
            django = { git = "https://github.com/django/django.git", ref = "main" }
            attrs = "===23.2.0"

            [dev-packages]
            pytest = "==8.0.0"
            prefix = "==8.*"
            bare-prefix = { version = "1.2.*" }
            """;
        const string Expected = """
            [packages]
            dummy1 = { version = "==9.9.9", extras = ["socks"] }
            flask = "*"
            django = { git = "https://github.com/django/django.git", ref = "main" }
            attrs = "===23.2.0"

            [dev-packages]
            dummy2 = "==9.9.9"
            prefix = "==8.*"
            bare-prefix = { version = "1.2.*" }
            """;

        AddFile("Pipfile", Original);
        var result = await GetDependencies<PythonProjectDependencyScanner>();
        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "requests", "2.31.0", 2, 27),
            (DependencyType.PyPi, "pytest", "8.0.0", 8, 13));

        await UpdateDependencies(result, "dummy", "9.9.9");
        AssertFileContentEqual("Pipfile", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task PythonPipfileLock_InvalidVersionsAreIgnored()
    {
        AddFile("Pipfile.lock", /*lang=json,strict*/ """
            {
              "default": {
                "number": { "version": 2 },
                "arbitrary": { "version": "===1.0" },
                "requests": { "version": "==2.31.0" }
              }
            }
            """);

        var result = await GetDependencies<PythonLockFileDependencyScanner>();
        Assert.HasCount(1, result);
        AssertContainDependency(result, (DependencyType.PyPi, "requests", "2.31.0", 0, 0));
    }

    [Theory]
    [InlineData("""{ "default": { "requests": { "version": "==2.31.0" }, "requests": { "version": "==2.31.0" } } }""")]
    [InlineData("""{ "default": { "requests": { "version": "==2.31.0\uD800" } } }""")]
    public async Task PythonPipfileLock_Malformed(string content)
    {
        AddFile("Pipfile.lock", content);

        var result = await GetDependencies<PythonLockFileDependencyScanner>();
        Assert.Empty(result);
    }

    [Fact]
    public async Task PythonUvLockDependencies()
    {
        AddFile("uv.lock", """
            version = 1
            requires-python = ">=3.12"

            [[package]]
            name = "my-app"
            version = "0.1.0"
            source = { editable = "." }
            dependencies = [
                { name = "requests" },
            ]

            [[package]]
            name = "requests"
            version = "2.31.0"
            source = { registry = "https://pypi.org/simple" }
            sdist = { url = "https://files.pythonhosted.org/requests-2.31.0.tar.gz", hash = "sha256:abc", size = 1 }

            [package.optional-dependencies]
            socks = [
                { name = "pysocks" },
            ]

            [[package]]
            name = "pysocks"
            version = "1.7.1"
            source = { registry = "https://pypi.org/simple" }
            """);

        var result = await GetDependencies<PythonLockFileDependencyScanner>();
        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "requests", "2.31.0", 0, 0),
            (DependencyType.PyPi, "pysocks", "1.7.1", 0, 0));
        Assert.All(result, d => Assert.False(d.VersionLocation!.IsUpdatable));
        Assert.Single(result, d => d.Name is "requests" && d.NameLocation is ILocationLineInfo { LineNumber: 13, LinePosition: 9 });
    }

    [Fact]
    public async Task PythonPoetryLockDependencies_LocalPackagesAreIgnored()
    {
        AddFile("poetry.lock", """
            [[package]]
            name = "my-lib"
            version = "0.1.0"
            files = []
            develop = true

            [package.dependencies]
            requests = "^2.31"

            [package.source]
            type = "directory"
            url = "../my-lib"

            [[package]]
            name = "wheel-file"
            version = "1.0.0"
            files = []

            [package.source]
            type = "file"
            url = "dist/wheel_file-1.0.0-py3-none-any.whl"

            [[package]]
            name = "requests"
            version = "2.31.0"
            files = [
                {file = "requests-2.31.0.tar.gz", hash = "sha256:abc"},
            ]

            [package.extras]
            socks = ["PySocks (>=1.5.6,!=1.5.7)"]

            [[package]]
            name = "forked"
            version = "1.2.0"
            files = []

            [package.source]
            type = "git"
            url = "https://github.com/acme/forked.git"
            reference = "main"

            [metadata]
            lock-version = "2.0"
            content-hash = "abc"
            """);

        var result = await GetDependencies<PythonLockFileDependencyScanner>();
        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "requests", "2.31.0", 0, 0),
            (DependencyType.PyPi, "forked", "1.2.0", 0, 0));
        Assert.All(result, d => Assert.False(d.VersionLocation!.IsUpdatable));
        Assert.Single(result, d => d.Name is "forked" && d.NameLocation is ILocationLineInfo { LineNumber: 34, LinePosition: 9 });
    }

    [Theory]
    [InlineData("poetry.lock")]
    [InlineData("uv.lock")]
    public async Task PythonTomlLockDependencies_SubTablesDoNotChangeThePackage(string path)
    {
        AddFile(path, """
            [[package]]
            name = "alpha"
            version = "1.0.0"

            [package.dependencies]
            version = ">=0.1"
            name = "*"
            source = { path = "../source" }

            [[package]]
            name = "beta"
            version = "2.0.0"

            [package.extras]
            version = ["x"]

            [[package]]
            name = "local"
            version = "3.0.0"

            [package.dependencies]
            name = "*"

            [package.source]
            type = "directory"
            url = "../local"
            """);

        var result = await GetDependencies<PythonLockFileDependencyScanner>();
        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "alpha", "1.0.0", 0, 0),
            (DependencyType.PyPi, "beta", "2.0.0", 0, 0));
        Assert.Single(result, d => d.Name is "alpha" && d.NameLocation is ILocationLineInfo { LineNumber: 2, LinePosition: 9 });
        Assert.Single(result, d => d.Name is "beta" && d.NameLocation is ILocationLineInfo { LineNumber: 11, LinePosition: 9 });
    }

    [Fact]
    public async Task ComposerDependencies()
    {
        AddFile("composer.json", """
            {
              "require": {
                "php": ">=8.1",
                "ext-json": "*",
                "monolog/monolog": "^3.0"
              },
              "require-dev": {
                "phpunit/phpunit": "^11.0"
              }
            }
            """);
        AddFile("composer.lock", """
            {
              "packages": [
                { "name": "monolog/monolog", "version": "3.0.0" }
              ],
              "packages-dev": [
                { "name": "phpunit/phpunit", "version": "11.0.0" }
              ]
            }
            """);

        var result = await GetDependencies<ComposerDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.PhpPackage, "monolog/monolog", "^3.0", 0, 0),
            (DependencyType.PhpPackage, "phpunit/phpunit", "^11.0", 0, 0));
        Assert.HasCount(2, result);
        Assert.DoesNotContain(result, d => d.Name is "php" or "ext-json");

        var lockResult = await GetDependencies<ComposerLockFileDependencyScanner>();
        AssertContainDependency(lockResult,
            (DependencyType.PhpPackage, "monolog/monolog", "3.0.0", 0, 0),
            (DependencyType.PhpPackage, "phpunit/phpunit", "11.0.0", 0, 0));
        Assert.HasCount(2, lockResult);
        Assert.DoesNotContain(lockResult, d => d.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task ComposerDependencies_MalformedLockFileEntries_AreSkipped()
    {
        AddFile("composer.lock", """
            {
              "packages": [
                { "name": 1, "version": "1.0.0" },
                { "name": "a/b", "version": ["1.0.0"] },
                { "name": "c/d", "version": null },
                "e/f",
                { "name": "monolog/monolog", "version": "3.0.0" }
              ],
              "packages-dev": { "name": "g/h", "version": "1.0.0" }
            }
            """);

        var result = await GetDependencies<ComposerLockFileDependencyScanner>();

        var dependency = Assert.Single(result);
        Assert.Equal("monolog/monolog", dependency.Name);
        Assert.Equal("3.0.0", dependency.Version);
    }

    [Fact]
    public async Task JavaDependencies()
    {
        AddFile("pom.xml", """
            <project>
              <groupId>com.acme</groupId>
              <artifactId>app</artifactId>
              <version>1.0-SNAPSHOT</version>
              <parent>
                <groupId>org.example</groupId>
                <artifactId>example-parent</artifactId>
                <version>2.0.0</version>
              </parent>
              <dependencies>
                <dependency>
                  <groupId>org.example</groupId>
                  <artifactId>example-bom-managed</artifactId>
                </dependency>
                <dependency>
                  <groupId>org.example</groupId>
                  <artifactId>example-core</artifactId>
                  <version>1.2.3</version>
                  <exclusions>
                    <exclusion>
                      <groupId>org.excluded</groupId>
                      <artifactId>excluded</artifactId>
                    </exclusion>
                  </exclusions>
                </dependency>
                <dependency>
                  <groupId>org.example</groupId>
                  <artifactId>example-property</artifactId>
                  <version>${example.version}</version>
                </dependency>
              </dependencies>
              <build>
                <plugins>
                  <plugin>
                    <artifactId>maven-compiler-plugin</artifactId>
                    <version>3.11.0</version>
                  </plugin>
                </plugins>
              </build>
            </project>
            """);
        AddFile("build.gradle", """
            dependencies {
                implementation "org.example:example-core:1.2.3"
                implementation 'org.example:example-aar:1.0.0@aar'
                implementation "org.example:example-interpolated:$exampleVersion"
            }
            """);

        var result = await GetDependencies<JavaDependencyScanner>();

        // A pom.xml location is an XML location, whose position is the one of the element, as for the MSBuild scanner
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "org.example:example-parent", "2.0.0", 8, 6),
            (DependencyType.JavaPackage, "org.example:example-bom-managed", null, 0, 0),
            (DependencyType.JavaPackage, "org.example:example-core", "1.2.3", 18, 8),
            (DependencyType.JavaPackage, "org.example:example-property", "${example.version}", 0, 0),
            (DependencyType.JavaPackage, "org.apache.maven.plugins:maven-compiler-plugin", "3.11.0", 36, 10),
            (DependencyType.JavaPackage, "org.example:example-core", "1.2.3", 2, 46),
            (DependencyType.JavaPackage, "org.example:example-aar", "1.0.0", 3, 45));
        Assert.Null(Assert.Single(result, d => d.Name == "org.example:example-bom-managed").VersionLocation);
        Assert.DoesNotContain(result, d => d.Name is "com.acme:app" or "org.excluded:excluded" or "org.example:maven-compiler-plugin");

        // A property or a variable that is not defined in the file is reported as written, and is not resolved
        foreach (var (name, rawVersion) in new[] { ("org.example:example-property", "${example.version}"), ("org.example:example-interpolated", "$exampleVersion") })
        {
            var dependency = Assert.Single(result, d => d.Name == name);
            Assert.Equal(rawVersion, dependency.Version);
            Assert.Equal(rawVersion, dependency.RawVersion);
            Assert.Null(dependency.ResolvedVersion);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        }
    }

    [Fact]
    public async Task JavaMavenDependencies_AnyLayout()
    {
        const string Original = """
            <?xml version="1.0" encoding="UTF-8"?>
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <parent><artifactId>parent</artifactId><version>1.0.0</version><groupId>org.parent</groupId></parent>
              <properties>
                <single.version>2.0.0</single.version>
                <shared.version> 3.0.0 </shared.version>
                <profile.version>4.0.0</profile.version>
              </properties>
              <dependencyManagement>
                <dependencies>
                  <dependency>
                    <version>5.0.0</version>
                    <groupId>org.bom</groupId>
                    <artifactId>bom</artifactId>
                    <type>pom</type>
                    <scope>import</scope>
                  </dependency>
                </dependencies>
              </dependencyManagement>
              <dependencies>
                <dependency><groupId>org.single</groupId><artifactId>single</artifactId><version>${single.version}</version></dependency>
                <dependency><groupId>org.shared</groupId><artifactId>a</artifactId><version>${shared.version}</version></dependency>
                <dependency><groupId>org.shared</groupId><artifactId>b</artifactId><version>${shared.version}</version></dependency>
                <dependency><groupId>org.profile</groupId><artifactId>profile</artifactId><version>${profile.version}</version></dependency>
                <dependency><groupId>org.managed</groupId><artifactId>managed</artifactId></dependency>
                <!--
                <dependency>
                  <groupId>org.commented</groupId>
                  <artifactId>commented</artifactId>
                  <version>1.0.0</version>
                </dependency>
                -->
              </dependencies>
              <build>
                <pluginManagement>
                  <plugins>
                    <plugin>
                      <groupId>org.plugins</groupId>
                      <artifactId>managed-plugin</artifactId>
                      <version>6.0.0</version>
                      <dependencies>
                        <dependency>
                          <groupId>org.plugin-dependency</groupId>
                          <artifactId>plugin-dependency</artifactId>
                          <version> 7.0.0 </version>
                        </dependency>
                      </dependencies>
                      <configuration>
                        <artifactItems>
                          <artifactItem>
                            <groupId>org.configuration</groupId>
                            <artifactId>configuration</artifactId>
                            <version>1.0.0</version>
                          </artifactItem>
                        </artifactItems>
                        <dependencies>
                          <dependency>
                            <groupId>org.configuration</groupId>
                            <artifactId>configuration-dependency</artifactId>
                            <version>1.0.0</version>
                          </dependency>
                        </dependencies>
                      </configuration>
                    </plugin>
                  </plugins>
                </pluginManagement>
                <extensions>
                  <extension>
                    <groupId>org.extension</groupId>
                    <artifactId>extension</artifactId>
                    <version>8.0.0</version>
                  </extension>
                </extensions>
              </build>
              <profiles>
                <profile>
                  <properties>
                    <profile.version>4.1.0</profile.version>
                  </properties>
                  <dependencies>
                    <dependency>
                      <groupId>org.in-profile</groupId>
                      <artifactId>in-profile</artifactId>
                      <version>9.0.0</version>
                    </dependency>
                  </dependencies>
                </profile>
              </profiles>
            </project>
            """;

        AddFile("pom.xml", Original);
        var result = await GetDependencies<JavaDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "org.parent:parent", "1.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.bom:bom", "5.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.single:single", "2.0.0", 5, 6),
            (DependencyType.JavaPackage, "org.shared:a", "3.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.shared:b", "3.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.profile:profile", "${profile.version}", 0, 0),
            (DependencyType.JavaPackage, "org.managed:managed", null, 0, 0),
            (DependencyType.JavaPackage, "org.plugins:managed-plugin", "6.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.plugin-dependency:plugin-dependency", "7.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.extension:extension", "8.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.in-profile:in-profile", "9.0.0", 0, 0));
        Assert.HasCount(11, result);
        Assert.Equal("single.version", Assert.Single(result, d => d.Name == "org.single:single").Metadata["property"]);
        Assert.Equal("${single.version}", Assert.Single(result, d => d.Name == "org.single:single").RawVersion);
        Assert.False(Assert.Single(result, d => d.Name == "org.profile:profile").VersionLocation!.IsUpdatable);

        // The dependencies that share a property share the location of its definition, so one update changes all of them
        var sharedA = Assert.Single(result, d => d.Name == "org.shared:a");
        var sharedB = Assert.Single(result, d => d.Name == "org.shared:b");
        Assert.True(sharedA.VersionLocation!.IsUpdatable);
        Assert.Same(sharedA.VersionLocation, sharedB.VersionLocation);

        foreach (var dependency in result.Where(d => d.VersionLocation is { IsUpdatable: true }))
        {
            await dependency.UpdateVersionAsync("10.0.0");
        }

        AssertFileContentEqual("pom.xml", Original
            .Replace("<version>1.0.0</version><groupId>org.parent</groupId>", "<version>10.0.0</version><groupId>org.parent</groupId>", StringComparison.Ordinal)
            .Replace("<single.version>2.0.0</single.version>", "<single.version>10.0.0</single.version>", StringComparison.Ordinal)
            .Replace("<shared.version> 3.0.0 </shared.version>", "<shared.version> 10.0.0 </shared.version>", StringComparison.Ordinal)
            .Replace("<version>5.0.0</version>", "<version>10.0.0</version>", StringComparison.Ordinal)
            .Replace("<version>6.0.0</version>", "<version>10.0.0</version>", StringComparison.Ordinal)
            .Replace("<version> 7.0.0 </version>", "<version> 10.0.0 </version>", StringComparison.Ordinal)
            .Replace("<version>8.0.0</version>", "<version>10.0.0</version>", StringComparison.Ordinal)
            .Replace("<version>9.0.0</version>", "<version>10.0.0</version>", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Fact]
    public async Task JavaMavenDependencies_PropertiesInNames()
    {
        const string Original = """
            <?xml version="1.0" encoding="UTF-8"?>
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <groupId>org.project</groupId>
              <properties>
                <jackson.group> com.fasterxml.jackson.core </jackson.group>
                <jackson.artifact>jackson-databind</jackson.artifact>
                <jackson.version>2.17.0</jackson.version>
                <jackson.module>annotations</jackson.module>
                <scala.version>2.13</scala.version>
                <profile.group>org.profile</profile.group>
              </properties>
              <dependencies>
                <dependency><groupId>${jackson.group}</groupId><artifactId>jackson-core</artifactId></dependency>
                <dependency><groupId>org.literal</groupId><artifactId>${jackson.artifact}</artifactId><version>1.0.0</version></dependency>
                <dependency><groupId>${jackson.group}</groupId><artifactId>${jackson.artifact}</artifactId><version>${jackson.version}</version></dependency>
                <dependency><groupId>${jackson.group}</groupId><artifactId>jackson-${jackson.module}</artifactId><version>${unknown.version}</version></dependency>
                <dependency><groupId>${unknown.group}</groupId><artifactId>${jackson.artifact}</artifactId><version>3.0.0</version></dependency>
                <dependency><groupId>org.partial</groupId><artifactId>${jackson.module}-${unknown.artifact}</artifactId><version>4.0.0</version></dependency>
                <dependency><groupId>${profile.group}</groupId><artifactId>profile</artifactId><version>5.0.0</version></dependency>
                <dependency><groupId>${project.groupId}</groupId><artifactId>module</artifactId><version>6.0.0</version></dependency>
                <dependency><groupId>org.scala</groupId><artifactId>library_${scala.version}</artifactId><version>${scala.version}</version></dependency>
              </dependencies>
              <build>
                <plugins>
                  <plugin><artifactId>${jackson.artifact}</artifactId><version>7.0.0</version></plugin>
                </plugins>
              </build>
              <profiles>
                <profile>
                  <properties>
                    <profile.group>org.other</profile.group>
                  </properties>
                </profile>
              </profiles>
            </project>
            """;

        AddFile("pom.xml", Original);
        var result = await GetDependencies<JavaDependencyScanner>();

        Assert.HasCount(10, result);
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "com.fasterxml.jackson.core:jackson-core", null, 0, 0),
            (DependencyType.JavaPackage, "org.literal:jackson-databind", "1.0.0", 0, 0),
            (DependencyType.JavaPackage, "com.fasterxml.jackson.core:jackson-databind", "2.17.0", 7, 6),
            (DependencyType.JavaPackage, "com.fasterxml.jackson.core:jackson-annotations", "${unknown.version}", 0, 0),
            (DependencyType.JavaPackage, "${unknown.group}:jackson-databind", "3.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.partial:${jackson.module}-${unknown.artifact}", "4.0.0", 0, 0),
            (DependencyType.JavaPackage, "${profile.group}:profile", "5.0.0", 0, 0),
            (DependencyType.JavaPackage, "${project.groupId}:module", "6.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.scala:library_2.13", "2.13", 9, 6),
            (DependencyType.JavaPackage, "org.apache.maven.plugins:jackson-databind", "7.0.0", 0, 0));
        Assert.All(result, d => Assert.False(d.NameLocation!.IsUpdatable));

        // The metadata is the property of the version, not the ones of the name
        Assert.Equal(
            ["jackson.version", "scala.version", "unknown.version"],
            result.Where(d => d.Metadata.ContainsKey("property")).Select(d => (string)d.Metadata["property"]!).Order(StringComparer.Ordinal).ToArray());

        await Assert.Single(result, d => d.Name == "org.scala:library_2.13").UpdateVersionAsync("3.10", XunitCancellationToken);
        AssertFileContentEqual("pom.xml", Original.Replace("<scala.version>2.13<", "<scala.version>3.10<", StringComparison.Ordinal), ignoreNewLines: false);
        AssertContainDependency(await GetDependencies<JavaDependencyScanner>(), (DependencyType.JavaPackage, "org.scala:library_3.10", "3.10", 9, 6));
    }

    [Fact]
    public async Task JavaGradleDependencies_CommentsMapNotationAndPlugins()
    {
        const string Original = """
            plugins {
                id 'org.springframework.boot' version '3.2.0'
                id("com.diffplug.spotless") version "6.25.0" apply false
                id 'java'
                // id 'org.commented' version '1.0.0'
            }

            dependencies {
                implementation "org.a:a:1.0.0", 'org.b:b:2.0.0'
                // implementation "org.commented:line:1.0.0"
                /* implementation "org.commented:block:1.0.0"
                   implementation "org.commented:block2:1.0.0" */
                implementation "org.c:c:3.0.0" // "org.commented:trailing:1.0.0"
                implementation "https://example.com/not-a-comment" + "org.d:d:4.0.0"
                implementation group: 'org.e', name: 'e', version: '5.0.0'
                runtimeOnly(group: 'org.f', name: 'f', version: '6.0.0', classifier: 'jdk')
                implementation group: 'org.g', name: 'g', version: gVersion
                testImplementation "org.h:h:$hVersion"
            }
            """;

        AddFile("build.gradle", Original);
        AddFile("build.gradle.kts", """
            plugins {
                id("org.jetbrains.dokka") version "1.9.20"
                kotlin("jvm") version "1.9.22"
                /* /* nested */ id("org.commented") version "1.0.0" */
            }

            group = "com.acme"
            version = "1.0.0"

            dependencies {
                implementation(group = "org.i", name = "i", version = "7.0.0")
                implementation("org.j:j:8.0.0"); implementation("org.k:k:9.0.0")
                implementation("org.l:l:${lVersion}")
            }
            """);

        var result = await GetDependencies<JavaDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "org.springframework.boot:org.springframework.boot.gradle.plugin", "3.2.0", 2, 44),
            (DependencyType.JavaPackage, "com.diffplug.spotless:com.diffplug.spotless.gradle.plugin", "6.25.0", 3, 42),
            (DependencyType.JavaPackage, "org.a:a", "1.0.0", 9, 29),
            (DependencyType.JavaPackage, "org.b:b", "2.0.0", 9, 46),
            (DependencyType.JavaPackage, "org.c:c", "3.0.0", 13, 29),
            (DependencyType.JavaPackage, "org.d:d", "4.0.0", 14, 67),
            (DependencyType.JavaPackage, "org.e:e", "5.0.0", 15, 57),
            (DependencyType.JavaPackage, "org.f:f", "6.0.0", 16, 54),
            (DependencyType.JavaPackage, "org.jetbrains.dokka:org.jetbrains.dokka.gradle.plugin", "1.9.20", 2, 40),
            (DependencyType.JavaPackage, "org.jetbrains.kotlin.jvm:org.jetbrains.kotlin.jvm.gradle.plugin", "1.9.22", 3, 28),
            (DependencyType.JavaPackage, "org.i:i", "7.0.0", 11, 60),
            (DependencyType.JavaPackage, "org.j:j", "8.0.0", 12, 29),
            (DependencyType.JavaPackage, "org.k:k", "9.0.0", 12, 62),
            (DependencyType.JavaPackage, "org.g:g", "gVersion", 0, 0),
            (DependencyType.JavaPackage, "org.h:h", "$hVersion", 0, 0),
            (DependencyType.JavaPackage, "org.l:l", "${lVersion}", 0, 0));
        Assert.HasCount(16, result);

        // The variables are not defined in the files
        Assert.All(result.Where(d => d.Name is "org.g:g" or "org.h:h" or "org.l:l"), d => Assert.True(d.ResolvedVersion is null && !d.VersionLocation!.IsUpdatable));
        Assert.Equal("org.jetbrains.kotlin.jvm", Assert.Single(result, d => d.Name == "org.jetbrains.kotlin.jvm:org.jetbrains.kotlin.jvm.gradle.plugin").Metadata["pluginId"]);

        foreach (var dependency in result.Where(d => d.VersionLocation is { IsUpdatable: true } && d.VersionLocation.FilePath.EndsWith("build.gradle", StringComparison.Ordinal)).OrderByDescending(d => ((ILocationLineInfo)d.VersionLocation!).LinePosition))
        {
            await dependency.UpdateVersionAsync("10.0.0");
        }

        AssertFileContentEqual("build.gradle", """
            plugins {
                id 'org.springframework.boot' version '10.0.0'
                id("com.diffplug.spotless") version "10.0.0" apply false
                id 'java'
                // id 'org.commented' version '1.0.0'
            }

            dependencies {
                implementation "org.a:a:10.0.0", 'org.b:b:10.0.0'
                // implementation "org.commented:line:1.0.0"
                /* implementation "org.commented:block:1.0.0"
                   implementation "org.commented:block2:1.0.0" */
                implementation "org.c:c:10.0.0" // "org.commented:trailing:1.0.0"
                implementation "https://example.com/not-a-comment" + "org.d:d:10.0.0"
                implementation group: 'org.e', name: 'e', version: '10.0.0'
                runtimeOnly(group: 'org.f', name: 'f', version: '10.0.0', classifier: 'jdk')
                implementation group: 'org.g', name: 'g', version: gVersion
                testImplementation "org.h:h:$hVersion"
            }
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task JavaGradleDependencies_VariablesAreResolved()
    {
        const string Original = """
            def junitVersion = '5.10.0'
            ext.guavaVersion = "33.0.0"
            ext {
                slf4jVersion = '2.0.9'
                twiceVersion = '1.0.0'
            }
            ext['mockitoVersion'] = '5.8.0'
            twiceVersion = '1.1.0'
            def computedVersion = '1.0.' + patch

            dependencies {
                testImplementation "org.junit.jupiter:junit-jupiter-api:$junitVersion"
                testImplementation "org.junit.jupiter:junit-jupiter-engine:${junitVersion}"
                implementation "com.google.guava:guava:${project.ext.guavaVersion}"
                implementation group: 'org.slf4j', name: 'slf4j-api', version: slf4jVersion
                implementation "org.mockito:mockito-core:$mockitoVersion"
                implementation "org.example:composite:$junitVersion-$slf4jVersion"
                implementation "org.example:twice:$twiceVersion"
                implementation "org.example:computed:$computedVersion"
                implementation "org.example:property-path:$project.version"
                implementation "org.example:undefined:${undefinedVersion}"
            }
            """;

        AddFile("build.gradle", Original);
        AddFile("build.gradle.kts", """
            val kotlinxVersion = "1.7.3"
            val ktorVersion: String = "2.3.7"
            val koinVersion by extra("3.5.3")
            extra["arrowVersion"] = "1.2.1"

            dependencies {
                implementation("org.jetbrains.kotlinx:kotlinx-coroutines-core:$kotlinxVersion")
                implementation("io.ktor:ktor-server-core:${ktorVersion}")
                implementation("io.insert-koin:koin-core:$koinVersion")
                implementation("io.arrow-kt:arrow-core:$arrowVersion")
                implementation(group = "org.example", name = "kotlin-named", version = kotlinxVersion)
            }
            """);

        var result = await GetDependencies<JavaDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "org.junit.jupiter:junit-jupiter-api", "5.10.0", 1, 21),
            (DependencyType.JavaPackage, "org.junit.jupiter:junit-jupiter-engine", "5.10.0", 1, 21),
            (DependencyType.JavaPackage, "com.google.guava:guava", "33.0.0", 2, 21),
            (DependencyType.JavaPackage, "org.slf4j:slf4j-api", "2.0.9", 4, 21),
            (DependencyType.JavaPackage, "org.mockito:mockito-core", "5.8.0", 7, 26),
            (DependencyType.JavaPackage, "org.example:composite", "5.10.0-2.0.9", 0, 0),
            (DependencyType.JavaPackage, "org.example:twice", "$twiceVersion", 0, 0),
            (DependencyType.JavaPackage, "org.example:computed", "$computedVersion", 0, 0),
            (DependencyType.JavaPackage, "org.example:property-path", "$project.version", 0, 0),
            (DependencyType.JavaPackage, "org.example:undefined", "${undefinedVersion}", 0, 0),
            (DependencyType.JavaPackage, "org.jetbrains.kotlinx:kotlinx-coroutines-core", "1.7.3", 1, 23),
            (DependencyType.JavaPackage, "io.ktor:ktor-server-core", "2.3.7", 2, 28),
            (DependencyType.JavaPackage, "io.insert-koin:koin-core", "3.5.3", 3, 27),
            (DependencyType.JavaPackage, "io.arrow-kt:arrow-core", "1.2.1", 4, 26),
            (DependencyType.JavaPackage, "org.example:kotlin-named", "1.7.3", 1, 23));
        Assert.HasCount(15, result);

        var junit = result.Where(d => d.Name!.StartsWith("org.junit.jupiter:", StringComparison.Ordinal)).ToArray();
        Assert.Same(junit[0].VersionLocation, junit[1].VersionLocation);
        Assert.Equal(("$junitVersion", "junitVersion"), (junit[0].RawVersion, junit[0].Metadata["property"]));
        Assert.Equal((12, 61), (((ILocationLineInfo)junit[0].RawVersionLocation!).LineNumber, ((ILocationLineInfo)junit[0].RawVersionLocation!).LinePosition));
        Assert.Equal((15, 68), (((ILocationLineInfo)Assert.Single(result, d => d.Name == "org.slf4j:slf4j-api").RawVersionLocation!).LineNumber, ((ILocationLineInfo)Assert.Single(result, d => d.Name == "org.slf4j:slf4j-api").RawVersionLocation!).LinePosition));
        Assert.Equal("slf4jVersion", Assert.Single(result, d => d.Name == "org.slf4j:slf4j-api").RawVersion);
        Assert.False(Assert.Single(result, d => d.Name == "org.example:composite").VersionLocation!.IsUpdatable);
        foreach (var name in new[] { "org.example:twice", "org.example:computed", "org.example:property-path", "org.example:undefined" })
        {
            var dependency = Assert.Single(result, d => d.Name == name);
            Assert.Null(dependency.ResolvedVersion);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        }

        await junit[0].UpdateVersionAsync("5.11.0", XunitCancellationToken);
        await Assert.Single(result, d => d.Name == "com.google.guava:guava").UpdateVersionAsync("33.1.0", XunitCancellationToken);
        await Assert.Single(result, d => d.Name == "org.slf4j:slf4j-api").UpdateVersionAsync("2.0.10", XunitCancellationToken);
        AssertFileContentEqual("build.gradle", Original
            .Replace("'5.10.0'", "'5.11.0'", StringComparison.Ordinal)
            .Replace("\"33.0.0\"", "\"33.1.0\"", StringComparison.Ordinal)
            .Replace("'2.0.9'", "'2.0.10'", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Fact]
    public async Task JavaGradleDependencies_OtherStringsWithColonsAreIgnored()
    {
        const string Original = """
            flyway { url = 'jdbc:postgresql://localhost:5432/mydb' }
            liquibase { url 'jdbc:h2:mem:test' }
            jooq { jdbcUrl = "r2dbc:h2:mem1" }
            datasource { address = "jdbc:postgresql://$host/db" }
            tasks.named('x') { dependsOn 'app:core:build', "app:core:$task", 'app:core:jacoco2' }
            tasks.named('y') { mustRunAfter(['app:core:test2']) }
            publishing { scm { connection = 'scm:git:git://example.com/repo.git' } }
            def t = "12:30:45"
            def libs = [junit: 'junit:junit:4.13.2', guava: "com.google.guava:guava:$guavaVersion"]
            ext.pinned = ['org.pinned:a:latest.release', 'org.pinned:b:+']

            buildscript {
                dependencies { classpath 'org.plugin:plugin:1.0' }
            }

            configurations.all {
                resolutionStrategy {
                    force 'org.forced:a:1.0', 'org.forced:b:Hoxton.RELEASE'
                }
            }

            dependencyManagement {
                imports { mavenBom 'org.cloud:bom:Greenwich.RELEASE' }
            }

            dependencies {
                implementation 'g:a:1.0@aar'
                implementation platform('org.bom:bom:2.0')
                implementation project(':core'), 'org.list:a:1.0'
                implementation(['org.list:b:1.1', 'org.list:c:1.2'])
                implementation project('app:core:v2')
                implementation project(path: 'app:core:v3', configuration: 'shadow')
                implementation 'org.version:range:[1.0,2.0)'
                implementation 'org.version:exclusive:]1.0, 2.0['
                implementation 'org.version:minimum:[1.0,)'
                implementation 'org.version:prefix:1.+'
                implementation 'org.version:strict:1.0!!'
                implementation 'org.version:strict-range:[1.7, 1.8[!!1.7.25'
                implementation 'org.version:latest:latest.release'
                implementation 'org.version:branch:main-SNAPSHOT'
                implementation "org.version:interpolated-range:[${min}, $max)"
                implementation 'org.version:classifier:1.0:jdk8@jar'
                constraints { implementation 'org.constraint:a:RELEASE' }
            }
            """;

        AddFile("build.gradle", Original);
        AddFile("build.gradle.kts", """
            val path = "libs"
            dependencies {
                val url = "https://example.com"
                "implementation"("org.kotlin:a:1.0")
                implementation(project(":core"))
                "kapt"("org.kotlin:b:RELEASE")
            }
            """);

        var result = await GetDependencies<JavaDependencyScanner>();
        (string Name, string Version)[] expected =
        [
            ("junit:junit", "4.13.2"),
            ("com.google.guava:guava", "$guavaVersion"),
            ("org.pinned:a", "latest.release"),
            ("org.pinned:b", "+"),
            ("org.plugin:plugin", "1.0"),
            ("org.forced:a", "1.0"),
            ("org.forced:b", "Hoxton.RELEASE"),
            ("org.cloud:bom", "Greenwich.RELEASE"),
            ("g:a", "1.0"),
            ("org.bom:bom", "2.0"),
            ("org.list:a", "1.0"),
            ("org.list:b", "1.1"),
            ("org.list:c", "1.2"),
            ("org.version:range", "[1.0,2.0)"),
            ("org.version:exclusive", "]1.0, 2.0["),
            ("org.version:minimum", "[1.0,)"),
            ("org.version:prefix", "1.+"),
            ("org.version:strict", "1.0!!"),
            ("org.version:strict-range", "[1.7, 1.8[!!1.7.25"),
            ("org.version:latest", "latest.release"),
            ("org.version:branch", "main-SNAPSHOT"),
            ("org.version:interpolated-range", "[${min}, $max)"),
            ("org.version:classifier", "1.0"),
            ("org.constraint:a", "RELEASE"),
            ("org.kotlin:a", "1.0"),
            ("org.kotlin:b", "RELEASE"),
        ];
        Assert.Equal(expected.Order(), result.Select(d => (d.Name!, d.Version!)).Order());

        await Assert.Single(result, d => d.Name == "org.version:range").UpdateVersionAsync("[3.0,4.0)");
        await Assert.Single(result, d => d.Name == "org.version:strict").UpdateVersionAsync("1.1!!");
        await Assert.Single(result, d => d.Name == "org.list:a").UpdateVersionAsync("1.0.1");
        AssertFileContentEqual("build.gradle", Original
            .Replace("[1.0,2.0)", "[3.0,4.0)", StringComparison.Ordinal)
            .Replace("1.0!!", "1.1!!", StringComparison.Ordinal)
            .Replace("org.list:a:1.0", "org.list:a:1.0.1", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Fact]
    public async Task JavaGradleDependencies_SlashyStrings()
    {
        const string Original = """
            def p = ~/libs\/*.jar/
            def quote = /"/
            def multiline = /a
              '${"/"}' /* " */
            def dollar = $/ " /* $/ $$ $/$ ${ x } /$
            def ratio = a / b // '
            def percent = (a + b) / list[0] / 2 /* " */
            def next = (a
                / b) + "/"
            if (name ==~ /.*"/ || name =~/'/ || name.matches(/\/*/)) { }
            files.each { if (it in /a"/) return /b"/ }
            dependencies {
                // implementation 'org.commented:a:1.0'
                implementation 'g:a:1.0' /* implementation 'org.commented:b:1.0' */
                implementation 'g:b:2.0' // /
            }
            """;

        AddFile("build.gradle", Original);
        AddFile("build.gradle.kts", """
            val ratio = 4 /2
            dependencies { implementation("g:c:3.0") /* "g:d:4.0" */ }
            """);

        var result = await GetDependencies<JavaDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "g:a", "1.0", 14, 25),
            (DependencyType.JavaPackage, "g:b", "2.0", 15, 25),
            (DependencyType.JavaPackage, "g:c", "3.0", 2, 36));
        Assert.HasCount(3, result);

        await Assert.Single(result, d => d.Name == "g:a").UpdateVersionAsync("1.1");
        AssertFileContentEqual("build.gradle", Original.Replace("'g:a:1.0'", "'g:a:1.1'", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Theory]
    [InlineData("def p = ~/libs\\/*.jar/")]
    [InlineData("def p = name =~/libs\\/*.jar/")]
    [InlineData("def p = foo(/a\\/*/)")]
    [InlineData("def p = /'''/")]
    [InlineData("def p = /a\n'''/")]
    [InlineData("def p = $/ /* /$")]
    [InlineData("def p = $/ $$ $/$ ''' /$")]
    public async Task JavaGradleDependencies_SlashyStringDoesNotHideTheNextDependencies(string statement)
    {
        AddFile("build.gradle", statement + "\ndependencies { implementation 'g:a:1.0' }");

        var dependency = Assert.Single(await GetDependencies<JavaDependencyScanner>());
        Assert.Equal(("g:a", "1.0"), (dependency.Name, dependency.Version));
    }

    [Fact]
    public async Task JavaGradleDependencies_UnterminatedSlashyStringIsAnOperator()
    {
        AddFile("build.gradle", """
            def p = /a
            dependencies { implementation 'g:a:1.0' }
            """);

        var dependency = Assert.Single(await GetDependencies<JavaDependencyScanner>());
        Assert.Equal(("g:a", "1.0"), (dependency.Name, dependency.Version));
    }

    [Theory]
    [InlineData("v += '-SNAPSHOT'")]
    [InlineData("v ?= '2.0'")]
    [InlineData("v -= '.0'")]
    [InlineData("v *= 2")]
    [InlineData("v <<= 2")]
    [InlineData("v =-1")]
    [InlineData("v =~/a/")]
    [InlineData("v = v + '-SNAPSHOT'")]
    [InlineData("v = /2.0/")]
    [InlineData("ext.v += '-SNAPSHOT'")]
    [InlineData("ext['v'] += '-SNAPSHOT'")]
    [InlineData("println(v += '-SNAPSHOT')")]
    public async Task JavaGradleDependencies_ReassignedVariablesAreNotResolved(string statement)
    {
        AddFile("build.gradle", $$"""
            def v = '1.0'
            {{statement}}
            dependencies { implementation "g:a:$v" }
            """);

        // v =~/a/ compares the variable with a regular expression
        var dependency = Assert.Single(await GetDependencies<JavaDependencyScanner>());
        if (statement is "v =~/a/")
        {
            Assert.Equal(("1.0", true), (dependency.Version, dependency.VersionLocation!.IsUpdatable));
        }
        else
        {
            Assert.Equal(("$v", null, false), (dependency.Version, dependency.ResolvedVersion, dependency.VersionLocation!.IsUpdatable));
        }
    }

    [Fact]
    public async Task JavaVersionCatalogDependencies()
    {
        AddFile("gradle/libs.versions.toml", """
            [versions]
            guava = "33.0.0"
            shared = "1.0.0"

            [libraries]
            guava = { module = "com.google.guava:guava", version.ref = "guava" }
            commons = "org.apache.commons:commons-lang3:3.14.0"
            junit = { group = "org.junit.jupiter", name = "junit-jupiter", version = "5.10.0" }
            a = { module = "org.example:a", version.ref = "shared" }
            b = { module = "org.example:b", version.ref = "shared" }

            [plugins]
            kotlin = { id = "org.jetbrains.kotlin.jvm", version.ref = "kotlin" }
            """);

        var result = await GetDependencies<JavaDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "com.google.guava:guava", "33.0.0", 2, 10),
            (DependencyType.JavaPackage, "org.apache.commons:commons-lang3", "3.14.0", 7, 45),
            (DependencyType.JavaPackage, "org.junit.jupiter:junit-jupiter", "5.10.0", 8, 75),
            (DependencyType.JavaPackage, "org.example:a", "1.0.0", 3, 11),
            (DependencyType.JavaPackage, "org.example:b", "1.0.0", 3, 11),
            (DependencyType.JavaPackage, "org.jetbrains.kotlin.jvm:org.jetbrains.kotlin.jvm.gradle.plugin", null, 0, 0));

        // The libraries that share a version share its location, and only reference the version
        var a = Assert.Single(result, d => d.Name == "org.example:a");
        Assert.True(a.VersionLocation!.IsUpdatable);
        Assert.Same(a.VersionLocation, Assert.Single(result, d => d.Name == "org.example:b").VersionLocation);
        Assert.Null(a.RawVersion);
        Assert.Equal("1.0.0", a.ResolvedVersion);
        Assert.Equal("shared", a.Metadata["property"]);
        Assert.Null(a.RawVersionLocation);
        Assert.Same(a.VersionLocation, a.ResolvedVersionLocation);

        // A version that is not defined has no location
        var kotlin = Assert.Single(result, d => d.Name == "org.jetbrains.kotlin.jvm:org.jetbrains.kotlin.jvm.gradle.plugin");
        Assert.Null(kotlin.VersionLocation);
        Assert.Null(kotlin.ResolvedVersionLocation);
        Assert.Equal(6, result.Count(d => d.Type == DependencyType.JavaPackage));
    }

    [Fact]
    public async Task JavaVersionCatalogDependencies_PluginsAndVersionTables()
    {
        const string Original = """
            [versions]
            kotlin = "1.9.22"
            spotless = "6.25.0"
            dokka = "1.9.20"

            [libraries]
            kotlin-stdlib = { module = "org.jetbrains.kotlin:kotlin-stdlib", version = { ref = "kotlin" } }
            guava = { module = "com.google.guava:guava", version = "33.0.0" }
            escaped = "org.example:escaped:\u0031.0.0"
            rich = { module = "org.example:rich", version = { strictly = "1.0.0" } }

            [plugins]
            kotlin-jvm = { id = "org.jetbrains.kotlin.jvm", version.ref = "kotlin" }
            spotless = { id = "com.diffplug.spotless", version = { ref = "spotless" } }
            dokka = { id = "org.jetbrains.dokka", version.ref = "dokka" }
            boot = { id = "org.springframework.boot", version = "3.2.0" }
            detekt = "io.gitlab.arturbosch.detekt:1.23.4"
            """;

        AddFile("gradle/libs.versions.toml", Original);
        var result = await GetDependencies<JavaDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.JavaPackage, "org.jetbrains.kotlin:kotlin-stdlib", "1.9.22", 2, 11),
            (DependencyType.JavaPackage, "com.google.guava:guava", "33.0.0", 8, 57),
            (DependencyType.JavaPackage, "org.example:escaped", "1.0.0", 0, 0),
            (DependencyType.JavaPackage, "org.example:rich", null, 0, 0),
            (DependencyType.JavaPackage, "org.jetbrains.kotlin.jvm:org.jetbrains.kotlin.jvm.gradle.plugin", "1.9.22", 2, 11),
            (DependencyType.JavaPackage, "com.diffplug.spotless:com.diffplug.spotless.gradle.plugin", "6.25.0", 3, 13),
            (DependencyType.JavaPackage, "org.jetbrains.dokka:org.jetbrains.dokka.gradle.plugin", "1.9.20", 4, 10),
            (DependencyType.JavaPackage, "org.springframework.boot:org.springframework.boot.gradle.plugin", "3.2.0", 16, 54),
            (DependencyType.JavaPackage, "io.gitlab.arturbosch.detekt:io.gitlab.arturbosch.detekt.gradle.plugin", "1.23.4", 17, 39));
        Assert.HasCount(9, result);
        Assert.Equal("com.diffplug.spotless", Assert.Single(result, d => d.Name == "com.diffplug.spotless:com.diffplug.spotless.gradle.plugin").Metadata["pluginId"]);

        // The kotlin version is shared by a library and a plugin, and the escaped version is not written as its value
        Assert.Same(
            Assert.Single(result, d => d.Name == "org.jetbrains.kotlin:kotlin-stdlib").VersionLocation,
            Assert.Single(result, d => d.Name == "org.jetbrains.kotlin.jvm:org.jetbrains.kotlin.jvm.gradle.plugin").VersionLocation);
        Assert.False(Assert.Single(result, d => d.Name == "org.example:escaped").VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("gradle/libs.versions.toml", Original
            .Replace("kotlin = \"1.9.22\"", "kotlin = \"2.0.0\"", StringComparison.Ordinal)
            .Replace("spotless = \"6.25.0\"", "spotless = \"2.0.0\"", StringComparison.Ordinal)
            .Replace("dokka = \"1.9.20\"", "dokka = \"2.0.0\"", StringComparison.Ordinal)
            .Replace("version = \"33.0.0\"", "version = \"2.0.0\"", StringComparison.Ordinal)
            .Replace("version = \"3.2.0\"", "version = \"2.0.0\"", StringComparison.Ordinal)
            .Replace("detekt:1.23.4", "detekt:2.0.0", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Fact]
    public async Task GoModuleDependencies()
    {
        const string Original = """
            module example.com/app

            require github.com/foo/bar v1.2.3

            require (
                golang.org/x/text v0.14.0 // indirect
                example.com/local v0.1.0
            )
            """;
        const string Expected = """
            module example.com/app

            require dummy1 v2.0.0

            require (
                dummy2 v2.0.0 // indirect
                dummy3 v2.0.0
            )
            """;

        AddFile("go.mod", Original);
        var result = await GetDependencies<GoModuleDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.GoModule, "github.com/foo/bar", "v1.2.3", 3, 28),
            (DependencyType.GoModule, "golang.org/x/text", "v0.14.0", 6, 23),
            (DependencyType.GoModule, "example.com/local", "v0.1.0", 7, 23));

        await UpdateDependencies(result, "dummy", "v2.0.0");
        AssertFileContentEqual("go.mod", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task GoModuleDependencies_Directives()
    {
        const string Original = """
            module example.com/app

            go 1.22

            toolchain go1.22.3

            require(
                golang.org/x/text v0.14.0
                // example.com/commented v1.0.0
                example.com/local v0.1.0// indirect
            )

            replace example.com/a => example.com/fork v1.2.3

            replace example.com/b v1.0.0 => ../b

            replace (
                example.com/c v1.0.0 => example.com/c2 v0.0.1
                example.com/d => ./d
            )

            exclude (
                example.com/e v1.0.0
            )
            """;
        const string Expected = """
            module example.com/app

            go 1.23

            toolchain go1.23.1

            require(
                dummy1 v2.0.0
                // example.com/commented v1.0.0
                dummy2 v2.0.0// indirect
            )

            replace example.com/a => dummy3 v2.0.0

            replace example.com/b v1.0.0 => ../b

            replace (
                example.com/c v1.0.0 => dummy4 v2.0.0
                example.com/d => ./d
            )

            exclude (
                example.com/e v1.0.0
            )
            """;

        AddFile("go.mod", Original);
        var result = await GetDependencies<GoModuleDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.GoModule, "go", "1.22", 3, 4),
            (DependencyType.GoModule, "toolchain", "go1.22.3", 5, 11),
            (DependencyType.GoModule, "golang.org/x/text", "v0.14.0", 8, 23),
            (DependencyType.GoModule, "example.com/local", "v0.1.0", 10, 23),
            (DependencyType.GoModule, "example.com/fork", "v1.2.3", 13, 43),
            (DependencyType.GoModule, "example.com/c2", "v0.0.1", 18, 44));
        Assert.HasCount(6, result);
        Assert.Equal("example.com/a", Assert.Single(result, d => d.Name == "example.com/fork").Metadata["replaces"]);
        Assert.Equal("example.com/c", Assert.Single(result, d => d.Name == "example.com/c2").Metadata["replaces"]);

        await UpdateDependencies(result.Where(d => d.Name is not ("go" or "toolchain")), "dummy", "v2.0.0");
        await Assert.Single(result, d => d.Name == "go").UpdateVersionAsync("1.23");
        await Assert.Single(result, d => d.Name == "toolchain").UpdateVersionAsync("go1.23.1");
        AssertFileContentEqual("go.mod", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task GoModuleDependencies_VersionsStartWithVAndDigit()
    {
        AddFile("go.mod", """
            module example.com/app

            require example.com/a v.
            require example.com/b vnext
            require example.com/c v0.0.0-20240101000000-abcdef123456
            replace example.com/d => example.com/e v.
            replace example.com/f => example.com/g v2.0.0+incompatible
            """);

        var result = await GetDependencies<GoModuleDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.GoModule, "example.com/c", "v0.0.0-20240101000000-abcdef123456", 5, 23),
            (DependencyType.GoModule, "example.com/g", "v2.0.0+incompatible", 7, 40));
        Assert.HasCount(2, result);
    }

    [Fact]
    public async Task GoModuleSumDependencies()
    {
        AddFile("go.sum", """
            github.com/foo/bar v1.2.3 h1:abc
            github.com/foo/bar v1.2.3/go.mod h1:def
            golang.org/x/text v0.14.0 h1:ghi
            """);

        var result = await GetDependencies<GoSumDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.GoModule, "github.com/foo/bar", "v1.2.3", 0, 0),
            (DependencyType.GoModule, "golang.org/x/text", "v0.14.0", 0, 0));
        Assert.DoesNotContain(result, d => d.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task CargoDependencies()
    {
        const string Original = """
            [dependencies]
            serde = "1.0"
            tokio = { version = "1.0", features = ["full"] }
            local = { path = "../local" }
            reqwest = { features = ["json"], version = "0.12" }
            renamed = { package = "foo-version", version = "2" }
            git = { git = "https://github.com/a/version-lib", branch = "main" }
            literal = '1.5'
            dotted.version = "0.3"
            dotted.features = ["a"]
            member.workspace = true

            [dev-dependencies]
            anyhow = "1.0"
            """;
        const string Expected = """
            [dependencies]
            dummy1 = "2.0.0"
            dummy2 = { version = "2.0.0", features = ["full"] }
            dummy3 = { path = "../local" }
            dummy4 = { features = ["json"], version = "2.0.0" }
            renamed = { package = "dummy5", version = "2.0.0" }
            dummy6 = { git = "https://github.com/a/version-lib", branch = "main" }
            dummy7 = '2.0.0'
            dotted.version = "2.0.0"
            dotted.features = ["a"]
            dummy8.workspace = true

            [dev-dependencies]
            dummy9 = "2.0.0"
            """;

        AddFile("Cargo.toml", Original);
        var result = await GetDependencies<CargoDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RustCrate, "serde", "1.0", 2, 10),
            (DependencyType.RustCrate, "tokio", "1.0", 3, 22),
            (DependencyType.RustCrate, "local", null, 0, 0),
            (DependencyType.RustCrate, "reqwest", "0.12", 5, 45),
            (DependencyType.RustCrate, "foo-version", "2", 6, 49),
            (DependencyType.RustCrate, "git", null, 0, 0),
            (DependencyType.RustCrate, "literal", "1.5", 8, 12),
            (DependencyType.RustCrate, "dotted", "0.3", 9, 19),
            (DependencyType.RustCrate, "member", null, 0, 0),
            (DependencyType.RustCrate, "anyhow", "1.0", 14, 11));
        Assert.Equal(10, result.Count(d => d.Type == DependencyType.RustCrate));

        // A renamed dependency is the crate of its package, and the key is the name the code uses
        var renamed = Assert.Single(result, d => d.Name == "foo-version");
        Assert.Equal("renamed", renamed.Metadata["alias"]);
        Assert.Equal(24, Assert.IsAssignableTo<ILocationLineInfo>(renamed.NameLocation).LinePosition);

        // Renaming dotted.version alone would leave dotted.features behind
        Assert.False(Assert.Single(result, d => d.Name == "dotted").NameLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Cargo.toml", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task CargoDependencies_TablesAndTargets()
    {
        const string Original = """
            [dependencies.serde]
            version = "1.0"
            features = ["derive"]

            [target.'cfg(unix)'.dependencies]
            nix = "0.29"

            [target.x86_64-pc-windows-gnu.dev-dependencies]
            winapi = { version = "0.3" }

            [target.'cfg(windows)'.build-dependencies.winres]
            version = "0.1"

            [workspace.dependencies.json]
            package = "serde_json"
            version = "1.0"

            [[bin]]
            name = "app"
            """;
        const string Expected = """
            [dependencies.dummy1]
            version = "2.0.0"
            features = ["derive"]

            [target.'cfg(unix)'.dependencies]
            dummy2 = "2.0.0"

            [target.x86_64-pc-windows-gnu.dev-dependencies]
            dummy3 = { version = "2.0.0" }

            [target.'cfg(windows)'.build-dependencies.dummy4]
            version = "2.0.0"

            [workspace.dependencies.json]
            package = "dummy5"
            version = "2.0.0"

            [[bin]]
            name = "app"
            """;

        AddFile("Cargo.toml", Original);
        var result = await GetDependencies<CargoDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RustCrate, "serde", "1.0", 2, 12),
            (DependencyType.RustCrate, "nix", "0.29", 6, 8),
            (DependencyType.RustCrate, "winapi", "0.3", 9, 23),
            (DependencyType.RustCrate, "winres", "0.1", 12, 12),
            (DependencyType.RustCrate, "serde_json", "1.0", 16, 12));
        Assert.HasCount(5, result);
        Assert.Equal("json", Assert.Single(result, d => d.Name == "serde_json").Metadata["alias"]);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Cargo.toml", Expected, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("[dependencies]\n\"\n")]
    [InlineData("[dependencies]\n\"serde = \"1.0\"\n")]
    [InlineData("[dependencies]\n'serde\n")]
    [InlineData("[dependencies]\nserde\n")]
    [InlineData("[dependencies.\"\nversion = \"1.0\"\n")]
    public async Task CargoDependencies_MalformedKeys_AreSkipped(string content)
    {
        AddFile("Cargo.toml", content);

        var result = await GetDependencies<CargoDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task CargoDependencies_EscapedStrings_AreNotUpdatable()
    {
        AddFile("Cargo.toml", """
            [dependencies]
            "ser\u0064e" = "1\u002E0"
            tokio = "1\u002E0"
            json = { package = "serde\u005Fjson", version = "1.0" }
            """);

        var result = await GetDependencies<CargoDependencyScanner>();

        var serde = Assert.Single(result, d => d.Name == "serde");
        Assert.Equal("1.0", serde.Version);
        Assert.False(serde.NameLocation!.IsUpdatable);
        Assert.False(serde.VersionLocation!.IsUpdatable);

        var tokio = Assert.Single(result, d => d.Name == "tokio");
        Assert.True(tokio.NameLocation!.IsUpdatable);
        Assert.False(tokio.VersionLocation!.IsUpdatable);

        var json = Assert.Single(result, d => d.Name == "serde_json");
        Assert.False(json.NameLocation!.IsUpdatable);
        Assert.True(json.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task CargoDependencies_WithAnUnterminatedString()
    {
        AddFile("Cargo.toml", """
            [dependencies]
            tokio = "1.0
            serde = "
            """);

        var result = await GetDependencies<CargoDependencyScanner>();

        AssertContainDependency(result,
            (DependencyType.RustCrate, "tokio", null, 0, 0),
            (DependencyType.RustCrate, "serde", null, 0, 0));
    }

    [Fact]
    public async Task CargoDependencies_InEveryFormOfTheTable()
    {
        const string Original = """
            dependencies.anyhow = "1.0"

            [dependencies.tokio]
            version = "1.2"
            features = ["full"]

            [target.'cfg(windows)'.dependencies]
            winapi = "0.3"

            [workspace.dependencies]
            serde = { version = "1.0" }

            [build-dependencies.cc]
            path = "../cc"
            """;
        const string Expected = """
            dependencies.dummy1 = "2.0.0"

            [dependencies.dummy2]
            version = "2.0.0"
            features = ["full"]

            [target.'cfg(windows)'.dependencies]
            dummy3 = "2.0.0"

            [workspace.dependencies]
            dummy4 = { version = "2.0.0" }

            [build-dependencies.dummy5]
            path = "../cc"
            """;

        AddFile("Cargo.toml", Original);
        var result = await GetDependencies<CargoDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RustCrate, "anyhow", "1.0", 1, 24),
            (DependencyType.RustCrate, "tokio", "1.2", 4, 12),
            (DependencyType.RustCrate, "winapi", "0.3", 8, 11),
            (DependencyType.RustCrate, "serde", "1.0", 11, 22));
        Assert.Equal(5, result.Count(d => d.Type == DependencyType.RustCrate));

        // A path dependency has no version, whichever form of the table declares it
        var cc = Assert.Single(result, d => d.Name is "cc");
        Assert.Null(cc.Version);
        Assert.False(cc.VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Cargo.toml", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task CargoDependencies_VersionOfGitAndPathDependencies_IsNotUpdatable()
    {
        const string Original = """
            dependencies.top.git = "https://example.com/top.git"
            dependencies.top.version = "0.1"

            [dependencies]
            inline = { git = "https://example.com/inline.git", version = "1.0" }
            inline-reversed = { version = "1.1", git = "https://example.com/inline.git" }
            inline-path = { path = "../inline", version = "1.2" }
            inline-path-reversed = { version = "1.3", path = "../inline" }
            dotted.git = "https://example.com/dotted.git"
            dotted.version = "1.4"
            dotted-reversed.version = "1.5"
            dotted-reversed.git = "https://example.com/dotted.git"
            dotted-path.path = "../dotted"
            dotted-path.version = "1.6"
            json = { package = "renamed", git = "https://example.com/renamed.git", version = "1.7" }
            registry = { version = "2.0", registry = "private" }
            registry-index = { registry-index = "https://example.com/index", version = "2.1" }

            [dependencies.table]
            git = "https://example.com/table.git"
            version = "1.8"

            [dependencies.table-reversed]
            version = "1.9"
            path = "../table"

            [dev-dependencies]
            inline = "3.0"
            """;
        const string Expected = """
            dependencies.top.git = "https://example.com/top.git"
            dependencies.top.version = "0.1"

            [dependencies]
            inline = { git = "https://example.com/inline.git", version = "1.0" }
            inline-reversed = { version = "1.1", git = "https://example.com/inline.git" }
            inline-path = { path = "../inline", version = "1.2" }
            inline-path-reversed = { version = "1.3", path = "../inline" }
            dotted.git = "https://example.com/dotted.git"
            dotted.version = "1.4"
            dotted-reversed.version = "1.5"
            dotted-reversed.git = "https://example.com/dotted.git"
            dotted-path.path = "../dotted"
            dotted-path.version = "1.6"
            json = { package = "renamed", git = "https://example.com/renamed.git", version = "1.7" }
            registry = { version = "9.9.9", registry = "private" }
            registry-index = { registry-index = "https://example.com/index", version = "9.9.9" }

            [dependencies.table]
            git = "https://example.com/table.git"
            version = "1.8"

            [dependencies.table-reversed]
            version = "1.9"
            path = "../table"

            [dev-dependencies]
            inline = "9.9.9"
            """;

        AddFile("Cargo.toml", Original);
        var result = await GetDependencies<CargoDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RustCrate, "top", "0.1", 0, 0),
            (DependencyType.RustCrate, "inline", "1.0", 0, 0),
            (DependencyType.RustCrate, "inline-reversed", "1.1", 0, 0),
            (DependencyType.RustCrate, "inline-path", "1.2", 0, 0),
            (DependencyType.RustCrate, "inline-path-reversed", "1.3", 0, 0),
            (DependencyType.RustCrate, "dotted", "1.4", 0, 0),
            (DependencyType.RustCrate, "dotted-reversed", "1.5", 0, 0),
            (DependencyType.RustCrate, "dotted-path", "1.6", 0, 0),
            (DependencyType.RustCrate, "renamed", "1.7", 0, 0),
            (DependencyType.RustCrate, "table", "1.8", 0, 0),
            (DependencyType.RustCrate, "table-reversed", "1.9", 0, 0),
            (DependencyType.RustCrate, "registry", "2.0", 16, 25),
            (DependencyType.RustCrate, "registry-index", "2.1", 17, 77),
            (DependencyType.RustCrate, "inline", "3.0", 28, 11));
        Assert.HasCount(14, result);

        // Cargo only checks that the crate of a git or path source matches the version, so a version of the registry would break the manifest
        Assert.Equal(["2.0", "2.1", "3.0"], result.Where(d => d.VersionLocation!.IsUpdatable).Select(d => d.Version!).Order(StringComparer.Ordinal).ToArray());

        foreach (var dependency in result.Where(d => d.VersionLocation!.IsUpdatable))
        {
            await dependency.UpdateVersionAsync("9.9.9", XunitCancellationToken);
        }

        AssertFileContentEqual("Cargo.toml", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task CargoDependencies_WithEscapeSequences_AreNotUpdatable()
    {
        AddFile("Cargo.toml", """
            [dependencies]
            serde = "1\u002E0"
            "tok\u0069o" = "1.2"
            """);

        var result = await GetDependencies<CargoDependencyScanner>();

        Assert.False(Assert.Single(result, d => d.Name == "serde" && d.Version == "1.0").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "tokio" && d.Version == "1.2").NameLocation!.IsUpdatable);
    }

    [Fact]
    public async Task JavaVersionCatalogDependencies_WithEscapeSequences_AreNotUpdatable()
    {
        AddFile("gradle/libs.versions.toml", """
            [versions]
            shared = "2\u002E0"

            [libraries]
            guava = "com.google\u002Eguava:guava:33.0.0"
            x = { module = "org.example:x", version = "1\u002E0" }
            y = { module = "org.example:y", version.ref = "shared" }
            """);

        var result = await GetDependencies<JavaDependencyScanner>();

        Assert.False(Assert.Single(result, d => d.Name == "com.google.guava:guava" && d.Version == "33.0.0").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "org.example:x" && d.Version == "1.0").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "org.example:y" && d.Version == "2.0").VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task CargoLockDependencies()
    {
        AddFile("Cargo.lock", """
            version = 4

            [[package]]
            name = "serde"
            version = "1.0.0"
            source = "registry+https://github.com/rust-lang/crates.io-index"

            [[package]]
            name = "serde_derive"
            version = "1.0.0"
            source = "git+https://github.com/serde-rs/serde?tag=v1.0.0#abc"

            [[package]]
            name = "app"
            version = "0.1.0"
            dependencies = [
             "serde",
            ]
            """);

        var result = await GetDependencies<CargoLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RustCrate, "serde", "1.0.0", 0, 0),
            (DependencyType.RustCrate, "serde_derive", "1.0.0", 0, 0));
        Assert.DoesNotContain(result, d => d.VersionLocation!.IsUpdatable);

        // A package without a source is a crate of the workspace itself
        Assert.HasCount(2, result);
    }

    [Fact]
    public async Task RubyGemDependencies()
    {
        const string Original = """
            source "https://rubygems.org"
            gem "rails", "~> 7.0"
            gem 'without-version'
            """;
        const string Expected = """
            source "https://rubygems.org"
            gem "dummy1", "2.0.0"
            gem 'dummy2'
            """;

        AddFile("Gemfile", Original);
        var result = await GetDependencies<RubyGemDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RubyGem, "rails", "~> 7.0", 2, 15),
            (DependencyType.RubyGem, "without-version", null, 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Gemfile", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task RubyGemDependencies_GemspecAndLockFile()
    {
        AddFile("sample.gemspec", """
            Gem::Specification.new do |spec|
              spec.add_dependency "rack", "3.0.0"
              spec.add_runtime_dependency("puma", "~> 6.0")
              spec.add_development_dependency "rspec"
            end
            """);
        AddFile("Gemfile.lock", """
            GEM
              specs:
                rack (3.0.0)
                  base64
                puma (6.0.1)

            DEPENDENCIES
              rack
            """);

        var gemspecResult = await GetDependencies<RubyGemDependencyScanner>();
        AssertContainDependency(gemspecResult,
            (DependencyType.RubyGem, "rack", "3.0.0", 2, 32),
            (DependencyType.RubyGem, "puma", "~> 6.0", 3, 40),
            (DependencyType.RubyGem, "rspec", null, 0, 0));
        Assert.HasCount(3, gemspecResult);

        var lockPath = _directory.GetFullPath("Gemfile.lock");
        var lockResult = await DependencyScanner.ScanFileAsync(_directory.FullPath, lockPath, await File.ReadAllBytesAsync(lockPath), [new RubyGemLockFileDependencyScanner()], XunitCancellationToken);
        AssertContainDependency(lockResult,
            (DependencyType.RubyGem, "rack", "3.0.0", 0, 0),
            (DependencyType.RubyGem, "puma", "6.0.1", 0, 0));
        Assert.DoesNotContain(lockResult, d => d.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task RubyGemDependencies_GeneratedGemspecLiterals()
    {
        const string Original = """
            # gem "commented", "1.0.0"
            Gem::Specification.new do |s|
              s.description = "Add gem 'in-string' to your Gemfile"
              s.post_install_message = <<~MESSAGE
                gem "in-heredoc", "1.0.0"
              MESSAGE
              s.add_runtime_dependency(%q<rack>.freeze, ["~> 3.0".freeze])
              s.add_runtime_dependency(%q{puma}.freeze, [">= 6.0".freeze, "< 7".freeze])
              s.add_development_dependency(%q(rspec).freeze, "~> 3.12".freeze)
              s.add_dependency "json", "~> 2.0",
                ">= 2.0.1"
              s.add_dependency "escaped", "\x31.0"
            end
            =begin
            gem "in-embedded-document", "1.0.0"
            =end
            """;

        AddFile("sample.gemspec", Original);
        var result = await GetDependencies<RubyGemDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RubyGem, "rack", "~> 3.0", 7, 47),
            (DependencyType.RubyGem, "puma", ">= 6.0, < 7", 0, 0),
            (DependencyType.RubyGem, "rspec", "~> 3.12", 9, 51),
            (DependencyType.RubyGem, "json", "~> 2.0, >= 2.0.1", 0, 0),
            (DependencyType.RubyGem, "escaped", "\\x31.0", 0, 0));
        Assert.HasCount(5, result);
        Assert.False(Assert.Single(result, d => d.Name == "puma").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "escaped").VersionLocation!.IsUpdatable);

        await Assert.Single(result, d => d.Name == "rack").UpdateVersionAsync("~> 3.1");
        await Assert.Single(result, d => d.Name == "rspec").UpdateVersionAsync("~> 3.13");
        AssertFileContentEqual("sample.gemspec", Original
            .Replace("[\"~> 3.0\".freeze]", "[\"~> 3.1\".freeze]", StringComparison.Ordinal)
            .Replace("\"~> 3.12\".freeze", "\"~> 3.13\".freeze", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Fact]
    public async Task RubyGemDependencies_LiteralsDoNotHideTheNextGems()
    {
        const string Original = """
            Gem::Specification.new do |s|
              s.add_dependency "before", "~> 1.0"
              s.files = `git ls-files`.split("\n").reject { |f| f =~ %r{^spec/.*/fixtures} }
              s.add_dependency "a", "1.0"
              s.name = File.read("a.rb")[%r{"(.+)}i, 1].slice /"/
              s.add_dependency "b", "1.0"
              s.homepage = lines.grep(/'/i).map { |l| l.split(?') }.join(?") if RUBY_PLATFORM !~ /"/
              s.add_dependency "c", "1.0"
              x = ?"
              y = [?', ?\", ?\u0022, ?a]
              s.add_dependency "d", "1.0"
              z = %x(echo ") + %s(") .to_s
              s.add_dependency "e", "1.0"
              s.summary = %w:a: / 2 unless /"/ =~ x and /'/ =~ y or not /'/
              s.add_dependency "f", "1.0"
              ratio = a / b; other = a /b; c = x.then /2
              s.add_dependency "g", "1.0" # /
              value = count ? "'":'"'; range = "a"..?"
              s.add_dependency "h", "1.0"
              system %(echo ")
              size %= 2; size /= 2; size = size %-2
              s.add_dependency "i", "1.0"
            end
            """;

        AddFile("sample.gemspec", Original);
        var result = await GetDependencies<RubyGemDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RubyGem, "a", "1.0", 4, 26),
            (DependencyType.RubyGem, "i", "1.0", 22, 26));
        Assert.Equal(["before", "a", "b", "c", "d", "e", "f", "g", "h", "i"], result.Select(d => d.Name));

        await Assert.Single(result, d => d.Name == "a").UpdateVersionAsync("1.1");
        await Assert.Single(result, d => d.Name == "i").UpdateVersionAsync("1.2");
        AssertFileContentEqual("sample.gemspec", Original
            .Replace("\"a\", \"1.0\"", "\"a\", \"1.1\"", StringComparison.Ordinal)
            .Replace("\"i\", \"1.0\"", "\"i\", \"1.2\"", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Fact]
    public async Task RubyGemDependencies_RegularExpressionAfterKeyword()
    {
        AddFile("Gemfile", """
            case RUBY_PLATFORM
            when /^x86"/ then gem "x86", "1.0"
            end
            gem "b", "1.0"
            """);

        // The conditions are not evaluated, so all the branches are reported
        var result = await GetDependencies<RubyGemDependencyScanner>();
        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.RubyGem, "x86", "1.0", 2, 31),
            (DependencyType.RubyGem, "b", "1.0", 4, 11));
    }

    [Fact]
    public async Task RubyGemDependencies_DeclarationsAfterBlockParameters()
    {
        AddFile("sample.gemspec", """
            Gem::Specification.new { |s| s.add_dependency "a", "1.0"
            s.add_dependency "b", "1.0" }
            Gem::Specification.new do |s, (t, u), v = 1| s.add_dependency "c", "1.0" end
            Gem::Specification.new { || gem "d", "1.0" }
            x = y | gem("not-a-block", "1.0")
            x = y || gem("not-a-block", "1.0")
            each { |s| x | gem("not-a-block", "1.0") }
            """);

        var result = await GetDependencies<RubyGemDependencyScanner>();
        Assert.Equal(["a", "b", "c", "d"], result.Select(d => d.Name));
        AssertContainDependency(result,
            (DependencyType.RubyGem, "a", "1.0", 1, 53),
            (DependencyType.RubyGem, "b", "1.0", 2, 24));
    }

    [Fact]
    public async Task RubyGemDependencies_OptionsWithStringKeysAreNotVersions()
    {
        const string Original = """
            gem "nokogiri", "platforms" => :ruby
            gem "x", "github": "org/x"
            gem "y", "~> 1.0", "require" => false
            gem "z", "~> 2.0", "github":"org/z"
            gem "array", ["~> 3.0"], 'require'=>false
            gem "several", "~> 4.0", ">= 4.0.1", "require".freeze => false
            gem "conditional", ENV["A"] ? "1.0":"2.0"
            """;

        AddFile("Gemfile", Original);
        var result = await GetDependencies<RubyGemDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.RubyGem, "nokogiri", null, 0, 0),
            (DependencyType.RubyGem, "x", null, 0, 0),
            (DependencyType.RubyGem, "y", "~> 1.0", 3, 11),
            (DependencyType.RubyGem, "z", "~> 2.0", 4, 11),
            (DependencyType.RubyGem, "array", "~> 3.0", 5, 16),
            (DependencyType.RubyGem, "several", "~> 4.0, >= 4.0.1", 0, 0),
            (DependencyType.RubyGem, "conditional", null, 0, 0));
        Assert.HasCount(7, result);

        await Assert.Single(result, d => d.Name == "y").UpdateVersionAsync("~> 1.1");
        await Assert.Single(result, d => d.Name == "z").UpdateVersionAsync("~> 2.1");
        await Assert.Single(result, d => d.Name == "array").UpdateVersionAsync("~> 3.1");
        AssertFileContentEqual("Gemfile", Original
            .Replace("~> 1.0", "~> 1.1", StringComparison.Ordinal)
            .Replace("~> 2.0", "~> 2.1", StringComparison.Ordinal)
            .Replace("~> 3.0", "~> 3.1", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Theory]
    [InlineData("<<~'a'", 700_000)]
    [InlineData("x /\\/", 500_000)]
    [InlineData("gem |", 500_000)]
    public async Task RubyGemDependencies_LongLinesAreScannedInLinearTime(string repeatedText, int count)
    {
        var content = "gem 'a', '1.0'\n" + string.Concat(Enumerable.Repeat(repeatedText, count));
        var path = _directory.GetFullPath("Gemfile");

        var result = await DependencyScanner.ScanFileAsync(_directory.FullPath, path, Encoding.UTF8.GetBytes(content), [new RubyGemDependencyScanner()], XunitCancellationToken);

        var dependency = Assert.Single(result);
        Assert.Equal(("a", "1.0"), (dependency.Name, dependency.Version));
    }

    [Fact]
    public async Task RubyGemDependencies_LockFilePlatforms()
    {
        AddFile("Gemfile.lock", """
            GEM
              remote: https://rubygems.org/
              specs:
                nokogiri (1.15.0)
                  racc (~> 1.4)
                nokogiri (1.15.0-arm64-darwin)
                  racc (~> 1.4)
                nokogiri (1.15.0-x86_64-linux)
                  racc (~> 1.4)
                racc (1.7.1)

            PLATFORMS
              arm64-darwin
              x86_64-linux
            """);

        var result = await GetDependencies<RubyGemLockFileDependencyScanner>();
        Assert.HasCount(4, result);
        Assert.Equal(3, result.Count(d => d.Name == "nokogiri" && d.Version == "1.15.0"));
        Assert.Single(result, d => d.Name == "nokogiri" && !d.Metadata.ContainsKey("platform"));
        Assert.Single(result, d => d.Name == "nokogiri" && d.Metadata.TryGetValue("platform", out var platform) && platform is "arm64-darwin");
        Assert.Single(result, d => d.Name == "nokogiri" && d.Metadata.TryGetValue("platform", out var platform) && platform is "x86_64-linux");
        Assert.Single(result, d => d.Name == "racc" && d.Version == "1.7.1");
    }

    [Fact]
    public async Task NpmPackageJsonDependencies()
    {
        const string Original = /*lang=json,strict*/ """
{
  "name": "sample",
  "version": "0.1.0",
  "dependencies": {
    "a": "1.0.0"
  },
  "devDependencies": {
    "b": "1.2.3",
    "c": null
  },
  "peerDependencies": {
    "d": "3.1.4"
  },
  "optionalDependencies": {
    "e": "4.1.5"
  }
}
""";

        const string Expected = /*lang=json,strict*/ """
{
  "name": "sample",
  "version": "0.1.0",
  "dependencies": {
    "a": "2.0.0"
  },
  "devDependencies": {
    "b": "2.0.0",
    "c": null
  },
  "peerDependencies": {
    "d": "2.0.0"
  },
  "optionalDependencies": {
    "e": "2.0.0"
  }
}
""";

        AddFile("package.json", Original);
        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "b", "1.2.3", 0, 0),
            (DependencyType.Npm, "d", "3.1.4", 0, 0),
            (DependencyType.Npm, "e", "4.1.5", 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("package.json", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task NpmPackageJsonDependencies_ProtocolsAndAliases()
    {
        const string Original = /*lang=json,strict*/ """
{
  "dependencies": {
    "a": "1.0.0",
    "b": "npm:real-b@^2.0.0",
    "c": "npm:@scope/real-c@3.0.0",
    "d": "workspace:*",
    "e": "file:../e",
    "f": "link:../f",
    "g": "portal:../g",
    "h": "git+https://github.com/owner/h.git#v1",
    "i": "github:owner/i#v1",
    "j": "https://example.com/j.tgz",
    "k": "owner/k#v1"
  }
}
""";
        const string Expected = /*lang=json,strict*/ """
{
  "dependencies": {
    "a": "4.0.0",
    "b": "npm:real-b@4.0.0",
    "c": "npm:@scope/real-c@4.0.0",
    "d": "workspace:*",
    "e": "file:../e",
    "f": "link:../f",
    "g": "portal:../g",
    "h": "git+https://github.com/owner/h.git#v1",
    "i": "github:owner/i#v1",
    "j": "https://example.com/j.tgz",
    "k": "owner/k#v1"
  }
}
""";

        AddFile("package.json", Original);
        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();
        Assert.HasCount(11, result);
        Assert.True(Assert.Single(result, d => d.Name == "a").VersionLocation!.IsUpdatable);

        var realB = Assert.Single(result, d => d.Name == "real-b");
        Assert.Equal("^2.0.0", realB.Version);
        Assert.Equal("b", realB.Metadata["alias"]);
        Assert.True(realB.VersionLocation!.IsUpdatable);

        var realC = Assert.Single(result, d => d.Name == "@scope/real-c");
        Assert.Equal("3.0.0", realC.Version);
        Assert.Equal("c", realC.Metadata["alias"]);

        foreach (var name in new[] { "d", "e", "f", "g", "h", "i", "j", "k" })
        {
            var dependency = Assert.Single(result, d => d.Name == name);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        }

        await UpdateDependencies(result, "dummy", "4.0.0");
        AssertFileContentEqual("package.json", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task NpmPackageJsonDependencies_PackageManagerOverridesAndResolutions()
    {
        const string Original = /*lang=json,strict*/ """
{
  "packageManager": "yarn@4.1.0",
  "overrides": {
    "foo": "1.0.0",
    "bar": {
      ".": "2.0.0",
      "baz": "3.0.0"
    },
    "@scope/qux@^1.0.0": "4.0.0",
    "ref": "$foo"
  },
  "resolutions": {
    "**/r": "5.0.0",
    "p/@scope/q": "6.0.0",
    "s@npm:1.0.0": "7.0.0"
  },
  "pnpm": {
    "overrides": {
      "m@1>n": "8.0.0",
      "o": "-"
    }
  }
}
""";
        const string Expected = /*lang=json,strict*/ """
{
  "packageManager": "yarn@9.0.0",
  "overrides": {
    "foo": "9.0.0",
    "bar": {
      ".": "9.0.0",
      "baz": "9.0.0"
    },
    "@scope/qux@^1.0.0": "9.0.0",
    "ref": "$foo"
  },
  "resolutions": {
    "**/r": "9.0.0",
    "p/@scope/q": "9.0.0",
    "s@npm:1.0.0": "9.0.0"
  },
  "pnpm": {
    "overrides": {
      "m@1>n": "9.0.0",
      "o": "-"
    }
  }
}
""";
        const string WithHash = /*lang=json,strict*/ """
{
  "packageManager": "pnpm@9.1.0+sha512.abc"
}
""";

        AddFile("package.json", Original);
        AddFile("hash/package.json", WithHash);
        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "yarn", "4.1.0", 0, 0),
            (DependencyType.Npm, "pnpm", "9.1.0", 0, 0),
            (DependencyType.Npm, "foo", "1.0.0", 0, 0),
            (DependencyType.Npm, "bar", "2.0.0", 0, 0),
            (DependencyType.Npm, "baz", "3.0.0", 0, 0),
            (DependencyType.Npm, "@scope/qux", "4.0.0", 0, 0),
            (DependencyType.Npm, "ref", "$foo", 0, 0),
            (DependencyType.Npm, "r", "5.0.0", 0, 0),
            (DependencyType.Npm, "@scope/q", "6.0.0", 0, 0),
            (DependencyType.Npm, "s", "7.0.0", 0, 0),
            (DependencyType.Npm, "n", "8.0.0", 0, 0));
        Assert.HasCount(11, result);

        // Corepack checks the hash, which would not match a new version
        Assert.False(Assert.Single(result, d => d.Name == "pnpm").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "ref").VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "9.0.0");
        AssertFileContentEqual("package.json", Expected, ignoreNewLines: true);
        AssertFileContentEqual("hash/package.json", WithHash, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("package-lock.json")]
    [InlineData("npm-shrinkwrap.json")]
    public async Task NpmPackageLockDependencies(string fileName)
    {
        AddFile(fileName, /*lang=json,strict*/ """
{
  "name": "app",
  "lockfileVersion": 3,
  "packages": {
    "": { "name": "app", "dependencies": { "a": "^1.0.0" } },
    "node_modules/a": { "version": "1.0.0", "resolved": "https://registry.npmjs.org/a/-/a-1.0.0.tgz", "integrity": "sha512-abc" },
    "node_modules/b": { "name": "real-b", "version": "2.0.0" },
    "node_modules/a/node_modules/@scope/c": { "version": "3.0.0" },
    "node_modules/d": { "version": 1 },
    "node_modules/w": { "resolved": "packages/w", "link": true },
    "packages/w": { "name": "w", "version": "0.0.1" }
  }
}
""");

        var result = await GetDependencies<NpmLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "real-b", "2.0.0", 0, 0),
            (DependencyType.Npm, "@scope/c", "3.0.0", 0, 0));
        Assert.HasCount(3, result);
        Assert.Equal("b", Assert.Single(result, d => d.Name == "real-b").Metadata["alias"]);

        // The version is not updatable as the integrity of the package would not match anymore
        Assert.DoesNotContain(result, d => d.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task NpmPackageJsonDependencies_PackageManagerUrl_IsNotUpdatable()
    {
        AddFile("url/package.json", """
            { "packageManager": "yarn@https://example.com/yarn-4.1.0.js" }
            """);
        AddFile("plus/package.json", """
            { "packageManager": "pnpm@https://example.com/pnpm-9.1.0+build.1.tgz" }
            """);
        AddFile("hash/package.json", """
            { "packageManager": "npm@https://example.com/npm-10.5.0.tgz#sha224.0123abcd" }
            """);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.Npm, "yarn", "https://example.com/yarn-4.1.0.js", 0, 0),
            (DependencyType.Npm, "pnpm", "https://example.com/pnpm-9.1.0+build.1.tgz", 0, 0),
            (DependencyType.Npm, "npm", "https://example.com/npm-10.5.0.tgz#sha224.0123abcd", 0, 0));
        Assert.All(result, dependency => Assert.False(dependency.VersionLocation!.IsUpdatable));
    }

    [Fact]
    public async Task NpmPackageLockV1Dependencies()
    {
        AddFile("package-lock.json", /*lang=json,strict*/ """
{
  "name": "app",
  "version": "1.0.0",
  "lockfileVersion": 1,
  "requires": true,
  "dependencies": {
    "a": {
      "version": "1.0.0",
      "resolved": "https://registry.npmjs.org/a/-/a-1.0.0.tgz",
      "integrity": "sha512-abc",
      "dependencies": {
        "@scope/c": { "version": "3.0.0" }
      }
    },
    "b": { "version": "npm:real-b@2.0.0" },
    "d": { "version": 1 },
    "w": { "version": "file:packages/w" }
  }
}
""");

        var result = await GetDependencies<NpmLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "real-b", "2.0.0", 0, 0),
            (DependencyType.Npm, "@scope/c", "3.0.0", 0, 0));
        Assert.HasCount(3, result);
        Assert.Equal("b", Assert.Single(result, d => d.Name == "real-b").Metadata["alias"]);
        Assert.DoesNotContain(result, d => d.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task PnpmLockV9Dependencies()
    {
        AddFile("pnpm-lock.yaml", """
lockfileVersion: '9.0'

importers:
  .:
    dependencies:
      a:
        specifier: ^1.0.0
        version: 1.0.0(react@18.0.0)
      w:
        specifier: workspace:*
        version: link:packages/w

packages:
  a@1.0.0:
    resolution: {integrity: sha512-abc}
    peerDependencies:
      react: '*'
  '@scope/c@3.0.0':
    resolution: {integrity: sha512-def}
  react@18.0.0:
    resolution: {integrity: sha512-ghi}
  tar@https://example.com/tar.tgz:
    resolution: {tarball: https://example.com/tar.tgz}
    version: 4.0.0
  local@file:../local:
    resolution: {directory: ../local, type: directory}
    version: 5.0.0

snapshots:
  a@1.0.0(react@18.0.0):
    dependencies:
      react: 18.0.0
  '@scope/c@3.0.0': {}
  react@18.0.0: {}
""");

        var result = await GetDependencies<PnpmLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "@scope/c", "3.0.0", 0, 0),
            (DependencyType.Npm, "react", "18.0.0", 0, 0),
            (DependencyType.Npm, "tar", "4.0.0", 0, 0));
        Assert.HasCount(4, result);
        Assert.DoesNotContain(result, d => d.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task PnpmLockV6Dependencies()
    {
        AddFile("pnpm-lock.yaml", """
lockfileVersion: '6.0'

dependencies:
  a:
    specifier: ^1.0.0
    version: 1.0.0(react@17.0.0)

packages:
  /a@1.0.0(react@17.0.0):
    resolution: {integrity: sha512-abc}
  /a@1.0.0(react@18.0.0):
    resolution: {integrity: sha512-abc}
  /@scope/c@3.0.0:
    resolution: {integrity: sha512-def}
  github.com/user/repo/abc123:
    resolution: {tarball: https://codeload.github.com/user/repo/tar.gz/abc123}
    name: from-git
    version: 6.0.0
""");

        var result = await GetDependencies<PnpmLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "@scope/c", "3.0.0", 0, 0),
            (DependencyType.Npm, "from-git", "6.0.0", 0, 0));
        Assert.HasCount(3, result);
    }

    [Fact]
    public async Task PnpmLockV5Dependencies()
    {
        AddFile("pnpm-lock.yaml", """
lockfileVersion: 5.4

specifiers:
  a: ^1.0.0

dependencies:
  a: 1.0.0_react@17.0.0

packages:
  /a/1.0.0_react@17.0.0:
    resolution: {integrity: sha512-abc}
  /@scope/c/3.0.0:
    resolution: {integrity: sha512-def}
  /my_pkg/2.0.0:
    resolution: {integrity: sha512-ghi}
""");

        var result = await GetDependencies<PnpmLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "@scope/c", "3.0.0", 0, 0),
            (DependencyType.Npm, "my_pkg", "2.0.0", 0, 0));
        Assert.HasCount(3, result);
    }

    [Fact]
    public async Task YarnClassicLockDependencies()
    {
        AddFile("yarn.lock", """
# THIS IS AN AUTOGENERATED FILE. DO NOT EDIT THIS FILE DIRECTLY.
# yarn lockfile v1


"@scope/c@^3.0.0", "@scope/c@^3.0.1":
  version "3.0.1"
  resolved "https://registry.yarnpkg.com/@scope/c/-/c-3.0.1.tgz#abc"
  integrity sha512-abc
  dependencies:
    a "^1.0.0"

a@^1.0.0:
  version "1.0.0"
  resolved "https://registry.yarnpkg.com/a/-/a-1.0.0.tgz#def"

b@npm:real-b@^2.0.0:
  version "2.0.0"

"local@file:../local":
  version "5.0.0"

"git-dep@git+https://github.com/user/repo.git#abc123":
  version "6.0.0"
""");

        var result = await GetDependencies<YarnLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "@scope/c", "3.0.1", 0, 0),
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "real-b", "2.0.0", 0, 0),
            (DependencyType.Npm, "git-dep", "6.0.0", 0, 0));
        Assert.HasCount(4, result);
        Assert.Equal("b", Assert.Single(result, d => d.Name == "real-b").Metadata["alias"]);
        Assert.DoesNotContain(result, d => d.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task YarnBerryLockDependencies()
    {
        AddFile("yarn.lock", """
# This file is generated by running "yarn install" inside your project.
# Manual changes might be lost - proceed with caution!

__metadata:
  version: 8
  cacheKey: 10c0

"@scope/c@npm:^3.0.0, @scope/c@npm:^3.0.1":
  version: 3.0.1
  resolution: "@scope/c@npm:3.0.1"
  checksum: 10c0/abc
  languageName: node
  linkType: hard

"a@npm:^1.0.0":
  version: 1.0.0
  resolution: "a@npm:1.0.0"
  languageName: node
  linkType: hard

"b@npm:real-b@^2.0.0":
  version: 2.0.0
  resolution: "real-b@npm:2.0.0"
  languageName: node
  linkType: hard

"app@workspace:.":
  version: 0.0.0-use.local
  resolution: "app@workspace:."
  languageName: unknown
  linkType: soft

"resolve@patch:resolve@npm%3A^1.0.0#~builtin<compat/resolve>":
  version: 1.22.1
  resolution: "resolve@patch:resolve@npm%3A1.22.1#~builtin<compat/resolve>::version=1.22.1&hash=c3c19d"
  languageName: node
  linkType: hard

"git-dep@https://github.com/user/repo.git#commit=abc123":
  version: 6.0.0
  resolution: "git-dep@https://github.com/user/repo.git#commit=abc123"
  languageName: node
  linkType: hard

"@acme/ui@npm:^1.0.0":
  version: 1.2.3
  resolution: "@acme/ui@npm:1.2.3::__archiveUrl=https%3A%2F%2Fnpm.pkg.github.com%2Fdownload%2F%40acme%2Fui%2F1.2.3%2Fabc"
  languageName: node
  linkType: hard

"renamed@npm:@acme/icons@^2.0.0":
  version: 2.0.1
  resolution: "@acme/icons@npm:2.0.1::__archiveUrl=https%3A%2F%2Fnpm.pkg.github.com%2Fdownload%2F%40acme%2Ficons%2F2.0.1%2Fabc"
  languageName: node
  linkType: hard
""");

        var result = await GetDependencies<YarnLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "@scope/c", "3.0.1", 0, 0),
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "real-b", "2.0.0", 0, 0),
            (DependencyType.Npm, "git-dep", "6.0.0", 0, 0),
            (DependencyType.Npm, "@acme/ui", "1.2.3", 0, 0),
            (DependencyType.Npm, "@acme/icons", "2.0.1", 0, 0));
        Assert.HasCount(6, result);
        Assert.Equal("b", Assert.Single(result, d => d.Name == "real-b").Metadata["alias"]);
        Assert.Equal("renamed", Assert.Single(result, d => d.Name == "@acme/icons").Metadata["alias"]);
        Assert.DoesNotContain("alias", Assert.Single(result, d => d.Name == "a").Metadata);
    }

    [Fact]
    public async Task BunLockDependencies()
    {
        AddFile("bun.lock", """
{
  "lockfileVersion": 1,
  "workspaces": {
    "": {
      "name": "app",
      "dependencies": {
        "a": "^1.0.0",
      },
    },
  },
  "packages": {
    "a": ["a@1.0.0", "", { "dependencies": { "@scope/c": "^3.0.0" } }, "sha512-abc"],
    "@scope/c": ["@scope/c@3.0.0", "", {}, "sha512-def"],
    "a/@scope/c": ["@scope/c@3.1.0", "", {}, "sha512-ghi"],
    "b": ["real-b@2.0.0", "", {}, "sha512-jkl"],
    "w": ["w@workspace:packages/w"],
    "git-dep": ["git-dep@github:user/repo#abc123", {}, "user-repo-abc123"],
  }
}
""");

        var result = await GetDependencies<BunLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.Npm, "a", "1.0.0", 0, 0),
            (DependencyType.Npm, "@scope/c", "3.0.0", 0, 0),
            (DependencyType.Npm, "@scope/c", "3.1.0", 0, 0),
            (DependencyType.Npm, "real-b", "2.0.0", 0, 0));
        Assert.HasCount(4, result);
        Assert.Equal("b", Assert.Single(result, d => d.Name == "real-b").Metadata["alias"]);
        Assert.DoesNotContain(result, d => d.Name == "@scope/c" && d.Metadata.ContainsKey("alias"));
        Assert.DoesNotContain(result, d => d.VersionLocation!.IsUpdatable);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public async Task NpmPackageJsonDependencies_Encodings(string encodingName)
    {
        Encoding encoding = encodingName switch
        {
            "utf-8" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            "utf-8-bom" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            "utf-16le" => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
            _ => new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
        };

        const string Content = /*lang=json,strict*/ """
{
  "dependencies": {
    "a": "1.0.0"
  }
}
""";
        const string Expected = /*lang=json,strict*/ """
{
  "dependencies": {
    "a": "2.0.0"
  }
}
""";
        AddFile("package.json", [.. encoding.GetPreamble(), .. encoding.GetBytes(Content)]);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();
        AssertContainDependency(result, (DependencyType.Npm, "a", "1.0.0", 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("package.json", Expected, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("""{"dependencies":{"a":"1.0.0","a":"2.0.0"}}""")]
    [InlineData("""{"dependencies":{"a":"1.0.0"},"dependencies":{"b":"2.0.0"}}""")]
    [InlineData("""{"dependencies":{"a":"\uD800"}}""")]
    public async Task NpmPackageJsonDependencies_MalformedJson_IsSkipped(string content)
    {
        AddFile("package.json", content);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task NpmPackageJsonDependencies_InvalidUtf8_IsSkipped()
    {
        AddFile("package.json", [.. """{"dependencies":{"a":"1.0."""u8, 0xE9, .. "\"}}"u8]);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();

        Assert.Empty(result);
    }

    [Theory]
    [InlineData("""{"name":"x","version":"1.0.0","scripts":{"a":"1","a":"2"},"dependencies":{"lodash":"1.0.0"}}""", """{"name":"x","version":"1.0.0","scripts":{"a":"1","a":"2"},"dependencies":{"lodash":"2.0.0"}}""")]
    [InlineData("""{"x":1,"x":{"y":1},"dependencies":{"lodash":"1.0.0"}}""", """{"x":1,"x":{"y":1},"dependencies":{"lodash":"2.0.0"}}""")]
    public async Task NpmPackageJsonDependencies_UnrelatedDuplicateKey(string content, string expected)
    {
        AddFile("package.json", content);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();

        var dependency = Assert.Single(result);
        Assert.Equal("lodash", dependency.Name);
        Assert.Equal("1.0.0", dependency.Version);

        await dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken);
        AssertFileContentEqual("package.json", expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task NpmPackageJsonDependencies_PnpmOverridesWithRanges()
    {
        AddFile("package.json", """
            {
              "pnpm": {
                "overrides": {
                  "axios@>=0.8.1 <0.28.0": "1.0.0",
                  "x@>2": "1.0.0",
                  "@scope/a@>=1 <2": "1.0.0",
                  "y@^1 || >3": "1.0.0",
                  "z@1||>3": "1.0.0",
                  "foo@1>bar@^2": "1.0.0",
                  "foo@>2>baz@>2": "1.0.0",
                  "@scope/parent>@scope/child": "1.0.0"
                }
              }
            }
            """);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();

        Assert.Equal(["@scope/a", "@scope/child", "axios", "bar", "baz", "x", "y", "z"], result.Select(dependency => dependency.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("""{ "catalog": { "react": "^18.3.1" }, "catalogs": { "testing": { "jest": "30.0.0", "alias": "npm:package@1.0.0" } } }""", """{ "catalog": { "react": "2.0.0" }, "catalogs": { "testing": { "jest": "2.0.0", "alias": "npm:package@2.0.0" } } }""")]
    [InlineData("""{ "workspaces": { "packages": ["packages/*"], "catalog": { "react": "^18.3.1" }, "catalogs": { "testing": { "jest": "30.0.0", "alias": "npm:package@1.0.0" } } } }""", """{ "workspaces": { "packages": ["packages/*"], "catalog": { "react": "2.0.0" }, "catalogs": { "testing": { "jest": "2.0.0", "alias": "npm:package@2.0.0" } } } }""")]
    public async Task NpmPackageJsonDependencies_Catalogs(string content, string expected)
    {
        AddFile("package.json", content);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.Npm, "react", "^18.3.1", 0, 0),
            (DependencyType.Npm, "jest", "30.0.0", 0, 0),
            (DependencyType.Npm, "package", "1.0.0", 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("package.json", expected, ignoreNewLines: false);
    }

    [Theory]
    [InlineData("""{ "workspaces": ["packages/*"], "catalog": [], "catalogs": { "a": "1.0.0" }, "dependencies": { "react": "catalog:" } }""")]
    [InlineData("""{ "catalog": "1.0.0", "catalogs": [], "dependencies": { "react": "catalog:" } }""")]
    public async Task NpmPackageJsonDependencies_InvalidCatalogs(string content)
    {
        AddFile("package.json", content);

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>();

        var dependency = Assert.Single(result);
        Assert.Equal("catalog:", dependency.Version);
        Assert.False(dependency.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task PnpmWorkspaceDependencies()
    {
        AddFile("pnpm-workspace.yaml", """
            packages: [packages/*]
            catalog:
              react: ^18.3.1
              aliased: npm:package@1.0.0
            catalogs:
              testing:
                jest: "30.0.0"
                local: workspace:*
            overrides:
              "lodash@<2.1.0": "^2.1.0"
              "axios@>=0.8.1 <0.28.0": '>=0.28.0'
              "foo@1>bar@^2": 3.0.0
              removed: "-"
              react: $react
            """);

        var result = await GetDependencies<PnpmWorkspaceDependencyScanner>();

        Assert.HasCount(8, result);
        AssertContainDependency(result,
            (DependencyType.Npm, "react", "^18.3.1", 3, 10),
            (DependencyType.Npm, "package", "1.0.0", 4, 24),
            (DependencyType.Npm, "jest", "30.0.0", 7, 12),
            (DependencyType.Npm, "local", "workspace:*", 0, 0),
            (DependencyType.Npm, "lodash", "^2.1.0", 10, 21),
            (DependencyType.Npm, "axios", ">=0.28.0", 11, 29),
            (DependencyType.Npm, "bar", "3.0.0", 12, 19),
            (DependencyType.Npm, "react", "$react", 0, 0));
        Assert.Equal("aliased", Assert.Single(result, dependency => dependency.Name == "package").Metadata["alias"]);
        Assert.All(result.Where(dependency => dependency.Version is "workspace:*" or "$react"), dependency => Assert.False(dependency.VersionLocation!.IsUpdatable));

        await UpdateDependencies(result, "dummy", "9.0.0");
        AssertFileContentEqual("pnpm-workspace.yaml", """
            packages: [packages/*]
            catalog:
              react: 9.0.0
              aliased: npm:package@9.0.0
            catalogs:
              testing:
                jest: "9.0.0"
                local: workspace:*
            overrides:
              "lodash@<2.1.0": "9.0.0"
              "axios@>=0.8.1 <0.28.0": '9.0.0'
              "foo@1>bar@^2": 9.0.0
              removed: "-"
              react: $react
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task PnpmWorkspaceDependencies_SharedVersions()
    {
        const string Original = """
            catalog:
              react: &reactVersion ^18.3.1
              react-dom: *reactVersion
              first: &package npm:package@1.0.0
              second: *package
            catalogs:
              testing: &testing
                jest: 30.0.0
              integration: *testing
            overrides:
              react: *reactVersion
              "scheduler@1": *reactVersion
            """;

        AddFile("pnpm-workspace.yaml", Original);
        var result = await GetDependencies<PnpmWorkspaceDependencyScanner>();

        Assert.HasCount(7, result);
        AssertContainDependency(result,
            (DependencyType.Npm, "react", "^18.3.1", 2, 24),
            (DependencyType.Npm, "react-dom", "^18.3.1", 2, 24),
            (DependencyType.Npm, "scheduler", "^18.3.1", 2, 24),
            (DependencyType.Npm, "package", "1.0.0", 4, 31),
            (DependencyType.Npm, "jest", "30.0.0", 8, 11));
        Assert.Equal(2, result.Count(dependency => dependency.Name == "react"));
        Assert.Equal(["first", "second"], result.Where(dependency => dependency.Name == "package").Select(dependency => (string)dependency.Metadata["alias"]!).Order(StringComparer.Ordinal).ToArray());

        // The anchor holds the version of all its packages
        await result.First(dependency => dependency.Name == "react").UpdateVersionAsync("^19.0.0", XunitCancellationToken);
        AssertFileContentEqual("pnpm-workspace.yaml", Original.Replace("^18.3.1", "^19.0.0", StringComparison.Ordinal), ignoreNewLines: false);
        await Assert.Single(result, dependency => dependency.Name == "react-dom").UpdateVersionAsync("^19.10.0", XunitCancellationToken);
        AssertFileContentEqual("pnpm-workspace.yaml", Original.Replace("^18.3.1", "^19.10.0", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Theory]
    [InlineData("packages: [a]")]
    [InlineData("catalog: 1.0.0")]
    [InlineData("catalogs: [a, b]")]
    [InlineData("catalogs: { a: 1.0.0 }")]
    [InlineData("overrides: { a: [1.0.0] }")]
    [InlineData("- catalog: { a: 1.0.0 }")]
    [InlineData("")]
    public async Task PnpmWorkspaceDependencies_NothingToReport(string content)
    {
        AddFile("pnpm-workspace.yaml", content);

        Assert.Empty(await GetDependencies<PnpmWorkspaceDependencyScanner>());
    }

    [Theory]
    [InlineData("http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd")]
    [InlineData("http://schemas.microsoft.com/packaging/2011/08/nuspec.xsd")]
    [InlineData("http://schemas.microsoft.com/packaging/2011/10/nuspec.xsd")]
    [InlineData("http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd")]
    [InlineData("http://schemas.microsoft.com/packaging/2013/01/nuspec.xsd")]
    [InlineData("http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd")]
    public async Task NuSpecDependencies(string xmlns)
    {
        var original = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="{xmlns}">
                <metadata>
                    <id>sample</id>
                    <version>1.0.0</version>
                    <authors>Microsoft</authors>
                    <dependencies>
                        <dependency id="another-package" version="3.0.0" />
                        <dependency id="yet-another-package" version="1.0.0" />
                    </dependencies>
                </metadata>
            </package>
            """;

        var expected = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="{xmlns}">
                <metadata>
                    <id>sample</id>
                    <version>1.0.0</version>
                    <authors>Microsoft</authors>
                    <dependencies>
                        <dependency id="dummy1" version="2.0.0" />
                        <dependency id="dummy2" version="2.0.0" />
                    </dependencies>
                </metadata>
            </package>
            """;

        AddFile("test.nuspec", original);
        var result = await GetDependencies<NuSpecDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.NuGet, "another-package", "3.0.0", 8, 46),
            (DependencyType.NuGet, "yet-another-package", "1.0.0", 9, 50));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.nuspec", expected, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" xmlns=\"urn:unknown\"")]
    public async Task NuSpecDependencies_AnyRootNamespace(string xmlns)
    {
        var original = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package{xmlns}>
                <metadata>
                    <id>sample</id>
                    <dependencies>
                        <dependency id="another-package" version="3.0.0" />
                    </dependencies>
                </metadata>
            </package>
            """;

        var expected = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package{xmlns}>
                <metadata>
                    <id>sample</id>
                    <dependencies>
                        <dependency id="dummy1" version="2.0.0" />
                    </dependencies>
                </metadata>
            </package>
            """;

        AddFile("test.nuspec", original);
        var result = await GetDependencies<NuSpecDependencyScanner>();
        AssertContainDependency(result, (DependencyType.NuGet, "another-package", "3.0.0", 6, 46));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.nuspec", expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task NuSpecDependencies_ReplacementTokensAreNotUpdatable()
    {
        const string Original = """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                <metadata>
                    <dependencies>
                        <dependency id="PackageA" version="$version$" />
                        <dependency id="PackageB" version="[$version$]" />
                        <dependency id="PackageC" version="1.0.0" />
                        <dependency id="$id$" version="1.0.0" />
                    </dependencies>
                </metadata>
            </package>
            """;

        const string Expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                <metadata>
                    <dependencies>
                        <dependency id="dummy1" version="$version$" />
                        <dependency id="dummy2" version="[$version$]" />
                        <dependency id="dummy3" version="2.0.0" />
                        <dependency id="$id$" version="2.0.0" />
                    </dependencies>
                </metadata>
            </package>
            """;

        AddFile("test.nuspec", Original);
        var result = await GetDependencies<NuSpecDependencyScanner>();
        Assert.HasCount(4, result);
        Assert.False(Assert.Single(result, d => d.Name == "$id$").NameLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "PackageA" && d.Version == "$version$").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "PackageB" && d.Version == "[$version$]").VersionLocation!.IsUpdatable);
        Assert.True(Assert.Single(result, d => d.Name == "PackageC" && d.Version == "1.0.0").VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.nuspec", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task NuSpecDependencies_WithoutVersion()
    {
        AddFile("test.nuspec", """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                <metadata>
                    <dependencies>
                        <dependency id="PackageA" />
                        <dependency id="PackageB" version="" />
                        <dependency version="1.0.0" />
                    </dependencies>
                </metadata>
            </package>
            """);

        var result = await GetDependencies<NuSpecDependencyScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "PackageA", null, 0, 0),
            (DependencyType.NuGet, "PackageB", null, 0, 0));
        Assert.All(result, d =>
        {
            Assert.Null(d.VersionLocation);
            Assert.True(d.NameLocation!.IsUpdatable);
        });
    }

    [Fact]
    public async Task MsBuildReferencesDependencies()
    {
        const string Original = """
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <RootNamespace>Sample</RootNamespace>
  </PropertyGroup>

  <ItemGroup>
      <PackageVersion Include="PackageA" Version="1.0.0" />
  </ItemGroup>

  <!-- Comment -->
  <ItemGroup>
    <PackageReference Include="TestPackage" Version="4.2.1" />
    <PackageReference Include="PackageA" VersionOverride="1.2.1" />
    <PackageDownload Include="PackageC" Version="1.2.2" />
    <GlobalPackageReference Include="PackageD" Version="1.2.3" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="ProjectA.csproj" />
    <PackageReference Include="PackageE" />
  </ItemGroup>
</Project>
""";
        const string Expected = """
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <RootNamespace>Sample</RootNamespace>
  </PropertyGroup>

  <ItemGroup>
      <PackageVersion Include="dummy1" Version="2.0.0" />
  </ItemGroup>

  <!-- Comment -->
  <ItemGroup>
    <PackageReference Include="dummy2" Version="2.0.0" />
    <PackageReference Include="dummy3" VersionOverride="2.0.0" />
    <PackageDownload Include="dummy4" Version="2.0.0" />
    <GlobalPackageReference Include="dummy5" Version="2.0.0" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="dummy6" />
    <PackageReference Include="dummy7" />
  </ItemGroup>
</Project>
""";

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.NuGet, "PackageA", "1.0.0", 8, 42),
            (DependencyType.NuGet, "PackageA", "1.2.1", 14, 42),
            (DependencyType.NuGet, "TestPackage", "4.2.1", 13, 45),
            (DependencyType.NuGet, "PackageC", "1.2.2", 15, 41),
            (DependencyType.NuGet, "PackageD", "1.2.3", 16, 48),
            (DependencyType.MSBuildProjectReference, "ProjectA.csproj", null, 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("test.fsproj")]
    [InlineData("test.vbproj")]
    [InlineData("build.proj")]
    [InlineData("Setup.wixproj")]
    [InlineData("Database.sqlproj")]
    [InlineData("App.esproj")]
    [InlineData("Native.vcxproj")]
    [InlineData("Test.CSPROJ")]
    public async Task MsBuildReferencesDependencies_ProjectFileExtensions(string fileName)
    {
        AddFile(fileName, """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="TestPackage" Version="4.2.1" />
              </ItemGroup>
            </Project>
            """);

        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();

        AssertContainDependency(result, (DependencyType.NuGet, "TestPackage", "4.2.1", 3, 45));
    }

    [Theory]
    [InlineData("project.pbxproj")]
    [InlineData("Setup.vdproj")]
    public async Task MsBuildReferencesDependencies_NonMsBuildProjectFileExtensions(string fileName)
    {
        AddFile(fileName, """
            <Project>
              <ItemGroup>
                <PackageReference Include="TestPackage" Version="4.2.1" />
              </ItemGroup>
            </Project>
            """);

        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task MsBuildReferencesDependencies_ItemTypesAndMetadataNamesAreCaseInsensitive()
    {
        const string Original = """
            <Project>
              <PropertyGroup>
                <targetframework>net8.0</targetframework>
              </PropertyGroup>
              <ItemGroup>
                <packagereference Include="PackageA" version="1.0.0" />
                <PACKAGEVERSION Include="PackageB" VERSION="1.0.1" />
                <PackageReference Include="PackageC" versionoverride="1.0.2" />
                <PackageReference Include="PackageD">
                  <version>1.0.3</version>
                </PackageReference>
                <projectreference Include="ProjectA.csproj" />
              </ItemGroup>
            </Project>
            """;
        const string Expected = """
            <Project>
              <PropertyGroup>
                <targetframework>net10.0</targetframework>
              </PropertyGroup>
              <ItemGroup>
                <packagereference Include="dummy1" version="2.0.0" />
                <PACKAGEVERSION Include="dummy2" VERSION="2.0.0" />
                <PackageReference Include="dummy3" versionoverride="2.0.0" />
                <PackageReference Include="dummy4">
                  <version>2.0.0</version>
                </PackageReference>
                <projectreference Include="dummy5" />
              </ItemGroup>
            </Project>
            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.HasCount(6, result);
        AssertContainDependency(result,
            (DependencyType.DotNetTargetFramework, null, "net8.0", 3, 0),
            (DependencyType.NuGet, "PackageA", "1.0.0", 6, 0),
            (DependencyType.NuGet, "PackageB", "1.0.1", 7, 0),
            (DependencyType.NuGet, "PackageC", "1.0.2", 8, 0),
            (DependencyType.NuGet, "PackageD", "1.0.3", 10, 0),
            (DependencyType.MSBuildProjectReference, "ProjectA.csproj", null, 0, 0));

        foreach (var dependency in result.Where(d => d.Type == DependencyType.DotNetTargetFramework))
        {
            await dependency.UpdateVersionAsync("net10.0");
        }

        await UpdateDependencies(result.Where(d => d.Type != DependencyType.DotNetTargetFramework), "dummy", "2.0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task MsBuildReferencesDependencies_ValuesAreTrimmedAndIncludeIsSplit()
    {
        const string Original = """
            <Project>
              <ItemGroup>
                <PackageReference Include=" PackageA " Version=" 1.0.0 " />
                <PackageReference Include="PackageB;PackageC" Version="1.0.1" />
                <PackageVersion Include="PackageD ; PackageE" Version="1.0.2" />
                <PackageReference Include="PackageF">
                  <Version>
                    1.0.3
                  </Version>
                </PackageReference>
                <ProjectReference Include="ProjectA.csproj;ProjectB.csproj" />
              </ItemGroup>
            </Project>
            """;
        const string Expected = """
            <Project>
              <ItemGroup>
                <PackageReference Include=" dummy1 " Version=" 2.0.0 " />
                <PackageReference Include="dummy2;dummy3" Version="1.0.1" />
                <PackageVersion Include="dummy4 ; dummy5" Version="1.0.2" />
                <PackageReference Include="dummy6">
                  <Version>
                    2.0.0
                  </Version>
                </PackageReference>
                <ProjectReference Include="dummy7;dummy8" />
              </ItemGroup>
            </Project>
            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.HasCount(8, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "PackageA", "1.0.0", 3, 45),
            (DependencyType.NuGet, "PackageB", "1.0.1", 0, 0),
            (DependencyType.NuGet, "PackageC", "1.0.1", 0, 0),
            (DependencyType.NuGet, "PackageD", "1.0.2", 0, 0),
            (DependencyType.NuGet, "PackageE", "1.0.2", 0, 0),
            (DependencyType.NuGet, "PackageF", "1.0.3", 0, 0),
            (DependencyType.MSBuildProjectReference, "ProjectA.csproj", null, 0, 0),
            (DependencyType.MSBuildProjectReference, "ProjectB.csproj", null, 0, 0));

        // Updating the version shared by several items would also update the other items
        Assert.All(result.Where(d => d.Name is "PackageB" or "PackageC" or "PackageD" or "PackageE"), d => Assert.False(d.VersionLocation!.IsUpdatable));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task MsBuildReferencesDependencies_UpdateItems()
    {
        const string Original = """
            <Project>
              <ItemGroup>
                <PackageReference Update="PackageA" Version="1.0.0" />
                <PackageVersion Update="PackageB" Version="1.0.1" />
                <PackageDownload Update="PackageC" Version="1.0.2" />
                <GlobalPackageReference Update="PackageD" Version="1.0.3" />
                <PackageReference Update="PackageE">
                  <Version>1.0.4</Version>
                </PackageReference>
              </ItemGroup>
            </Project>
            """;
        const string Expected = """
            <Project>
              <ItemGroup>
                <PackageReference Update="dummy1" Version="2.0.0" />
                <PackageVersion Update="dummy2" Version="2.0.0" />
                <PackageDownload Update="dummy3" Version="2.0.0" />
                <GlobalPackageReference Update="dummy4" Version="2.0.0" />
                <PackageReference Update="dummy5">
                  <Version>2.0.0</Version>
                </PackageReference>
              </ItemGroup>
            </Project>
            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.HasCount(5, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "PackageA", "1.0.0", 3, 41),
            (DependencyType.NuGet, "PackageB", "1.0.1", 4, 39),
            (DependencyType.NuGet, "PackageC", "1.0.2", 5, 40),
            (DependencyType.NuGet, "PackageD", "1.0.3", 6, 47),
            (DependencyType.NuGet, "PackageE", "1.0.4", 8, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task MsBuildReferencesDependencies_PackageDownloadAndDotNetCliToolReference()
    {
        AddFile("test.csproj", """
            <Project>
              <ItemGroup>
                <DotNetCliToolReference Include="dotnet-xunit" Version="2.3.1" />
                <PackageDownload Include="A" Version="[1.0.0]" />
                <PackageDownload Include="B" Version="[1.0.0];[2.0.0]" />
                <PackageDownload Include="C">
                  <Version>
                    [3.0.0];
                    [4.0.0]
                  </Version>
                </PackageDownload>
                <PackageDownload Include="D;E" Version="[5.0.0];[6.0.0]" />
                <PackageDownload Include="F" />
              </ItemGroup>
            </Project>
            """);

        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();

        Assert.HasCount(11, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "dotnet-xunit", "2.3.1", 0, 0),
            (DependencyType.NuGet, "A", "[1.0.0]", 0, 0),
            (DependencyType.NuGet, "B", "[1.0.0]", 0, 0),
            (DependencyType.NuGet, "B", "[2.0.0]", 0, 0),
            (DependencyType.NuGet, "C", "[3.0.0]", 0, 0),
            (DependencyType.NuGet, "C", "[4.0.0]", 0, 0),
            (DependencyType.NuGet, "D", "[5.0.0]", 0, 0),
            (DependencyType.NuGet, "D", "[6.0.0]", 0, 0),
            (DependencyType.NuGet, "E", "[5.0.0]", 0, 0),
            (DependencyType.NuGet, "E", "[6.0.0]", 0, 0),
            (DependencyType.NuGet, "F", null, 0, 0));
        Assert.All(result.Where(dependency => dependency.Name is "D" or "E"), dependency => Assert.False(dependency.VersionLocation!.IsUpdatable));

        foreach (var dependency in result.Where(dependency => dependency.VersionLocation is { IsUpdatable: true }))
        {
            await dependency.UpdateVersionAsync(dependency.Version!.Replace(".0.0", ".10.0", StringComparison.Ordinal).Replace("2.3.1", "2.4.0", StringComparison.Ordinal), XunitCancellationToken);
        }

        AssertFileContentEqual("test.csproj", """
            <Project>
              <ItemGroup>
                <DotNetCliToolReference Include="dotnet-xunit" Version="2.4.0" />
                <PackageDownload Include="A" Version="[1.10.0]" />
                <PackageDownload Include="B" Version="[1.10.0];[2.10.0]" />
                <PackageDownload Include="C">
                  <Version>
                    [3.10.0];
                    [4.10.0]
                  </Version>
                </PackageDownload>
                <PackageDownload Include="D;E" Version="[5.0.0];[6.0.0]" />
                <PackageDownload Include="F" />
              </ItemGroup>
            </Project>
            """, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("1.0<!-- comment -->")]
    [InlineData("<![CDATA[1.0]]>")]
    [InlineData("<?pi data?>1.0")]
    public async Task MsBuildReferencesDependencies_VersionWithNonTextContent_IsNotUpdatable(string version)
    {
        AddFile("test.csproj", $"""<Project><PropertyGroup><P>{version}</P></PropertyGroup><ItemGroup><PackageReference Include="A"><Version>{version}</Version></PackageReference><PackageReference Include="B" Version="$(P)" /></ItemGroup></Project>""");

        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();

        Assert.HasCount(2, result);
        Assert.All(result, dependency =>
        {
            Assert.Equal("1.0", dependency.Version);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        });
    }

    [Fact]
    public async Task MsBuildReferencesDependencies_MsBuildExpressionsAreNotUpdatable()
    {
        const string Original = """
            <Project>
              <PropertyGroup>
                <TargetFramework>$(DefaultTargetFramework)</TargetFramework>
                <TargetFrameworks>$(TargetFrameworks);net48</TargetFrameworks>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="PackageA" Version="$(XunitVersion)" />
                <PackageReference Include="PackageB" Version="1.0.$(Patch)" />
                <PackageReference Include="PackageC" VersionOverride="$(PackageCVersion)" />
                <PackageReference Include="PackageD">
                  <Version>$(PackageDVersion)</Version>
                </PackageReference>
                <PackageReference Include="$(PackageEName)" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """;
        const string Expected = """
            <Project>
              <PropertyGroup>
                <TargetFramework>$(DefaultTargetFramework)</TargetFramework>
                <TargetFrameworks>$(TargetFrameworks);2.0.0</TargetFrameworks>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="dummy1" Version="$(XunitVersion)" />
                <PackageReference Include="dummy2" Version="1.0.$(Patch)" />
                <PackageReference Include="dummy3" VersionOverride="$(PackageCVersion)" />
                <PackageReference Include="dummy4">
                  <Version>$(PackageDVersion)</Version>
                </PackageReference>
                <PackageReference Include="$(PackageEName)" Version="2.0.0" />
              </ItemGroup>
            </Project>
            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.HasCount(8, result);
        Assert.False(Assert.Single(result, d => d.Name == "$(PackageEName)" && d.Version == "1.0.0").NameLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "PackageA" && d.Version == "$(XunitVersion)").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "PackageB" && d.Version == "1.0.$(Patch)").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "PackageC" && d.Version == "$(PackageCVersion)").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "PackageD" && d.Version == "$(PackageDVersion)").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Type == DependencyType.DotNetTargetFramework && d.Version == "$(DefaultTargetFramework)").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Type == DependencyType.DotNetTargetFramework && d.Version == "$(TargetFrameworks)").VersionLocation!.IsUpdatable);
        Assert.True(Assert.Single(result, d => d.Type == DependencyType.DotNetTargetFramework && d.Version == "net48").VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task MsBuildReferencesDependencies_PropertiesAreResolved()
    {
        const string Original = """
            <Project Sdk="Contoso.Sdk/$(ContosoSdkVersion)">
              <PropertyGroup>
                <DefaultTargetFramework>net10.0</DefaultTargetFramework>
                <TargetFramework>$(DefaultTargetFramework)</TargetFramework>
                <xunitversion> 2.9.3 </xunitversion>
                <ContosoSdkVersion>1.0.0</ContosoSdkVersion>
                <Major>3</Major>
                <ConditionalVersion Condition="'$(ConditionalVersion)' == ''">4.0.0</ConditionalVersion>
                <TwiceVersion>5.0.0</TwiceVersion>
                <TwiceVersion>5.1.0</TwiceVersion>
                <NestedVersion>$(Major).0.0</NestedVersion>
                <Frameworks>net8.0;net10.0</Frameworks>
              </PropertyGroup>
              <PropertyGroup Condition="'$(Configuration)' == 'Release'">
                <ReleaseVersion>6.0.0</ReleaseVersion>
              </PropertyGroup>
              <PropertyGroup>
                <TargetFrameworks>$(Frameworks)</TargetFrameworks>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="xunit.core" Version="$(XunitVersion)" />
                <PackageVersion Include="xunit.assert" Version="$(XunitVersion)" />
                <PackageReference Include="PackageA;PackageB" Version="$(XunitVersion)" />
                <PackageReference Include="Composite" Version="$(Major).1.$(Major)" />
                <PackageReference Include="Conditional" Version="$(ConditionalVersion)" />
                <PackageReference Include="Twice" Version="$(TwiceVersion)" />
                <PackageReference Include="Nested" Version="$(NestedVersion)" />
                <PackageReference Include="Release" Version="$(ReleaseVersion)" />
                <PackageReference Include="Function" Version="$([System.String]::Copy('1.0.0'))" />
                <PackageReference Include="Undefined" Version="$(UndefinedVersion)" />
              </ItemGroup>
            </Project>
            """;

        AddFile("Directory.Packages.props", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.HasCount(14, result);

        // Property names are case-insensitive, and the definition is the updatable location of every dependency that uses it
        var xunit = result.Where(d => d.RawVersion == "$(XunitVersion)").ToArray();
        Assert.HasCount(4, xunit);
        Assert.All(xunit, d => Assert.Equal(("2.9.3", "2.9.3"), (d.Version, d.ResolvedVersion)));
        Assert.All(xunit, d => Assert.Same(xunit[0].VersionLocation, d.VersionLocation));
        Assert.All(xunit, d => Assert.Equal("XunitVersion", d.Metadata["property"]));
        Assert.True(xunit[0].VersionLocation!.IsUpdatable);
        Assert.Equal(5, ((ILocationLineInfo)xunit[0].VersionLocation!).LineNumber);
        Assert.All(xunit, d => Assert.Same(d.VersionLocation, d.ResolvedVersionLocation));

        // The raw version location is where the reference is written, one per dependency
        var xunitCore = Assert.Single(xunit, d => d.Name == "xunit.core");
        var xunitAssert = Assert.Single(xunit, d => d.Name == "xunit.assert");
        Assert.Equal(21, ((ILocationLineInfo)xunitCore.RawVersionLocation!).LineNumber);
        Assert.NotSame(xunitCore.RawVersionLocation, xunitAssert.RawVersionLocation);

        var targetFramework = Assert.Single(result, d => d.RawVersion == "$(DefaultTargetFramework)");
        Assert.Equal("net10.0", targetFramework.Version);
        Assert.Equal(3, ((ILocationLineInfo)targetFramework.VersionLocation!).LineNumber);

        var sdk = Assert.Single(result, d => d.Name == "Contoso.Sdk");
        Assert.Equal(("1.0.0", "$(ContosoSdkVersion)"), (sdk.Version, sdk.RawVersion));
        Assert.True(sdk.VersionLocation!.IsUpdatable);

        // A value that is not exactly one property reference is resolved, but it cannot be updated in place
        var composite = Assert.Single(result, d => d.Name == "Composite");
        Assert.Equal(("3.1.3", "$(Major).1.$(Major)"), (composite.Version, composite.RawVersion));
        Assert.False(composite.VersionLocation!.IsUpdatable);
        Assert.Null(composite.ResolvedVersionLocation);
        Assert.True(composite.RawVersionLocation!.IsUpdatable);

        // A property that is conditional, defined twice, defined from other properties, holding a list, or not
        // defined in the file, and a property function, are not resolved
        foreach (var rawVersion in new[] { "$(ConditionalVersion)", "$(TwiceVersion)", "$(NestedVersion)", "$(ReleaseVersion)", "$([System.String]::Copy('1.0.0'))", "$(UndefinedVersion)", "$(Frameworks)" })
        {
            var dependency = Assert.Single(result, d => d.RawVersion == rawVersion);
            Assert.Equal(rawVersion, dependency.Version);
            Assert.Null(dependency.ResolvedVersion);
            Assert.Null(dependency.ResolvedVersionLocation);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        }

        // Updating one dependency updates the property, so the next update of a dependency that uses it expects the new value
        await xunit[0].UpdateVersionAsync("2.9.4", XunitCancellationToken);
        await xunit[1].UpdateVersionAsync("2.9.5", XunitCancellationToken);

        // Updating the raw version replaces the reference, so this dependency stops using the property
        await composite.RawVersionLocation!.UpdateAsync("3.2.0", XunitCancellationToken);
        await targetFramework.UpdateVersionAsync("net11.0", XunitCancellationToken);
        await sdk.UpdateVersionAsync("1.1.0", XunitCancellationToken);
        AssertFileContentEqual("Directory.Packages.props", Original
            .Replace("<xunitversion> 2.9.3 </xunitversion>", "<xunitversion> 2.9.5 </xunitversion>", StringComparison.Ordinal)
            .Replace("<DefaultTargetFramework>net10.0</DefaultTargetFramework>", "<DefaultTargetFramework>net11.0</DefaultTargetFramework>", StringComparison.Ordinal)
            .Replace("<ContosoSdkVersion>1.0.0</ContosoSdkVersion>", "<ContosoSdkVersion>1.1.0</ContosoSdkVersion>", StringComparison.Ordinal)
            .Replace("Version=\"$(Major).1.$(Major)\"", "Version=\"3.2.0\"", StringComparison.Ordinal), ignoreNewLines: true);

        // A rescan finds the new values
        var rescanned = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.All(rescanned.Where(d => d.RawVersion == "$(XunitVersion)"), d => Assert.Equal("2.9.5", d.Version));
    }

    [Fact]
    public async Task MsBuildSdkReferencesDependencies()
    {
        const string Original = """
            <Project Sdk="MSBuild.Sdk.Extras/2.0.54">
                <Sdk Name="My.Custom.Sdk1" Version="1.0.0" />
                <Import Sdk="My.Custom.Sdk2/2.0.55" />
            </Project>
            """;
        const string Expected = """
            <Project Sdk="dummy1/1.2.3">
                <Sdk Name="dummy2" Version="1.2.3" />
                <Import Sdk="dummy3/1.2.3" />
            </Project>
            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        await UpdateDependencies(result, "dummy", "1.2.3");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task MsBuildSdkReferencesDependencies_SdkListsAndImportVersion()
    {
        const string Original = """
            <Project Sdk="SdkA/1.0.0; SdkB/2.0.0 ;SdkC;SdkD/min=4.0.0">
                <Import Sdk="SdkE" Version="5.0.0" Project="Sdk.props" />
                <Import Sdk="SdkF" MinimumVersion="6.0.0" Project="Sdk.props" />
                <Import Sdk="SdkG/7.0.0;SdkH/8.0.0" Project="Sdk.targets" />
            </Project>
            """;
        const string Expected = """
            <Project Sdk="dummy1/1.2.3; dummy2/1.2.3 ;SdkC;SdkD/min=4.0.0">
                <Import Sdk="dummy3" Version="1.2.3" Project="Sdk.props" />
                <Import Sdk="SdkF" MinimumVersion="6.0.0" Project="Sdk.props" />
                <Import Sdk="dummy4/1.2.3;dummy5/1.2.3" Project="Sdk.targets" />
            </Project>
            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.HasCount(5, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "SdkA", "1.0.0", 1, 0),
            (DependencyType.NuGet, "SdkB", "2.0.0", 1, 0),
            (DependencyType.NuGet, "SdkE", "5.0.0", 2, 24),
            (DependencyType.NuGet, "SdkG", "7.0.0", 4, 0),
            (DependencyType.NuGet, "SdkH", "8.0.0", 4, 0));

        await UpdateDependencies(result, "dummy", "1.2.3");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task PackagesReferencesWithNamespaceDependencies()
    {
        const string Original = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project Sdk="Microsoft.NET.Sdk" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">

              <PropertyGroup>
                <TargetFramework>netstandard2.0</TargetFramework>
                <RootNamespace>Sample</RootNamespace>
              </PropertyGroup>

                <!-- Comment -->
              <ItemGroup>
                <PackageReference Include="TestPackage" Version="4.2.1" />
              </ItemGroup>

            </Project>

            """;
        const string Expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project Sdk="Microsoft.NET.Sdk" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">

              <PropertyGroup>
                <TargetFramework>2.0.0</TargetFramework>
                <RootNamespace>Sample</RootNamespace>
              </PropertyGroup>

                <!-- Comment -->
              <ItemGroup>
                <PackageReference Include="dummy1" Version="2.0.0" />
              </ItemGroup>

            </Project>

            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.NuGet, "TestPackage", "4.2.1", 11, 45),
            (DependencyType.DotNetTargetFramework, null, "netstandard2.0", 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task MsBuildSdkReference_FileShrankSinceScan()
    {
        AddFile("test.csproj", """
            <Project Sdk="My.Sdk/1.2.3" />
            """);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        var dependency = Assert.Single(result, d => d.Name == "My.Sdk");

        // The recorded location points past the end of the shortened attribute value
        AddFile("test.csproj", """
            <Project Sdk="A" />
            """);

        await Assert.ThrowsAsync<DependencyScannerException>(() => dependency.UpdateVersionAsync("2.0.0"));
    }

    [Fact]
    public async Task DotNetTargetFrameworkWithNamespace()
    {
        const string Original = """
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
    <PropertyGroup>
        <TargetFramework>net472</TargetFramework>
        <TargetFrameworks>net48</TargetFrameworks>
        <TargetFrameworks>net5.0;net6.0</TargetFrameworks>
        <TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion>
    </PropertyGroup>
</Project>
""";
        const string Expected = """
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
    <PropertyGroup>
        <TargetFramework>net0.0</TargetFramework>
        <TargetFrameworks>net0.0</TargetFrameworks>
        <TargetFrameworks>net0.0;net0.0</TargetFrameworks>
        <TargetFrameworkVersion>net0.0</TargetFrameworkVersion>
    </PropertyGroup>
</Project>
""";

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.DotNetTargetFramework, null, "net472", 0, 0),
            (DependencyType.DotNetTargetFramework, null, "v4.7.2", 0, 0));

        await UpdateDependencies(result, "dummy", "net0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task DotNetTargetFramework()
    {
        const string Original = """
<Project>
    <PropertyGroup>
        <TargetFramework>net472</TargetFramework>
        <TargetFrameworks>net48</TargetFrameworks>
        <TargetFrameworks>net5.0;net6.0</TargetFrameworks>
        <TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion>
    </PropertyGroup>
</Project>
""";
        const string Expected = """
<Project>
    <PropertyGroup>
        <TargetFramework>net0.0</TargetFramework>
        <TargetFrameworks>net0.0</TargetFrameworks>
        <TargetFrameworks>net0.0;net0.0</TargetFrameworks>
        <TargetFrameworkVersion>net0.0</TargetFrameworkVersion>
    </PropertyGroup>
</Project>
""";

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        await UpdateDependencies(result, "dummy", "net0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task DotNetTargetFramework_WhitespaceAndEmptyEntries()
    {
        const string Original = """
            <Project>
                <PropertyGroup>
                    <TargetFramework> net8.0 </TargetFramework>
                    <TargetFramework />
                    <TargetFramework>   </TargetFramework>
                    <TargetFrameworks> net5.0;;net6.0; </TargetFrameworks>
                    <TargetFrameworks>;</TargetFrameworks>
                    <TargetFrameworkVersion> v4.7.2 </TargetFrameworkVersion>
                    <TargetFrameworkVersion></TargetFrameworkVersion>
                </PropertyGroup>
            </Project>
            """;
        const string Expected = """
            <Project>
                <PropertyGroup>
                    <TargetFramework> net0.0 </TargetFramework>
                    <TargetFramework />
                    <TargetFramework>   </TargetFramework>
                    <TargetFrameworks> net0.0;;net0.0; </TargetFrameworks>
                    <TargetFrameworks>;</TargetFrameworks>
                    <TargetFrameworkVersion> net0.0 </TargetFrameworkVersion>
                    <TargetFrameworkVersion></TargetFrameworkVersion>
                </PropertyGroup>
            </Project>
            """;

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.Equal(["net5.0", "net6.0", "net8.0", "v4.7.2"], result.Select(d => d.Version).Order(StringComparer.Ordinal));

        await UpdateDependencies(result, "dummy", "net0.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: true);
    }

    // Updating requires XmlLocation to map offsets in the normalized element value onto the raw CRLF text
    [Fact]
    public async Task DotNetTargetFrameworks_MultilineWithCrLf()
    {
        const string Original = "<Project>\r\n  <PropertyGroup>\r\n    <TargetFrameworks>\r\n      net8.0;\r\n      net9.0\r\n    </TargetFrameworks>\r\n  </PropertyGroup>\r\n</Project>\r\n";
        const string Expected = "<Project>\r\n  <PropertyGroup>\r\n    <TargetFrameworks>\r\n      net10.0;\r\n      net10.0\r\n    </TargetFrameworks>\r\n  </PropertyGroup>\r\n</Project>\r\n";

        AddFile("test.csproj", Original);
        var result = await GetDependencies<MsBuildReferencesDependencyScanner>();
        Assert.Equal(["net8.0", "net9.0"], result.Select(d => d.Version).Order(StringComparer.Ordinal));

        await UpdateDependencies(result, "dummy", "net10.0");
        AssertFileContentEqual("test.csproj", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task ProjectJsonDependencies()
    {
        const string Original = /*lang=json,strict*/ """
{
  "dependencies": {
    "a": {
      "version": "1.0.1",
      "type": "platform"
    },
    "b": {
      "target": "project"
    },
    "c": "1.0.2"
  },
  "tools": {
    "d": "1.0.3"
  }
}
""";

        const string Expected = /*lang=json,strict*/ """
{
  "dependencies": {
    "a": {
      "version": "2.0.0",
      "type": "platform"
    },
    "b": {
      "target": "project"
    },
    "c": "2.0.0"
  },
  "tools": {
    "d": "2.0.0"
  }
}
""";

        AddFile("project.json", Original);
        var result = await GetDependencies<ProjectJsonDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.NuGet, "a", "1.0.1", 0, 0),
            (DependencyType.NuGet, "c", "1.0.2", 0, 0),
            (DependencyType.NuGet, "d", "1.0.3", 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("project.json", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task PythonRequirementsDependencies()
    {
        const string Original = "A==1.1.0\nB==1.2.0\r\nC==1.3.0";
        const string Expected = "dummy1==2.0.0\ndummy2==2.0.0\r\ndummy3==2.0.0";

        AddFile("requirements.txt", Original);
        var result = await GetDependencies<PythonRequirementsDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.PyPi, "A", "1.1.0", 1, 4),
            (DependencyType.PyPi, "B", "1.2.0", 2, 4),
            (DependencyType.PyPi, "C", "1.3.0", 3, 4));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("requirements.txt", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task PythonRequirementsDependencies_RealWorldLines()
    {
        const string Original =
            "requests==2.31.0 # pinned\n" +
            "pkg==1.0 ; python_version<'3.8'\n" +
            "certifi==2024.2.2 \\\n" +
            "    --hash=sha256:abc \\\n" +
            "    --hash=sha256:def\n" +
            "urllib3==2.2.1   \n" +
            "torch==2.0.1+cu118\n" +
            "empty==\n" +
            "arbitrary===1.0\n" +
            "range>=1.0\n" +
            "-r other.txt\n" +
            "extras[security] == 1.2.3\n" +
            "prefix==1.2.*\n" +
            "prefix == 1.* ; python_version<'3.8'\n";
        const string Expected =
            "dummy1==9.9.9 # pinned\n" +
            "dummy2==9.9.9 ; python_version<'3.8'\n" +
            "dummy3==9.9.9 \\\n" +
            "    --hash=sha256:abc \\\n" +
            "    --hash=sha256:def\n" +
            "dummy4==9.9.9   \n" +
            "dummy5==9.9.9\n" +
            "empty==\n" +
            "arbitrary===1.0\n" +
            "range>=1.0\n" +
            "-r other.txt\n" +
            "dummy6[security] == 9.9.9\n" +
            "prefix==1.2.*\n" +
            "prefix == 1.* ; python_version<'3.8'\n";

        AddFile("requirements.txt", Original);
        var result = await GetDependencies<PythonRequirementsDependencyScanner>();
        Assert.HasCount(6, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "requests", "2.31.0", 1, 11),
            (DependencyType.PyPi, "pkg", "1.0", 2, 6),
            (DependencyType.PyPi, "certifi", "2024.2.2", 3, 10),
            (DependencyType.PyPi, "urllib3", "2.2.1", 6, 10),
            (DependencyType.PyPi, "torch", "2.0.1+cu118", 7, 8),
            (DependencyType.PyPi, "extras", "1.2.3", 12, 21));

        await UpdateDependencies(result, "dummy", "9.9.9");
        AssertFileContentEqual("requirements.txt", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task PythonRequirementsDependencies_ContinuedLines()
    {
        AddFile("requirements.txt", """
            demo \
              == 1.2
            requests[socks,\
              security]==2.31.0 \
              --hash=sha256:abc \
              --hash=sha256:def
            flask==3.0.0 ; \
              python_version > "3.8"
            certifi==2024.\
            2.2
            dja\
            ngo==5.0
            range==1.0 \
              , <2.0
            --index-url https://example.com \
              ignored==1.0
            pinned==1.0\
            # a comment ends the requirement
            commented==2.0 # not continued \
            next==3.0
            last==4.0 \
            """);

        var result = await GetDependencies<PythonRequirementsDependencyScanner>();

        Assert.HasCount(9, result);
        AssertContainDependency(result,
            (DependencyType.PyPi, "demo", "1.2", 2, 6),
            (DependencyType.PyPi, "requests", "2.31.0", 4, 14),
            (DependencyType.PyPi, "flask", "3.0.0", 7, 8),
            (DependencyType.PyPi, "certifi", "2024.2.2", 0, 0),
            (DependencyType.PyPi, "django", "5.0", 12, 6),
            (DependencyType.PyPi, "pinned", "1.0", 17, 9),
            (DependencyType.PyPi, "commented", "2.0", 19, 12),
            (DependencyType.PyPi, "next", "3.0", 20, 7),
            (DependencyType.PyPi, "last", "4.0", 21, 7));

        // A value split by a backslash is not at a single place of the file
        Assert.Equal(["certifi"], result.Where(d => !d.VersionLocation!.IsUpdatable).Select(d => d.Name!).ToArray());
        Assert.Equal(["django"], result.Where(d => !d.NameLocation!.IsUpdatable).Select(d => d.Name!).ToArray());
    }

    [Fact]
    public async Task PythonRequirementsDependencies_ContinuedLines_Update()
    {
        AddFile("requirements.txt", "demo \\\r\n  == 1.2 \\\r\n  --hash=sha256:abc\r\nflask==3.0.0\r\n");

        var result = await GetDependencies<PythonRequirementsDependencyScanner>();

        Assert.HasCount(2, result);
        await Assert.Single(result, d => d.Name == "demo").UpdateVersionAsync("1.10.0", XunitCancellationToken);
        await Assert.Single(result, d => d.Name == "demo").UpdateNameAsync("sample", XunitCancellationToken);
        await Assert.Single(result, d => d.Name == "flask").UpdateVersionAsync("3.1.0", XunitCancellationToken);
        AssertFileContentEqual("requirements.txt", "sample \\\r\n  == 1.10.0 \\\r\n  --hash=sha256:abc\r\nflask==3.1.0\r\n", ignoreNewLines: false);
    }

    [Theory]
    [InlineData("requirements.txt")]
    [InlineData("requirements-dev.txt")]
    [InlineData("dev-requirements.txt")]
    [InlineData("requirements/base.txt")]
    [InlineData("requirements.in")]
    [InlineData("requirements-dev.in")]
    [InlineData("requirements/base.in")]
    [InlineData("constraints.txt")]
    [InlineData("pip-constraints.txt")]
    public async Task PythonRequirementsFileNames(string path)
    {
        AddFile(path, "requests==2.31.0\n");

        var result = await GetDependencies<PythonRequirementsDependencyScanner>();

        AssertContainDependency(result, (DependencyType.PyPi, "requests", "2.31.0", 1, 11));
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("MANIFEST.in")]
    [InlineData("requirements/readme.md")]
    [InlineData("requirements/sub/base.txt")]
    public async Task PythonRequirementsFileNames_NotScanned(string path)
    {
        AddFile(path, "requests==2.31.0\n");

        var result = await GetDependencies<PythonRequirementsDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies()
    {
        const string Original =
            "#!/usr/bin/env dotnet\n" +
            "#:sdk Microsoft.NET.Sdk.Web\n" +
            "#:sdk Aspire.AppHost.Sdk@13.0.2\n" +
            "#:package Newtonsoft.Json\n" +
            "#:package Serilog@3.1.1\n" +
            "#:package Spectre.Console@*\n" +
            "#:project ../SharedLibrary/SharedLibrary.csproj\n" +
            "#:ref ../SharedLibrary/bin/Debug/net10.0/SharedLibrary.dll\n" +
            "#:property TargetFramework=net10.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello, World!\");\n";

        const string Expected =
            "#!/usr/bin/env dotnet\n" +
            "#:sdk Microsoft.NET.Sdk.Web\n" +
            "#:sdk dummy1@2.0.0\n" +
            "#:package dummy2\n" +
            "#:package dummy3@2.0.0\n" +
            "#:package dummy4@2.0.0\n" +
            "#:project dummy5\n" +
            "#:ref dummy6\n" +
            "#:property TargetFramework=2.0.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello, World!\");\n";

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        Assert.DoesNotContain(result, d => d.Name == "Microsoft.NET.Sdk.Web");
        AssertContainDependency(result,
            (DependencyType.NuGet, "Aspire.AppHost.Sdk", "13.0.2", 3, 26),
            (DependencyType.NuGet, "Newtonsoft.Json", null, 0, 0),
            (DependencyType.NuGet, "Serilog", "3.1.1", 5, 19),
            (DependencyType.NuGet, "Spectre.Console", "*", 6, 27),
            (DependencyType.MSBuildProjectReference, "../SharedLibrary/SharedLibrary.csproj", null, 0, 0),
            (DependencyType.DotNetAssemblyReference, "../SharedLibrary/bin/Debug/net10.0/SharedLibrary.dll", null, 0, 0),
            (DependencyType.DotNetTargetFramework, null, "net10.0", 9, 28));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("app.cs", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_PropertiesAreResolved()
    {
        const string Original =
            "#:package xunit.v3@$(XunitVersion)\n" +
            "#:package xunit.v3.assert Version=$(XunitVersion)\n" +
            "#:sdk Contoso.Sdk@$(SdkVersion)\n" +
            "#:package Undefined@$(UndefinedVersion)\n" +
            "#:property XunitVersion=3.0.0\n" +
            "#:property SdkVersion=$(XunitVersion)\n" +
            "#:property TargetFramework=$(Tfm)\n" +
            "#:property Tfm=net10.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello, World!\");\n";

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        Assert.HasCount(5, result);

        // The properties apply to the directives before them
        var xunit = result.Where(d => d.RawVersion == "$(XunitVersion)").ToArray();
        Assert.HasCount(2, xunit);
        Assert.All(xunit, d => Assert.Equal("3.0.0", d.Version));
        Assert.Same(xunit[0].VersionLocation, xunit[1].VersionLocation);
        Assert.Equal((5, 25), (((ILocationLineInfo)xunit[0].VersionLocation!).LineNumber, ((ILocationLineInfo)xunit[0].VersionLocation!).LinePosition));

        var targetFramework = Assert.Single(result, d => d.Type == DependencyType.DotNetTargetFramework);
        Assert.Equal(("net10.0", "$(Tfm)"), (targetFramework.Version, targetFramework.RawVersion));

        // A property defined from another property, or not defined, is not resolved
        Assert.Null(Assert.Single(result, d => d.Name == "Contoso.Sdk").ResolvedVersion);
        Assert.Null(Assert.Single(result, d => d.Name == "Undefined").ResolvedVersion);

        await xunit[0].UpdateVersionAsync("3.1.0", XunitCancellationToken);
        await targetFramework.UpdateVersionAsync("net11.0", XunitCancellationToken);
        AssertFileContentEqual("app.cs", Original
            .Replace("XunitVersion=3.0.0", "XunitVersion=3.1.0", StringComparison.Ordinal)
            .Replace("Tfm=net10.0", "Tfm=net11.0", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_WithComments()
    {
        const string Original =
            "// This is a file-based app\n" +
            "#:package Serilog@3.1.1\n" +
            "\n" +
            "Console.WriteLine(\"Hello\");\n";

        const string Expected =
            "// This is a file-based app\n" +
            "#:package dummy1@2.0.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello\");\n";

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.NuGet, "Serilog", "3.1.1", 2, 19));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("app.cs", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_WithMultilineComments()
    {
        const string Original = """
            /*
            This is a file-based app
            */
            #:package Serilog@3.1.1

            Console.WriteLine("Hello");
            """;

        const string Expected = """
            /*
            This is a file-based app
            */
            #:package dummy1@2.0.0

            Console.WriteLine("Hello");
            """;

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.NuGet, "Serilog", "3.1.1", 4, 19));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("app.cs", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_IndentedDirectives()
    {
        const string Original =
            "  #:package Serilog@3.1.1\n" +
            "\t#:sdk Aspire.AppHost.Sdk@13.0.2\n" +
            "   #:property TargetFramework=net10.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello\");\n";

        const string Expected =
            "  #:package dummy1@2.0.0\n" +
            "\t#:sdk dummy2@2.0.0\n" +
            "   #:property TargetFramework=2.0.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello\");\n";

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "Serilog", "3.1.1", 1, 21),
            (DependencyType.NuGet, "Aspire.AppHost.Sdk", "13.0.2", 2, 27),
            (DependencyType.DotNetTargetFramework, null, "net10.0", 3, 31));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("app.cs", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_DirectiveAfterCommentOnSameLineIsIgnored()
    {
        // The compiler only accepts a directive as the first non-whitespace text of a line, and stops reading directives after it
        AddFile("app1.cs",
            "/* comment */ #:package Serilog@3.1.1\n" +
            "#:package Newtonsoft.Json@13.0.1\n" +
            "Console.WriteLine(\"Hello\");\n");
        AddFile("app2.cs",
            "/* multi-line\n" +
            "   comment */ #:package Serilog@3.1.1\n" +
            "#:package Newtonsoft.Json@13.0.1\n" +
            "Console.WriteLine(\"Hello\");\n");

        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_PathsWithSpacesAndPropertyNameCase()
    {
        const string Original =
            "#:project ../My Library/MyLibrary.csproj  \n" +
            "#:ref ../My Library/bin/MyLibrary.dll\n" +
            "#:property targetframework = net10.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello\");\n";

        const string Expected =
            "#:project dummy1  \n" +
            "#:ref dummy2\n" +
            "#:property targetframework = 2.0.0\n" +
            "\n" +
            "Console.WriteLine(\"Hello\");\n";

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.MSBuildProjectReference, "../My Library/MyLibrary.csproj", null, 0, 0),
            (DependencyType.DotNetAssemblyReference, "../My Library/bin/MyLibrary.dll", null, 0, 0),
            (DependencyType.DotNetTargetFramework, null, "net10.0", 3, 30));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("app.cs", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_AfterOtherPreprocessorDirectives()
    {
        // Like the SDK, which reads the directives from the leading trivia of the first token, other directives do not stop the scan
        AddFile("app1.cs",
            "#nullable enable\n" +
            "#region Directives\n" +
            "#pragma warning disable CS1591\n" +
            "# define TRACE\n" +
            "#:package Serilog@3.1.1\n" +
            "#endregion\n" +
            "#:package Newtonsoft.Json@13.0.1\n" +
            "Console.WriteLine(\"Hello\");\n" +
            "#:package Ignored@1.0.0\n");

        // The directives in or after an #if are not read
        AddFile("app2.cs",
            "#:package Spectre.Console@0.49.1\n" +
            "#if DEBUG\n" +
            "#:package IgnoredInIf@1.0.0\n" +
            "#endif\n" +
            "#:package IgnoredAfterIf@1.0.0\n" +
            "Console.WriteLine(\"Hello\");\n");

        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "Serilog", "3.1.1", 5, 19),
            (DependencyType.NuGet, "Newtonsoft.Json", "13.0.1", 7, 27),
            (DependencyType.NuGet, "Spectre.Console", "0.49.1", 1, 27));
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_SdkWithoutVersionIsNotReported()
    {
        // Consistent with Sdk="Name" in a project file: the version of such an SDK comes from global.json, or the SDK is built in
        AddFile("app.cs",
            "#:sdk Microsoft.NET.Sdk.Web\n" +
            "#:sdk My.Sdk@1.0.0\n" +
            "Console.WriteLine(\"Hello\");\n");
        AddFile("test.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web" />""");

        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        var projectResult = await GetDependencies<MsBuildReferencesDependencyScanner>();

        AssertContainDependency(result, (DependencyType.NuGet, "My.Sdk", "1.0.0", 2, 14));
        Assert.Single(result);
        Assert.Empty(projectResult);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_QuotedValues()
    {
        const string Original = """
            #:sdk "Aspire.AppHost.Sdk"@"13.0.2"
            #:package "Serilog" @ 3.1.1
            #:package Spectre.Console@"0.49.1"
            #:project "../My Library/MyLibrary.csproj"
            #:ref "../My Library/lib.cs"
            #:property Company="RC2 Validation Team"
            #:property TargetFramework = "net10.0"

            Console.WriteLine("Hello");
            """;

        const string Expected = """
            #:sdk "dummy1"@"2.0.0"
            #:package "dummy2" @ 2.0.0
            #:package dummy3@"2.0.0"
            #:project "dummy4"
            #:ref "dummy5"
            #:property Company="RC2 Validation Team"
            #:property TargetFramework = "2.0.0"

            Console.WriteLine("Hello");
            """;

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        Assert.HasCount(6, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "Aspire.AppHost.Sdk", "13.0.2", 1, 29),
            (DependencyType.NuGet, "Serilog", "3.1.1", 2, 23),
            (DependencyType.NuGet, "Spectre.Console", "0.49.1", 3, 28),
            (DependencyType.MSBuildProjectReference, "../My Library/MyLibrary.csproj", null, 0, 0),
            (DependencyType.DotNetAssemblyReference, "../My Library/lib.cs", null, 0, 0),
            (DependencyType.DotNetTargetFramework, null, "net10.0", 7, 31));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("app.cs", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_Metadata()
    {
        const string Original = """
            #:package System.CommandLine@2.0.1 Aliases=CommandLine
            #:package Microsoft.Build@17.0.0 ExcludeAssets=runtime PrivateAssets="all"
            #:package Newtonsoft.Json Version=13.0.1
            #:package Serilog ExcludeAssets=runtime VersionOverride = "3.1.1"
            #:package Humanizer@ ExcludeAssets=runtime
            #:project ../SharedLibrary/SharedLibrary.csproj Private=false
            #:ref ../lib/lib.cs Aliases="a b"

            Console.WriteLine("Hello");
            """;

        const string Expected = """
            #:package dummy1@2.0.0 Aliases=CommandLine
            #:package dummy2@2.0.0 ExcludeAssets=runtime PrivateAssets="all"
            #:package dummy3 Version=2.0.0
            #:package dummy4 ExcludeAssets=runtime VersionOverride = "2.0.0"
            #:package dummy5@ ExcludeAssets=runtime
            #:project dummy6 Private=false
            #:ref dummy7 Aliases="a b"

            Console.WriteLine("Hello");
            """;

        AddFile("app.cs", Original);
        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();
        Assert.HasCount(7, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "System.CommandLine", "2.0.1", 1, 30),
            (DependencyType.NuGet, "Microsoft.Build", "17.0.0", 2, 27),
            (DependencyType.NuGet, "Newtonsoft.Json", "13.0.1", 3, 35),
            (DependencyType.NuGet, "Serilog", "3.1.1", 4, 60),
            (DependencyType.NuGet, "Humanizer", null, 0, 0),
            (DependencyType.MSBuildProjectReference, "../SharedLibrary/SharedLibrary.csproj", null, 0, 0),
            (DependencyType.DotNetAssemblyReference, "../lib/lib.cs", null, 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("app.cs", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DotNetFileBasedAppDependencies_EscapedValuesAndVersionMetadata()
    {
        // A value that contains whitespace and no quote is still a single value, unless it is followed by valid metadata only
        AddFile("app.cs", """
            #:package Foo Version=1.0.0 VersionOverride=2.0.0
            #:package Bar@[1.0, 2.0)
            #:package Baz@"3.0\u002E0"
            #:project "C:\\src\\my lib"
            #:project ../My Library/MyLibrary.csproj Private=false

            Console.WriteLine("Hello");
            """);

        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();

        Assert.HasCount(6, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "Foo", "1.0.0", 1, 23),
            (DependencyType.NuGet, "Foo", "2.0.0", 1, 45),
            (DependencyType.NuGet, "Bar", "[1.0, 2.0)", 2, 15),
            (DependencyType.MSBuildProjectReference, "../My Library/MyLibrary.csproj Private=false", null, 0, 0));

        // The value of an escaped literal is not its text in the file
        Assert.Single(result, d => d.Name is "Baz" && d.Version is "3.0.0" && d.NameLocation is { IsUpdatable: true } && d.VersionLocation is { IsUpdatable: false });
        Assert.Single(result, d => d.Name is @"C:\src\my lib" && d.NameLocation is { IsUpdatable: false });
    }

    [Theory]
    [InlineData("""#:package Serilog@"3.1.1""")] // Unterminated quote
    [InlineData("""#:package Serilog@"3.1.\q" """)] // Invalid escape sequence
    [InlineData("""#:package Serilog@3.1"."1""")] // A quote must enclose a whole value
    [InlineData("#:package \"\"\"Serilog\"\"\"@3.1.1")] // Raw string literals are not supported
    [InlineData("""#:package "Serilog@3.1.1" """)] // The separator must be outside of the quotes
    [InlineData("""#:package Serilog@3.1.1 Version=3.1.2""")] // The version is set twice
    [InlineData("""#:package Serilog@3.1.1 Aliases=A aliases=B""")] // Duplicate metadata
    [InlineData("""#:package Serilog@3.1.1 Aliases="A" B""")] // Not a metadata
    [InlineData("""#:package Serilog@3.1.1 1Aliases="A" """)] // Invalid metadata name
    [InlineData("""#:sdk My.Sdk@"1.0.0" Aliases=A""")] // #:sdk does not support metadata
    [InlineData("""#:project "../Shared Library" Private""")]
    [InlineData("""#:ref "../lib/lib.cs" "Private" """)]
    [InlineData("""#:property TargetFramework="net10.0" Condition=A""")] // #:property does not support metadata
    public async Task DotNetFileBasedAppDependencies_InvalidDirectivesAreNotReported(string directive)
    {
        // The SDK rejects these directives
        AddFile("app.cs", directive + "\nConsole.WriteLine(\"Hello\");\n");

        var result = await GetDependencies<DotNetFileBasedAppDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task PackagesConfigDependencies()
    {
        const string Original = """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="A" version="4.2.1" targetFramework="net461" />
            </packages>
            """;

        const string Expected = """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="dummy1" version="2.0.0" targetFramework="net461" />
            </packages>
            """;

        AddFile("packages.config", Original);
        var result = await GetDependencies<PackagesConfigDependencyScanner>();
        AssertContainDependency(result, (DependencyType.NuGet, "A", "4.2.1", 3, 19));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("packages.config", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task ProjectAssetsDependencies()
    {
        AddFile("obj/project.assets.json", /*lang=json,strict*/ """
            {
              "libraries": {
                "DirectDependency/1.0.0": {
                  "type": "package"
                },
                "TransitiveDependency/2.0.0": {
                  "type": "package"
                },
                "ProjectReference/1.0.0": {
                  "type": "project"
                },
                "Invalid": {
                  "type": "package"
                }
              }
            }
            """);

        var result = await GetDependencies<ProjectAssetsDependencyScanner>([new ProjectAssetsDependencyScanner()]);

        AssertContainDependency(result,
            (DependencyType.NuGet, "DirectDependency", "1.0.0", 0, 0),
            (DependencyType.NuGet, "TransitiveDependency", "2.0.0", 0, 0));
        Assert.HasCount(2, result);
        Assert.All(result, dependency =>
        {
            Assert.False(dependency.NameLocation!.IsUpdatable);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        });
    }

    [Theory]
    [InlineData("packages.lock.json")]
    [InlineData("packages.MyProject.lock.json")]
    public async Task NuGetLockFileDependencies(string fileName)
    {
        AddFile(fileName, /*lang=json,strict*/ """
            {
              "version": 1,
              "dependencies": {
                "net8.0": {
                  "Newtonsoft.Json": {
                    "type": "Direct",
                    "requested": "[13.0.3, )",
                    "resolved": "13.0.3",
                    "contentHash": "HrC5BXdl00IP9zeV+0Z848QWPAoCr9P3bDEZguI+gkLcBKAOxix/tLEAAHC+UvDNPv4a2d18lOReHMOagPa+zQ=="
                  },
                  "System.Memory": {
                    "type": "Transitive",
                    "resolved": "4.5.5",
                    "contentHash": "XIWiDvKPXaTveaB7HVganDlOCRoj03l+jrwNvcge/t8vhGYKvqV+dMv6G4SAX2NoNmN0wZfVPTAlFwZcZvVOUw=="
                  },
                  "MyLibrary": {
                    "type": "Project",
                    "dependencies": {
                      "System.Memory": "[4.5.5, )"
                    }
                  }
                },
                "net8.0/win-x64": {
                  "System.Memory": {
                    "type": "Transitive",
                    "resolved": "4.5.5"
                  }
                },
                "net48": {
                  "Newtonsoft.Json": {
                    "type": "Direct",
                    "requested": "[13.0.1, )",
                    "resolved": "13.0.1"
                  },
                  "Invalid": {
                    "type": "Direct",
                    "resolved": 1
                  }
                }
              }
            }
            """);

        var result = await GetDependencies<NuGetLockFileDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "Newtonsoft.Json", "13.0.3", 0, 0),
            (DependencyType.NuGet, "Newtonsoft.Json", "13.0.1", 0, 0),
            (DependencyType.NuGet, "System.Memory", "4.5.5", 0, 0));
        Assert.All(result, dependency =>
        {
            Assert.False(dependency.NameLocation!.IsUpdatable);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        });
    }

    [Fact]
    public async Task NuGetLockFileDependencies_InvalidJson()
    {
        AddFile("packages.lock.json", """{"dependencies": {"net8.0": {"A": {"resolved": "1.0.0" """);
        AddFile("other/packages.lock.json", """{"dependencies": ["net8.0"]}""");

        var result = await GetDependencies<NuGetLockFileDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task PackagesConfigWithCsprojDependencies()
    {
        const string Original = """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="NUnit" version="3.11.0" targetFramework="net461" />
            </packages>
            """;

        const string OriginalCsproj = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <Import Project="..\packages\NUnit.3.11.0\build\NUnit.props" Condition="Exists('..\packages\NUnit.3.11.0\build\NUnit.props')" />
              <Import Project="$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props" Condition="Exists('$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props')" />
              <ItemGroup>
                <Reference Include="nunit.framework, Version=3.11.0.0, Culture=neutral, PublicKeyToken=2638cd05610744eb, processorArchitecture=MSIL">
                  <HintPath>..\packages\NUnit.3.11.0\lib\net45\nunit.framework.dll</HintPath>
                </Reference>
              </ItemGroup>
              <Import Project="$(MSBuildToolsPath)\Microsoft.CSharp.targets" />
              <Target Name="EnsureNuGetPackageBuildImports" BeforeTargets="PrepareForBuild">
                <PropertyGroup>
                  <ErrorText>This project references NuGet package(s) that are missing on this computer. Use NuGet Package Restore to download them.  For more information, see http://go.microsoft.com/fwlink/?LinkID=322105. The missing file is {0}.</ErrorText>
                </PropertyGroup>
                <Error Condition="!Exists('..\packages\NUnit.3.11.0\build\NUnit.props')" Text="$([System.String]::Format('$(ErrorText)', '..\packages\NUnit.3.11.0\build\NUnit.props'))" />
              </Target>
            </Project>
            """;

        const string Expected = """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="dummy1" version="3.12.0-beta00" targetFramework="net461" />
            </packages>
            """;

        const string ExpectedCsproj = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <Import Project="..\packages\NUnit.3.12.0-beta00\build\NUnit.props" Condition="Exists('..\packages\NUnit.3.12.0-beta00\build\NUnit.props')" />
              <Import Project="$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props" Condition="Exists('$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props')" />
              <ItemGroup>
                <Reference Include="nunit.framework, Version=3.11.0.0, Culture=neutral, PublicKeyToken=2638cd05610744eb, processorArchitecture=MSIL">
                  <HintPath>..\packages\NUnit.3.12.0-beta00\lib\net45\nunit.framework.dll</HintPath>
                </Reference>
              </ItemGroup>
              <Import Project="$(MSBuildToolsPath)\Microsoft.CSharp.targets" />
              <Target Name="EnsureNuGetPackageBuildImports" BeforeTargets="PrepareForBuild">
                <PropertyGroup>
                  <ErrorText>This project references NuGet package(s) that are missing on this computer. Use NuGet Package Restore to download them.  For more information, see http://go.microsoft.com/fwlink/?LinkID=322105. The missing file is {0}.</ErrorText>
                </PropertyGroup>
                <Error Condition="!Exists('..\packages\NUnit.3.12.0-beta00\build\NUnit.props')" Text="$([System.String]::Format('$(ErrorText)', '..\packages\NUnit.3.12.0-beta00\build\NUnit.props'))" />
              </Target>
            </Project>
            """;

        AddFile("packages.config", Original);
        AddFile("file.csproj", OriginalCsproj);
        var result = await GetDependencies<PackagesConfigDependencyScanner>();
        await UpdateDependencies(result, "dummy", "3.12.0-beta00");
        AssertFileContentEqual("packages.config", Expected, ignoreNewLines: true);
        AssertFileContentEqual("file.csproj", ExpectedCsproj, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("file.vbproj")]
    [InlineData("file.fsproj")]
    public async Task PackagesConfigWithVbprojOrFsprojDependencies(string projectFileName)
    {
        AddFile("packages.config", """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="NUnit" version="3.11.0" targetFramework="net461" />
            </packages>
            """);
        AddFile(projectFileName, """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup>
                <Reference Include="nunit.framework, Version=3.11.0.0, Culture=neutral">
                  <HintPath>..\packages\NUnit.3.11.0\lib\net45\nunit.framework.dll</HintPath>
                </Reference>
              </ItemGroup>
            </Project>
            """);

        var result = await GetDependencies<PackagesConfigDependencyScanner>();
        await UpdateDependencies(result, "dummy", "3.12.0");

        AssertFileContentEqual(projectFileName, """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup>
                <Reference Include="nunit.framework, Version=3.11.0.0, Culture=neutral">
                  <HintPath>..\packages\NUnit.3.12.0\lib\net45\nunit.framework.dll</HintPath>
                </Reference>
              </ItemGroup>
            </Project>
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task PackagesConfigWithCsproj_PackageFolderMustBeAWholePathSegment()
    {
        AddFile("packages.config", """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="Microsoft.Owin" version="1.0.0" targetFramework="net461" />
              <package id="Owin" version="1.0.0" targetFramework="net461" />
              <package id="Foo" version="1.0" targetFramework="net461" />
            </packages>
            """);
        const string OriginalCsproj = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <Import Project="..\packages\Microsoft.Owin.1.0.0\build\Microsoft.Owin.props" Condition="Exists('..\packages\Microsoft.Owin.1.0.0\build\Microsoft.Owin.props')" />
              <ItemGroup>
                <Reference Include="Microsoft.Owin">
                  <HintPath>..\packages\Microsoft.Owin.1.0.0\lib\net45\Microsoft.Owin.dll</HintPath>
                </Reference>
                <Reference Include="Owin">
                  <HintPath>..\packages\Owin.1.0.0\lib\net40\Owin.dll</HintPath>
                </Reference>
                <Reference Include="Foo">
                  <HintPath>..\packages\Foo.1.0.1\lib\net40\Foo.dll</HintPath>
                </Reference>
              </ItemGroup>
            </Project>
            """;
        AddFile("file.csproj", OriginalCsproj);

        var result = await GetDependencies<PackagesConfigDependencyScanner>();

        Assert.HasCount(2, result.Where(d => d.Name == "Owin"));
        Assert.HasCount(4, result.Where(d => d.Name == "Microsoft.Owin"));
        Assert.Single(result, d => d.Name == "Foo");

        foreach (var dependency in result.Where(d => d.Name == "Owin"))
        {
            await dependency.UpdateVersionAsync("2.0.0");
        }

        AssertFileContentEqual("file.csproj", OriginalCsproj.Replace(@"packages\Owin.1.0.0\", @"packages\Owin.2.0.0\", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Fact]
    public async Task PackagesConfigWithCsproj_AssemblyVersionIsNotReportedAsPackageVersion()
    {
        AddFile("packages.config", """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="Newtonsoft.Json" version="12.0.3" targetFramework="net461" />
            </packages>
            """);
        const string OriginalCsproj = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup>
                <Reference Include="Newtonsoft.Json, Version=12.0.0.0, Culture=neutral, PublicKeyToken=30ad4fe6b2a6aeed, processorArchitecture=MSIL">
                  <HintPath>..\packages\Newtonsoft.Json.12.0.3\lib\net45\Newtonsoft.Json.dll</HintPath>
                </Reference>
              </ItemGroup>
            </Project>
            """;
        AddFile("file.csproj", OriginalCsproj);

        var result = await GetDependencies<PackagesConfigDependencyScanner>();

        Assert.HasCount(2, result);
        Assert.All(result, d => Assert.Equal("12.0.3", d.Version));
        var hintPathDependency = Assert.Single(result, d => d.VersionLocation!.FilePath.EndsWith("file.csproj", StringComparison.Ordinal));
        Assert.Equal("12.0.0.0", hintPathDependency.Metadata["assemblyVersion"]);
        var assemblyVersionLocation = (Location)hintPathDependency.Metadata["assemblyVersionLocation"]!;
        Assert.True(assemblyVersionLocation.IsUpdatable);

        foreach (var dependency in result)
        {
            await dependency.UpdateVersionAsync("13.0.3");
        }

        var expectedCsproj = OriginalCsproj.Replace(@"Newtonsoft.Json.12.0.3\", @"Newtonsoft.Json.13.0.3\", StringComparison.Ordinal);
        AssertFileContentEqual("file.csproj", expectedCsproj, ignoreNewLines: true);

        // The caller knows the assembly version of the new package, and can update it
        await assemblyVersionLocation.UpdateAsync("12.0.0.0", "13.0.0.0");
        expectedCsproj = expectedCsproj.Replace("Version=12.0.0.0", "Version=13.0.0.0", StringComparison.Ordinal);
        AssertFileContentEqual("file.csproj", expectedCsproj, ignoreNewLines: true);

        foreach (var invalidVersion in new[] { "70000.0.0.0", "1.0.20240101", "1.2.3.4.5", "1.2.x", "", "1..2" })
        {
            await Assert.ThrowsAsync<DependencyScannerException>(() => assemblyVersionLocation.UpdateAsync(invalidVersion));
            AssertFileContentEqual("file.csproj", expectedCsproj, ignoreNewLines: true);
        }

        await assemblyVersionLocation.UpdateAsync("v14.0-beta.1+sha");
        AssertFileContentEqual("file.csproj", expectedCsproj.Replace("Version=13.0.0.0", "Version=14.0.0.0", StringComparison.Ordinal), ignoreNewLines: true);
    }

    [Theory]
    [InlineData("1", "1.0.0.0")]
    [InlineData("1.2", "1.2.0.0")]
    [InlineData("1.2.3", "1.2.3.0")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData("v1.2.3", "1.2.3.0")]
    [InlineData("V1.2.3", "1.2.3.0")]
    [InlineData("1.2.3-beta.1", "1.2.3.0")]
    [InlineData("1.2.3+sha.abc", "1.2.3.0")]
    [InlineData("65534.65534.65534.65534", "65534.65534.65534.65534")]
    [InlineData("01.002.0.0", "1.2.0.0")]
    [InlineData("65535.0.0.0", null)]
    [InlineData("70000.0.0.0", null)]
    [InlineData("1.0.20240101", null)]
    [InlineData("1.2.3.4.5", null)]
    [InlineData("-1.0.0.0", null)]
    [InlineData("1.-2", null)]
    [InlineData("vv1.0", null)]
    [InlineData("1. 2", null)]
    [InlineData("+1.0", null)]
    [InlineData("", null)]
    public void AssemblyVersionXmlLocation_NormalizeAssemblyVersion(string value, string? expected)
    {
        if (expected is null)
        {
            Assert.Throws<DependencyScannerException>(() => AssemblyVersionXmlLocation.NormalizeAssemblyVersion(value));
        }
        else
        {
            Assert.Equal(expected, AssemblyVersionXmlLocation.NormalizeAssemblyVersion(value));
        }
    }

    [Fact]
    public async Task PackagesConfigPerProject()
    {
        AddFile("packages.config", """<packages><package id="A" version="1.0.0" /></packages>""");
        AddFile("packages.ProjectB.config", """<packages><package id="B" version="2.0.0" /></packages>""");
        AddFile("packages.Project_C.config", """<packages><package id="C" version="3.0.0" /></packages>""");
        const string Csproj = """
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup>
                <Reference Include="A"><HintPath>..\packages\A.1.0.0\lib\A.dll</HintPath></Reference>
                <Reference Include="B"><HintPath>..\packages\B.2.0.0\lib\B.dll</HintPath></Reference>
                <Reference Include="C"><HintPath>..\packages\C.3.0.0\lib\C.dll</HintPath></Reference>
              </ItemGroup>
            </Project>
            """;
        AddFile("ProjectA.csproj", Csproj);
        AddFile("ProjectB.csproj", Csproj);
        AddFile("Project C.vcxproj", Csproj);

        var result = await GetDependencies<PackagesConfigDependencyScanner>();

        Assert.HasCount(6, result);
        AssertContainDependency(result,
            (DependencyType.NuGet, "A", "1.0.0", 0, 0),
            (DependencyType.NuGet, "B", "2.0.0", 0, 0),
            (DependencyType.NuGet, "C", "3.0.0", 0, 0));
        Assert.Equal(["A", "B", "C"], result.Where(d => d.VersionLocation!.FilePath.EndsWith("proj", StringComparison.Ordinal)).Select(d => d.Name).Order(StringComparer.Ordinal));
        Assert.Single(result, d => d.Name == "A" && d.VersionLocation!.FilePath.EndsWith("ProjectA.csproj", StringComparison.Ordinal));
        Assert.Single(result, d => d.Name == "B" && d.VersionLocation!.FilePath.EndsWith("ProjectB.csproj", StringComparison.Ordinal));
        Assert.Single(result, d => d.Name == "C" && d.VersionLocation!.FilePath.EndsWith("Project C.vcxproj", StringComparison.Ordinal));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task PackagesConfigWithUnreadableProjectFile()
    {
        AddFile("packages.config", """
            <?xml version="1.0" encoding="utf-8" ?>
            <packages>
              <package id="A" version="4.2.1" targetFramework="net461" />
            </packages>
            """);
        File.CreateSymbolicLink(_directory.GetFullPath("dangling.csproj"), _directory.GetFullPath("missing.csproj"));

        var result = await GetDependencies<PackagesConfigDependencyScanner>([new PackagesConfigDependencyScanner()]);

        AssertContainDependency(result, (DependencyType.NuGet, "A", "4.2.1", 3, 19));
    }

    [Fact]
    public async Task PackagesConfigWithCsproj_AnalyzerItems()
    {
        AddFile("packages.config", """
            <packages>
              <package id="StyleCop.Analyzers" version="1.1.118" />
              <package id="Other" version="1.0.0" />
            </packages>
            """);
        AddFile("App.csproj", """
            <Project>
              <Import Project="..\packages\Other.1.0.0\build\Other.props" Condition="Exists('..\packages\Other.1.0.0\build\Other.props') and Exists('$(Dir)StyleCop.Analyzers.1.1.118\a')" />
              <ItemGroup>
                <Analyzer Include="..\packages\StyleCop.Analyzers.1.1.118\analyzers\dotnet\cs\StyleCop.Analyzers.dll" />
                <analyzer Include="..\packages\StyleCop.Analyzers.1.1.118\analyzers\dotnet\cs\StyleCop.Analyzers.CodeFixes.dll" />
              </ItemGroup>
            </Project>
            """);

        var result = await GetDependencies<PackagesConfigDependencyScanner>();

        Assert.HasCount(7, result);
        foreach (var dependency in result)
        {
            await dependency.UpdateVersionAsync(dependency.Name is "Other" ? "10.0.0" : "2.0.0", XunitCancellationToken);
        }

        AssertFileContentEqual("App.csproj", """
            <Project>
              <Import Project="..\packages\Other.10.0.0\build\Other.props" Condition="Exists('..\packages\Other.10.0.0\build\Other.props') and Exists('$(Dir)StyleCop.Analyzers.2.0.0\a')" />
              <ItemGroup>
                <Analyzer Include="..\packages\StyleCop.Analyzers.2.0.0\analyzers\dotnet\cs\StyleCop.Analyzers.dll" />
                <analyzer Include="..\packages\StyleCop.Analyzers.2.0.0\analyzers\dotnet\cs\StyleCop.Analyzers.CodeFixes.dll" />
              </ItemGroup>
            </Project>
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task PackagesConfigWithCsproj_ProjectChangedSinceScan_ThrowsInsteadOfUpdatingAnotherPackage()
    {
        const string Project = """<Project><ItemGroup><Reference Include="A"><HintPath>packages\A.1.0.0\lib\A.dll</HintPath></Reference></ItemGroup></Project>""";
        AddFile("packages.config", """<packages><package id="A" version="1.0.0" /></packages>""");
        AddFile("App.csproj", Project);

        var result = await GetDependencies<PackagesConfigDependencyScanner>();
        var dependency = Assert.Single(result, dependency => dependency.VersionLocation!.FilePath.EndsWith(".csproj", StringComparison.Ordinal));

        var changedProject = Project.Replace("<ItemGroup>", """<ItemGroup><Reference Include="B"><HintPath>packages\B.1.0.0\lib\B.dll</HintPath></Reference>""", StringComparison.Ordinal);
        AddFile("App.csproj", changedProject);

        await Assert.ThrowsAsync<DependencyScannerException>(() => dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken));
        AssertFileContentEqual("App.csproj", changedProject, ignoreNewLines: false);
    }

    [Fact]
    public async Task PackagesConfigWithCsproj_ProjectExcludedFromTheScan()
    {
        const string Project = """<Project><ItemGroup><Reference Include="A"><HintPath>packages\A.1.0.0\lib\A.dll</HintPath></Reference></ItemGroup></Project>""";
        Directory.CreateDirectory(_directory.GetFullPath(".git"));
        AddFile(".gitignore", "Generated.csproj");
        AddFile("sub/packages.config", """<packages><package id="A" version="1.0.0" /></packages>""");
        AddFile("sub/App.csproj", Project);
        AddFile("sub/Generated.csproj", Project);

        Assert.Equal(["App.csproj", "Generated.csproj"], await GetProjects(new ScannerOptions()));
        Assert.Equal(["App.csproj"], await GetProjects(new ScannerOptions { ExcludeGitIgnoredFiles = true }));

        var roots = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Assert.Equal(["Generated.csproj"], await GetProjects(new ScannerOptions
        {
            ShouldScanFilePredicate = (ref System.IO.Enumeration.FileSystemEntry entry) =>
            {
                roots.Enqueue(entry.RootDirectory.ToString());
                return !entry.FileName.SequenceEqual("App.csproj");
            },
        }));
        Assert.All(roots, root => Assert.Equal(_directory.FullPath.Value, root));

        async Task<string[]> GetProjects(ScannerOptions options)
        {
            options.Scanners = [new PackagesConfigDependencyScanner()];
            var dependencies = await DependencyScanner.ScanDirectoryAsync(_directory.FullPath, options, XunitCancellationToken);
            return [.. dependencies.Select(dependency => Path.GetFileName(dependency.VersionLocation!.FilePath)).Where(name => name != "packages.config").Order(StringComparer.Ordinal)];
        }
    }

    [Fact]
    public async Task PackagesConfigWithCsproj_SymbolicLink_IsOnlyReadWhenItsTargetIsInTheRootDirectory()
    {
        const string Project = """<Project><ItemGroup><Reference Include="A"><HintPath>packages\A.1.0.0\lib\A.dll</HintPath></Reference></ItemGroup></Project>""";
        await using var outside = TemporaryDirectory.Create();
        var outsideProject = outside.GetFullPath("Outside.csproj");
        await File.WriteAllTextAsync(outsideProject, Project, XunitCancellationToken);
        AddFile("src/packages.config", """<packages><package id="A" version="1.0.0" /></packages>""");
        AddFile("shared/Inside.csproj", Project);
        try
        {
            File.CreateSymbolicLink(_directory.GetFullPath("src/Outside.csproj"), outsideProject);
            File.CreateSymbolicLink(_directory.GetFullPath("src/Inside.csproj"), _directory.GetFullPath("shared/Inside.csproj"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            global::Xunit.Assert.Skip("Symbolic links cannot be created on this machine: " + ex.Message);
        }

        var result = await GetDependencies<PackagesConfigDependencyScanner>();

        Assert.Equal(["Inside.csproj", "packages.config"], result.Select(dependency => Path.GetFileName(dependency.VersionLocation!.FilePath)).Order(StringComparer.Ordinal));
        foreach (var dependency in result)
        {
            await dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken);
        }

        Assert.Equal(Project, await File.ReadAllTextAsync(outsideProject, XunitCancellationToken));
        AssertFileContentEqual("shared/Inside.csproj", Project.Replace("1.0.0", "2.0.0", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Fact]
    public async Task PackagesConfigInvalidXml()
    {
        AddFile("packages.config", """<packages><package id="a" version="1.0.0">""");

        var result = await GetDependencies<PackagesConfigDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task PackagesConfigInvalidXmlDoesNotStopTheScan()
    {
        AddFile("packages.config", """<packages><package id="a" version="1.0.0">""");
        AddFile("Chart.yaml", """
            dependencies:
              - name: mariadb
                version: 7.x.x
                repository: https://example.com/charts
            """);

        var result = await GetDependencies<HelmChartDependencyScanner>();

        AssertContainDependency(result, (DependencyType.HelmChart, "mariadb", "7.x.x", 0, 0));
    }

    [Fact]
    public async Task DockerfileFromDependencies()
    {
        const string Original = """
            FROM a.com/b:1.2.2
            FROM a.com/c:1.2.3 AS base
            COPY --from a.com/d:4.5.6 /tool /tool
            COPY --chown=app:app --from=a.com/e:7.8.9 /src /dest
            COPY --from=base /output /output
            CMD  /code/run-app
            """;
        const string Expected = """
            FROM dummy1:2.0.0
            FROM dummy2:2.0.0 AS base
            COPY --from dummy3:2.0.0 /tool /tool
            COPY --chown=app:app --from=dummy4:2.0.0 /src /dest
            COPY --from=base /output /output
            CMD  /code/run-app
            """;

        AddFile("Dockerfile", Original);
        var result = await GetDependencies<DockerfileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.DockerImage, "a.com/b", "1.2.2", 1, 14),
            (DependencyType.DockerImage, "a.com/c", "1.2.3", 2, 14),
            (DependencyType.DockerImage, "a.com/d", "4.5.6", 3, 21),
            (DependencyType.DockerImage, "a.com/e", "7.8.9", 4, 37));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Dockerfile", Expected, ignoreNewLines: false);
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\r\r\n")]
    public async Task DockerfileFromDependencies_CarriageReturnLineEndings(string newLine)
    {
        var original = "FROM a.com/b:1.2.2" + newLine + "FROM a.com/c:1.2.3" + newLine + "CMD /code/run-app" + newLine;
        var expected = "FROM dummy1:2.0.0" + newLine + "FROM dummy2:2.0.0" + newLine + "CMD /code/run-app" + newLine;

        AddFile("Dockerfile", original);
        var result = await GetDependencies<DockerfileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.DockerImage, "a.com/b", "1.2.2", 1, 14),
            (DependencyType.DockerImage, "a.com/c", "1.2.3", newLine == "\r" ? 2 : 3, 14));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Dockerfile", expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DockerfileFromDependencies_FileThatIsNotValidUtf8_IsScannedButNotCorruptedByUpdates()
    {
        byte[] original = [.. "# caf"u8, 0xE9, .. "\nFROM a.com/b:1.2.2\n"u8];
        AddFile("Dockerfile", original);

        var result = await GetDependencies<DockerfileDependencyScanner>();
        var dependency = Assert.Single(result);
        Assert.Equal("1.2.2", dependency.Version);

        await Assert.ThrowsAsync<DependencyScannerException>(() => dependency.UpdateVersionAsync("2.0.0"));
        Assert.Equal(original, File.ReadAllBytes(_directory.GetFullPath("Dockerfile")));
    }

    [Theory]
    [InlineData("Dockerfile")]
    [InlineData("dockerfile")]
    [InlineData("Dockerfile.prod")]
    [InlineData("app.Dockerfile")]
    [InlineData("Containerfile")]
    [InlineData("Containerfile.prod")]
    [InlineData("app.Containerfile")]
    public async Task DockerfileFileNames(string fileName)
    {
        AddFile(fileName, "FROM a.com/b:1.2.2\n");

        var result = await GetDependencies<DockerfileDependencyScanner>();

        AssertContainDependency(result, (DependencyType.DockerImage, "a.com/b", "1.2.2", 1, 14));
    }

    [Theory]
    [InlineData("NotADockerfile")]
    [InlineData("readme.txt")]
    public async Task DockerfileFileNames_NotScanned(string fileName)
    {
        AddFile(fileName, "FROM a.com/b:1.2.2\n");

        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task DockerfileFromDependencies_Variants()
    {
        const string Original = """
            # syntax=docker/dockerfile:1
            FROM node:18 AS build-env
            FROM --platform=linux/amd64 node:19
              FROM node:20
            FROMnode:1
            FROM localhost:5000/img:1.0 as base
            FROM localhost:5000/noversion
            FROM --platform=$BUILDPLATFORM \
                # comment inside the instruction
                mcr.microsoft.com/dotnet/sdk:8.0 AS build
            COPY --from=localhost:5000/tool:2.0 /tool /tool
            FROM scratch
            FROM node:21 AS build extra
            """;
        const string Expected = """
            # syntax=dummy1:2.0.0
            FROM dummy2:2.0.0 AS build-env
            FROM --platform=linux/amd64 dummy3:2.0.0
              FROM dummy4:2.0.0
            FROMnode:1
            FROM dummy5:2.0.0 as base
            FROM localhost:5000/noversion
            FROM --platform=$BUILDPLATFORM \
                # comment inside the instruction
                dummy6:2.0.0 AS build
            COPY --from=dummy7:2.0.0 /tool /tool
            FROM scratch
            FROM node:21 AS build extra
            """;

        AddFile("Dockerfile", Original);
        var result = await GetDependencies<DockerfileDependencyScanner>();
        Assert.HasCount(7, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "docker/dockerfile", "1", 1, 28),
            (DependencyType.DockerImage, "node", "18", 2, 11),
            (DependencyType.DockerImage, "node", "19", 3, 34),
            (DependencyType.DockerImage, "node", "20", 4, 13),
            (DependencyType.DockerImage, "localhost:5000/img", "1.0", 6, 25),
            (DependencyType.DockerImage, "mcr.microsoft.com/dotnet/sdk", "8.0", 10, 34),
            (DependencyType.DockerImage, "localhost:5000/tool", "2.0", 11, 33));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Dockerfile", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task DockerfileFromDependencies_DigestsAndVariables()
    {
        AddFile("Dockerfile", """
            FROM node@sha256:abcdef
            FROM node:18@sha256:123456
            FROM node:${NODE_VERSION}
            FROM ${REGISTRY}/node:18
            FROM $IMAGE
            """);

        var result = await GetDependencies<DockerfileDependencyScanner>();
        Assert.HasCount(4, result);

        var digest = Assert.Single(result, d => d.Version == "sha256:abcdef");
        Assert.Equal("node", digest.Name);
        Assert.True(digest.NameLocation!.IsUpdatable);
        Assert.False(digest.VersionLocation!.IsUpdatable);
        Assert.Equal("sha256:abcdef", digest.Metadata["digest"]);
        Assert.Null(digest.Metadata["tag"]);

        var tagAndDigest = Assert.Single(result, d => d.Version == "sha256:123456");
        Assert.Equal("node", tagAndDigest.Name);
        Assert.False(tagAndDigest.VersionLocation!.IsUpdatable);
        Assert.Equal("18", tagAndDigest.Metadata["tag"]);

        var versionVariable = Assert.Single(result, d => d.Version == "${NODE_VERSION}");
        Assert.Equal("node", versionVariable.Name);
        Assert.True(versionVariable.NameLocation!.IsUpdatable);
        Assert.False(versionVariable.VersionLocation!.IsUpdatable);

        var nameVariable = Assert.Single(result, d => d.Name == "${REGISTRY}/node");
        Assert.Equal("18", nameVariable.Version);
        Assert.False(nameVariable.NameLocation!.IsUpdatable);
        Assert.True(nameVariable.VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task DockerfileFromDependencies_EscapeDirective()
    {
        AddFile("Dockerfile", """
            # escape=`
            FROM mcr.microsoft.com/windows/servercore:ltsc2022 `
                AS build
            COPY --from=build C:\app C:\app
            """);

        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.HasCount(1, result);
        AssertContainDependency(result, (DependencyType.DockerImage, "mcr.microsoft.com/windows/servercore", "ltsc2022", 2, 43));
    }

    [Fact]
    public async Task DockerfileFromDependencies_QuotedImages()
    {
        AddFile("Dockerfile", """
            ARG BASE=base:1
            FROM "node:18" AS build
            FROM '${BASE}'
            FROM python:"3"
            COPY --from="q:1" a b
            COPY --from='r:1' a b
            FROM "scratch"
            """);

        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.HasCount(5, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "node", "18", 2, 12),
            (DependencyType.DockerImage, "base", "1", 1, 15),
            (DependencyType.DockerImage, "python", "3", 0, 0),
            (DependencyType.DockerImage, "q", "1", 5, 16),
            (DependencyType.DockerImage, "r", "1", 6, 16));

        // The quotes are in the middle of the image, so its parts are not one run of text
        var python = Assert.Single(result, dependency => dependency.Name == "python");
        Assert.False(python.NameLocation!.IsUpdatable);
        Assert.False(python.VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "20");
        AssertFileContentEqual("Dockerfile", """
            ARG BASE=dummy1:20
            FROM "dummy2:20" AS build
            FROM '${BASE}'
            FROM python:"3"
            COPY --from="dummy3:20" a b
            COPY --from='dummy4:20' a b
            FROM "scratch"
            """, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task DockerfileFromDependencies_SyntaxDirectiveAfterShebang(string newLine)
    {
        AddFile("Dockerfile", string.Join(newLine, "#!/usr/bin/env docker", "# syntax=docker/dockerfile:1.7", "FROM a:1"));

        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "docker/dockerfile", "1.7", 2, 28),
            (DependencyType.DockerImage, "a", "1", 3, 8));
    }

    [Fact]
    public async Task DockerfileFromDependencies_LongLine()
    {
        AddFile("Dockerfile", "FROM " + string.Concat(Enumerable.Repeat("a:", 32 * 1024)) + " b\nFROM node:18\n");

        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.HasCount(1, result);
        AssertContainDependency(result, (DependencyType.DockerImage, "node", "18", 2, 11));
    }

    [Fact]
    public async Task DockerfileFromDependencies_EscapeDirectiveWithCrLfLineEndings()
    {
        AddFile("Dockerfile", "# syntax=docker/dockerfile:1\r\n# escape=`\r\nFROM mcr.microsoft.com/windows/servercore:ltsc2022\r\nRUN dir c:\\\r\nFROM node:18\r\n");

        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "docker/dockerfile", "1", 1, 28),
            (DependencyType.DockerImage, "mcr.microsoft.com/windows/servercore", "ltsc2022", 3, 43),
            (DependencyType.DockerImage, "node", "18", 5, 11));
    }

    [Fact]
    public async Task DockerfileFromDependencies_HeredocBodiesAreNotInstructions()
    {
        // <<- removes the leading tabs of the body and of the delimiter line
        const string Tab = "\t";
        AddFile("Dockerfile", $"""
            FROM alpine:3.19
            RUN <<EOF
            FROM node:18
            EOF
            RUN <<-"END" bash
            {Tab}COPY --from=python:3.12 /a /b
            {Tab}END
            COPY <<FILE1 <<'FILE2' /dest/
            FROM ruby:3.3
            FILE1
            FROM golang:1.22
            FILE2
            RUN cat <<EOF > /file && echo done
            FROM php:8
            EOF
            FROM node:20
            """);

        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "alpine", "3.19", 1, 13),
            (DependencyType.DockerImage, "node", "20", 16, 11));
    }

    [Fact]
    public async Task DockerfileFromDependencies_SyntaxDirectiveMountsAndArguments()
    {
        const string Original = """
            # syntax=docker/dockerfile:1.7
            ARG NODE_VERSION=18.20.0
            ARG BASE_IMAGE="mcr.microsoft.com/dotnet/sdk:8.0" SHARED=3.19
            ARG NO_DEFAULT
            FROM node:${NODE_VERSION} AS build
            RUN --mount=type=cache,target=/root/.npm --mount=type=bind,from=golang:1.22,source=/usr/local/go,target=/go npm ci
            RUN --mount=type=bind,from=build,target=/src ls
            FROM $BASE_IMAGE AS sdk
            FROM alpine:${SHARED}
            FROM busybox:$SHARED
            FROM python:${NO_DEFAULT}
            FROM ${UNKNOWN}
            ARG STAGE_VERSION=1.0
            FROM ruby:${STAGE_VERSION}
            """;

        AddFile("Dockerfile", Original);
        var result = await GetDependencies<DockerfileDependencyScanner>();

        Assert.HasCount(8, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "docker/dockerfile", "1.7", 1, 28),
            (DependencyType.DockerImage, "node", "18.20.0", 2, 18),
            (DependencyType.DockerImage, "golang", "1.22", 6, 72),
            (DependencyType.DockerImage, "mcr.microsoft.com/dotnet/sdk", "8.0", 3, 46));

        var sdk = Assert.Single(result, d => d.Name == "mcr.microsoft.com/dotnet/sdk");
        Assert.Equal(17, ((ILocationLineInfo)sdk.NameLocation!).LinePosition);

        var node = Assert.Single(result, d => d.Name == "node");
        Assert.Equal("${NODE_VERSION}", node.RawVersion);
        Assert.Equal("18.20.0", node.ResolvedVersion);
        Assert.Equal("NODE_VERSION", node.Metadata["property"]);
        Assert.Equal((5, 11), (((ILocationLineInfo)node.RawVersionLocation!).LineNumber, ((ILocationLineInfo)node.RawVersionLocation!).LinePosition));
        Assert.Same(node.VersionLocation, node.ResolvedVersionLocation);
        Assert.Equal("$BASE_IMAGE", sdk.RawVersion);
        Assert.Equal("8.0", sdk.ResolvedVersion);

        // The images that share an argument share the location of its default value, so one update changes all of them
        var alpine = Assert.Single(result, d => d.Name == "alpine");
        var busybox = Assert.Single(result, d => d.Name == "busybox");
        Assert.Equal(("3.19", "${SHARED}", "3.19"), (alpine.Version, alpine.RawVersion, alpine.ResolvedVersion));
        Assert.Equal(("3.19", "$SHARED", "3.19"), (busybox.Version, busybox.RawVersion, busybox.ResolvedVersion));
        Assert.True(alpine.VersionLocation!.IsUpdatable);
        Assert.Same(alpine.VersionLocation, busybox.VersionLocation);

        // An argument without a default value, or declared after the first FROM, cannot be resolved
        foreach (var (name, version) in new[] { ("python", "${NO_DEFAULT}"), ("ruby", "${STAGE_VERSION}") })
        {
            var dependency = Assert.Single(result, d => d.Name == name);
            Assert.Equal(version, dependency.Version);
            Assert.Null(dependency.ResolvedVersion);
            Assert.True(dependency.NameLocation!.IsUpdatable);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        }

        await alpine.UpdateVersionAsync("3.20", XunitCancellationToken);
        await busybox.UpdateVersionAsync("3.20", XunitCancellationToken);
        await node.UpdateVersionAsync("20.0.0", XunitCancellationToken);
        await sdk.UpdateVersionAsync("9.0", XunitCancellationToken);
        await Assert.Single(result, d => d.Name == "golang").UpdateVersionAsync("1.23", XunitCancellationToken);
        AssertFileContentEqual("Dockerfile", Original
            .Replace("NODE_VERSION=18.20.0", "NODE_VERSION=20.0.0", StringComparison.Ordinal)
            .Replace("SHARED=3.19", "SHARED=3.20", StringComparison.Ordinal)
            .Replace("sdk:8.0", "sdk:9.0", StringComparison.Ordinal)
            .Replace("golang:1.22", "golang:1.23", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Theory]
    [InlineData("compose.yaml")]
    [InlineData("compose.yml")]
    [InlineData("docker-compose.yml")]
    [InlineData("docker-compose.yaml")]
    [InlineData("docker-compose.override.yml")]
    [InlineData("compose.prod.yaml")]
    [InlineData("sub/Docker-Compose.yml")]
    public async Task DockerComposeDependencies(string fileName)
    {
        const string Original = """
            x-common: &common
              image: redis:7.2
            services:
              web:
                image: nginx:1.25
              db:
                image: "postgres:16@sha256:abcdef"
              app:
                build: .
                image: myorg/app:1.0.0
              worker:
                image: ${REGISTRY:-docker.io}/worker:${TAG}
              plain:
                image: busybox
            """;

        AddFile(fileName, Original);
        var result = await GetDependencies<DockerComposeDependencyScanner>();

        Assert.HasCount(4, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "nginx", "1.25", 5, 18),
            (DependencyType.DockerImage, "postgres", "sha256:abcdef", 0, 0),
            (DependencyType.DockerImage, "${REGISTRY:-docker.io}/worker", "${TAG}", 0, 0),
            (DependencyType.DockerImage, "busybox", null, 0, 0));

        var worker = Assert.Single(result, d => d.Name == "${REGISTRY:-docker.io}/worker");
        Assert.Equal("${TAG}", worker.RawVersion);
        Assert.Null(worker.ResolvedVersion);
        Assert.Null(worker.ResolvedVersionLocation);
        Assert.False(worker.VersionLocation!.IsUpdatable);

        // Other scanners of YAML files do not report the images of a compose file
        Assert.Empty(await GetDependencies<AzureDevOpsScanner>());
        Assert.Empty(await GetDependencies<KubernetesDependencyScanner>());

        await Assert.Single(result, d => d.Name == "nginx").UpdateVersionAsync("1.27", XunitCancellationToken);
        AssertFileContentEqual(fileName, Original.Replace("nginx:1.25", "nginx:1.27", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Theory]
    [InlineData("compose.json")]
    [InlineData("mycompose.yml")]
    [InlineData("docker-compose")]
    public async Task DockerComposeDependencies_NotScanned(string fileName)
    {
        AddFile(fileName, """
            services:
              web:
                image: nginx:1.25
            """);

        Assert.Empty(await GetDependencies<DockerComposeDependencyScanner>());
    }

    [Fact]
    public async Task DockerComposeDependencies_MergeKeys()
    {
        AddFile("compose.yml", """
            x-base: &base
              image: node:18
              restart: always
            x-other: &other
              image: other:1
            x-nested: &nested
              <<: *base
            x-build: &build
              build: .
            services:
              web:
                <<: *base
              api:
                <<: *base
              nested:
                <<: *nested
              list:
                <<: [*other, *base]
              own:
                <<: *other
                image: own:1
              built:
                <<: [*build, *other]
            """);

        var result = await GetDependencies<DockerComposeDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "node", "18", 2, 15),
            (DependencyType.DockerImage, "other", "1", 5, 16),
            (DependencyType.DockerImage, "own", "1", 21, 16));

        await Assert.Single(result, dependency => dependency.Name == "node").UpdateVersionAsync("20", XunitCancellationToken);
        Assert.Contains("  image: node:20\n", (await File.ReadAllTextAsync(_directory.GetFullPath("compose.yml"), XunitCancellationToken)).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DockerComposeDependencies_MergeKeysAtTheRoot()
    {
        AddFile("merged/compose.yml", """
            x-common: &common
              services:
                web:
                  image: nginx:1.25
            <<: *common
            """);
        AddFile("own/compose.yml", """
            x-common: &common
              services:
                web:
                  image: nginx:1.26
            <<: *common
            services:
              db:
                image: postgres:16
            """);
        AddFile("list/compose.yml", """
            x-volumes: &volumes
              volumes:
                data:
            x-first: &first
              services:
                cache:
                  image: redis:7.2
            x-second: &second
              services:
                cache:
                  image: redis:7.3
            <<: [*volumes, *first, *second]
            """);

        var result = await GetDependencies<DockerComposeDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "nginx", "1.25", 4, 20),
            (DependencyType.DockerImage, "postgres", "16", 8, 21),
            (DependencyType.DockerImage, "redis", "7.2", 7, 20));
    }

    [Fact]
    public async Task KubernetesDependencies()
    {
        const string Original = """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: web
            spec:
              template:
                spec:
                  initContainers:
                  - name: init
                    image: busybox:1.36
                  containers:
                  - name: web
                    image: nginx:1.25
                  - name: sidecar
                    image: ghcr.io/owner/sidecar@sha256:abcdef
            ---
            apiVersion: batch/v1
            kind: CronJob
            metadata:
              name: job
            spec:
              schedule: "* * * * *"
              jobTemplate:
                spec:
                  template:
                    spec:
                      containers:
                      - name: job
                        image: "alpine:3.19"
            ---
            apiVersion: v1
            kind: Pod
            metadata:
              name: pod
            spec:
              containers:
              - name: app
                image: redis
              ephemeralContainers:
              - name: debug
                image: debian:12
            ---
            apiVersion: v1
            kind: List
            items:
            - apiVersion: apps/v1
              kind: StatefulSet
              spec:
                template:
                  spec:
                    containers:
                    - name: db
                      image: postgres:16
            ---
            apiVersion: v1
            kind: ConfigMap
            data:
              containers: |
                image: not-an-image:1.0
            """;

        AddFile("k8s/manifests.yaml", Original);
        var result = await GetDependencies<KubernetesDependencyScanner>();

        Assert.HasCount(7, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "busybox", "1.36", 10, 24),
            (DependencyType.DockerImage, "nginx", "1.25", 13, 22),
            (DependencyType.DockerImage, "ghcr.io/owner/sidecar", "sha256:abcdef", 0, 0),
            (DependencyType.DockerImage, "alpine", "3.19", 29, 28),
            (DependencyType.DockerImage, "redis", null, 0, 0),
            (DependencyType.DockerImage, "debian", "12", 41, 19),
            (DependencyType.DockerImage, "postgres", "16", 53, 27));

        // Other scanners of YAML files do not report the images of a manifest
        Assert.Empty(await GetDependencies<AzureDevOpsScanner>());

        await Assert.Single(result, d => d.Name == "nginx").UpdateVersionAsync("1.27", XunitCancellationToken);
        AssertFileContentEqual("k8s/manifests.yaml", Original.Replace("nginx:1.25", "nginx:1.27", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Fact]
    public async Task KubernetesDependencies_EscapedKeys()
    {
        AddFile("k8s/containers.yaml", """
            apiVersion: v1
            kind: Pod
            spec:
              "contain\u0065rs":
              - name: web
                image: nginx:1.25
            """);
        AddFile("k8s/kind.yaml", """
            apiVersion: v1
            "k\x69nd": Pod
            spec:
              containers:
              - name: db
                image: postgres:16
            """);

        var result = await GetDependencies<KubernetesDependencyScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "nginx", "1.25", 6, 18),
            (DependencyType.DockerImage, "postgres", "16", 6, 21));
    }

    [Theory]
    [InlineData("chart/templates/deployment.yaml")]
    [InlineData(".github/workflows/deploy.yml")]
    [InlineData("compose.yaml")]
    public async Task KubernetesDependencies_NotScanned(string fileName)
    {
        // A Helm template is a Go template, not a manifest, even when it is valid YAML
        var content = """
            apiVersion: apps/v1
            kind: Deployment
            spec:
              template:
                spec:
                  containers:
                  - name: web
                    image: nginx:1.25
            """;
        if (fileName.Contains("templates", StringComparison.Ordinal))
        {
            content = content.Replace("nginx:1.25", "\"{{ .Values.image.repository }}:{{ .Values.image.tag }}\"", StringComparison.Ordinal);
        }

        AddFile(fileName, content);

        Assert.Empty(await GetDependencies<KubernetesDependencyScanner>());
    }

    [Fact]
    public async Task GlobalJsonFromDependencies()
    {
        const string Original = /*lang=json,strict*/ """
{
  "sdk": {
    "version": "3.1.100",
    "rollForward": "disable"
  },
  "msbuild-sdks": {
    "My.Custom.Sdk" : "5.0.0",
    "My.Other.Sdk": "1.0.0-beta"
  }
}
""";
        const string Expected = /*lang=json,strict*/ """
{
  "sdk": {
    "version": "3.1.400",
    "rollForward": "disable"
  },
  "msbuild-sdks": {
    "My.Custom.Sdk" : "3.1.400",
    "My.Other.Sdk": "3.1.400"
  }
}
""";

        AddFile("global.json", Original);
        var result = await GetDependencies<DotNetGlobalJsonDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.DotNetSdk, Name: null, "3.1.100", 0, 0),
            (DependencyType.NuGet, "My.Custom.Sdk", "5.0.0", 0, 0),
            (DependencyType.NuGet, "My.Other.Sdk", "1.0.0-beta", 0, 0));

        await UpdateDependencies(result, "dummy", "3.1.400");
        AssertFileContentEqual("global.json", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task GlobalJsonDependencies_DuplicateKey_IsSkipped()
    {
        AddFile("global.json", """{"sdk":{"version":"8.0.100","version":"9.0.100"}}""");

        var result = await GetDependencies<DotNetGlobalJsonDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task GlobalJsonDependencies_UnrelatedDuplicateKey()
    {
        AddFile("global.json", """{"sdk":{"version":"11.0.101"},"x":1,"x":2}""");

        var result = await GetDependencies<DotNetGlobalJsonDependencyScanner>();

        var dependency = Assert.Single(result);
        Assert.Equal("11.0.101", dependency.Version);
        await dependency.UpdateVersionAsync("11.0.200", XunitCancellationToken);
        AssertFileContentEqual("global.json", """{"sdk":{"version":"11.0.200"},"x":1,"x":2}""", ignoreNewLines: false);
    }

    [Fact]
    public Task GitSubmodulesFromDependencies() => GitSubmodulesFromDependenciesCore(directory => { });

    [Fact(DisableParallelization = true)]
    public async Task GitSubmodulesFromDependencies_GitProgramOfTheCurrentDirectory_IsNotUsed()
    {
        var currentDirectory = Environment.CurrentDirectory;
        try
        {
            await GitSubmodulesFromDependenciesCore(directory =>
            {
                Environment.CurrentDirectory = directory;

                // A program that is not git: its result is not the one of git
                if (OperatingSystem.IsWindows())
                {
                    File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), Path.Combine(directory, "git.exe"));
                }
                else
                {
                    var path = Path.Combine(directory, "git");
                    File.WriteAllText(path, "#!/bin/sh\nexit 1\n");
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            });
        }
        finally
        {
            Environment.CurrentDirectory = currentDirectory;
        }
    }

    private async Task GitSubmodulesFromDependenciesCore(Action<string> beforeUpdate)
    {
        // Initialize remote repository
        await using var remote = TemporaryDirectory.Create();
        await ExecuteProcess("git", "init", remote.FullPath);
        await ExecuteProcess("git", "config user.name test", remote.FullPath);
        await ExecuteProcess("git", "config user.email test@example.com", remote.FullPath);
        await ExecuteProcess("git", "config commit.gpgsign false", remote.FullPath);
        await File.WriteAllTextAsync(remote.GetFullPath("test.txt"), "content");
        await ExecuteProcess("git", "add .", remote.FullPath);
        await ExecuteProcess("git", "commit -m commit-message", remote.FullPath);

        var head = (await ExecuteProcess("git", "rev-parse HEAD", remote.FullPath)).Trim();
        testOutputHelper.WriteLine("Head: " + head);

        // Initialize current directory
        await ExecuteProcess("git", "init", _directory.FullPath);
        await ExecuteProcess("git", "config user.name test", _directory.FullPath);
        await ExecuteProcess("git", "config user.email test@example.com", _directory.FullPath);
        await ExecuteProcess("git", "config commit.gpgsign false", _directory.FullPath);
        await File.WriteAllTextAsync(_directory.GetFullPath("test.txt"), "content");
        await ExecuteProcess("git", "add .", _directory.FullPath);
        await ExecuteProcess("git", "commit -m commit-message", _directory.FullPath);

        // Add submodule
        await ExecuteProcess2("git", ["-c", "protocol.file.allow=always", "submodule", "add", remote.FullPath, "submodule_path"], _directory.FullPath);

        // List files
        var files = Directory.GetFiles(_directory.FullPath, "*", SearchOption.AllDirectories);
        testOutputHelper.WriteLine("Content of " + _directory.FullPath);
        foreach (var file in files)
        {
            var attr = File.GetAttributes(file);
            testOutputHelper.WriteLine($"{file} ({attr})");
        }

        // Assert
        var result = await GetDependencies<GitSubmoduleDependencyScanner>();
        var dependency = Assert.Single(result, d =>
            d.Type == DependencyType.GitReference &&
            d.Version == head &&
            IsEquivalentPath(d.Name, remote.FullPath));

        Assert.False(dependency.NameLocation!.IsUpdatable);
        Assert.True(dependency.VersionLocation!.IsUpdatable);

        await File.WriteAllTextAsync(remote.GetFullPath("test.txt"), "updated-content");
        await ExecuteProcess("git", "add .", remote.FullPath);
        await ExecuteProcess("git", "commit -m updated-submodule-head", remote.FullPath);
        var updatedHead = (await ExecuteProcess("git", "rev-parse HEAD", remote.FullPath)).Trim();

        beforeUpdate(_directory.FullPath);
        await dependency.UpdateVersionAsync(updatedHead);

        var submoduleHead = (await ExecuteProcess("git", "-C submodule_path rev-parse HEAD", _directory.FullPath)).Trim();
        Assert.Equal(updatedHead, submoduleHead);

        var indexHead = (await ExecuteProcess("git", "rev-parse :submodule_path", _directory.FullPath)).Trim();
        Assert.Equal(updatedHead, indexHead);

        async Task<string> ExecuteProcess(string process, string args, string workingDirectory)
        {
            testOutputHelper.WriteLine($"Executing: '{process}' {args} ({workingDirectory})");
            var processInstance = ProcessWrapper.Create(process)
                .WithArguments(args.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .WithWorkingDirectory(workingDirectory)
                .WithValidation(ProcessValidationMode.None)
                .ExecuteBufferedAsync(XunitCancellationToken);

            var processResult = await processInstance;
            AssertProcessResult(processResult.ExitCode, string.Join('\n', processResult.Output));
            return string.Join('\n', processResult.Output);
        }

        async Task ExecuteProcess2(string process, string[] args, string workingDirectory)
        {
            testOutputHelper.WriteLine($"Executing: '{process}' {string.Join(' ', args)} ({workingDirectory})");
            var processInstance = ProcessWrapper.Create(process)
                .WithArguments(args)
                .WithWorkingDirectory(workingDirectory)
                .WithValidation(ProcessValidationMode.None)
                .ExecuteBufferedAsync(XunitCancellationToken);

            var processResult = await processInstance;
            AssertProcessResult(processResult.ExitCode, string.Join('\n', processResult.Output));
        }

        void AssertProcessResult(int exitCode, string output)
        {
            Assert.Equal(0, exitCode);
            testOutputHelper.WriteLine("git command succeeds\n" + output);
        }

        static bool IsEquivalentPath(string? left, string? right)
        {
            if (left is null || right is null)
                return left is null && right is null;

            var normalizedLeft = left.Replace('\\', '/').TrimEnd('/');
            var normalizedRight = right.Replace('\\', '/').TrimEnd('/');
            return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task GitSubmodulesFromDependenciesInWorktree()
    {
        await using var remote = TemporaryDirectory.Create();
        await ExecuteProcess("git", ["init"], remote.FullPath);
        await ExecuteProcess("git", ["config", "user.name", "test"], remote.FullPath);
        await ExecuteProcess("git", ["config", "user.email", "test@example.com"], remote.FullPath);
        await ExecuteProcess("git", ["config", "commit.gpgsign", "false"], remote.FullPath);
        await File.WriteAllTextAsync(remote.GetFullPath("test.txt"), "content");
        await ExecuteProcess("git", ["add", "."], remote.FullPath);
        await ExecuteProcess("git", ["commit", "-m", "commit-message"], remote.FullPath);

        var head = (await ExecuteProcess("git", ["rev-parse", "HEAD"], remote.FullPath)).Trim();
        testOutputHelper.WriteLine("Head: " + head);

        await ExecuteProcess("git", ["init"], _directory.FullPath);
        await ExecuteProcess("git", ["config", "user.name", "test"], _directory.FullPath);
        await ExecuteProcess("git", ["config", "user.email", "test@example.com"], _directory.FullPath);
        await ExecuteProcess("git", ["config", "commit.gpgsign", "false"], _directory.FullPath);
        await File.WriteAllTextAsync(_directory.GetFullPath("test.txt"), "content");
        await ExecuteProcess("git", ["add", "."], _directory.FullPath);
        await ExecuteProcess("git", ["commit", "-m", "commit-message"], _directory.FullPath);

        await ExecuteProcess("git", ["-c", "protocol.file.allow=always", "submodule", "add", remote.FullPath, "submodule_path"], _directory.FullPath);
        await ExecuteProcess("git", ["add", ".gitmodules", "submodule_path"], _directory.FullPath);
        await ExecuteProcess("git", ["commit", "-m", "add-submodule"], _directory.FullPath);

        await using var worktree = TemporaryDirectory.Create();
        await ExecuteProcess("git", ["worktree", "add", "-b", "scanner-test-worktree", worktree.FullPath], _directory.FullPath);

        var dotGitPath = Path.Combine(worktree.FullPath, ".git");
        Assert.True(File.Exists(dotGitPath));
        Assert.False(Directory.Exists(dotGitPath));

        var options = new ScannerOptions
        {
            DegreeOfParallelism = 1,
            Scanners = [new GitSubmoduleDependencyScanner()],
        };

        var result = await DependencyScanner.ScanDirectoryAsync(worktree.FullPath, options);
        Assert.Contains(result, d =>
            d.Type == DependencyType.GitReference &&
            d.Version == head &&
            IsEquivalentPath(d.Name, remote.FullPath));

        async Task<string> ExecuteProcess(string process, string[] args, string workingDirectory)
        {
            testOutputHelper.WriteLine($"Executing: '{process}' {string.Join(' ', args)} ({workingDirectory})");
            var processInstance = ProcessWrapper.Create(process)
                .WithArguments(args)
                .WithWorkingDirectory(workingDirectory)
                .WithValidation(ProcessValidationMode.None)
                .ExecuteBufferedAsync(XunitCancellationToken);

            var processResult = await processInstance;
            AssertProcessResult(processResult.ExitCode, string.Join('\n', processResult.Output));
            return string.Join('\n', processResult.Output);
        }

        void AssertProcessResult(int exitCode, string output)
        {
            Assert.Equal(0, exitCode);
            testOutputHelper.WriteLine("git command succeeds\n" + output);
        }

        static bool IsEquivalentPath(string? left, string? right)
        {
            if (left is null || right is null)
                return left is null && right is null;

            var normalizedLeft = left.Replace('\\', '/').TrimEnd('/');
            var normalizedRight = right.Replace('\\', '/').TrimEnd('/');
            return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("none")]
    [InlineData(null)]
    public async Task GitSubmodulesFromDependencies_Update_OnlyChangesTheSubmodule(string? updateSetting)
    {
        await using var remote = TemporaryDirectory.Create();
        await InitializeRepositoryAsync(remote.FullPath);
        await CommitFileAsync(remote.FullPath, "f.txt", "1");
        await RunGitAsync(remote.FullPath, "tag", "v1.0");
        await CommitFileAsync(remote.FullPath, "f.txt", "2");
        await RunGitAsync(remote.FullPath, "tag", "v2.0");

        // The repository has a tag with the same name as the one of the submodule
        var root = _directory.FullPath;
        await InitializeRepositoryAsync(root);
        await RunGitAsync(root, "-c", "protocol.file.allow=always", "submodule", "add", remote.FullPath, "lib");
        await RunGitAsync(Path.Combine(root, "lib"), "checkout", "v2.0");
        if (updateSetting is not null)
        {
            await RunGitAsync(root, "config", "-f", ".gitmodules", "submodule.lib.update", updateSetting);
        }

        await RunGitAsync(root, "commit", "-a", "-m", "submodule");
        await RunGitAsync(root, "tag", "v1.0");
        await CommitFileAsync(root, "new.txt", "x");

        // The submodule is not checked out, but its repository is known, so git does not clone it again
        await RunGitAsync(root, "submodule", "deinit", "--force", "lib");

        var head = await RunGitAsync(root, "rev-parse", "HEAD");
        var branch = await RunGitAsync(root, "symbolic-ref", "HEAD");
        var expectedCommit = await RunGitAsync(remote.FullPath, "rev-parse", "v1.0");
        var dependency = Assert.Single(await GetDependencies<GitSubmoduleDependencyScanner>());

        // The value is not an option of git. Nothing changes: the submodule is still not checked out.
        await Assert.ThrowsAsync<ArgumentException>(() => dependency.UpdateVersionAsync("-f", XunitCancellationToken));
        Assert.False(File.Exists(Path.Combine(root, "lib", "f.txt")));

        await dependency.UpdateVersionAsync("v1.0", XunitCancellationToken);

        Assert.Equal(head, await RunGitAsync(root, "rev-parse", "HEAD"));
        Assert.Equal(branch, await RunGitAsync(root, "symbolic-ref", "HEAD"));
        Assert.True(File.Exists(Path.Combine(root, "new.txt")));
        Assert.Contains(expectedCommit, await RunGitAsync(root, "ls-files", "--stage", "lib"), StringComparison.Ordinal);
        Assert.Equal("1", await File.ReadAllTextAsync(Path.Combine(root, "lib", "f.txt"), XunitCancellationToken));

        async Task InitializeRepositoryAsync(string path)
        {
            await RunGitAsync(path, "init");
            await File.AppendAllTextAsync(Path.Combine(path, ".git", "config"), "[user]\nname = test\nemail = test@example.com\n[commit]\ngpgsign = false\n[tag]\ngpgsign = false\n", XunitCancellationToken);
        }

        async Task CommitFileAsync(string path, string name, string content)
        {
            await File.WriteAllTextAsync(Path.Combine(path, name), content, XunitCancellationToken);
            await RunGitAsync(path, "add", name);
            await RunGitAsync(path, "commit", "-m", "commit-message");
        }
    }

    [Fact]
    public async Task GitSubmodulesFromDependencies_Update_DoesNotUseTheRepositoryOfTheEnvironment()
    {
        // The tests run in parallel, so the variables of the process cannot be changed
        var names = (await RunGitAsync(_directory.FullPath, "rev-parse", "--local-env-vars")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains("GIT_DIR", names);
        var environment = names.Append("PATH").ToDictionary(name => name, string? (_) => "value", StringComparer.Ordinal);

        GitSubmoduleDependencyScanner.RemoveRepositoryEnvironmentVariables(environment);

        // As git does for a submodule, the configuration given with "git -c" is kept
        Assert.DoesNotContain("GIT_DIR", environment.Keys);
        Assert.DoesNotContain("GIT_WORK_TREE", environment.Keys);
        Assert.DoesNotContain("GIT_INDEX_FILE", environment.Keys);
        Assert.DoesNotContain("GIT_OBJECT_DIRECTORY", environment.Keys);
        Assert.DoesNotContain("GIT_COMMON_DIR", environment.Keys);
        Assert.Contains("GIT_CONFIG_COUNT", environment.Keys);
        Assert.Contains("PATH", environment.Keys);
    }

    [Theory]
    [InlineData("sha1", 2, false)]
    [InlineData("sha1", 3, false)]
    [InlineData("sha1", 4, false)]
    [InlineData("sha256", 2, false)]
    [InlineData("sha256", 4, false)]
    [InlineData("sha1", 2, true)]
    [InlineData("sha1", 4, true)]
    [InlineData("sha256", 3, true)]
    public async Task GitSubmodulesFromDependencies_IndexFormats(string objectFormat, int indexVersion, bool splitIndex)
    {
        await RunGitAsync(_directory.FullPath, "init", "--object-format=" + objectFormat);
        await RunGitAsync(_directory.FullPath, "config", "index.version", indexVersion is 4 ? "4" : "2");
        if (splitIndex)
        {
            await RunGitAsync(_directory.FullPath, "config", "core.splitIndex", "true");
            await RunGitAsync(_directory.FullPath, "config", "splitIndex.maxPercentChange", "100");
        }

        var hashLength = objectFormat is "sha256" ? 64 : 40;
        AddFile("file.txt", "content");
        AddFile("libs/readme.md", "content");
        await RunGitAsync(_directory.FullPath, "add", "file.txt", "libs/readme.md");

        // Paths sharing prefixes exercise the path compression of index v4
        string[] submodulePaths = ["libs/alpha", "libs/alpha-beta", "libs/alphabet/nested", "libs/b", "vendor/zeta"];
        foreach (var submodulePath in submodulePaths)
        {
            await AddGitLinkAsync(submodulePath, CreateFakeCommitSha(submodulePath, hashLength));
        }

        if (indexVersion is 3 or 4)
        {
            // Intent-to-add entries use the extended flags, which upgrade a version 2 index to version 3
            AddFile("libs/intent-to-add.txt", "content");
            await RunGitAsync(_directory.FullPath, "add", "--intent-to-add", "libs/intent-to-add.txt");
        }

        if (splitIndex)
        {
            await RunGitAsync(_directory.FullPath, "update-index", "--split-index");

            // Changes after the split are stored in the split index as replacements, deletions and additions
            await AddGitLinkAsync("libs/alpha", CreateFakeCommitSha("libs/alpha-updated", hashLength));
            await RunGitAsync(_directory.FullPath, "update-index", "--force-remove", "libs/b");
            await AddGitLinkAsync("libs/gamma", CreateFakeCommitSha("libs/gamma", hashLength));
        }

        var indexContent = await File.ReadAllBytesAsync(_directory.GetFullPath(".git/index"), XunitCancellationToken);
        var actualIndexVersion = GetIndexVersion(indexContent);
        if (splitIndex)
        {
            Assert.True(indexContent.AsSpan().IndexOf("link"u8) >= 0);
            var sharedIndexContent = await File.ReadAllBytesAsync(GetSharedIndexPath(_directory.GetFullPath(".git"), indexContent), XunitCancellationToken);
            actualIndexVersion = Math.Max(actualIndexVersion, GetIndexVersion(sharedIndexContent));
        }

        Assert.Equal(indexVersion, actualIndexVersion);

        // git is the reference
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in (await RunGitAsync(_directory.FullPath, "ls-files", "--stage")).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            var fields = parts[0].Split(' ');
            if (fields[0] == "160000")
            {
                expected.Add(parts[1], fields[1]);
            }
        }

        Assert.HasCount(5, expected);
        AddFile(".gitmodules", string.Concat(expected.Keys.Select(path => $"[submodule \"{path}\"]\n\tpath = {path}\n\turl = https://example.com/{path}.git\n")));

        var result = await GetDependencies<GitSubmoduleDependencyScanner>();
        Assert.Equal(
            expected.Select(item => $"https://example.com/{item.Key}.git@{item.Value}").Order(StringComparer.Ordinal),
            result.Select(d => $"{d.Name}@{d.Version}").Order(StringComparer.Ordinal));

        Task AddGitLinkAsync(string path, string sha) => RunGitAsync(_directory.FullPath, "update-index", "--add", "--cacheinfo", $"160000,{sha},{path}");
    }

    [Fact]
    public async Task GitSubmodulesFromDependencies_GitModulesComments()
    {
        await RunGitAsync(_directory.FullPath, "init");
        string[] submodulePaths = ["libs/a", "libs/b#1", "libs/c", "libs/d"];
        foreach (var submodulePath in submodulePaths)
        {
            await RunGitAsync(_directory.FullPath, "update-index", "--add", "--cacheinfo", $"160000,{CreateFakeCommitSha(submodulePath, 40)},{submodulePath}");
        }

        AddFile(".gitmodules", """
            [submodule "a"] # note
            	path = libs/a # vendored
            	url = https://example.com/a.git ; note
            [submodule "b"]
            	path = "libs/b#1"
            	url = "https://example.com/b.git;x" # comment
            [submodule "c"]
            	path = libs/c
            [submodule "c"]
            	url = https://example.com/\
            c.git
            [submodule "d"]; comment
            	path = libs/d
            	url = "https://example.com/d \"quoted\" \\ .git"
            """.Replace("libs/d", "libs/d\t", StringComparison.Ordinal) + "   ");

        var result = await GetDependencies<GitSubmoduleDependencyScanner>();
        Assert.Equal(
            [
                $"https://example.com/a.git@{CreateFakeCommitSha("libs/a", 40)}",
                $"https://example.com/b.git;x@{CreateFakeCommitSha("libs/b#1", 40)}",
                $"https://example.com/c.git@{CreateFakeCommitSha("libs/c", 40)}",
                $"https://example.com/d \"quoted\" \\ .git@{CreateFakeCommitSha("libs/d", 40)}",
            ],
            result.Select(d => $"{d.Name}@{d.Version}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task GitSubmodulesFromDependencies_MetadataAndRelativeUrls()
    {
        const string GitModules = """
            [submodule "lib"]
                path = libs/lib
                url = ../lib.git
                branch = main
            [submodule "other"]
                path = libs/other
                url = ./../../other/other.git
            [submodule "absolute"]
                path = libs/absolute
                url = https://example.com/absolute.git
            """;

        await RunGitAsync(_directory.FullPath, "init");
        await RunGitAsync(_directory.FullPath, "remote", "add", "origin", "https://github.com/owner/repo.git");
        foreach (var path in new[] { "libs/lib", "libs/other", "libs/absolute" })
        {
            await RunGitAsync(_directory.FullPath, "update-index", "--add", "--cacheinfo", $"160000,{CreateFakeCommitSha(path, 40)},{path}");
        }

        AddFile(".gitmodules", GitModules);
        var result = await GetDependencies<GitSubmoduleDependencyScanner>();

        Assert.HasCount(3, result);
        var lib = Assert.Single(result, d => d.Name == "../lib.git");
        Assert.Equal(CreateFakeCommitSha("libs/lib", 40), lib.Version);
        Assert.True(lib.VersionLocation!.IsUpdatable);
        Assert.Equal("lib", lib.Metadata["name"]);
        Assert.Equal("libs/lib", lib.Metadata["path"]);
        Assert.Equal("main", lib.Metadata["branch"]);
        Assert.Equal("https://github.com/owner/lib.git", lib.Metadata["url"]);

        var other = Assert.Single(result, d => d.Name == "./../../other/other.git");
        Assert.Null(other.Metadata["branch"]);
        Assert.Equal("https://github.com/other/other.git", other.Metadata["url"]);

        var absolute = Assert.Single(result, d => d.Name == "https://example.com/absolute.git");
        Assert.Equal("https://example.com/absolute.git", absolute.Metadata["url"]);

        // Without an index, the submodules are reported without their commit, and a scp-like remote url is supported
        var root = Path.Combine(Path.GetTempPath(), "virtual-" + Guid.NewGuid().ToString("N"));
        var fileSystem = new GitInMemoryFileSystem();
        fileSystem.AddFile(Path.Combine(root, ".gitmodules"), GitModules);
        fileSystem.AddFile(Path.Combine(root, ".git", "config"), "[remote \"upstream\"]\n\turl = https://example.com/upstream.git\n[remote \"origin\"]\n\turl = git@github.com:owner/repo.git\n");

        var options = new ScannerOptions { FileSystem = fileSystem, Scanners = [new GitSubmoduleDependencyScanner()] };
        var noIndexResult = await DependencyScanner.ScanFileAsync(root, Path.Combine(root, ".gitmodules"), options, XunitCancellationToken);
        Assert.HasCount(3, noIndexResult);
        Assert.DoesNotContain(noIndexResult, d => d.Version is not null || d.VersionLocation is not null);
        Assert.Equal("git@github.com:owner/lib.git", Assert.Single(noIndexResult, d => d.Name == "../lib.git").Metadata["url"]);
        Assert.Equal("git@github.com:other/other.git", Assert.Single(noIndexResult, d => d.Name == "./../../other/other.git").Metadata["url"]);

        // Without a remote, a relative url cannot be resolved
        fileSystem.AddFile(Path.Combine(root, ".git", "config"), "[core]\n\tbare = false\n");
        noIndexResult = await DependencyScanner.ScanFileAsync(root, Path.Combine(root, ".gitmodules"), options, XunitCancellationToken);
        Assert.Null(Assert.Single(noIndexResult, d => d.Name == "../lib.git").Metadata["url"]);
    }

    [Fact]
    public async Task GitSubmodulesFromDependencies_ReadsThroughFileSystem()
    {
        const string GitModules = "[submodule \"a\"]\n\tpath = libs/a\n\turl = https://example.com/a.git\n";
        var sha = CreateFakeCommitSha("libs/a", 40);
        await RunGitAsync(_directory.FullPath, "init");
        await RunGitAsync(_directory.FullPath, "update-index", "--add", "--cacheinfo", $"160000,{sha},libs/a");
        AddFile(".gitmodules", GitModules);
        var indexContent = await File.ReadAllBytesAsync(_directory.GetFullPath(".git/index"), XunitCancellationToken);

        // The file system scan finds the submodule on disk
        Assert.Single(await GetDependencies<GitSubmoduleDependencyScanner>());

        // The single-file in-memory scan must not read the repository on disk, so the commit is unknown
        var inMemoryResult = await DependencyScanner.ScanFileAsync(_directory.FullPath, _directory.GetFullPath(".gitmodules"), Encoding.UTF8.GetBytes(GitModules), [new GitSubmoduleDependencyScanner()], XunitCancellationToken);
        var inMemoryDependency = Assert.Single(inMemoryResult);
        Assert.Equal("https://example.com/a.git", inMemoryDependency.Name);
        Assert.Null(inMemoryDependency.Version);
        Assert.Null(inMemoryDependency.VersionLocation);

        // A custom file system is used for the .git directory, the gitdir file of worktrees and their common directory
        var root = Path.Combine(Path.GetTempPath(), "virtual-" + Guid.NewGuid().ToString("N"));
        var fileSystem = new GitInMemoryFileSystem();
        fileSystem.AddFile(Path.Combine(root, "repo", ".gitmodules"), GitModules);
        fileSystem.AddFile(Path.Combine(root, "repo", ".git", "index"), indexContent);
        fileSystem.AddFile(Path.Combine(root, "repo", ".git", "config"), "[core]\n\trepositoryformatversion = 0\n");
        fileSystem.AddFile(Path.Combine(root, "worktree", ".gitmodules"), GitModules);
        fileSystem.AddFile(Path.Combine(root, "worktree", ".git"), "gitdir: ../repo/.git/worktrees/wt\n");
        fileSystem.AddFile(Path.Combine(root, "repo", ".git", "worktrees", "wt", "index"), indexContent);
        fileSystem.AddFile(Path.Combine(root, "repo", ".git", "worktrees", "wt", "commondir"), "../..\n");

        var options = new ScannerOptions { FileSystem = fileSystem, Scanners = [new GitSubmoduleDependencyScanner()] };
        foreach (var repository in new[] { "repo", "worktree" })
        {
            var result = await DependencyScanner.ScanFileAsync(root, Path.Combine(root, repository, ".gitmodules"), options, XunitCancellationToken);
            var dependency = Assert.Single(result);
            Assert.Equal("https://example.com/a.git", dependency.Name);
            Assert.Equal(sha, dependency.Version);
        }

        // On Windows, the git directory cannot be on a network share when the repository is not on the same one
        if (OperatingSystem.IsWindows())
        {
            foreach (var gitDirectory in new[] { "//server/share/repo", @"\\server\share\repo", @"\\?\UNC\server\share\repo", @"\??\UNC\server\share\repo", @"\\.\UNC\server\share\repo" })
            {
                fileSystem.OpenedPaths.Clear();
                fileSystem.AddFile(Path.Combine(root, "worktree", ".git"), "gitdir: " + gitDirectory + "\n");
                Assert.Null(Assert.Single(await DependencyScanner.ScanFileAsync(root, Path.Combine(root, "worktree", ".gitmodules"), options, XunitCancellationToken)).Version);
                Assert.DoesNotContain(fileSystem.OpenedPaths, path => path.Contains("server", StringComparison.Ordinal));
            }

            const string Share = @"\\server\share";
            fileSystem.AddFile(Path.Combine(Share, "worktree", ".gitmodules"), GitModules);
            fileSystem.AddFile(Path.Combine(Share, "worktree", ".git"), "gitdir: //server/share/repo/.git/worktrees/wt\n");
            fileSystem.AddFile(Path.Combine(Share, "repo", ".git", "config"), "[core]\n\trepositoryformatversion = 0\n");
            fileSystem.AddFile(Path.Combine(Share, "repo", ".git", "worktrees", "wt", "index"), indexContent);
            fileSystem.AddFile(Path.Combine(Share, "repo", ".git", "worktrees", "wt", "commondir"), "../..\n");
            Assert.Equal(sha, Assert.Single(await DependencyScanner.ScanFileAsync(Share, Path.Combine(Share, "worktree", ".gitmodules"), options, XunitCancellationToken)).Version);
        }

        // An unknown object format cannot be read
        fileSystem.AddFile(Path.Combine(root, "repo", ".git", "config"), "[extensions]\n\tobjectFormat = sha512\n");
        var unknownFormatDependency = Assert.Single(await DependencyScanner.ScanFileAsync(root, Path.Combine(root, "repo", ".gitmodules"), options, XunitCancellationToken));
        Assert.Null(unknownFormatDependency.Version);
    }

    [Fact]
    public async Task GitSubmodulesFromDependencies_MalformedRepositoryIsSkipped()
    {
        const string GitModules = "[submodule \"a\"]\n\tpath = libs/a\n\turl = https://example.com/a.git\n[submodule \"b\"]\n\tpath = libs/abc\n\turl = https://example.com/b.git\n";

        // A .git file with an invalid gitdir path: the submodules are reported without their commit
        AddFile(".gitmodules", GitModules);
        AddFile(".git", "gitdir: invalid\0path\n");
        var dependencies = await GetDependencies<GitSubmoduleDependencyScanner>();
        Assert.HasCount(2, dependencies);
        Assert.DoesNotContain(dependencies, d => d.Version is not null || d.VersionLocation is not null);

        // A .git directory without an index: opening the directory as a file must not throw
        File.Delete(_directory.GetFullPath(".git"));
        await RunGitAsync(_directory.FullPath, "init");
        dependencies = await GetDependencies<GitSubmoduleDependencyScanner>();
        Assert.HasCount(2, dependencies);
        Assert.DoesNotContain(dependencies, d => d.Version is not null || d.VersionLocation is not null);

        // Truncated and corrupted indexes, in every supported format
        var root = Path.Combine(Path.GetTempPath(), "virtual-" + Guid.NewGuid().ToString("N"));
        var gitModulesPath = Path.Combine(root, ".gitmodules");
        var indexPath = Path.Combine(root, ".git", "index");
        var validIndexes = new List<(byte[] Index, string SharedIndexName, byte[] SharedIndex)>();
        foreach (var indexVersion in new[] { "2", "4" })
        {
            await using var repository = TemporaryDirectory.Create();
            await RunGitAsync(repository.FullPath, "init");
            await RunGitAsync(repository.FullPath, "config", "index.version", indexVersion);
            await RunGitAsync(repository.FullPath, "config", "core.splitIndex", "true");
            await RunGitAsync(repository.FullPath, "config", "splitIndex.maxPercentChange", "100");
            await RunGitAsync(repository.FullPath, "update-index", "--add", "--cacheinfo", $"160000,{CreateFakeCommitSha("libs/a", 40)},libs/a");
            await RunGitAsync(repository.FullPath, "update-index", "--add", "--cacheinfo", $"160000,{CreateFakeCommitSha("libs/abc", 40)},libs/abc");
            await RunGitAsync(repository.FullPath, "update-index", "--split-index");
            await RunGitAsync(repository.FullPath, "update-index", "--cacheinfo", $"160000,{CreateFakeCommitSha("libs/a2", 40)},libs/a");
            await RunGitAsync(repository.FullPath, "update-index", "--add", "--cacheinfo", $"160000,{CreateFakeCommitSha("libs/c", 40)},libs/c");

            var index = await File.ReadAllBytesAsync(repository.GetFullPath(".git/index"), XunitCancellationToken);
            var sharedIndexPath = GetSharedIndexPath(repository.GetFullPath(".git"), index);
            validIndexes.Add((index, Path.GetFileName(sharedIndexPath), await File.ReadAllBytesAsync(sharedIndexPath, XunitCancellationToken)));
        }

        foreach (var (index, sharedIndexName, sharedIndex) in validIndexes)
        {
            var candidates = new List<(byte[] Index, byte[] SharedIndex)> { (index, sharedIndex) };
            for (var length = 0; length < index.Length; length++)
            {
                candidates.Add((index[..length], sharedIndex));
            }

            for (var length = 0; length < sharedIndex.Length; length++)
            {
                candidates.Add((index, sharedIndex[..length]));
            }

            // Deterministic byte corruptions of both files
            foreach (var target in new[] { index, sharedIndex })
            {
                for (var position = 0; position < target.Length; position++)
                {
                    foreach (var value in new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFF, (byte)(target[position] ^ 0x40) })
                    {
                        var corrupted = target.ToArray();
                        corrupted[position] = value;
                        candidates.Add(target == index ? (corrupted, sharedIndex) : (index, corrupted));
                    }
                }
            }

            foreach (var (candidateIndex, candidateSharedIndex) in candidates)
            {
                var fileSystem = new GitInMemoryFileSystem();
                fileSystem.AddFile(gitModulesPath, GitModules);
                fileSystem.AddFile(indexPath, candidateIndex);
                fileSystem.AddFile(Path.Combine(root, ".git", sharedIndexName), candidateSharedIndex);

                var options = new ScannerOptions { FileSystem = fileSystem, Scanners = [new GitSubmoduleDependencyScanner()] };
                var result = await DependencyScanner.ScanFileAsync(root, gitModulesPath, options, XunitCancellationToken);
                Assert.True(result.Count <= 2);
            }
        }
    }

    private static int GetIndexVersion(byte[] indexContent) => (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(indexContent.AsSpan(4, 4));

    // git does not delete the previous shared indexes right away, so find the one referenced by the link extension
    private static string GetSharedIndexPath(string gitDirectory, byte[] indexContent)
    {
        return Assert.Single(Directory.GetFiles(gitDirectory, "sharedindex.*"), path =>
        {
            var hash = Convert.FromHexString(Path.GetExtension(path).TrimStart('.'));
            return indexContent.AsSpan().IndexOf("link"u8) is var linkIndex and >= 0 && indexContent.AsSpan(linkIndex + 8).StartsWith(hash);
        });
    }

    private static string CreateFakeCommitSha(string seed, int length)
    {
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..length].PadRight(length, 'a');
    }

    private async Task<string> RunGitAsync(string workingDirectory, params string[] arguments)
    {
        testOutputHelper.WriteLine($"Executing: git {string.Join(' ', arguments)} ({workingDirectory})");
        var result = await ProcessWrapper.Create("git")
            .WithArguments(arguments)
            .WithWorkingDirectory(workingDirectory)
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync(XunitCancellationToken);

        var output = string.Join('\n', result.Output.StandardOutput.Select(line => line.Text));
        testOutputHelper.WriteLine(string.Join('\n', result.Output));
        Assert.Equal(0, result.ExitCode);
        return output;
    }

    private sealed class GitInMemoryFileSystem : IFileSystem
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

        public void AddFile(string path, byte[] content) => _files[path] = content;

        public void AddFile(string path, string content) => _files[path] = Encoding.UTF8.GetBytes(content);

        /// <summary>The paths that were opened, whether the files exist or not.</summary>
        public ConcurrentQueue<string> OpenedPaths { get; } = new();

        public Stream OpenRead(string path)
        {
            OpenedPaths.Enqueue(path);
            return _files.TryGetValue(path, out var content) ? new MemoryStream(content, writable: false) : throw new FileNotFoundException("File not found", path);
        }

        public Stream OpenReadWrite(string path) => throw new NotSupportedException();

        public IEnumerable<string> GetFiles(string path, string pattern, SearchOption searchOptions) => throw new NotSupportedException();
    }

    [Fact]
    public async Task GitHubActions()
    {
        const string Path = ".github/workflows/sample.yml";
        const string Original = """
name: demo
on: [push]
jobs:
    check-bats-version:
        runs-on: ubuntu-latest
        steps:
            - uses: actions/checkout@v2
            - uses: actions/setup-node@v1
            - uses: docker://test/setup:v3
            - uses: "docker://image/without/version"
            - uses: "sample-org/project/.github/workflows/test@main"
            - run: npm install -g bats
            - run: bats -v
        container:
            image: node:10.16-jessie
        services:
            nginx:
                image: nginx:latest
            redis:
                image: redis:1.0
            service3:
                image: alpine
    job_template:
        uses: sample/template.yml@v1
""";
        const string Expected = """
name: demo
on: [push]
jobs:
    check-bats-version:
        runs-on: ubuntu-latest
        steps:
            - uses: dummy1@v3.0.0
            - uses: dummy2@v3.0.0
            - uses: docker://dummy3:v3.0.0
            - uses: "docker://dummy4"
            - uses: "dummy5@v3.0.0"
            - run: npm install -g bats
            - run: bats -v
        container:
            image: dummy6:v3.0.0
        services:
            nginx:
                image: dummy7:v3.0.0
            redis:
                image: dummy8:v3.0.0
            service3:
                image: dummy9
    job_template:
        uses: dummy10@v3.0.0
""";

        AddFile(Path, Original);
        var result = await GetDependencies<GitHubActionsScanner>();
        AssertContainDependency(result,
            (DependencyType.GitHubActions, "actions/checkout", "v2", 7, 38),
            (DependencyType.GitHubActions, "actions/setup-node", "v1", 8, 40),
            (DependencyType.DockerImage, "test/setup", "v3", 9, 41),
            (DependencyType.DockerImage, "image/without/version", null, 0, 0),
            (DependencyType.GitHubActions, "sample-org/project/.github/workflows/test", "main", 11, 64),
            (DependencyType.DockerImage, "node", "10.16-jessie", 15, 25),
            (DependencyType.DockerImage, "nginx", "latest", 18, 30),
            (DependencyType.DockerImage, "redis", "1.0", 20, 30),
            (DependencyType.DockerImage, "alpine", null, 0, 0));

        await UpdateDependencies(result, "dummy", "v3.0.0");
        AssertFileContentEqual(Path, Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task GitHubActions_ParallelSteps()
    {
        const string Path = ".github/workflows/sample.yml";
        const string Original = """
name: demo
on: [push]
jobs:
    build:
        runs-on: ubuntu-latest
        steps:
            - uses: actions/checkout@v2
            - parallel:
                - uses: actions/setup-node@v1
                - uses: docker://alpine:3.8
                - parallel:
                    - uses: actions/cache@v4
            - uses: actions/upload-artifact@v4
              background: true
""";
        AddFile(Path, Original);
        var result = await GetDependencies<GitHubActionsScanner>();
        Assert.Equal(
            ["actions/cache", "actions/checkout", "actions/setup-node", "actions/upload-artifact", "alpine"],
            result.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task GitHubActions_WrongPath_NoDependency()
    {
        const string Path = "sample/.github/workflows/sample.yml";
        const string Original = """
name: demo
on: [push]
jobs:
    check-bats-version:
        runs-on: ubuntu-latest
        steps:
            - uses: actions/checkout@v2
            - uses: actions/setup-node@v1
""";
        AddFile(Path, Original);
        var result = await GetDependencies<GitHubActionsScanner>();
        Assert.Empty(result);
    }

    [Theory]
    [InlineData("jobs:\n  build:\n    steps:\n      - uses: &a")]
    [InlineData("jobs:\n  build:\n    steps:\n      - uses: &a\n")]
    [InlineData("jobs:\n  build:\n    steps:\n      - uses:")]
    [InlineData("jobs:\n  build:\n    steps:\n      - uses: ''")]
    public async Task GitHubActions_EmptyUses_NoDependency(string content)
    {
        AddFile(".github/workflows/sample.yml", content);
        var result = await GetDependencies<GitHubActionsScanner>();
        Assert.Empty(result);
    }

    [Fact]
    public async Task GitHubActions_ImageReferencesAndLocalActions()
    {
        const string Path = ".github/workflows/sample.yml";
        const string Original = """
jobs:
  build:
    runs-on: ubuntu-latest
    container: localhost:5000/node:18
    services:
      db:
        image: postgres@sha256:abcdef
    steps:
      - uses: ./.github/actions/local
      - uses: ../shared/action
      - uses: docker://localhost:5000/tool:2.0
      - uses: actions/checkout@v4
      - uses: $/actions/local
  reusable:
    uses: ./.github/workflows/reusable.yml
  self:
    uses: $/.github/workflows/reusable.yml
""";
        const string Expected = """
jobs:
  build:
    runs-on: ubuntu-latest
    container: dummy1:3.0.0
    services:
      db:
        image: dummy2@sha256:abcdef
    steps:
      - uses: ./.github/actions/local
      - uses: ../shared/action
      - uses: docker://dummy3:3.0.0
      - uses: dummy4@3.0.0
      - uses: $/actions/local
  reusable:
    uses: ./.github/workflows/reusable.yml
  self:
    uses: $/.github/workflows/reusable.yml
""";

        AddFile(Path, Original);
        var result = await GetDependencies<GitHubActionsScanner>();
        Assert.HasCount(4, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "localhost:5000/node", "18", 4, 36),
            (DependencyType.DockerImage, "postgres", "sha256:abcdef", 0, 0),
            (DependencyType.DockerImage, "localhost:5000/tool", "2.0", 11, 44),
            (DependencyType.GitHubActions, "actions/checkout", "v4", 12, 32));
        Assert.False(Assert.Single(result, d => d.Name == "postgres").VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "3.0.0");
        AssertFileContentEqual(Path, Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task GitHubActions_ScalarStylesAndAliases()
    {
        const string Path = ".github/workflows/sample.yml";
        const string Original = """
jobs:
  build:
    steps:
      - uses: 'actions/checkout@v1'
      - uses: "actions/setup-node@v2"
      - uses: "actions/setup-dotnet@v\x33"
      - uses: >-
          actions/cache@v4
      - uses: &upload actions/upload-artifact@v5
      - uses: *upload
      - uses: !!str actions/download-artifact@v6
""";
        const string Expected = """
jobs:
  build:
    steps:
      - uses: 'dummy1@v9'
      - uses: "dummy2@v9"
      - uses: "actions/setup-dotnet@v\x33"
      - uses: >-
          actions/cache@v4
      - uses: &upload dummy3@v9
      - uses: *upload
      - uses: !!str dummy4@v9
""";

        AddFile(Path, Original);
        var result = await GetDependencies<GitHubActionsScanner>();
        Assert.HasCount(6, result);
        AssertContainDependency(result,
            (DependencyType.GitHubActions, "actions/checkout", "v1", 4, 33),
            (DependencyType.GitHubActions, "actions/setup-node", "v2", 5, 35),
            (DependencyType.GitHubActions, "actions/setup-dotnet", "v3", 0, 0),
            (DependencyType.GitHubActions, "actions/cache", "v4", 0, 0),
            (DependencyType.GitHubActions, "actions/upload-artifact", "v5", 9, 47),
            (DependencyType.GitHubActions, "actions/download-artifact", "v6", 11, 47));

        var escaped = Assert.Single(result, d => d.Name == "actions/setup-dotnet");
        Assert.False(escaped.NameLocation!.IsUpdatable);
        Assert.False(escaped.VersionLocation!.IsUpdatable);

        var folded = Assert.Single(result, d => d.Name == "actions/cache");
        Assert.False(folded.NameLocation!.IsUpdatable);
        Assert.False(folded.VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "v9");
        AssertFileContentEqual(Path, Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task GitHubActions_ActionMetadataFiles()
    {
        AddFile("actions/composite/action.yml", """
            name: composite
            runs:
              using: composite
              steps:
                - uses: actions/setup-node@v4
                - uses: ./local
            """);
        AddFile("actions/docker/action.yaml", """
            name: docker
            runs:
              using: docker
              image: docker://alpine:3.20
            """);
        AddFile("actions/dockerfile/action.yml", """
            runs:
              using: docker
              image: Dockerfile
            """);

        var result = await GetDependencies<GitHubActionsScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.GitHubActions, "actions/setup-node", "v4", 5, 32),
            (DependencyType.DockerImage, "alpine", "3.20", 4, 26));
    }

    [Fact]
    public async Task GitHubActions_RootDirectoryWithTrailingSeparator()
    {
        AddFile(".github/workflows/sample.yml", """
            jobs:
              build:
                steps:
                  - uses: actions/checkout@v4
            """);

        var rootDirectory = _directory.FullPath.Value + System.IO.Path.DirectorySeparatorChar;
        var filePath = _directory.GetFullPath(".github/workflows/sample.yml");
        var result = await DependencyScanner.ScanFileAsync(rootDirectory, filePath, new ScannerOptions { Scanners = [new GitHubActionsScanner()] }, XunitCancellationToken);

        Assert.Single(result, d => d.Name == "actions/checkout");
    }

    [Fact]
    public async Task GitHubActions_LockFile()
    {
        AddFile(".github/workflows/actions.lock", """
            # This file is machine-generated by `gh actions-lock`.
            # Do not edit by hand; run `gh actions-lock` to update.
            # Docs: https://gh.io/actions-lockfile
            version: 'v0.0.3'
            workflows:
                '.github/workflows/release.yml':
                    - 'actions/checkout@v6.0.2'
                    - 'cli/gh-extension-precompile@v2.1.0'
            dependencies:
                'actions/attest@67422f5511b7ff725f4dbd6fb9bd2cd925c65a8d':
                    ref: 'v1.4.1'
                    commit: 'sha1-67422f5511b7ff725f4dbd6fb9bd2cd925c65a8d'
                    owner_id: 44036562
                    repo_id: 760701061
                'actions/checkout@v6.0.2':
                    hostname: 'github.com'
                    ref: 'v6.0.2'
                    commit: 'sha1-de0fac2e4500dabe0009e67214ff5f5447ce83dd'
                    owner_id: 44036562
                    repo_id: 197814629
                'cli/gh-extension-precompile@v2.1.0':
                    ref: 'v2.1.0'
                    commit: 'sha1-9e2237c30f869ad3bcaed6a4be2cd43564dd421b'
                    owner_id: 59704711
                    repo_id: 421583656
                    uses:
                        - 'actions/attest@67422f5511b7ff725f4dbd6fb9bd2cd925c65a8d'
            """);
        AddFile(".github/workflows/release.yml", """
            jobs:
              release:
                steps:
                  - uses: actions/checkout@v6.0.2
                  - uses: cli/gh-extension-precompile@v2.1.0
            """);

        // The workflows are scanned by GitHubActionsScanner
        var result = await GetDependencies<GitHubActionsLockFileDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.GitHubActions, "actions/attest", "67422f5511b7ff725f4dbd6fb9bd2cd925c65a8d", 0, 0),
            (DependencyType.GitHubActions, "actions/checkout", "v6.0.2", 0, 0),
            (DependencyType.GitHubActions, "cli/gh-extension-precompile", "v2.1.0", 0, 0));

        var attest = Assert.Single(result, d => d.Name == "actions/attest");
        Assert.Equal("sha1-67422f5511b7ff725f4dbd6fb9bd2cd925c65a8d", attest.Metadata["commit"]);
        Assert.Equal("v1.4.1", attest.Metadata["ref"]);
        Assert.Null(attest.Metadata["hostname"]);
        Assert.Equal(44036562L, attest.Metadata["ownerId"]);
        Assert.Equal(760701061L, attest.Metadata["repoId"]);

        var checkout = Assert.Single(result, d => d.Name == "actions/checkout");
        Assert.Equal("sha1-de0fac2e4500dabe0009e67214ff5f5447ce83dd", checkout.Metadata["commit"]);
        Assert.Equal("v6.0.2", checkout.Metadata["ref"]);
        Assert.Equal("github.com", checkout.Metadata["hostname"]);

        // The lock file records the commit of each action, so its entries are not updatable
        foreach (var dependency in result)
        {
            Assert.False(dependency.NameLocation!.IsUpdatable);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
        }

        Assert.HasCount(2, await GetDependencies<GitHubActionsScanner>());
    }

    [Fact]
    public async Task GitHubActions_LockFile_Version001()
    {
        AddFile(".github/workflows/actions.lock", """
            version: v0.0.1
            workflows:
              .github/workflows/ci.yml:
                - actions/checkout@v4:sha1-34e114876b0b11c390a56381ad16ebd13914f8d5
            dependencies:
              actions/checkout@v4:sha1-34e114876b0b11c390a56381ad16ebd13914f8d5:
                tag: v4.3.1
                commit: sha1-34e114876b0b11c390a56381ad16ebd13914f8d5
                owner_id: 44036562
                repo_id: 197814629
              actions/setup-go@main:sha256-0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef:
                branch: main
                commit: sha256-0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
                owner_id: 44036562
                repo_id: 192624594
            """);

        var result = await GetDependencies<GitHubActionsLockFileDependencyScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.GitHubActions, "actions/checkout", "v4", 0, 0),
            (DependencyType.GitHubActions, "actions/setup-go", "main", 0, 0));

        var checkout = Assert.Single(result, d => d.Name == "actions/checkout");
        Assert.Equal("v4.3.1", checkout.Metadata["ref"]);
        Assert.Equal("sha1-34e114876b0b11c390a56381ad16ebd13914f8d5", checkout.Metadata["commit"]);

        var setupGo = Assert.Single(result, d => d.Name == "actions/setup-go");
        Assert.Equal("main", setupGo.Metadata["ref"]);
        Assert.Equal("sha256-0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", setupGo.Metadata["commit"]);
    }

    [Fact]
    public async Task GitHubActions_LockFile_InvalidEntries()
    {
        AddFile(".github/workflows/actions.lock", """
            version: v0.0.3
            dependencies:
              actions/checkout:
                ref: v4
              '@v4':
                ref: v4
              'actions/cache@':
                ref: v4
              'actions/setup-node@:sha1-34e114876b0b11c390a56381ad16ebd13914f8d5':
                ref: v4
              actions/setup-dotnet@v5: invalid
              actions/upload-artifact@v6:
                ref: ''
                owner_id: -1
                repo_id: abc
            """);

        var result = await GetDependencies<GitHubActionsLockFileDependencyScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.GitHubActions, "actions/setup-dotnet", "v5", 0, 0),
            (DependencyType.GitHubActions, "actions/upload-artifact", "v6", 0, 0));
        Assert.All(result, dependency =>
        {
            Assert.Null(dependency.Metadata["commit"]);
            Assert.Null(dependency.Metadata["ref"]);
            Assert.Null(dependency.Metadata["hostname"]);
            Assert.Null(dependency.Metadata["ownerId"]);
            Assert.Null(dependency.Metadata["repoId"]);
        });
    }

    [Theory]
    [InlineData("actions.lock")]
    [InlineData(".github/actions.lock")]
    [InlineData(".github/workflows/Actions.lock")]
    [InlineData(".github/workflows/nested/actions.lock")]
    [InlineData("sample/.github/workflows/actions.lock")]
    public async Task GitHubActions_LockFile_WrongPath_NoDependency(string path)
    {
        AddFile(path, """
            version: v0.0.3
            dependencies:
              actions/checkout@v4:
                ref: v4
                commit: sha1-34e114876b0b11c390a56381ad16ebd13914f8d5
                owner_id: 44036562
                repo_id: 197814629
            """);

        var result = await GetDependencies<GitHubActionsLockFileDependencyScanner>();
        Assert.Empty(result);
    }

    [Theory]
    [InlineData("dependencies: [actions/checkout@v4]")]
    [InlineData("dependencies: actions/checkout@v4")]
    [InlineData("- actions/checkout@v4")]
    [InlineData("dependencies: {")]
    [InlineData("")]
    public async Task GitHubActions_LockFile_InvalidContent_NoDependency(string content)
    {
        AddFile(".github/workflows/actions.lock", content);

        var result = await GetDependencies<GitHubActionsLockFileDependencyScanner>();
        Assert.Empty(result);
    }

    [Fact]
    public async Task Regex()
    {
        const string Original = """
            container:
              image: node:10
            services:
              abc
            """;
        const string Expected = """
            container:
              image: dummy1:v3.0.0
            services:
              abc
            """;

        AddFile("custom/sample.yml", Original);
        var result = await GetDependencies<RegexScanner>([new RegexScanner()
        {
            FilePatterns = new GlobCollection(Glob.Parse("**/*", GlobDialect.Standard)),
            DependencyType = DependencyType.DockerImage,
            Regex = DockerImageWithVersionRegex(),
        }]);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "node", "10", 2, 15));

        await UpdateDependencies(result, "dummy", "v3.0.0");
        AssertFileContentEqual("custom/sample.yml", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task Regex_FirstLine()
    {
        const string Original = """
            image: node:10
            image: alpine:3
            """;
        const string Expected = """
            image: dummy1:2.0.0
            image: dummy2:2.0.0
            """;

        AddFile("custom/sample.yml", Original);
        var result = await GetDependencies<RegexScanner>([new RegexScanner()
        {
            FilePatterns = new GlobCollection(Glob.Parse("**/*", GlobDialect.Standard)),
            DependencyType = DependencyType.DockerImage,
            Regex = DockerImageWithVersionRegex(),
        }]);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "node", "10", 1, 13),
            (DependencyType.DockerImage, "alpine", "3", 2, 15));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("custom/sample.yml", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task Regex_OptionalVersion()
    {
        const string Original = """
            container:
              image: node
            services:
              abc
            """;
        const string Expected = """
            container:
              image: dummy1
            services:
              abc
            """;

        AddFile("custom/sample.yml", Original);
        var result = await GetDependencies<RegexScanner>([new RegexScanner()
        {
            FilePatterns = new GlobCollection(Glob.Parse("**/*", GlobDialect.Standard)),
            DependencyType = DependencyType.DockerImage,
            Regex = DockerImageWithOptionalVersionRegex(),
        }]);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "node", null, 0, 0));

        await UpdateDependencies(result, "dummy", "v3.0.0");
        AssertFileContentEqual("custom/sample.yml", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task Regex_LeavesTheSharedStreamOpenForTheNextScanner()
    {
        AddFile("package.json", /*lang=json,strict*/ """
{
  "dependencies": {
    "a": "1.0.0"
  }
}
""");

        var result = await GetDependencies<NpmPackageJsonDependencyScanner>([
            new RegexScanner
            {
                FilePatterns = new GlobCollection(Glob.Parse("**/*", GlobDialect.Standard)),
                DependencyType = DependencyType.DockerImage,
                Regex = DockerImageWithVersionRegex(),
            },
            new NpmPackageJsonDependencyScanner(),
        ]);

        AssertContainDependency(result, (DependencyType.Npm, "a", "1.0.0", 0, 0));
    }

    [Fact]
    public async Task Regex_FilePatternsAreRelativeToTheRootDirectory()
    {
        AddFile("build/ci.yml", "image: node:10");
        AddFile("other/build/ci.yml", "image: node:11");
        AddFile("root.yml", "image: node:12");

        var relativeResult = await GetDependencies<RegexScanner>([new RegexScanner()
        {
            FilePatterns = new GlobCollection(Glob.Parse("build/*.yml", GlobDialect.Standard)),
            DependencyType = DependencyType.DockerImage,
            Regex = DockerImageWithVersionRegex(),
        }]);
        Assert.HasCount(1, relativeResult);
        AssertContainDependency(relativeResult, (DependencyType.DockerImage, "node", "10", 1, 13));

        var recursiveResult = await GetDependencies<RegexScanner>([new RegexScanner()
        {
            FilePatterns = new GlobCollection(Glob.Parse("**/*.yml", GlobDialect.Standard)),
            DependencyType = DependencyType.DockerImage,
            Regex = DockerImageWithVersionRegex(),
        }]);
        Assert.HasCount(3, recursiveResult);
        AssertContainDependency(recursiveResult,
            (DependencyType.DockerImage, "node", "10", 1, 13),
            (DependencyType.DockerImage, "node", "11", 1, 13),
            (DependencyType.DockerImage, "node", "12", 1, 13));
    }

    [Fact]
    public async Task Regex_LineBreaks()
    {
        AddFile("custom/sample.yml", "a\r\nimage: node:10\rimage: alpine:3\n\nimage: nginx:1");

        var result = await GetDependencies<RegexScanner>([new RegexScanner()
        {
            FilePatterns = new GlobCollection(Glob.Parse("**/*", GlobDialect.Standard)),
            DependencyType = DependencyType.DockerImage,
            Regex = DockerImageWithVersionRegex(),
        }]);

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "node", "10", 2, 13),
            (DependencyType.DockerImage, "alpine", "3", 3, 15),
            (DependencyType.DockerImage, "nginx", "1", 5, 14));
        var nginx = Assert.Single(result, d => d.Name == "nginx");
        Assert.Equal(5, ((ILocationLineInfo)nginx.NameLocation!).LineNumber);
        Assert.Equal(8, ((ILocationLineInfo)nginx.NameLocation!).LinePosition);
    }

    [Fact]
    public async Task DotNetToolsDependencies()
    {
        const string Original = /*lang=json,strict*/ """
{
  "version": 1,
  "isRoot": true,
  "tools": {
    "dotnet-validate": {
      "version": "0.0.1-preview.130",
      "commands": [
        "dotnet-validate"
      ]
    },
    "dotnet-format": {
      "version": "5.0.211103",
      "commands": [
        "dotnet-format"
      ]
    }
  }
}
""";

        const string Expected = /*lang=json,strict*/ """
{
  "version": 1,
  "isRoot": true,
  "tools": {
    "dotnet-validate": {
      "version": "2.0.0",
      "commands": [
        "dotnet-validate"
      ]
    },
    "dotnet-format": {
      "version": "2.0.0",
      "commands": [
        "dotnet-format"
      ]
    }
  }
}
""";

        AddFile("dotnet-tools.json", Original);
        var result = await GetDependencies<DotNetToolManifestDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.NuGet, "dotnet-validate", "0.0.1-preview.130", 0, 0),
            (DependencyType.NuGet, "dotnet-format", "5.0.211103", 0, 0));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("dotnet-tools.json", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task DotNetToolsDependencies_InvalidUtf8_IsSkipped()
    {
        AddFile("dotnet-tools.json", [.. """{"version":1,"tools":{"dotnet-format":{"version":"5."""u8, 0xFF, .. "\"}}}"u8]);

        var result = await GetDependencies<DotNetToolManifestDependencyScanner>();

        Assert.Empty(result);
    }

    [Fact]
    public async Task SwiftPackageResolvedDependencies()
    {
        const string Original = /*lang=json,strict*/ """
{
  "version": 2,
  "pins": [
    {
      "identity": "swift-nio",
      "kind": "remoteSourceControl",
      "location": "https://github.com/apple/swift-nio.git",
      "state": {
        "revision": "3ef4f4ec7fcd0d949f79e421bd1209e7ee48357f",
        "version": "2.76.0"
      }
    },
    {
      "identity": "swift-log",
      "kind": "remoteSourceControl",
      "location": "https://github.com/apple/swift-log.git",
      "state": {
        "branch": "main",
        "revision": "01f8f2c34d3ebd20e607d06c3ca4d62f6ec4f234"
      }
    },
    {
      "identity": "swift-collections",
      "kind": "remoteSourceControl",
      "location": "https://github.com/apple/swift-collections.git",
      "state": {
        "revision": "671108c96644956dddcd89dd59c203dcdb36cec7"
      }
    }
  ]
}
""";

        const string Expected = /*lang=json,strict*/ """
{
  "version": 2,
  "pins": [
    {
      "identity": "dummy1",
      "kind": "remoteSourceControl",
      "location": "https://github.com/apple/swift-nio.git",
      "state": {
        "revision": "3ef4f4ec7fcd0d949f79e421bd1209e7ee48357f",
        "version": "2.76.0"
      }
    },
    {
      "identity": "dummy2",
      "kind": "remoteSourceControl",
      "location": "https://github.com/apple/swift-log.git",
      "state": {
        "branch": "main",
        "revision": "01f8f2c34d3ebd20e607d06c3ca4d62f6ec4f234"
      }
    },
    {
      "identity": "dummy3",
      "kind": "remoteSourceControl",
      "location": "https://github.com/apple/swift-collections.git",
      "state": {
        "revision": "2.0.0"
      }
    }
  ]
}
""";

        AddFile("Package.resolved", Original);
        var result = await GetDependencies<SwiftPackageLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "swift-nio", "2.76.0", 0, 0),
            (DependencyType.SwiftPackage, "swift-log", "main", 0, 0),
            (DependencyType.SwiftPackage, "swift-collections", "671108c96644956dddcd89dd59c203dcdb36cec7", 0, 0));

        // SwiftPM checks out the pinned revision, so only a revision-only pin can be updated without leaving the pin inconsistent
        Assert.False(Assert.Single(result, d => d.Name == "swift-nio").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "swift-log").VersionLocation!.IsUpdatable);
        Assert.True(Assert.Single(result, d => d.Name == "swift-collections").VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Package.resolved", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task SwiftPackageResolvedDependencies_V1Schema()
    {
        const string Original = /*lang=json,strict*/ """
{
  "object": {
    "pins": [
      {
        "package": "alamofire",
        "repositoryURL": "https://github.com/alamofire/alamofire.git",
        "state": {
          "branch": null,
          "revision": "1c8560d32e6c41f6ad4c235f5be9c6f2248f5d7c",
          "version": "5.8.0"
        }
      }
    ]
  },
  "version": 1
}
""";

        const string Expected = /*lang=json,strict*/ """
{
  "object": {
    "pins": [
      {
        "package": "dummy1",
        "repositoryURL": "https://github.com/alamofire/alamofire.git",
        "state": {
          "branch": null,
          "revision": "1c8560d32e6c41f6ad4c235f5be9c6f2248f5d7c",
          "version": "5.8.0"
        }
      }
    ]
  },
  "version": 1
}
""";

        AddFile("Package.resolved", Original);
        var result = await GetDependencies<SwiftPackageLockFileDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "alamofire", "5.8.0", 0, 0));
        Assert.False(Assert.Single(result).VersionLocation!.IsUpdatable);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Package.resolved", Expected, ignoreNewLines: true);
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies()
    {
        const string Original = """
            // .package(url: "https://example.com/ignored.git", from: "0.0.1")
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(url: "https://github.com/apple/swift-nio.git", from: "2.76.0"),
                    .package(
                        id: "apple/swift-collections",
                        .upToNextMajor(from: "1.1.0")
                    ),
                    .package(path: "../LocalPackage")
                ]
            )
            """;

        const string Expected = """
            // .package(url: "https://example.com/ignored.git", from: "0.0.1")
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(url: "https://github.com/apple/swift-nio.git", exact: "2.0.0"),
                    .package(
                        id: "apple/swift-collections",
                        .upToNextMajor(from: "1.1.0")
                    ),
                    .package(path: "../LocalPackage")
                ]
            )
            """;

        AddFile("Package.swift", Original);
        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-nio.git", "from: \"2.76.0\"", 0, 0),
            (DependencyType.SwiftPackage, "apple/swift-collections", ".upToNextMajor(from: \"1.1.0\")", 0, 0),
            (DependencyType.SwiftPackage, "../LocalPackage", null, 0, 0));

        var swiftNioDependency = Assert.Single(result, d => d.Name == "https://github.com/apple/swift-nio.git");
        await swiftNioDependency.UpdateVersionAsync("exact: \"2.0.0\"");
        AssertFileContentEqual("Package.swift", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_RequirementArgumentIsSelectedExplicitly()
    {
        const string Original = """
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(url: "https://github.com/apple/swift-nio.git", from: "2.76.0", traits: [.defaults]),
                    .package(name: "Legacy", url: "https://example.com/legacy.git", .exact("1.2.3")),
                    .package(url: "https://example.com/range.git", "1.0.0"..<"2.0.0"),
                    .package(url: "https://example.com/closed-range.git", "1.0.0"..."1.5.0"),
                    .package(url: "https://example.com/minor.git", .upToNextMinor(from: "1.1.0")),
                    .package(url: "https://example.com/branch.git", branch: "main"),
                    .package(url: "https://example.com/revision.git", revision: "abc123"),
                    .package(url: "https://example.com/old-branch.git", .branch("develop")),
                    .package(url: "https://example.com/qualified.git", Package.Dependency.Requirement.revision("def456")),
                    .package(id: "scope.registry", exact: "3.0.0", traits: ["Foo"]),
                ]
            )
            """;

        const string Expected = """
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(url: "https://github.com/apple/swift-nio.git", exact: "2.80.0", traits: [.defaults]),
                    .package(name: "Legacy", url: "https://example.com/legacy.git", .exact("1.2.3")),
                    .package(url: "https://example.com/range.git", "1.0.0"..<"2.0.0"),
                    .package(url: "https://example.com/closed-range.git", "1.0.0"..."1.5.0"),
                    .package(url: "https://example.com/minor.git", .upToNextMinor(from: "1.1.0")),
                    .package(url: "https://example.com/branch.git", branch: "main"),
                    .package(url: "https://example.com/revision.git", revision: "abc123"),
                    .package(url: "https://example.com/old-branch.git", .branch("develop")),
                    .package(url: "https://example.com/qualified.git", Package.Dependency.Requirement.revision("def456")),
                    .package(id: "scope.registry", exact: "3.0.0", traits: ["Foo"]),
                ]
            )
            """;

        AddFile("Package.swift", Original);
        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        Assert.HasCount(10, result);
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-nio.git", "from: \"2.76.0\"", 4, 65),
            (DependencyType.SwiftPackage, "Legacy", ".exact(\"1.2.3\")", 0, 0),
            (DependencyType.SwiftPackage, "https://example.com/range.git", "\"1.0.0\"..<\"2.0.0\"", 0, 0),
            (DependencyType.SwiftPackage, "https://example.com/closed-range.git", "\"1.0.0\"...\"1.5.0\"", 0, 0),
            (DependencyType.SwiftPackage, "https://example.com/minor.git", ".upToNextMinor(from: \"1.1.0\")", 0, 0),
            (DependencyType.SwiftPackage, "https://example.com/branch.git", "branch: \"main\"", 0, 0),
            (DependencyType.SwiftPackage, "https://example.com/revision.git", "revision: \"abc123\"", 0, 0),
            (DependencyType.SwiftPackage, "https://example.com/old-branch.git", ".branch(\"develop\")", 0, 0),
            (DependencyType.SwiftPackage, "https://example.com/qualified.git", "Package.Dependency.Requirement.revision(\"def456\")", 0, 0),
            (DependencyType.SwiftPackage, "scope.registry", "exact: \"3.0.0\"", 0, 0));

        var swiftNioDependency = Assert.Single(result, d => d.Name == "https://github.com/apple/swift-nio.git");
        await swiftNioDependency.UpdateVersionAsync("exact: \"2.80.0\"");
        AssertFileContentEqual("Package.swift", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_CommentsAreNotPartOfArguments()
    {
        const string Original = """
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(
                        // networking
                        url: "https://github.com/apple/swift-nio.git",
                        from: "2.76.0" // pinned
                    ),
                    .package(url: /* mirror */ "https://github.com/apple/swift-log.git", /* keep */ exact: "1.5.0" /* reviewed */),
                ]
            )
            """;

        const string Expected = """
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(
                        // networking
                        url: "https://github.com/apple/swift-nio.git",
                        exact: "2.0.0" // pinned
                    ),
                    .package(url: /* mirror */ "https://github.com/apple/swift-log.git", /* keep */ exact: "2.0.0" /* reviewed */),
                ]
            )
            """;

        AddFile("Package.swift", Original);
        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-nio.git", "from: \"2.76.0\"", 7, 13),
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-log.git", "exact: \"1.5.0\"", 9, 89));

        foreach (var dependency in result)
        {
            await dependency.UpdateVersionAsync("exact: \"2.0.0\"");
        }

        AssertFileContentEqual("Package.swift", Expected, ignoreNewLines: false);
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_RawMultilineAndInterpolatedStrings()
    {
        const string Original = """"
            let windowsPath = #"C:\"#
            let quote = #"He said "hi""#
            let doc = """
                Use .package(url: "https://example.com/ignored.git", from: "0.0.1") in your manifest
                A lone " quote
                """
            let interpolated = "\(String(")"))"
            /* outer /* nested */ .package(url: "https://example.com/ignored-comment.git", from: "0.0.1") */
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(url: #"https://example.com/raw.git"#, from: "1.0.0"),
                    .package(url: """
                        https://example.com/multiline.git
                        """, from: "3.0.0"),
                    .package(url: "https://github.com/apple/swift-nio.git", from: "2.76.0"),
                ]
            )
            """";

        AddFile("Package.swift", Original);
        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "https://example.com/raw.git", "from: \"1.0.0\"", 12, 56),
            (DependencyType.SwiftPackage, "https://example.com/multiline.git", "from: \"3.0.0\"", 15, 18),
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-nio.git", "from: \"2.76.0\"", 16, 65));

        var rawDependency = Assert.Single(result, d => d.Name == "https://example.com/raw.git");
        Assert.True(rawDependency.NameLocation!.IsUpdatable);

        var multilineDependency = Assert.Single(result, d => d.Name == "https://example.com/multiline.git");
        Assert.False(multilineDependency.NameLocation!.IsUpdatable);
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_ExpressionsAndEscapeSequences()
    {
        const string Original = """
            let org = "apple"
            let version: Version = "1.0.0"
            let package = Package(
                name: "Sample",
                dependencies: [
                    .package(url: "https://github.com/\(org)/swift-nio.git", from: "2.76.0"),
                    .package(url: "https://github.com/" + "apple/swift-log.git", exact: "1.5.0"),
                    .package(url: "https://github.com/apple/swift-collections.git", from: version),
                    .package(url: "https://github.com/apple/swift-algorithms.git", .upToNextMinor(from: "\(version)")),
                    .package(url: "https://github.com/apple/swift\u{2D}argument-parser.git", from: "1.3.0"),
                    .package(url: #"https://github.com/apple/swift\#u{2D}system.git"#, from: "1.2.0"),
                    .package(url: "https://github.com/apple/swift-atomics.git", from: "1.2.0"),
                ]
            )
            """;

        AddFile("Package.swift", Original);
        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        Assert.HasCount(7, result);
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "https://github.com/\\(org)/swift-nio.git", "from: \"2.76.0\"", 0, 0),
            (DependencyType.SwiftPackage, "\"https://github.com/\" + \"apple/swift-log.git\"", "exact: \"1.5.0\"", 0, 0),
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-collections.git", "from: version", 0, 0),
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-algorithms.git", ".upToNextMinor(from: \"\\(version)\")", 0, 0),
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-argument-parser.git", "from: \"1.3.0\"", 0, 0),
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-system.git", "from: \"1.2.0\"", 0, 0),
            (DependencyType.SwiftPackage, "https://github.com/apple/swift-atomics.git", "from: \"1.2.0\"", 0, 0));

        Assert.False(Assert.Single(result, d => d.Name!.Contains("swift-nio", StringComparison.Ordinal)).NameLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name!.Contains("swift-log", StringComparison.Ordinal)).NameLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name!.Contains("swift-collections", StringComparison.Ordinal)).VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name!.Contains("swift-algorithms", StringComparison.Ordinal)).VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name!.Contains("swift-argument-parser", StringComparison.Ordinal)).NameLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name!.Contains("swift-system", StringComparison.Ordinal)).NameLocation!.IsUpdatable);

        var atomics = Assert.Single(result, d => d.Name!.Contains("swift-atomics", StringComparison.Ordinal));
        Assert.True(atomics.NameLocation!.IsUpdatable);
        Assert.True(atomics.VersionLocation!.IsUpdatable);
        Assert.True(Assert.Single(result, d => d.Name!.Contains("swift-nio", StringComparison.Ordinal)).VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_QualifiedPackageCall()
    {
        const string Original = """
            let dependencies: [Package.Dependency] = [
                Package.Dependency.package(url: "https://example.com/qualified.git", from: "1.0.0"),
                Dependency.package(url: "https://example.com/dependency.git", from: "2.0.0"),
                foo.package(url: "https://example.com/ignored.git", from: "3.0.0"),
            ]
            """;

        AddFile("Package.swift", Original);
        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.SwiftPackage, "https://example.com/qualified.git", "from: \"1.0.0\"", 2, 74),
            (DependencyType.SwiftPackage, "https://example.com/dependency.git", "from: \"2.0.0\"", 3, 67));
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_UnbalancedParenthesesAreScannedInLinearTime()
    {
        var content = string.Concat(Enumerable.Repeat(".package(", 50_000)) + """.package(url: "https://example.com/a.git", from: "1.0.0")""";
        var path = _directory.GetFullPath("Package.swift");

        var stopwatch = ValueStopwatch.StartNew();
        var result = await DependencyScanner.ScanFileAsync(_directory.FullPath, path, Encoding.UTF8.GetBytes(content), [new SwiftPackageDependencyScanner()], XunitCancellationToken);
        var elapsed = stopwatch.GetElapsedTime();

        var dependency = Assert.Single(result);
        Assert.Equal("https://example.com/a.git", dependency.Name);
        Assert.Equal("from: \"1.0.0\"", dependency.Version);
        Assert.True(elapsed < TimeSpan.FromSeconds(10), $"Scanning took {elapsed}");
    }

    [Theory]
    [InlineData("", "#", 1_000_000, "")]
    [InlineData("", "`a`", 1_500_000, "")]
    [InlineData(".package(url: \"", "\\u{", 1_000_000, "\")")]
    public async Task SwiftPackageManifestDependencies_LongLinesAreScannedInLinearTime(string prefix, string repeatedText, int count, string suffix)
    {
        var content = prefix + string.Concat(Enumerable.Repeat(repeatedText, count)) + suffix + "\n.package(url: \"https://example.com/a.git\", from: \"1.0.0\")";
        var path = _directory.GetFullPath("Package.swift");

        var result = await DependencyScanner.ScanFileAsync(_directory.FullPath, path, Encoding.UTF8.GetBytes(content), [new SwiftPackageDependencyScanner()], XunitCancellationToken);

        AssertContainDependency(result, (DependencyType.SwiftPackage, "https://example.com/a.git", "from: \"1.0.0\"", 0, 0));
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_ManyPackagesAreScannedInLinearTime()
    {
        const int Count = 50_000;
        var content = string.Concat(Enumerable.Range(1, Count).Select(i => string.Create(CultureInfo.InvariantCulture, $".package(url: \"https://example.com/p{i}.git\", from: \"1.0.0\"),\n")));
        var path = _directory.GetFullPath("Package.swift");

        var result = await DependencyScanner.ScanFileAsync(_directory.FullPath, path, Encoding.UTF8.GetBytes(content), [new SwiftPackageDependencyScanner()], XunitCancellationToken);

        Assert.HasCount(Count, result);
        Assert.Contains(result, d => d.Name == "https://example.com/p50000.git");
    }

    [Fact]
    public async Task SwiftPackageManifestDependencies_VersionSpecificManifest()
    {
        const string Original = """
            let package = Package(
                dependencies: [
                    .package(url: "https://github.com/apple/swift-nio.git", from: "2.76.0"),
                ]
            )
            """;

        AddFile("Package@swift-5.9.swift", Original);
        AddFile("Package@swift-6.swift", Original);
        AddFile("Package@swift-.swift", Original);
        AddFile("Package@swift-5.9.swift.bak", Original);
        AddFile("Package@swift-latest.swift", Original);

        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        Assert.HasCount(2, result);
        Assert.Single(result, d => Path.GetFileName(d.VersionLocation!.FilePath) == "Package@swift-5.9.swift" && d.Version == "from: \"2.76.0\"");
        Assert.Single(result, d => Path.GetFileName(d.VersionLocation!.FilePath) == "Package@swift-6.swift" && d.Version == "from: \"2.76.0\"");

        var dependency = Assert.Single(result, d => Path.GetFileName(d.VersionLocation!.FilePath) == "Package@swift-5.9.swift");
        await dependency.UpdateVersionAsync("exact: \"2.80.0\"");
        AssertFileContentEqual("Package@swift-5.9.swift", Original.Replace("from: \"2.76.0\"", "exact: \"2.80.0\"", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\r\r\n")]
    public async Task SwiftPackageManifestDependencies_CarriageReturnLineEndings(string newLine)
    {
        var original = "let package = Package(" + newLine + "    dependencies: [" + newLine + "        .package(url: \"https://github.com/apple/swift-nio.git\", from: \"2.76.0\")," + newLine + "    ]" + newLine + ")" + newLine;

        AddFile("Package.swift", original);
        var result = await GetDependencies<SwiftPackageDependencyScanner>();
        var dependency = Assert.Single(result);
        Assert.Equal(newLine == "\r" ? 3 : 5, ((ILocationLineInfo)dependency.VersionLocation!).LineNumber);

        await dependency.UpdateVersionAsync("exact: \"2.80.0\"");
        AssertFileContentEqual("Package.swift", original.Replace("from: \"2.76.0\"", "exact: \"2.80.0\"", StringComparison.Ordinal), ignoreNewLines: false);
    }

    [Fact]
    public async Task AzureDevOpsContainerDependencies()
    {
        AddFile("sample.yml", """
            container: 'image:1.2.3'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2.3.4");
        AssertFileContentEqual("sample.yml", """
            container: 'dummy1:2.3.4'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsContainerWithoutVersionDependencies()
    {
        // A name without a tag, a digest or a path could be a container resource alias, so it has a path here
        AddFile("sample.yml", """
            container: 'org/image'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2.3.4");
        AssertFileContentEqual("sample.yml", """
            container: 'dummy1'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsInvalidYaml()
    {
        AddFile("sample.yml", """
            dummy
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        Assert.Empty(result);
    }

    [Fact]
    public async Task AzureDevOpsJobContainerDependencies()
    {
        AddFile("sample.yml", """
            jobs:
            - job: dummy
              container: 'image:1.2.3'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "image", "2.3.4");
        AssertFileContentEqual("sample.yml", """
            jobs:
            - job: dummy
              container: 'image1:2.3.4'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsDeploymentContainerDependencies()
    {
        AddFile("sample.yml", """
            jobs:
            - deployment: dummy
              container: 'image:1.2.3'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2.3.4");
        AssertFileContentEqual("sample.yml", """
            jobs:
            - deployment: dummy
              container: 'dummy1:2.3.4'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsContainerExpandedDependencies()
    {
        AddFile("sample.yml", """
            container:
                image: 'image:1.2.3'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2.3.4");
        AssertFileContentEqual("sample.yml", """
            container:
                image: 'dummy1:2.3.4'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsVmImageDependencies()
    {
        AddFile("sample.yml", """
            pool:
              vmImage: 'ubuntu-18.04'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "", "windows-latest");
        AssertFileContentEqual("sample.yml", """
            pool:
              vmImage: 'windows-latest'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsJobsVmImageDependencies()
    {
        AddFile("sample.yml", """
            jobs:
            - job: dummy
              pool:
                vmImage: 'ubuntu-18.04'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "", "windows-latest");
        AssertFileContentEqual("sample.yml", """
            jobs:
            - job: dummy
              pool:
                vmImage: 'windows-latest'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsStageVmImageDependencies()
    {
        AddFile("sample.yml", """
            stages:
            - stage: dummy
              pool:
                vmImage: 'ubuntu-18.04'
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "", "windows-latest");
        AssertFileContentEqual("sample.yml", """
            stages:
            - stage: dummy
              pool:
                vmImage: 'windows-latest'
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsResourcesContainerDependencies()
    {
        AddFile("sample.yml", """
            resources:
              containers:
              - container: dummy
                image: image:1.2.3
                registry: 'registry'
                type: ACR
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2.3.4");
        AssertFileContentEqual("sample.yml", """
            resources:
              containers:
              - container: dummy
                image: dummy1:2.3.4
                registry: 'registry'
                type: ACR
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsResourcesRepositoryDependencies()
    {
        AddFile("sample.yml", """
            resources:
              repositories:
              - repository: dummy
                name: repo
                endpoint: myendpoint
                ref: 'main'
                type: git
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();

        var dependency = Assert.Single(result, d => d.Type == DependencyType.GitReference);
        Assert.Equal("dummy", dependency.Metadata["repository"]);
        Assert.Equal("myendpoint", dependency.Metadata["endpoint"]);

        await UpdateDependencies(result, "dummy", "1.2.3");
        AssertFileContentEqual("sample.yml", """
            resources:
              repositories:
              - repository: dummy
                name: dummy1
                endpoint: myendpoint
                ref: '1.2.3'
                type: git
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsResourcesRepositoryDependencies_NoRef()
    {
        AddFile("sample.yml", """
            resources:
              repositories:
              - repository: dummy
                name: repo
                type: git
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "1.2.3");
        AssertFileContentEqual("sample.yml", """
            resources:
              repositories:
              - repository: dummy
                name: dummy1
                type: git
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsResourcesStepsTask()
    {
        AddFile("sample.yml", """
            pool:
                vmImage: 'ubuntu-18.04'
            steps:
            - task: UseDotNet@2
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2");
        AssertFileContentEqual("sample.yml", """
            pool:
                vmImage: '2'
            steps:
            - task: dummy1@2
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsResourcesJobsStepsTask()
    {
        AddFile("sample.yml", """
            pool:
                vmImage: 'ubuntu-18.04'
            jobs:
            - job: B
              steps:
              - task: UseDotNet@2
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2");
        AssertFileContentEqual("sample.yml", """
            pool:
                vmImage: '2'
            jobs:
            - job: B
              steps:
              - task: dummy1@2
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsResourcesStagesJobsStepsTask()
    {
        AddFile("sample.yml", """
            pool:
                vmImage: 'ubuntu-18.04'
            stages:
            - stage: A
              jobs:
              - job: B
                steps:
                - task: UseDotNet@2
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2");
        AssertFileContentEqual("sample.yml", """
            pool:
                vmImage: '2'
            stages:
            - stage: A
              jobs:
              - job: B
                steps:
                - task: dummy1@2
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsTemplateInSteps()
    {
        AddFile("sample.yml", """
            pool:
                vmImage: 'ubuntu-18.04'
            steps:
              - template: file.yml@templates
            """);
        var result = await GetDependencies<AzureDevOpsScanner>();
        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("sample.yml", """
            pool:
                vmImage: '2.0.0'
            steps:
              - template: dummy1@2.0.0
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsTemplatesInStagesJobsAndExtends()
    {
        AddFile("sample.yml", """
            extends:
              template: pipeline.yml@templates
            stages:
            - template: stage.yml@templates
            - stage: A
              jobs:
              - template: job.yml@templates
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.AzureDevOpsTemplate, "pipeline.yml", "templates", 2, 26),
            (DependencyType.AzureDevOpsTemplate, "stage.yml", "templates", 4, 23),
            (DependencyType.AzureDevOpsTemplate, "job.yml", "templates", 7, 23));
    }

    [Fact]
    public async Task AzureDevOpsDeploymentStrategySteps()
    {
        AddFile("sample.yml", """
            jobs:
            - deployment: Deploy
              strategy:
                runOnce:
                  preDeploy:
                    steps:
                    - task: A@1
                  deploy:
                    pool:
                      vmImage: ubuntu-22.04
                    steps:
                    - task: B@2
                  on:
                    failure:
                      steps:
                      - task: C@3
                    success:
                      steps:
                      - template: steps.yml@templates
            - deployment: Canary
              strategy:
                canary:
                  routeTraffic:
                    steps:
                    - task: D@4
                  postRouteTraffic:
                    steps:
                    - task: E@5
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(7, result);
        AssertContainDependency(result,
            (DependencyType.AzureDevOpsTask, "A", "1", 7, 19),
            (DependencyType.AzureDevOpsTask, "B", "2", 12, 19),
            (DependencyType.AzureDevOpsTask, "C", "3", 16, 21),
            (DependencyType.AzureDevOpsTemplate, "steps.yml", "templates", 19, 33),
            (DependencyType.AzureDevOpsTask, "D", "4", 25, 19),
            (DependencyType.AzureDevOpsTask, "E", "5", 28, 19),
            (DependencyType.AzureDevOpsVMPool, null, "ubuntu-22.04", 10, 20));
    }

    [Fact]
    public async Task AzureDevOpsResourcesGitHubAndBitbucketRepositories()
    {
        AddFile("sample.yml", """
            resources:
              repositories:
              - repository: templates
                type: github
                name: owner/repo
                ref: refs/tags/v1.0
                endpoint: github-connection
              - repository: bb
                type: bitbucket
                name: team/repo
                ref: refs/heads/main
                endpoint: bb-connection
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.GitReference, "owner/repo", "refs/tags/v1.0", 6, 10),
            (DependencyType.GitReference, "team/repo", "refs/heads/main", 11, 10));
        var github = Assert.Single(result, d => d.Name == "owner/repo");
        Assert.Equal("templates", github.Metadata["repository"]);
        Assert.Equal("github-connection", github.Metadata["endpoint"]);
        Assert.Equal("github", github.Metadata["type"]);
    }

    [Fact]
    public async Task AzureDevOpsContainerAliasAndRegistryPort()
    {
        AddFile("sample.yml", """
            resources:
              containers:
              - container: u14
                image: ubuntu:14.04
            jobs:
            - job: A
              container: u14
            - job: B
              container: localhost:5000/img:1.0
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "ubuntu", "14.04", 4, 19),
            (DependencyType.DockerImage, "localhost:5000/img", "1.0", 9, 33));

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("sample.yml", """
            resources:
              containers:
              - container: u14
                image: dummy1:2.0.0
            jobs:
            - job: A
              container: u14
            - job: B
              container: dummy2:2.0.0
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsTemplateContainerAliasesAndExpressions()
    {
        // In a template, the container resources are declared by the pipeline that includes it
        AddFile("templates/jobs.yml", """
            parameters:
            - name: container
              type: string
            jobs:
            - job: A
              container: build_container
            - job: B
              container: ${{ parameters.container }}
            - job: C
              container: $(containerImage)
            - job: D
              container: ubuntu:22.04
            - job: E
              container: $(registry)/image:$(tag)
            - job: F
              container:
                image: node
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "ubuntu", "22.04", 12, 21),
            (DependencyType.DockerImage, "$(registry)/image", "$(tag)", 0, 0),
            (DependencyType.DockerImage, "node", null, 0, 0));
        Assert.False(Assert.Single(result, d => d.Name == "$(registry)/image").VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task AzureDevOpsServicesVariableTemplatesAndPackages()
    {
        AddFile("azure-pipelines.yml", """
            resources:
              containers:
              - container: redis
                image: redis:7
              packages:
              - package: npmAlias
                type: npm
                connection: GitHubConnection
                name: owner/my-package
                version: 1.0.1
              - package: nugetAlias
                type: NuGet
                connection: GitHubConnection
                name: owner/My.Package
                version: 2.0.0
              pipelines:
              - pipeline: upstream
                source: Upstream
                version: 1.2.3
            variables:
            - template: vars.yml@templates
            - name: a
              value: b
            stages:
            - stage: S
              variables:
              - template: stage-vars.yml
              jobs:
              - job: J
                variables:
                - template: job-vars.yml@templates
                services:
                  redis: redis
                  postgres: postgres:16
                  nginx:
                    image: nginx:1.25
                steps:
                - script: echo
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(8, result);
        AssertContainDependency(result,
            (DependencyType.DockerImage, "redis", "7", 4, 18),
            (DependencyType.Npm, "owner/my-package", "1.0.1", 10, 14),
            (DependencyType.NuGet, "owner/My.Package", "2.0.0", 15, 14),
            (DependencyType.AzureDevOpsTemplate, "vars.yml", "templates", 21, 22),
            (DependencyType.AzureDevOpsTemplate, "stage-vars.yml", null, 0, 0),
            (DependencyType.AzureDevOpsTemplate, "job-vars.yml", "templates", 31, 30),
            (DependencyType.DockerImage, "postgres", "16", 34, 26),
            (DependencyType.DockerImage, "nginx", "1.25", 36, 22));

        var npm = Assert.Single(result, d => d.Type == DependencyType.Npm);
        Assert.Equal("npmAlias", npm.Metadata["package"]);
        Assert.Equal("GitHubConnection", npm.Metadata["connection"]);
        Assert.Equal("npm", npm.Metadata["type"]);

        await npm.UpdateVersionAsync("1.0.2", XunitCancellationToken);
        Assert.Contains("    version: 1.0.2\n", File.ReadAllText(_directory.GetFullPath("azure-pipelines.yml")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task AzureDevOpsRootServicesRequireSteps()
    {
        AddFile("azure-pipelines.yml", """
            services:
              postgres: postgres:16
            steps:
            - script: echo
            """);
        AddFile("other.yml", """
            services:
              web:
                image: nginx:1.25
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        var dependency = Assert.Single(result);
        Assert.Equal("postgres", dependency.Name);
    }

    [Fact]
    public async Task AzureDevOpsTemplateExpressions_InsertedElements()
    {
        AddFile("azure-pipelines.yml", """
            resources:
              repositories:
              - ${{ if eq(parameters.a, 'a') }}:
                - repository: templates
                  type: git
                  name: project/templates
                  ref: refs/tags/v1
            pool:
              ${{ if eq(parameters.a, 'a') }}:
                vmImage: image-1
              ${{ else }}:
                vmImage: image-2
            steps:
            - task: Direct@1
            - ${{ if eq(variables['Build.Reason'], 'PullRequest') }}:
              - task: InIf@1
            - ${{ else }}:
              - task: InElse@1
            - ${{ each project in parameters.projects }}:
              - task: InEach@1
              - ${{ if project.enabled }}:
                - task: Nested@1
              - template: each.yml@templates
            - ${{ if parameters.x }}:
                task: InMapping@1
            - ${{ parameters.steps }}
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(10, result);
        AssertContainDependency(result,
            (DependencyType.GitReference, "project/templates", "refs/tags/v1", 7, 12),
            (DependencyType.AzureDevOpsVMPool, null, "image-1", 10, 14),
            (DependencyType.AzureDevOpsVMPool, null, "image-2", 12, 14),
            (DependencyType.AzureDevOpsTask, "Direct", "1", 14, 16),
            (DependencyType.AzureDevOpsTask, "InIf", "1", 16, 16),
            (DependencyType.AzureDevOpsTask, "InElse", "1", 18, 18),
            (DependencyType.AzureDevOpsTask, "InEach", "1", 20, 18),
            (DependencyType.AzureDevOpsTask, "Nested", "1", 22, 20),
            (DependencyType.AzureDevOpsTemplate, "each.yml", "templates", 23, 24),
            (DependencyType.AzureDevOpsTask, "InMapping", "1", 25, 21));
    }

    [Fact]
    public async Task AzureDevOpsTemplateParameters()
    {
        AddFile("azure-pipelines.yml", """
            parameters:
            - name: steps
              type: stepList
              default:
              - task: StepListDefault@1
            - name: step
              type: step
              default:
                task: StepDefault@1
            - name: jobs
              type: jobList
              default:
              - job: a
                steps:
                - task: JobListDefault@1
            - name: stages
              type: stageList
              default:
              - stage: a
                jobs:
                - job: a
                  pool:
                    vmImage: stage-image
            - name: other
              type: object
              default:
              - task: NotAStep@1
            extends:
              template: v1/1ES.Official.PipelineTemplate.yml@1esPipelines
              parameters:
                pool:
                  vmImage: extends-image
                stages:
                - stage: build
                  jobs:
                  - ${{ if parameters.x }}:
                    - job: build
                      steps:
                      - task: ExtendsStage@1
                      - template: steps.yml
                        parameters:
                          steps:
                          - task: Nested@1
                jobs:
                - job: a
                  steps:
                  - task: ExtendsJob@1
                steps:
                - task: ExtendsStep@1
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.Equal(
            ["ExtendsJob", "ExtendsStage", "ExtendsStep", "JobListDefault", "Nested", "StepDefault", "StepListDefault"],
            result.Where(dependency => dependency.Type == DependencyType.AzureDevOpsTask).Select(dependency => dependency.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["extends-image", "stage-image"],
            result.Where(dependency => dependency.Type == DependencyType.AzureDevOpsVMPool).Select(dependency => dependency.Version).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["steps.yml", "v1/1ES.Official.PipelineTemplate.yml"],
            result.Where(dependency => dependency.Type == DependencyType.AzureDevOpsTemplate).Select(dependency => dependency.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AzureDevOpsMappingParametersOfATemplate()
    {
        AddFile("steps.yml", """
            parameters:
              name: ''
              pool:
                vmImage: ubuntu-24.04
              steps:
              - task: Default@1
            steps:
            - ${{ each step in parameters.steps }}:
              - ${{ step }}
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.AzureDevOpsVMPool, null, "ubuntu-24.04", 4, 14),
            (DependencyType.AzureDevOpsTask, "Default", "1", 6, 19));
    }

    [Fact]
    public async Task AzureDevOpsExpressionsAreNotLiteralValues()
    {
        AddFile("azure-pipelines.yml", """
            resources:
              repositories:
              - repository: a
                type: git
                name: project/a
                ref: refs/tags/${{ parameters.tag }}
              - repository: b
                type: git
                name: ${{ parameters.repository }}
            jobs:
            - job: a
              pool:
                vmImage: $(imageName)
            - job: b
              pool:
                vmImage: $[ variables['imageName'] ]
            - job: c
              pool:
                vmImage: ubuntu-24.04
              steps:
              - task: ${{ parameters.task }}
              - task: ${{ parameters.task }}@1
              - template: ${{ parameters.t }}
              - template: ${{ parameters.directory }}/x@1.yml@templates
              - template: a/${{ parameters.name }}.yml@templates
              - task: VSBuild@${{ parameters.version }}
              - task: VSBuild@1
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(8, result);
        AssertDependency(DependencyType.GitReference, "project/a", "refs/tags/${{ parameters.tag }}", isNameUpdatable: true, isResolved: false);
        AssertDependency(DependencyType.AzureDevOpsVMPool, name: null, "$(imageName)", isNameUpdatable: false, isResolved: false);
        AssertDependency(DependencyType.AzureDevOpsVMPool, name: null, "$[ variables['imageName'] ]", isNameUpdatable: false, isResolved: false);
        AssertDependency(DependencyType.AzureDevOpsVMPool, name: null, "ubuntu-24.04", isNameUpdatable: false, isResolved: true);
        AssertDependency(DependencyType.AzureDevOpsTemplate, "${{ parameters.directory }}/x", "1.yml@templates", isNameUpdatable: false, isResolved: true);
        AssertDependency(DependencyType.AzureDevOpsTemplate, "a/${{ parameters.name }}.yml", "templates", isNameUpdatable: false, isResolved: true);
        AssertDependency(DependencyType.AzureDevOpsTask, "VSBuild", "${{ parameters.version }}", isNameUpdatable: true, isResolved: false);
        AssertDependency(DependencyType.AzureDevOpsTask, "VSBuild", "1", isNameUpdatable: true, isResolved: true);

        void AssertDependency(DependencyType type, string? name, string version, bool isNameUpdatable, bool isResolved)
        {
            var dependency = Assert.Single(result, dependency => dependency.Type == type && dependency.Name == name && dependency.Version == version);
            Assert.Equal(version, dependency.RawVersion);
            Assert.Equal(isResolved ? version : null, dependency.ResolvedVersion);
            Assert.Equal(isResolved, dependency.VersionLocation!.IsUpdatable);
            Assert.Equal(isNameUpdatable, dependency.NameLocation?.IsUpdatable is true);
        }
    }

    [Fact]
    public async Task AzureDevOpsConditionalRepositoryReferences_ShareTheName()
    {
        AddFile("azure-pipelines.yml", """
            resources:
              repositories:
              - repository: a
                type: git
                name: project/a
                ${{ if parameters.preview }}:
                  ref: refs/heads/preview
                ${{ else }}:
                  ref: refs/tags/v1
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.HasCount(2, result);
        await result[0].UpdateNameAsync("project/renamed", XunitCancellationToken);
        await result[1].UpdateVersionAsync("refs/tags/v2", XunitCancellationToken);
        await result[0].UpdateVersionAsync("refs/heads/next", XunitCancellationToken);
        AssertFileContentEqual("azure-pipelines.yml", """
            resources:
              repositories:
              - repository: a
                type: git
                name: project/renamed
                ${{ if parameters.preview }}:
                  ref: refs/heads/next
                ${{ else }}:
                  ref: refs/tags/v2
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task AzureDevOpsConditionalResources_ValuesOfABranchBelongTogether()
    {
        AddFile("azure-pipelines.yml", """
            resources:
              repositories:
              - repository: both
                ${{ if parameters.a }}:
                  type: git
                  name: project/a
                  ref: refs/tags/a1
                ${{ elseif parameters.b }}:
                  type: github
                  endpoint: connection
                  name: owner/b
                  ref: refs/tags/b1
                ${{ else }}:
                  type: git
                  name: project/default
              - repository: split
                type: git
                ${{ if parameters.a }}:
                  name: project/c
                ${{ else }}:
                  name: project/d
                ${{if parameters.a}}:
                  ref: refs/tags/c1
                ${{else}}:
                  ref: refs/tags/d1
              - repository: shared
                type: git
                ref: refs/tags/shared
                ${{ if parameters.a }}:
                  name: project/e
                ${{ else }}:
                  name: project/f
              packages:
              - package: package
                type: npm
                ${{ if parameters.a }}:
                  name: owner/g
                  version: 1.0.0
                ${{ else }}:
                  name: owner/h
                  version: 2.0.0
            """);

        var result = await GetDependencies<AzureDevOpsScanner>();

        Assert.Equal(
            [
                (DependencyType.GitReference, "project/a", "refs/tags/a1", "git", null),
                (DependencyType.GitReference, "owner/b", "refs/tags/b1", "github", "connection"),
                (DependencyType.GitReference, "project/default", null, "git", null),
                (DependencyType.GitReference, "project/c", "refs/tags/c1", "git", null),
                (DependencyType.GitReference, "project/d", "refs/tags/d1", "git", null),
                (DependencyType.GitReference, "project/e", "refs/tags/shared", "git", null),
                (DependencyType.GitReference, "project/f", "refs/tags/shared", "git", null),
                (DependencyType.Npm, "owner/g", "1.0.0", "npm", null),
                (DependencyType.Npm, "owner/h", "2.0.0", "npm", null),
            ],
            result.OrderBy(GetLine).Select(dependency => (dependency.Type, dependency.Name, dependency.Version, (string?)dependency.Metadata["type"], dependency.Metadata.TryGetValue("endpoint", out var endpoint) ? (string?)endpoint : null)));

        foreach (var dependency in result.Where(dependency => dependency.Version is not null))
        {
            var letter = dependency.Name![^1];
            await dependency.UpdateVersionAsync(letter is 'e' or 'f' ? "refs/tags/updated" : letter + "-updated", XunitCancellationToken);
        }

        var lines = File.ReadAllLines(_directory.GetFullPath("azure-pipelines.yml")).Select(line => line.Trim()).ToArray();
        AssertNextLine("name: project/a", "ref: a-updated");
        AssertNextLine("name: owner/b", "ref: b-updated");
        AssertNextLine("${{if parameters.a}}:", "ref: c-updated");
        AssertNextLine("${{else}}:", "ref: d-updated");
        AssertNextLine("name: owner/g", "version: g-updated");
        AssertNextLine("name: owner/h", "version: h-updated");
        Assert.Contains("ref: refs/tags/updated", lines);

        void AssertNextLine(string line, string nextLine) => Assert.Equal(nextLine, lines[Array.IndexOf(lines, line) + 1]);
        static int GetLine(Dependency dependency) => ((ILocationLineInfo)dependency.NameLocation!).LineNumber;
    }

    [Theory]
    [InlineData("$(")]
    [InlineData("${{")]
    [InlineData("$[")]
    public async Task AzureDevOpsManyUnclosedExpressions(string expression)
    {
        AddFile("azure-pipelines.yml", $$"""
            pool:
              vmImage: "]})}{{string.Concat(Enumerable.Repeat(expression, 1_000_000))}}"
            steps:
            - task: VSBuild@1
            """);

        var result = await GetDependencies<AzureDevOpsScanner>().WaitAsync(TimeSpan.FromMinutes(1), XunitCancellationToken);

        Assert.HasCount(2, result);
        Assert.All(result, dependency => Assert.NotNull(dependency.ResolvedVersion));
    }

    [Fact]
    public async Task HelmChartsDependencies()
    {
        AddFile("Chart.yaml", """
            dependencies:
            - name: nginx
              version: "1.2.3"
              repository: "https://example.com/charts"
            - name: memcached
              version: "3.2.1"
              repository: https://another.example.com/charts
            """);
        var result = await GetDependencies<HelmChartDependencyScanner>();
        AssertContainDependency(result,
            (DependencyType.HelmChart, "nginx", "1.2.3", 3, 13),
            (DependencyType.HelmChart, "memcached", "3.2.1", 6, 13));
        Assert.Equal("https://example.com/charts", Assert.Single(result, d => d.Name == "nginx").Metadata["repository"]);
        Assert.Equal("https://another.example.com/charts", Assert.Single(result, d => d.Name == "memcached").Metadata["repository"]);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual("Chart.yaml", """
            dependencies:
            - name: dummy1
              version: "2.0.0"
              repository: "https://example.com/charts"
            - name: dummy2
              version: "2.0.0"
              repository: https://another.example.com/charts
            """, ignoreNewLines: true);
    }

    [Fact]
    public async Task HelmChartsDependencies_AliasAndRepositoryReferences()
    {
        AddFile("Chart.yaml", """
            dependencies:
            - name: postgresql
              version: 12.1.0
              repository: https://charts.bitnami.com/bitnami
            - name: redis
              alias: cache
              version: 17.0.0
              repository: "@bitnami"
            - name: local-chart
              version: 0.1.0
            """);

        var result = await GetDependencies<HelmChartDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.HelmChart, "postgresql", "12.1.0", 3, 12),
            (DependencyType.HelmChart, "redis", "17.0.0", 7, 12),
            (DependencyType.HelmChart, "local-chart", "0.1.0", 10, 12));

        var redis = Assert.Single(result, d => d.Name == "redis");
        Assert.Equal("@bitnami", redis.Metadata["repository"]);
        Assert.Equal("cache", redis.Metadata["alias"]);
        Assert.Null(Assert.Single(result, d => d.Name == "local-chart").Metadata["repository"]);
    }

    [Fact]
    public async Task HelmChartsDependencies_Anchors()
    {
        const string Original = """
            dependencies:
            - name: &redis redis
              version: 17.0.0
              alias: cache
            - name: *redis
              version: 18.0.0
              alias: sessions
            - name: first
              version: &version 1.0.0
            - name: second
              version: *version
            - &whole
              name: whole
              version: 2.0.0
            - *whole
            """;

        AddFile("Chart.yaml", Original);
        AddFile("Chart.lock", Original);
        var result = await GetDependencies<HelmChartDependencyScanner>();

        Assert.HasCount(5, result);
        AssertContainDependency(result,
            (DependencyType.HelmChart, "redis", "17.0.0", 3, 12),
            (DependencyType.HelmChart, "redis", "18.0.0", 6, 12),
            (DependencyType.HelmChart, "first", "1.0.0", 9, 21),
            (DependencyType.HelmChart, "second", "1.0.0", 9, 21),
            (DependencyType.HelmChart, "whole", "2.0.0", 14, 12));
        Assert.Equal("cache", Assert.Single(result, d => d.Version == "17.0.0").Metadata["alias"]);
        Assert.Equal("sessions", Assert.Single(result, d => d.Version == "18.0.0").Metadata["alias"]);

        var lockResult = await GetDependencies<HelmChartLockFileDependencyScanner>();
        Assert.Equal(
            ["first@1.0.0", "redis@17.0.0", "redis@18.0.0", "second@1.0.0", "whole@2.0.0"],
            lockResult.Select(d => d.Name + "@" + d.Version).Order(StringComparer.Ordinal).ToArray());

        await Assert.Single(result, d => d.Version == "18.0.0").UpdateVersionAsync("18.10.0", XunitCancellationToken);
        await Assert.Single(result, d => d.Version == "17.0.0").UpdateVersionAsync("17.10.0", XunitCancellationToken);
        await Assert.Single(result, d => d.Name == "first").UpdateVersionAsync("1.10.0", XunitCancellationToken);
        await Assert.Single(result, d => d.Name == "second").UpdateVersionAsync("1.20.0", XunitCancellationToken);
        await result.First(d => d.Name == "redis").UpdateNameAsync("valkey", XunitCancellationToken);
        AssertFileContentEqual("Chart.yaml", """
            dependencies:
            - name: &redis valkey
              version: 17.10.0
              alias: cache
            - name: *redis
              version: 18.10.0
              alias: sessions
            - name: first
              version: &version 1.20.0
            - name: second
              version: *version
            - &whole
              name: whole
              version: 2.0.0
            - *whole
            """, ignoreNewLines: false);
    }

    [Fact]
    public async Task HelmChartsDependencies_EmptyVersions()
    {
        // An empty plain scalar has no source text. At the end of a file without a final line break, the parser marks it on the line after the last one.
        AddFile("Chart.yaml", "dependencies:\n- name: nginx\n  version: \"\"\n- name: redis\n  version: &v");

        var result = await GetDependencies<HelmChartDependencyScanner>();

        Assert.HasCount(2, result);
        AssertContainDependency(result,
            (DependencyType.HelmChart, "nginx", "", 3, 13),
            (DependencyType.HelmChart, "redis", "", 0, 0));
        Assert.True(Assert.Single(result, d => d.Name == "nginx").VersionLocation!.IsUpdatable);
        Assert.False(Assert.Single(result, d => d.Name == "redis").VersionLocation!.IsUpdatable);
    }

    [Fact]
    public async Task HelmChartsDependencies_LockAndRequirementsFiles()
    {
        const string Lock = """
            dependencies:
            - name: mariadb
              repository: https://charts.bitnami.com/bitnami
              version: 11.4.2
            digest: sha256:0123456789abcdef
            generated: "2024-01-01T00:00:00Z"
            """;
        AddFile("v2/Chart.lock", Lock);
        AddFile("v1/requirements.lock", Lock.Replace("mariadb", "redis", StringComparison.Ordinal));
        AddFile("v1/requirements.yaml", """
            dependencies:
            - name: redis
              version: ~17.0.0
              repository: "@bitnami"
            """);

        var lockResult = await GetDependencies<HelmChartLockFileDependencyScanner>();

        Assert.HasCount(2, lockResult);
        AssertContainDependency(lockResult,
            (DependencyType.HelmChart, "mariadb", "11.4.2", 0, 0),
            (DependencyType.HelmChart, "redis", "11.4.2", 0, 0));

        // The lock files record a digest of the dependencies, so their entries are not updatable
        foreach (var dependency in lockResult)
        {
            Assert.False(dependency.NameLocation!.IsUpdatable);
            Assert.False(dependency.VersionLocation!.IsUpdatable);
            Assert.Equal("https://charts.bitnami.com/bitnami", dependency.Metadata["repository"]);
        }

        var requirement = Assert.Single(await GetDependencies<HelmChartDependencyScanner>());
        Assert.Equal("redis", requirement.Name);
        Assert.Equal("~17.0.0", requirement.Version);
        Assert.True(requirement.VersionLocation!.IsUpdatable);
        Assert.Equal("@bitnami", requirement.Metadata["repository"]);
    }

    [Theory]
    [InlineData("renovate.json")]
    [InlineData("renovate.json5")]
    [InlineData(".renovaterc")]
    [InlineData(".renovaterc.json")]
    [InlineData(".renovaterc.json5")]
    [InlineData("renovaterc")]
    [InlineData("renovaterc.json")]
    [InlineData("renovaterc.json5")]
    [InlineData(".github/renovate.json")]
    [InlineData(".github/renovate.json5")]
    [InlineData(".gitlab/renovate.json")]
    [InlineData(".gitlab/renovate.json5")]
    public async Task RenovateExtendsDependencies(string filePath)
    {
        AddFile(filePath, """
            {
              "extends": [
                "config:recommended",
                "github>owner/repo",
                "github>owner/repo#1.2.3",
                "github>owner/repo:file",
                "github>owner/repo:file#1.2.3",
                "github>owner/repo//file",
                "github>owner/repo//file#1.2.3",
              ],
              "packageRules": [
                {
                  "extends": [
                    "github>owner/repo//file#1.2.3"
                  ]
                }
              ]
            }
            """);
        var result = await GetDependencies<RenovateExtendsDependencyScanner>();
        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual(filePath, """
            {
              "extends": [
                "dummy1",
                "dummy2",
                "dummy3#2.0.0",
                "dummy4",
                "dummy5#2.0.0",
                "dummy6",
                "dummy7#2.0.0",
              ],
              "packageRules": [
                {
                  "extends": [
                    "dummy8#2.0.0"
                  ]
                }
              ]
            }
            """, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("renovate.jsonc")]
    [InlineData(".renovaterc.jsonc")]
    [InlineData(".github/renovate.jsonc")]
    public async Task RenovateExtendsDependencies_PresetParametersAndJsonc(string filePath)
    {
        AddFile(filePath, """
            {
              // Presets
              "extends": [
                "github>org/a#1.0.0(param#1)",
                "github>org/b(param#1)",
                "github>org/c#1.0.0"
              ]
            }
            """);

        var result = await GetDependencies<RenovateExtendsDependencyScanner>();

        Assert.HasCount(3, result);
        AssertContainDependency(result,
            (DependencyType.RenovateConfiguration, "github>org/a", "1.0.0", 0, 0),
            (DependencyType.RenovateConfiguration, "github>org/c", "1.0.0", 0, 0));
        Assert.Null(Assert.Single(result, dependency => dependency.Name!.StartsWith("github>org/b", StringComparison.Ordinal)).Version);

        foreach (var dependency in result.Where(dependency => dependency.Version is not null))
        {
            await dependency.UpdateVersionAsync("2.0.0", XunitCancellationToken);
        }

        AssertFileContentEqual(filePath, """
            {
              // Presets
              "extends": [
                "github>org/a#2.0.0(param#1)",
                "github>org/b(param#1)",
                "github>org/c#2.0.0"
              ]
            }
            """, ignoreNewLines: true);
    }

    [Theory]
    [InlineData(".claude-plugin/marketplace.json")]
    [InlineData(".github/plugin/marketplace.json")]
    [InlineData("marketplaces/sample/.claude-plugin/marketplace.json")]
    public async Task AgentPluginMarketplaceDependencies(string filePath)
    {
        AddFile(filePath, """
            {
              "name": "sample",
              "plugins": [
                { "name": "local", "source": "./plugins/local" },
                { "name": "local-without-prefix", "source": "plugins/local" },
                { "name": "github", "source": { "source": "github", "repo": "owner/github", "ref": "v1.0.0" } },
                { "name": "github-sha", "source": { "source": "github", "repo": "owner/github-sha", "ref": "v2.0.0", "sha": "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0", "path": "plugins/sha" } },
                { "name": "url", "source": { "source": "url", "url": "https://gitlab.com/team/plugin.git", "ref": "main" } },
                { "name": "subdir", "source": { "source": "git-subdir", "url": "https://github.com/acme/monorepo.git", "path": "tools/plugin" } },
                { "name": "npm", "source": { "source": "npm", "package": "@acme/plugin", "version": "2.1.0", "registry": "https://npm.example.com" } },
                { "name": "archive", "source": { "source": "archive", "url": "https://example.com/plugin.zip" } },
                { "name": "shorthand", "source": "owner/shorthand#v3.0.0" },
                { "name": "git-url", "source": "https://github.com/owner/git-url.git" },
              ]
            }
            """);
        var result = await GetDependencies<AgentPluginDependencyScanner>();
        Assert.HasCount(7, result);
        AssertContainDependency(result,
            (DependencyType.AgentPlugin, "owner/github", "v1.0.0", 0, 0),
            (DependencyType.AgentPlugin, "owner/github-sha", "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0", 0, 0),
            (DependencyType.AgentPlugin, "https://gitlab.com/team/plugin.git", "main", 0, 0),
            (DependencyType.AgentPlugin, "https://github.com/acme/monorepo.git", null, 0, 0),
            (DependencyType.Npm, "@acme/plugin", "2.1.0", 0, 0),
            (DependencyType.AgentPlugin, "owner/shorthand", "v3.0.0", 0, 0),
            (DependencyType.AgentPlugin, "https://github.com/owner/git-url.git", null, 0, 0));

        var githubSha = Assert.Single(result, d => d.Name == "owner/github-sha");
        Assert.Equal("github-sha", githubSha.Metadata["plugin"]);
        Assert.Equal("v2.0.0", githubSha.Metadata["ref"]);
        Assert.Equal("plugins/sha", githubSha.Metadata["path"]);
        Assert.Equal("tools/plugin", Assert.Single(result, d => d.Name == "https://github.com/acme/monorepo.git").Metadata["path"]);
        Assert.Equal("https://npm.example.com", Assert.Single(result, d => d.Name == "@acme/plugin").Metadata["registry"]);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual(filePath, """
            {
              "name": "sample",
              "plugins": [
                { "name": "local", "source": "./plugins/local" },
                { "name": "local-without-prefix", "source": "plugins/local" },
                { "name": "github", "source": { "source": "github", "repo": "dummy1", "ref": "2.0.0" } },
                { "name": "github-sha", "source": { "source": "github", "repo": "dummy2", "ref": "v2.0.0", "sha": "2.0.0", "path": "plugins/sha" } },
                { "name": "url", "source": { "source": "url", "url": "dummy3", "ref": "2.0.0" } },
                { "name": "subdir", "source": { "source": "git-subdir", "url": "dummy4", "path": "tools/plugin" } },
                { "name": "npm", "source": { "source": "npm", "package": "dummy5", "version": "2.0.0", "registry": "https://npm.example.com" } },
                { "name": "archive", "source": { "source": "archive", "url": "https://example.com/plugin.zip" } },
                { "name": "shorthand", "source": "dummy6#2.0.0" },
                { "name": "git-url", "source": "dummy7" },
              ]
            }
            """, ignoreNewLines: true);
    }

    [Theory]
    [InlineData(".claude/settings.json")]
    [InlineData(".claude/settings.local.json")]
    [InlineData(".github/copilot/settings.json")]
    [InlineData(".github/copilot/settings.local.json")]
    [InlineData("src/app/.claude/settings.json")]
    public async Task AgentPluginSettingsDependencies(string filePath)
    {
        AddFile(filePath, """
            {
              // Marketplaces shared with the team
              "extraKnownMarketplaces": {
                "github": { "source": { "source": "github", "repo": "owner/marketplace" } },
                "github-ref": { "source": { "source": "github", "repo": "owner/marketplace-ref", "ref": "v1.0.0" } },
                "git": { "source": { "source": "git", "url": "https://gitlab.com/team/marketplace.git", "ref": "main" } },
                "url": { "source": { "source": "url", "url": "https://example.com/marketplace.json" } },
                "directory": { "source": { "source": "directory", "path": "./local-marketplace" } },
                "flat": { "source": "github", "repo": "owner/flat", "ref": "v2.0.0", "autoUpdate": true },
              },
              "enabledPlugins": {
                "plugin@github": true
              }
            }
            """);
        var result = await GetDependencies<AgentPluginDependencyScanner>();
        Assert.HasCount(5, result);
        AssertContainDependency(result,
            (DependencyType.AgentPluginMarketplace, "owner/marketplace", null, 0, 0),
            (DependencyType.AgentPluginMarketplace, "owner/marketplace-ref", "v1.0.0", 0, 0),
            (DependencyType.AgentPluginMarketplace, "https://gitlab.com/team/marketplace.git", "main", 0, 0),
            (DependencyType.AgentPluginMarketplace, "https://example.com/marketplace.json", null, 0, 0),
            (DependencyType.AgentPluginMarketplace, "owner/flat", "v2.0.0", 0, 0));
        Assert.Equal("github-ref", Assert.Single(result, d => d.Name == "owner/marketplace-ref").Metadata["marketplace"]);

        await UpdateDependencies(result, "dummy", "2.0.0");
        AssertFileContentEqual(filePath, """
            {
              // Marketplaces shared with the team
              "extraKnownMarketplaces": {
                "github": { "source": { "source": "github", "repo": "dummy1" } },
                "github-ref": { "source": { "source": "github", "repo": "dummy2", "ref": "2.0.0" } },
                "git": { "source": { "source": "git", "url": "dummy3", "ref": "2.0.0" } },
                "url": { "source": { "source": "url", "url": "dummy4" } },
                "directory": { "source": { "source": "directory", "path": "./local-marketplace" } },
                "flat": { "source": "github", "repo": "dummy5", "ref": "2.0.0", "autoUpdate": true },
              },
              "enabledPlugins": {
                "plugin@github": true
              }
            }
            """, ignoreNewLines: true);
    }

    [Theory]
    [InlineData("marketplace.json")]
    [InlineData(".github/marketplace.json")]
    [InlineData("plugin/marketplace.json")]
    [InlineData(".claude/marketplace.json")]
    [InlineData("settings.json")]
    [InlineData(".vscode/settings.json")]
    [InlineData(".github/settings.json")]
    [InlineData("copilot/settings.json")]
    [InlineData(".claude-plugin/settings.json")]
    public async Task AgentPluginDependencies_IgnoresOtherFiles(string filePath)
    {
        AddFile(filePath, """
            {
              "plugins": [
                { "name": "github", "source": { "source": "github", "repo": "owner/plugin", "ref": "v1.0.0" } }
              ],
              "extraKnownMarketplaces": {
                "github": { "source": { "source": "github", "repo": "owner/marketplace", "ref": "v1.0.0" } }
              }
            }
            """);
        var result = await GetDependencies<AgentPluginDependencyScanner>();
        Assert.Empty(result);
    }

    private async Task<Dependency[]> GetDependencies<T>(ImmutableArray<DependencyScanner>? scanners = null) where T : DependencyScanner
    {
        var options = new ScannerOptions { DegreeOfParallelism = 1 };
        if (scanners is not null)
        {
            options.Scanners = scanners.Value;
        }

        var dependencies = await Scan(options);
        foreach (var dep in dependencies)
        {
            testOutputHelper.WriteLine($"- {dep}");
        }

        // Validate dependencies
        foreach (var dep in dependencies)
        {
            if (dep.Name is not null)
            {
                Assert.NotNull(dep.NameLocation);
            }

            if (dep.Version is not null)
            {
                Assert.NotNull(dep.VersionLocation);
            }
        }

        // Ensure getting scanning in parallel gives the same result
        options.DegreeOfParallelism = 16;
        var dependencies2 = await Scan(options);
        Assert.HasCount(dependencies.Length, dependencies2);
        return dependencies;

        async Task<Dependency[]> Scan(ScannerOptions options)
        {
            var items = await DependencyScanner.ScanDirectoryAsync(_directory.FullPath, options);
            var scannerType = typeof(T).FullName ?? throw new InvalidOperationException("Type full name should not be null");
            return items.Where(d => d.Tags.Contains(scannerType)).ToArray();
        }
    }

    private sealed record DetectedDependency(Dependency Dependency, Location Location, Func<Task> UpdateText);

    private static async Task UpdateDependencies(IEnumerable<Dependency> dependencies, string newName, string newVersion)
    {
        // dep name often have unique names (json, yaml, etc.)
        var i = dependencies.Count(d => d.NameLocation is not null && d.NameLocation.IsUpdatable);

        var allLocations = dependencies
            .SelectMany(d => new DetectedDependency[]
            {
                new(d, d.NameLocation!, () => d.UpdateNameAsync(newName + i--.ToStringInvariant())),
                new(d, d.VersionLocation!, () => d.UpdateVersionAsync(newVersion)),
            })
            .Where(item => item.Location is not null);

        // Group by file location and order by position desc
        foreach (var locationsByFile in allLocations.Where(item => item.Location.IsUpdatable).GroupBy(item => item.Location.FilePath, StringComparer.Ordinal))
        {
            var locationsWithLineInfo = locationsByFile
                .Where(item => item.Location is ILocationLineInfo)
                .OrderByDescending(item => (((ILocationLineInfo)item.Location).LineNumber, ((ILocationLineInfo)item.Location).LinePosition))
                .ToArray();

            // No line info to sort on, so fall back to the reverse of the discovery order to keep updating from the
            // end of the file like the branch above. Relying on the scan order instead only worked by accident, back
            // when the scanner returned a ConcurrentBag and its enumeration happened to be the reverse of insertion.
            var locationWithoutLineInfo = locationsByFile.Where(item => item.Location is not ILocationLineInfo).Reverse().ToArray();

            foreach (var item in locationsWithLineInfo)
            {

                await item.UpdateText().ConfigureAwait(false);
            }

            foreach (var item in locationWithoutLineInfo)
            {
                await item.UpdateText().ConfigureAwait(false);
            }
        }
    }

    private void AddFile(string path, string content) => AddFile(path, content, Encoding.UTF8);

    private void AddFile(string path, string content, Encoding encoding) => AddFile(path, encoding.GetBytes(content));

    private void AddFile(string path, byte[] content)
    {
        var fullPath = _directory.GetFullPath(path);
        Directory.CreateDirectory(fullPath.Parent);
        File.WriteAllBytes(fullPath, content);
    }

    private static void AssertContainDependency(IEnumerable<Dependency> dependencies, params (DependencyType Type, string? Name, string? Version, int VersionLine, int VersionColumn)[] expectedDependencies)
    {
        foreach (var expected in expectedDependencies)
        {
            Assert.Contains(dependencies, d =>
                d.Type == expected.Type &&
                d.Name == expected.Name &&
                d.Version == expected.Version &&
                (expected.VersionLine == 0 || (d.VersionLocation as ILocationLineInfo)?.LineNumber == expected.VersionLine) &&
                (expected.VersionColumn == 0 || (d.VersionLocation as ILocationLineInfo)?.LinePosition == expected.VersionColumn));
        }
    }

    private void AssertFileContentEqual(string path, string expected, bool ignoreNewLines)
    {
        var fullPath = _directory.GetFullPath(path);
        var actual = File.ReadAllText(fullPath);
        if (ignoreNewLines)
        {
            actual = actual.Replace("\r\n", "\n", StringComparison.Ordinal);
            expected = expected.Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        Assert.Equal(expected, actual);
    }

    public void Dispose()
    {
        _directory.Dispose();
    }

    [GeneratedRegex("image: (?<name>[a-z]+):(?<version>[0-9]+)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10000)]
    private static partial Regex DockerImageWithVersionRegex();

    [GeneratedRegex("image: (?<name>[a-z]+)(:(?<version>[0-9]+))?", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10000)]
    private static partial Regex DockerImageWithOptionalVersionRegex();
}
