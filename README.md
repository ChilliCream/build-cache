# ChilliCream.Build.Cache

**Reuse project builds on developer machines and CI runners with `dotnet build`.**
When MSBuild asks for a project you've built before, the plugin can restore its outputs
and skip compilation. If you change one library, MSBuild can still reuse projects outside
that library's dependency chain.

We built this after coding agents pushed our machines to 100% CPU. Dozens of builds
ran at once in separate Git worktrees. On our build machines, tests competed with
compilation for CPU time. We wanted to keep the parallelism and stop repeating work.

| Where you build | What you can do | Start here |
|---|---|---|
| Developer laptop | Recover outputs after a clean, branch switch or reverted edit | [Install the CLI](#developers-and-coding-agents) |
| Agent workstation | Enable graph builds across repositories and reuse earlier builds within each worktree | [Configure multiple checkouts](#developers-and-coding-agents) |
| Persistent build machine | Keep project outputs across jobs, limit disk usage and investigate misses | [Configure CI](#build-machines-and-ci) |
| Disposable runners | Give clean checkouts a persistent cache and verify reuse across jobs | [Test a fresh checkout](#test-a-fresh-checkout) |

You need Git, a .NET SDK with MSBuild 18.3 or later (SDK 10.0.200 or later), and
MSBuild graph mode. Use one of the two setup paths below.

See the [build and test compatibility matrix](docs/compatibility.md) for verified commands,
runners and target frameworks.

## Build machines and CI

### Put the plugin in the build

Use the NuGet package
so the repository selects the plugin version for every runner. The CLI's user-level
installation stays inactive in CI.

Add this item group inside the root `Directory.Build.props` project element.

```xml
<ItemGroup>
  <PackageReference Include="ChilliCream.Build.Cache" Version="0.1.1" PrivateAssets="all" />
</ItemGroup>
```

Add `-graph` on its own line in the root `Directory.Build.rsp`. Commit both changes.

### Keep the store and replace the workspace

For a persistent checkout, the default store lives in the Git common directory.
For disposable checkouts, mount a persistent directory outside the workspace and
point `ChilliCreamBuildCacheRoot` at it. Here is a Linux build step for a solution named `MyApp.sln`.

```bash
set -euo pipefail
export ChilliCreamBuildCacheRoot=/mnt/cache/my-repo
dotnet restore MyApp.sln
dotnet build MyApp.sln -c Release --no-restore -v:n
dotnet test MyApp.sln -c Release --no-build
```

The build restores matching projects into `bin/` and `obj/`. The tests run against
those outputs. Use the same build configuration for both commands.
Standalone `dotnet test` also caches compilation by default for supported
single-framework and multi-targeted projects using VSTest or Microsoft.Testing.Platform.
[Tests still run on every invocation](docs/developers.md#compilation-caching-for-standalone-dotnet-test).

**Give each runner a private checkout at the same absolute path**, for example
`/work/repo` inside each VM. Keep SDK and package paths stable too. Only share a
writable cache between builds that trust each other. A runner can execute restored code.

### Test a fresh checkout

Run a build, then use a fresh checkout of the same commit at the same path and point it
at the same store. Check the summary for hits. In the two-project example in
`docs/ci-demo.sh`, the first job stored both projects. The next job restored both.
Changing just the checkout path caused both projects to miss.

| Set `ChilliCreamBuildCacheMode` to | When you want to |
|---|---|
| `ReadWrite` (default) | Restore matching entries and populate missing ones |
| `WriteOnly` | Build and populate the store without serving hits |
| `ReadOnly` | Consume existing entries without publishing new project results |
| `Verify` | Rebuild and compare against existing entries, storing missing ones |

`ReadOnly` still writes metadata. Use a writable directory. In `Verify` mode, inspect
the JSON report under `v1/verify/` and the number of projects compared.

### Control disk use

The store keeps one copy of each distinct file content. Set
`ChilliCreamBuildCacheMaxSizeInMegabytes` to adjust the default 20,480 MiB eviction
threshold. The upcoming release first tries [copy-on-write restores](docs/reference.md#how-outputs-are-restored)
on supported volumes. When cloning is unavailable, eligible outputs on the same
filesystem can share a writable copy via hard links. Across mounts, the plugin falls back to copying.

Version 0.1.1 adds
`ChilliCreamBuildCacheLinksRoot`. Set it to a private temporary directory on the same
mount as your outputs. This lets projects reuse a single local copy of a common DLL
while keeping the shared cache on another volume. Clean up that directory after the job.

## Developers and coding agents

Install the CLI and
make sure the .NET tools directory is on your PATH. From a Git checkout with a single
project or solution at its root, try a clean rebuild.

```sh
dotnet tool install --global ChilliCream.Build.Cache.Tool
dotnet build-cache install
dotnet build-cache enable
dotnet build-cache status
dotnet build
dotnet clean
dotnet build
```

The install adds MSBuild imports for your user. The enable command sets up graph
builds for this checkout if needed. Check the second build's hit count. Now edit a
project, build it and undo the edit. An earlier cache entry can still be reused.

To cover many repositories, run `dotnet build-cache install --graph-root ~/code`.
It adds a response file above your checkouts. A closer `Directory.Build.rsp` takes
precedence. By default, worktrees share storage and each checkout path has its own
entries. For deterministic C# builds, you can try [sharing entries across
linked worktrees](docs/developers.md#sharing-entries-across-linked-worktrees)
(`true` mode on Windows and Unix; the relative layout is Unix-only).

| Task | Command |
|---|---|
| Set the experimental relative layout for this clone or user (Unix) | `dotnet build-cache worktrees on\|off [--global]` |
| See effective settings | `dotnet build-cache status` |
| Disable for this clone and its worktrees | `dotnet build-cache disable` |
| Disable for your user | `dotnet build-cache disable --global` |
| Disable compilation caching for `dotnet test` in this clone | `dotnet build-cache tests off` |
| Copy files for tools that edit assemblies in place | `dotnet build-cache hardlinks off` |
| Remove user-level imports | `dotnet build-cache uninstall` |

Replace linked outputs instead of editing them in place. The package also changes
local source revision stamping by default. Set `ChilliCreamBuildCacheKeepSourceRevision=true`
to retain it. CI builds normally keep source revision information, which can make a new
commit invalidate entries even when the source files stay the same.

## Understand a build

```text
ChilliCream.Build.Cache: 2 hits (122.0 KB copied, 6 files linked), 0 misses, 0 requests not cacheable.
```

A hit restores a project result. A miss lets MSBuild build the project. Requests outside
the supported targets are counted separately. The second half of the summary tells you
how many misses produced entries, failed or could not be stored.

| Symptom | Next check |
|---|---|
| No summary | Check graph mode, the Git checkout and the plugin import. In CI, check the package reference. |
| Unexpected misses | Run `dotnet build -v:n -p:ChilliCreamBuildCacheExplain=true` before and after a change. Follow the first changed input through the referencing projects. |
| Unexpected output | Try a clean build with `-p:ChilliCreamBuildCacheEnabled=false`. Check custom tasks for undeclared inputs. |
| Too much copying | Compare the cache and output mounts. Look at linked files and copied bytes together. |
| One project needs to opt out | Set `<ChilliCreamBuildCacheEnabled>false</ChilliCreamBuildCacheEnabled>` inside its property group. |

## What we measured

In a 13-project example, editing one library restored 11 projects. MSBuild compiled
the library and its consumer. With prior outputs removed, median build time fell from
1.87 s to 1.37 s across five trials. The first cache fill took 4.54 s. These measurements
cover one build at a time. For concurrent jobs, measure CPU time and time to test results
under comparable load.

## Guides

- [Build machines](docs/build-machines.md) covers persistent storage, GitHub Actions, cache modes, verification and rollout.
- [Developers and coding agents](docs/developers.md) covers worktrees, CLI settings, repository installs and rollback.
- [Reference](docs/reference.md) explains keys, storage, file timestamps, settings and diagnostics.
- [Why we built the cache](docs/reusing-build-outputs.md) reports clean rebuild times and explains how we measured them.

## License

ChilliCream.Build.Cache is licensed under the [MIT License](LICENSE).
