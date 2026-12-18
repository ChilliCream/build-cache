# Local development and coding agents

For a single checkout, follow the [quick start](../README.md#developers-and-coding-agents).
For a machine with many checkouts, install the tool once and enable graph builds above
the repositories. Use the [build machine guide](build-machines.md) for CI.

## Set up an agent workspace

```sh
dotnet tool install --global ChilliCream.Build.Cache.Tool
dotnet build-cache install --graph-root ~/code
```

From a project under that folder, run `dotnet build-cache status`. Check the selected
response file, the plugin path and the effective settings. An agent running under another
OS account needs its own install. If the runner sets `CI=true`, use the package setup.

## What gets reused?

Suppose both an application and its tests reference a library. The following examples
assume a populated store and the same SDK, paths and configuration.

| Action | Expected behavior |
|---|---|
| Repeat a build with intact outputs | Matching files can stay in place. A regular incremental build may already be fast. |
| Delete outputs or run `dotnet clean` | Matching entries restore the missing project outputs. |
| Edit only the test project | The library and application can hit. MSBuild builds the test project. |
| Edit the library | Its key changes and the change propagates to projects that reference it. |
| Undo that edit | Earlier entries can be restored if their keys match and they have not been evicted. |
| Commit without changing inputs | Local builds can reuse entries when the project does not query the commit. |
| Start a new worktree | By default the first build at a new absolute path starts cold. Later builds there can hit. |

A useful pattern for parallel agents is to keep each agent in a stable, independent
worktree through several edits. A pool of reusable worktree paths can help between tasks
if you clean each checkout safely. Different worktrees share the store and its disk budget.
A shared store does not make a path-dependent build portable.

## Sharing entries across linked worktrees

This experimental option requires a build of the plugin containing this feature.
The published 0.1.0 package ignores it. Use it for deterministic C# projects on Unix
when every worktree belongs to the same trusted clone and the build produces
relocatable outputs. Keep one independent checkout per agent.

### Relative paths for test runners

Use this option when tests resolve source-relative fixtures through `CallerFilePath`
and the test host starts in the assembly output directory. Install the matching CLI
and plugin first. In each linked worktree, start with clean outputs and run

```sh
dotnet build-cache worktrees on
dotnet build
dotnet test --no-build
```

The command edits the root `Directory.Build.rsp`. It enables graph builds, sets
`ArtifactsPath` for restore and build, and selects `ChilliCreamBuildCacheShareWorktrees=relative`.
The plugin sets the compiler path map for the standard SDK layout. Each worktree
gets its own `artifacts/bin/<project>/<pivot>/` and `artifacts/obj/<project>/<pivot>/`.
Keep project output names unique and ignore these generated directories in Git.
Review the response file diff if the file is tracked. A nearer response file
can hide these options, and IDE builds may ignore response files.

From `artifacts/bin/Tests/debug/`, the mapped path `../../../../src/Tests/Probe.cs`
points back into the current checkout. Running from another directory can resolve
it incorrectly. Check the actual runner and debugger before enabling this in a team.
Avoid this mode for repositories with custom output layouts. The response file
sets a global artifacts path that takes precedence over project defaults.

Run `dotnet build-cache worktrees off` to remove the generated response file
block. This leaves the cache and any generated outputs on disk. Clean stale
outputs before switching layouts. Disabling cache lookups alone leaves the
response file settings in place.

### Fixed virtual source paths

For builds that do not need physical source paths, keep the existing output layout
and run `dotnet build -p:ChilliCreamBuildCacheShareWorktrees=true` in each checkout.
This maps the compiler source root to `/_/repo`, including debugger paths and
`CallerFilePath`. Reading files under that virtual path can fail even on a cold build.

### Check the results

Build the same commit in two linked worktrees. Check the second summary for hits,
then edit the application and check that unchanged libraries still hit. Run
`dotnet build -p:ChilliCreamBuildCacheMode=Verify` with the same sharing settings in a
fresh checkout and run your tests too. Comparing outputs cannot establish that
a mapped path works at runtime.

An incompatible `PathMap`, Windows, or a graph with non-C# or nondeterministic
projects keeps keys specific to the checkout. A key fallback does not undo
compiler mapping. Other key inputs still apply, including source revision when enabled.

On a hit the plugin relocates MSBuild results, SDK file lists, generated editorconfig
files and coverage source-root maps. The SDK regenerates path-dependent scratch
caches on the next ordinary build. On misses the plugin scans other outputs for
physical checkout paths in UTF-8 and UTF-16LE and skips matching entries. This
adds I/O and cannot detect every custom encoding or input outside the checkout.

## Test the result of an edit

Build the graph that includes the tests. Use the same configuration on both commands.

```sh
dotnet build MyApp.sln -c Debug
dotnet test tests/Unit/Unit.csproj -c Debug --no-build
```

To see why an edit invalidated a project, use
`dotnet build MyApp.sln -p:ChilliCreamBuildCacheExplain=true -v:n` before and after the edit.
Look for a changed file in the library followed by dependency changes in its consumers.
See [how cache keys work](reference.md#the-cache-key).

## When a tool edits build outputs

Assemblies in `bin/` may share a writable file with other projects. Configure post-processing
tools to replace files atomically. For a tool that modifies assemblies in place, run
`dotnet build-cache hardlinks off` and clean existing outputs before rebuilding.
The switch affects future copies and restores. It preserves cached content.

## Setup for one repository

Add this import to the consuming repository's root `Directory.Build.targets`.

```xml
<Import
  Project="$(MSBuildThisFileDirectory)artifacts/build-cache/ChilliCream.Build.Cache.local.targets"
  Condition="Exists('$(MSBuildThisFileDirectory)artifacts/build-cache/ChilliCream.Build.Cache.local.targets')" />
```

Add `/artifacts/build-cache/` and `/Directory.Build.rsp` to its `.gitignore`. Then run
`dotnet build-cache install --repository` from the repository root. The tool copies the
plugin into `artifacts/build-cache/plugin/<content hash>/`, writes the imported targets
file, and enables graph builds in `Directory.Build.rsp`. Run the command in each worktree.
By default worktrees share storage and each worktree populates its own entries.

Run the install command again after updating the tool. A changed plugin gets a new path so
a running MSBuild server loads the new assembly. Use `dotnet build-cache uninstall --repository`
to undo the setup in the current worktree.

## Setup for a user, without changing a repository

`dotnet build-cache install --graph-root ~/code` installs the plugin for every build
of the current user:

1. the plugin goes to `<user folder>/plugin/<content hash>/` (`<user folder>` is
   `ChilliCream.Build.Cache` in MSBuild's `LocalAppData`, on Linux
   `~/.local/share/ChilliCream.Build.Cache`);
2. one small file in each of MSBuild's two per-user import folders
   (`$(MSBuildUserExtensionsPath)/Current/Microsoft.Common.targets/ImportAfter` and
   `.../Microsoft.Common.CrossTargeting.targets/ImportAfter`) imports it into every project;
3. `--graph-root` writes `-graph` into a `Directory.Build.rsp` in that folder, which MSBuild also
   finds from the repositories below it.

No file of any repository changes. A repository that has the plugin itself (a package reference
or its own bootstrap) keeps using its own copy. The user-level install does nothing in CI builds
(`CI`, `GITHUB_ACTIONS`, `TF_BUILD` or `ContinuousIntegrationBuild` set), so a build agent running
under the same account builds only what the repository says.

MSBuild reads `-graph` only from the command line or from the nearest `Directory.Build.rsp` in or
above the repository; it cannot come from a configuration file. In a repository outside the graph
root, `dotnet build-cache enable` writes that file into the repository root and hides it from git
(`.git/info/exclude`). A repository with its own `Directory.Build.rsp` hides the one above it.

## Configuration: per user and per clone

Two switches can be set for the user and overridden for one clone, in either direction:

```text
dotnet build-cache enable|disable [--global]      # the cache
dotnet build-cache hardlinks on|off [--global]    # hard links instead of copies in bin/
dotnet build-cache status                         # what applies here, and where it comes from
```

They are stored as lines (`cache=on|off`, `hardlinks=on|off`) in two text files:

| File | Applies to |
|---|---|
| `<user folder>/config` | every repository of the user |
| `<git common dir>/chillicream-build-cache/config` | one clone and its worktrees; never committed; wins over the user file |

- A value on the command line (`-p:ChilliCreamBuildCacheEnabled=...`) or in a project file wins
  over both files, so a project that must always build stays out of the cache whatever a
  developer configured.
- **`cache=off` leaves the build alone:** no plugin, no hard-link default, and the commit is
  stamped into assemblies again, which recompiles every project once after the switch.
  `-p:ChilliCreamBuildCacheEnabled=false` on one build only skips the plugin.
- **`hardlinks` covers both** what MSBuild does when it builds a project and what the plugin does
  when it restores one, and it wins over a value the repository sets. It is not part of cache
  keys: switching it keeps all entries.
- The files are read by the targets, not imported, so editing them does not make projects look
  out of date.

## Undo an installation

Use `dotnet build-cache disable` to opt a clone out, or `dotnet build-cache uninstall`
to remove the user imports. Uninstall leaves cache contents, configuration and response
files in place. Review any `Directory.Build.rsp` you created before removing it because
it may contain other build flags. For a repository install, use
`dotnet build-cache uninstall --repository`.
