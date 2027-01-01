---
title: Other ecosystems
description: The packages found in the manifests and lock files of Python, Ruby, Rust, Go, Java, PHP and Swift projects.
---

## Python

Reported as [PyPi](cref:Meziantou.Framework.DependencyScanning.DependencyType.PyPi).

**Requirements files** ([PythonRequirementsDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.PythonRequirementsDependencyScanner)): `*requirements*.txt` and `*constraints*.txt` files, their pip-tools `.in` counterparts (such as `requirements.in`), and the `.txt` and `.in` files of a `requirements` folder. Only exact pins (`==`) are reported; ranges, including prefix matches (`==1.2.*`), and arbitrary equality (`===`) are not. The lines joined with a backslash are read as a single one; a name or a version that a backslash splits is not updatable.

**Projects** ([PythonProjectDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.PythonProjectDependencyScanner)): `pyproject.toml` and `Pipfile`.

- The exact versions of the dependency sections are reported: `[project]` `dependencies`, `[project.optional-dependencies]`, `[dependency-groups]`, `[build-system]` `requires`, `[tool.uv]` `dev-dependencies`, `constraint-dependencies`, `build-constraint-dependencies` and `override-dependencies`, the Poetry dependency tables, and the Pipfile `[packages]` and `[dev-packages]`.
- Requirement strings follow PEP 508 (`name[extras] == version ; marker`). Poetry and Pipfile entries can be a string or a table with a `version` key.
- A Poetry package with several constraints, written as an array (`foo = [{ version = "1.9", python = "<3.8" }, { version = "2.0", python = ">=3.8" }]`) or as `[[tool.poetry.dependencies.foo]]` tables, is reported once per exact version, each with its own location. The name of an array is not updatable, as its constraints share it.
- Only exact pins (`==`, or a bare version in Poetry and Pipfile) are reported; ranges, including prefix matches (`==1.2.*` or `1.2.*`), and arbitrary equality (`===`) are not. Poetry's `python` entry is not a package and is ignored.
- A name or a version is not updatable when its TOML string contains an escape sequence or spans several lines.

**Lock files** ([PythonLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.PythonLockFileDependencyScanner)): `poetry.lock`, `uv.lock` and `Pipfile.lock`. The versions are not updatable. The local projects are ignored: the `editable`, `virtual`, `path` or `directory` sources of `uv.lock`, and the `directory` or `file` sources of `poetry.lock`.

## Ruby

Reported as [RubyGem](cref:Meziantou.Framework.DependencyScanning.DependencyType.RubyGem).

**`Gemfile` and `*.gemspec`** ([RubyGemDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.RubyGemDependencyScanner)):

- The `gem` and `add_*dependency` calls that start a statement are reported, so a call in a comment, a string, a heredoc or an `=begin` block is not. The conditions, such as `if` and `when`, are not evaluated: the gems of all the branches are reported.
- Names and requirements can be written as `"..."`, `'...'` or `%q<...>` literals, optionally followed by `.freeze`, and requirements can be passed as an array. The options that follow the requirements, such as `require: false` or `"require" => false`, are ignored.
- A gem with several requirements is reported with the requirements joined by `, ` and a version location that is not updatable, as is a requirement that contains an escape sequence or an interpolation.

**`Gemfile.lock`** ([RubyGemLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.RubyGemLockFileDependencyScanner)): the top-level specs are reported, with versions that are not updatable. A gem with native extensions has one entry per platform, such as `nokogiri (1.15.0-x86_64-linux)`: each entry is reported with the version without the platform, and the platform in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `platform` key.

## Rust

Reported as [RustCrate](cref:Meziantou.Framework.DependencyScanning.DependencyType.RustCrate).

**`Cargo.toml`** ([CargoDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.CargoDependencyScanner)): the `[dependencies]`, `[dev-dependencies]`, `[build-dependencies]` and `[workspace.dependencies]` sections, and their platform-specific `[target.'cfg(...)'.dependencies]` and `[target.<triple>.dependencies]` forms.

- A crate declared over several entries, such as a `[dependencies.serde]` table or dotted keys (`serde.version` and `serde.features`), is reported once.
- Registry version requirements are updatable; git, path, workspace and other specifications are not. The version written next to `git` or `path` is reported, but is not updatable: Cargo only checks that the crate of this source matches it.
- A renamed dependency (`json = { package = "serde_json" }`) is reported as the crate of its `package`, which is its name location, with the key in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `alias` key.
- A key is updatable only when it appears once, and a key or a value only when its text in the file is exactly its value (no escape sequences).

**`Cargo.lock`** ([CargoLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.CargoLockFileDependencyScanner)): the versions are not updatable, as their checksums would no longer match. The packages without a `source`, which are the crates of the workspace and the path dependencies, are not reported.

## Go

Reported as [GoModule](cref:Meziantou.Framework.DependencyScanning.DependencyType.GoModule).

**`go.mod`** ([GoModuleDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.GoModuleDependencyScanner)): the `require`, `replace`, `go` and `toolchain` directives. The versions are updatable.

- A `replace` directive is reported as its replacement module, with the replaced module path in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `replaces` key. A replacement with a local folder (`=> ../fork`) is not reported.
- The `go` and `toolchain` directives are reported as the `go` and `toolchain` modules, with versions such as `1.23.0` and `go1.23.0`.
- A module version must start with `v` and a digit, as semantic versions and pseudo-versions do: a `require` or a replacement with another version, such as `vnext`, is not reported.
- The `exclude`, `retract`, `tool` and `godebug` directives, and quoted module paths, are not reported.

**`go.sum`** ([GoSumDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.GoSumDependencyScanner)): the checksum entries, with versions that are not updatable, as their hashes would no longer match.

## Java

Reported as [JavaPackage](cref:Meziantou.Framework.DependencyScanning.DependencyType.JavaPackage), by [JavaDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.JavaDependencyScanner).

**Maven** (`pom.xml`): the dependencies, plugins, plugin dependencies, extensions and parent, including in `dependencyManagement`, `pluginManagement` and profiles, but not the coordinates in a plugin `configuration` or in `exclusions`.

- A dependency without a version, such as one managed by an imported BOM, is reported with a `null` version.
- A version that references properties defined once in the `properties` of the same pom with a literal value, and not redefined by a profile, such as `${junit.version}`, is resolved. A version that is exactly one reference is reported with the property name in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `property` key, and the location of the property definition, shared by every dependency that uses the property: one update changes all of them.
- The properties of a `groupId` or an `artifactId`, such as `${jackson.group}`, are resolved with the same rules, and the name is reported as written when one of them cannot be resolved. The `property` key is only the property of the version.
- Other property references, such as `${project.version}` or a property of a parent pom, are not resolved, and are reported as written with a location that is not updatable. See [Properties and variables](01-Overview.md#properties-and-variables).

**Gradle** (`build.gradle`, `build.gradle.kts`):

- Dependencies written as `"group:artifact:version"` strings or with named arguments (`group: 'g', name: 'a', version: '1.0'` in Groovy, `group = "g", name = "a", version = "1.0"` in Kotlin) are reported.
- The version of a string is a version (`1.0`, `1.+`, `latest.release`), a range (`[1.0,2.0)`) or a strict version (`1.0!!`). The strings are read anywhere in the script, such as in a list of the `ext` block, with these limits:
  - The JDBC URLs (`jdbc:...`), the values of a property or a method whose name ends with `url` or `uri`, and the project and task paths passed to `project`, `dependsOn`, `mustRunAfter`, `shouldRunAfter` or `finalizedBy` are not reported.
  - Outside a `dependencies`, `constraints`, `resolutionStrategy` or `dependencyManagement` block, a string whose version has no digit (`app:core:build`), other than `+` and `latest.*`, or whose artifact has no letter (`12:30:45`), is not reported.
- Plugins declared with a version (`id 'x' version '1.0'`, `id("x") version "1.0"`, `kotlin("jvm") version "1.0"`) are reported under the name of their plugin marker artifact, `<id>:<id>.gradle.plugin`, with the plugin id in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `pluginId` key.
- A version that references variables, such as `"group:artifact:$junitVersion"`, `"group:artifact:${junitVersion}"` or `version: junitVersion`, is resolved when the script defines the variable once with a string literal: `def name = '1.0'`, `ext.name = '1.0'`, `ext { name = '1.0' }`, `ext['name'] = '1.0'` or `ext.set('name', '1.0')` in Groovy, and `val name = "1.0"`, `val name by extra("1.0")` or `extra["name"] = "1.0"` in Kotlin. `${ext.name}` and `${project.ext.name}` reference the same variable. The version location is the string of the definition, shared by every dependency that uses it. Variables of `gradle.properties` or of another script, and expressions such as `libs.versions.junit.get()`, are not resolved. See [Properties and variables](01-Overview.md#properties-and-variables).
- A variable that is also modified, such as with `+=`, is not resolved.
- Comments and the slashy strings of Groovy (`/.../` and `$/.../$`) are ignored. Plugin versions are only read from string literals.

**Version catalogs** (`libs.versions.toml`): the `[libraries]` and `[plugins]`, with a literal version, a `version.ref` or a `version = { ref = "..." }`. A referenced version is resolved from the `[versions]` table: the library has no [RawVersion](cref:Meziantou.Framework.DependencyScanning.Dependency.RawVersion), the name of the version is in [Dependency.Metadata](cref:Meziantou.Framework.DependencyScanning.Dependency.Metadata) under the `property` key, and the location of the version is shared by all the libraries and plugins that use it. A catalog version written with escape sequences is not updatable.

## PHP

Reported as [PhpPackage](cref:Meziantou.Framework.DependencyScanning.DependencyType.PhpPackage). [ComposerDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.ComposerDependencyScanner) reads the `require` and `require-dev` entries of `composer.json`, and [ComposerLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.ComposerLockFileDependencyScanner) the packages of `composer.lock`. Platform requirements, such as `php` or `ext-json`, are ignored.

## Swift

Reported as [SwiftPackage](cref:Meziantou.Framework.DependencyScanning.DependencyType.SwiftPackage). [SwiftPackageDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.SwiftPackageDependencyScanner) reads `Package.swift` and `Package@swift-X.Y.swift`, and [SwiftPackageLockFileDependencyScanner](cref:Meziantou.Framework.DependencyScanning.Scanners.SwiftPackageLockFileDependencyScanner) reads `Package.resolved`.

- In a manifest, the version of a dependency is its whole requirement as written, such as `from: "1.0.0"`, so that an update can change the kind of requirement.
- A name or a requirement that is not made of string literals only, such as an interpolated or concatenated URL or `from: version`, is reported as written with a location that is not updatable.
- Escape sequences in string literals are resolved, and a string that contains one is not updatable.
