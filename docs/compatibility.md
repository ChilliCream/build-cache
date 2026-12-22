# Build and test compatibility

**`dotnet test` can reuse compilation by default. Tests still run on every invocation.**
Use `dotnet test --no-build` when you already have the binaries you want to test.
If you deleted the outputs, run `dotnet test` so the cache can restore them.

## Which configuration do I need?

Install the plugin [locally](developers.md) or [in CI](build-machines.md) and enable
MSBuild graph mode with `-graph` in the nearest `Directory.Build.rsp`. The table
assumes matching inputs and a populated cache.

| Configuration | `dotnet build` can hit | `dotnet test` can hit | Tests run on a successful build |
|---|:---:|:---:|:---:|
| Plugin active, graph mode, default settings | ✅ | ✅ | ✅ |
| Same setup with `dotnet build-cache tests off` | ✅ | ❌ | ✅ |
| Cache disabled with `dotnet build-cache disable` | ❌ | ❌ | ✅ |
| No graph mode or no active plugin | ❌ | ❌ | ✅ |

| Command | Scope |
|---|---|
| `dotnet build-cache tests off --global` | Disable test compilation caching for your user unless a clone overrides it. |
| `dotnet build-cache tests on --global` | Enable it for your user. Existing clone overrides still apply. |
| `dotnet build-cache tests off` | Disable it for the current clone and all its linked worktrees. |
| `dotnet build-cache tests on` | Enable it for this clone even if your user default is off. |

The clone override lives in `<git common dir>/chillicream-build-cache/config`.
It stays out of commits and leaves other clones untouched. Both `on` and `off`
set explicit overrides. To inherit the user default again, remove the `tests=`
line from that file. The main cache must still be enabled. An explicit
`ChilliCreamBuildCacheTestBuild` MSBuild property overrides the two configuration
files. Check the effective settings with `dotnet build-cache status`.

## Which commands and runners have been verified?

Each ✅ means the behavior in that row was verified on Linux with **both .NET
SDK 10.0.301 and 11.0.101**. The column headings pair the test framework with
the runner. MTP means Microsoft.Testing.Platform. A dash means the combination
has yet to be verified.

| Scenario | xUnit v2 on VSTest | xUnit v3 on VSTest | MSTest on VSTest | xUnit v3 on MTP |
|---|:---:|:---:|:---:|:---:|
| `dotnet build` restores outputs from the solution directory | ✅ | ✅ | ✅ | ✅ |
| `dotnet build` restores outputs from the project directory | ✅ | ✅ | ✅ | ✅ |
| `dotnet build --no-restore` hits after restore | ✅ | ✅ | ✅ | ✅ |
| `dotnet test` hits from the solution directory | ✅ | ✅ | ✅ | ✅ |
| `dotnet test` hits from the test project directory | ✅ | ✅ | ✅ | ✅ |
| `dotnet test -c Release --no-restore` hits after restore | ✅ | ✅ | ✅ | ✅ |
| `dotnet test -c Release --no-build` runs existing binaries without compiling | ✅ | ✅ | ✅ | ✅ |
| `dotnet test -c Release -f net10.0` runs only the selected framework | ✅ | ✅ | ✅ | ✅ |
| A failing test returns a nonzero exit code on a cache hit | ✅ | ✅ | ✅ | ✅ |
| A compiler error fails the command | ✅ | ✅ | ✅ | ✅ |
| Changing a referenced library invalidates its consumer | ✅ | ✅ | ✅ | ✅ |
| Two test projects compile in parallel and share one library build | — | ✅ | — | ✅ |

Run commands from a folder containing the intended solution or project.
From another folder, pass the path explicitly. VSTest accepts a positional
project path. MTP uses `--project` or `--solution`. Changing the entry point,
configuration, SDK or build properties can produce different keys. Options that only
affect the VSTest run, such as `--filter`, `--logger` and `--results-directory`, stay
out of the keys. `--collect`, `--settings` and `--test-adapter-path` are part of them.
A warm `dotnet build` does not guarantee a hit for the first `dotnet test`.

## How does multi-targeting work?

The plugin submits one build per target framework in a shared MSBuild graph.
For example, a test project and a library that both target `net9.0;net10.0`
have four compilations. A warm run restored all four entries after deleting
outputs. Neither project reached `CoreCompile`, and the runner executed both
test assemblies. With `-f net10.0`, only the .NET 10 tests ran. MSBuild could
still request both library frameworks.

| Target frameworks | SDK | Verified coverage |
|---|---|---|
| `net10.0` | 10 and 11 | All four runner combinations, including dependency changes |
| `net9.0;net10.0` | 10 and 11 | All four combinations, Debug from solution and project directories, Release from the solution directory |
| `net10.0;net11.0` | 11 | xUnit v3 on VSTest and MTP, two test projects and a shared library, six hits and four test assemblies executed |

The multi-targeted runs used xUnit v2 2.9.3, xUnit v3 3.2.2 or MSTest 3.10.2
for the .NET 9 and 10 pair. The [automated regression tests](../test/ChilliCream.Build.Cache.Tests/EndToEnd/TestBuildTests.cs)
cover the .NET 10 and 11 pair.

## Where are the limits?

- **Custom targets.** Direct framework builds can skip steps attached only to
  the outer multi-targeting build. Use `dotnet build-cache tests off` if your
  projects depend on those steps.
- **Worktrees.** Linked worktrees share a store. The default cache key includes
  the checkout path, so the first build in a different worktree starts cold.
  Separate checkouts keep concurrent agents from writing to the same outputs.
- **Other environments.** This matrix does not cover Windows, macOS, IDE test
  runners, NUnit, MSTest on MTP or code coverage. MTP integration depends on
  the SDK's internal `_MTPBuild` target.

## Check your own solution

Run the same command twice from the solution directory. Keep the verbosity
and configuration identical.

```sh
dotnet test -c Debug -v:n
dotnet test -c Debug -v:n
```

Look for `ChilliCream.Build.Cache` in the compilation summary and the runner’s
test count. A separate summary for the outer test request may show zero hits.
If compilation still misses, check [how cache keys work](reference.md#the-cache-key).
