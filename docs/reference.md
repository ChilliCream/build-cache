# Cache reference

[Local setup](developers.md) · [Build machines](build-machines.md) · [Settings](#settings) · [Diagnose a miss](#finding-out-why-a-project-missed)

## What is cached

A request is cacheable when it asks for `Build`, optionally with the information targets a
referencing project asks for (`GetTargetFrameworks`, `GetTargetPath`, `GetNativeManifest`,
`GetCopyToOutputDirectoryItems`, `GetTargetFrameworksWithPlatformForSingleTargetFramework`).
The cache skips `Clean`, `Pack` and `Publish`. For eligible `dotnet test` requests
the plugin submits a separate `Build` graph and leaves test execution to the runner.

The plugin collects files under `OutputPath` and `IntermediateOutputPath` and consults
MSBuild's file list. A detected write into the source tree can make the project
uncacheable. That list also keeps files of earlier builds. The plugin skips entries that
no longer exist or that lie in the output folder used before worktree sharing was
switched on or off. Opt a project out if a custom task produces required side effects that
the plugin cannot restore.

## The cache key

Each project has a SHA-256 key. A matching source file alone cannot establish a hit.
For example, two builds of a multi-targeted library can use identical source and
different reference assemblies.

| Input | Why the key can change |
|---|---|
| Plugin, MSBuild and runtime identifier | Changing the toolchain can change the output. |
| Absolute checkout root | Debug information and generated files can embed paths. Experimental worktree sharing uses the common Git directory instead. |
| Project path and global properties | Different target frameworks can create several nodes for one project. |
| Evaluated properties and items | Configuration, references and compiler options affect the result. The plugin filters invocation details, such as whether the compiler server is used, and environment-derived properties. |
| Files | The plugin considers files Git sees under the project, including untracked source, imported project files, evaluated file items, configuration files up to the root and `project.assets.json`. It treats SDK and NuGet package files as fixed by path. |
| Selected environment variables | Even an unset variable differs from a variable with an empty value. |
| [Source revision](#commit-sha) | A project with source control queries enabled includes the commit. |
| Project references | Changing a library's key changes the keys of its direct and indirect consumers. |
| Salt | A team can invalidate entries after a change the plugin cannot observe. |

An entry also needs to cover the requested targets and have all its stored files
available. A matching key with a missing blob produces a miss.

## The store

By default the store lives in `<git common dir>/chillicream-build-cache/v1/`, so all worktrees of a clone
share it. File contents are stored once, named by their SHA-256 (`cas/`); each entry lists the
files of one project build, the modification time each had, and the results its targets returned.
The plugin stages blobs and entries on the destination volume and publishes them with
atomic moves. An entry becomes visible after its blobs are stored.

## How outputs are restored

On a hit the cache first tries to create independent copies of both `bin/` and `obj/`
files directly from the stored blobs. Copy-on-write files can share physical data until
a write occurs. Editing a clone leaves the original and other clones intact. Keep the
store and checkout on the same volume to take advantage of this.

- On macOS the cache uses `clonefile` on APFS.
- On Linux the cache tries `FICLONE`, supported by Btrfs and reflink-enabled XFS.
- On Windows 11 24H2 and Windows Server 2025 or newer, the cache prefers Windows file
  copies on volumes with block refcounting, such as a [ReFS Dev Drive](https://learn.microsoft.com/en-us/windows/dev-drive/#block-cloning-support).
  Windows decides which copies can share blocks. NTFS uses the fallback below.

If cloning is unavailable or you pass `-p:ChilliCreamBuildCacheCloneFiles=false`, the
cache can hard-link assemblies, symbols, native libraries and accompanying XML documentation
in `bin/` to writable copies under `links/`. Files share a link source when their content,
timestamp and executable bit match. The original blobs in `cas/` stay separate.
Other outputs, including all intermediate files in `obj/`, get independent copies.
The cache also copies when hard links are unavailable or disabled.

The build summary counts clones as logical bytes copied. This count does not measure
physical disk writes. The clone setting only affects the cache restore path.

The package also defaults `CreateHardLinksForCopyLocalIfPossible` to `true`, which makes MSBuild
hard-link the dependency files it copies into `bin/` (to the NuGet package folder and to other
projects' outputs) when it really builds a project. A repository can set the property to `false`,
a developer can switch it with `hardlinks=on|off` (see [configuration](developers.md#configuration-per-user-and-per-clone)),
and inside Visual Studio MSBuild always copies. The plugin follows the same value when it
restores.

## Modification times

After a restore, an IDE or another MSBuild invocation may use file timestamps to
decide whether to recompile. The plugin handles three cases.

- Dependency copies take the time of the source when it can be resolved. MSBuild checks
  both size and time when deciding whether to copy again.
- A project's own outputs normally retain their recorded times. If the checkout gave
  an input a newer timestamp, the plugin can give the output group a new timestamp.
- An unchanged reference assembly keeps its timestamp so a consumer can stay up to date.

Items configured to copy on every build can still be copied. Web projects may regenerate
static asset manifests when a restored file gets a new modification time.

## Eviction

When the store grows past `ChilliCreamBuildCacheMaxSizeInMegabytes`, the end of the build first
deletes the files under `links/` (they are made again when needed; files already linked to them
stay), then file contents no entry uses (both when older than an hour), then the least recently
used entries until the store is at 80% of the limit.

For a shared store, see [local link sources on build machines](build-machines.md#7-limit-storage-and-restore-traffic).

## Commit SHA

The SDK can include a commit in informational versions and SourceLink data. When a
project enables `EnableSourceControlManagerQueries`, the plugin includes the revision
in its key. An empty commit can therefore invalidate the entry.

| Build | Source revision behavior |
|---|---|
| Local with the plugin targets imported | The targets disable SDK source control queries by default. Repeated local commits can reuse unchanged projects. |
| `CI=true`, `ContinuousIntegrationBuild=true` or `ChilliCreamBuildCacheKeepSourceRevision=true` | The targets leave SDK behavior in place. Keep this for builds that publish provenance. |
| One invocation with `-p:ChilliCreamBuildCacheEnabled=false` | Skips cache lookup and publication. The other target defaults still apply, including the output folder used for worktree sharing. |
| CLI configuration `cache=off` | The targets leave normal build settings in place unless a project or command line explicitly opts back in. |

## Settings

Keep the settings consistent across projects in a graph. Individual projects can opt out
with `ChilliCreamBuildCacheEnabled=false`. Use semicolons for lists.

All settings are MSBuild properties (`-p:`, `Directory.Build.props` or environment variables).

| Property | Default | Meaning |
|---|---|---|
| `ChilliCreamBuildCacheShareWorktrees` | `false` | [Share entries across linked worktrees](developers.md#sharing-entries-across-linked-worktrees) for deterministic C# builds on Unix. Use `true` for a virtual root or `relative` with the CLI artifacts layout |
| `ChilliCreamBuildCacheEnabled` | `true` | `false` turns the cache off |
| `ChilliCreamBuildCacheTestBuild` | `true` | Cache compilation for standalone `dotnet test` when the cache is enabled |
| `ChilliCreamBuildCacheMode` | `ReadWrite` | `ReadWrite`, `ReadOnly` (serve, never store), `WriteOnly` (store, never serve), `Verify` (rebuild and compare with stored entries) |
| `ChilliCreamBuildCacheDaemonSocket` | unset | Absolute Unix socket path for [experimental build coordination](build-daemon.md) in ReadWrite mode |
| `ChilliCreamBuildCacheRoot` | git common dir + `/chillicream-build-cache` | Store location |
| `ChilliCreamBuildCacheCloneFiles` | `true` | Prefer independent copy-on-write restores before considering hard links (after 0.1.0) |
| `ChilliCreamBuildCacheLinksRoot` | Store root | Absolute path for local hard-link sources and staging files (after 0.1.0) |
| `ChilliCreamBuildCacheMaxSizeInMegabytes` | `20480` | Eviction threshold |
| `ChilliCreamBuildCacheSalt` | empty | Any change starts from an empty cache |
| `ChilliCreamBuildCacheEnvironmentVariables` | `CI;CI_BUILD;ContinuousIntegrationBuild;TF_BUILD;GITHUB_ACTIONS;NUGET_PACKAGES;DOTNET_ROOT` | Environment variables included in the key |
| `ChilliCreamBuildCacheIgnoredGlobalProperties` | empty | Reserved setting. Use `ChilliCreamBuildCacheIgnoredProperties` for evaluated properties |
| `ChilliCreamBuildCacheIgnoredProperties` | empty | Extra evaluated properties left out of the key |
| `ChilliCreamBuildCacheIgnoredOutputPatterns` | empty | Outputs never stored (globs) |
| `ChilliCreamBuildCacheVerifyIgnoredOutputPatterns` | empty (some asset manifests and caches are always allowed) | Outputs allowed to differ in `Verify` mode |
| `ChilliCreamBuildCacheKeepSourceRevision` | `false` | Keep the SDK's commit SHA in assemblies (see [Commit SHA](#commit-sha)) |
| `ChilliCreamBuildCacheExplain` | `false` | Log which input changed for every project whose key changed |

## Finding out why a project missed

Every build compares each key with the previous build's. With
`-p:ChilliCreamBuildCacheExplain=true` the log names the change for each project:

```text
ChilliCream.Build.Cache: key changed for src/Lib/Lib.csproj: file changed: src/Lib/Parser.cs
ChilliCream.Build.Cache: key changed for src/App/App.csproj: dependency changed: src/Lib/Lib.csproj
```

For a custom generator that reads an environment variable, add that variable to the
existing key inputs. Setting the list replaces its default. For example, in
`Directory.Build.props` use the following inside the project element.

```xml
<PropertyGroup>
  <ChilliCreamBuildCacheEnvironmentVariables>CI;CI_BUILD;ContinuousIntegrationBuild;TF_BUILD;GITHUB_ACTIONS;NUGET_PACKAGES;DOTNET_ROOT;GENERATOR_PROFILE</ChilliCreamBuildCacheEnvironmentVariables>
</PropertyGroup>
```

Use nonsecret values only. The cache records diagnostic information on disk.
If an external input cannot be tracked, change `ChilliCreamBuildCacheSalt` when that
input changes or opt the affected project out. Salt changes the key space and leaves
old entries until eviction.

## Turning it off

- For one build: `dotnet build -p:ChilliCreamBuildCacheEnabled=false`.
- For one project: `<ChilliCreamBuildCacheEnabled>false</ChilliCreamBuildCacheEnabled>` in the
  project file. MSBuild then never asks the plugin about it and leaves it to normal MSBuild rules. Projects that reference it remain eligible.
- Without graph mode at all: `dotnet build -noAutoResponse` ignores `Directory.Build.rsp`.

## Verify mode

Run `dotnet build -p:ChilliCreamBuildCacheMode=Verify` to rebuild projects with cached
entries and compare their outputs. Look in `<store>/v1/verify/` for the report.

If identical inputs produce different assemblies, check for generated identifiers,
timestamps and unstable ordering in generated code. Start with the first project that
differs. Its assembly identifiers can also affect debug information in dependent projects.

A successful comparison covers the inputs you tested. To check whether the key includes
a particular input, change that input and inspect the next build with
`-p:ChilliCreamBuildCacheExplain=true`.

## Limits

- **Shared stores.** Only use a cache writable by trusted builds. Keep untrusted pull requests
  separate from release builds because restored assemblies may run during a build or test.
- **Undeclared inputs.** A build that reads a file the key does not cover (a file outside the
  repository, a file a task finds on its own) can be served stale. Use `Verify` mode and the
  `Salt` setting when in doubt.
- **`dotnet test`.** VSTest and Microsoft.Testing.Platform can reuse compilation
  for each target framework. If custom build steps depend on the outer build of
  a multi-targeted project, run `dotnet build-cache tests off` in the clone.
- **Hard links.** Never modify an assembly in a `bin/` folder in place; replace it. With the
  hard-link property the same file is in the NuGet package folder and in other projects' `bin/`.
- **Absolute paths.** Keys include the repository root, so two clones at different paths do not
  share entries.
- **MSBuild server.** The plugin assembly stays loaded in the MSBuild server. Load a new version
  from a new path, or stop the server (`dotnet build-server shutdown --msbuild`).

## Development

Run the tests and pack both packages from the repository root.

```sh
dotnet test ChilliCream.Build.Cache.slnx -noAutoResponse -p:ChilliCreamBuildCacheEnabled=false -p:ChilliCreamBuildCacheShareWorktrees=false
dotnet pack ChilliCream.Build.Cache.slnx -c Release -o artifacts/packages -noAutoResponse -p:ChilliCreamBuildCacheEnabled=false
```

`ChilliCreamBuildCacheShareWorktrees=false` keeps the SDK output layout if you have worktree
sharing on for your user. One test packs the plugin from that layout.
The end-to-end tests run real `dotnet` builds of temporary Git repositories. Restore must be
able to resolve the .NET 9 and .NET 10 targeting packs for those builds.
