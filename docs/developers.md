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

Install the matching CLI and plugin for your user. Choose a graph root containing
your checkouts. Then, from one checkout, enable sharing for its entire clone.

```sh
dotnet build-cache install --graph-root ~/code
dotnet build-cache worktrees on
dotnet build
dotnet test --no-build
```

Use `dotnet build-cache worktrees on --global` to make sharing the default for
eligible local Git projects. This applies even outside the graph root, which
only determines where the CLI writes the graph switch. Use
`dotnet build-cache worktrees off` to opt out a single clone, or
`dotnet build-cache worktrees off --global` to switch the user default off.
Clone settings take precedence. Switching layouts leaves existing files on
disk. Clean stale outputs when switching and ignore `artifacts/` in Git.

`-p:ChilliCreamBuildCacheEnabled=false` skips the cache for one invocation and keeps
this layout, so `dotnet test --no-build` finds the latest build with or without it.
If your tests search for the repository from their output folder and need `bin/`, use
`dotnet build-cache worktrees off` for the clone. For a single invocation, pass
`-p:ChilliCreamBuildCacheShareWorktrees=false` to the build and to the test.

The Unix installer adds an early MSBuild import under
`$(MSBuildUserExtensionsPath)/Current/Imports/Microsoft.Common.props/ImportBefore`.
When sharing is enabled it sets `BaseOutputPath` per checkout, leaving the SDK's
project-local `obj/` in place for restore and test discovery. The worktree
switch only changes cache configuration. It leaves response files and shell
profiles alone. If you tried the earlier experimental response-file setup,
remove its generated worktree block before switching.

Use this layout for projects with unique names, standard SDK output paths and
test hosts that start in the assembly output folder. Each checkout has its
own `artifacts/<project>/<configuration>/<framework>/`. From
`artifacts/Tests/Debug/net10.0/`, the compiler's relative path
`../../../../src/Tests/Probe.cs` points back to the current checkout. You can
launch tests from the solution or project folder with a compatible runner.
Verify your runner and debugger before relying on source-relative fixtures.
Avoid this mode for duplicate project names, custom layouts or applications
that resolve source paths from a different working directory.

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

Worktrees can be in any folder, including inside another checkout, such as
`.claude/worktrees/agent`. Analyzer configuration above a worktree can still give it
different keys, because the compiler reads it:

- An `.editorconfig` above the worktree counts unless the one at the worktree root sets
  `root = true`. It also counts if it covers source files or packages outside the worktree.
- A `.globalconfig` above the worktree always counts. If you commit one at the repository
  root, a worktree inside the main checkout sees two and does not share entries with it.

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

### Compilation caching for standalone dotnet test

See the [build and test compatibility matrix](compatibility.md) for verified commands,
runners and target frameworks.

With graph builds and the cache enabled, `dotnet test` caches compilation by
default for supported VSTest and Microsoft.Testing.Platform projects.
Test results are never cached.

```sh
dotnet build-cache tests off --global
dotnet build-cache tests on --global
dotnet build-cache tests off
dotnet build-cache tests on
dotnet build-cache status
```

Use `--global` to set your default across repositories. Without it, the command
sets an override for the current clone and all its linked worktrees. Setting
`tests off` leaves `dotnet build` caching enabled. An explicit
`ChilliCreamBuildCacheTestBuild` MSBuild property overrides both settings.

Run `dotnet test` twice with the same project or solution and configuration.
The first run can populate the cache. On the second run the plugin can restore
the test assembly and its project dependencies. The runner still discovers and
executes tests on every invocation. Use `-v:n` to see the inner build summary.
The outer test request may also print a separate summary with zero hits.
`--no-build` continues to require existing binaries.

This option works independently of worktree sharing. The plugin submits one
compilation graph to MSBuild with up to four workers. Projects in that invocation
share dependency builds. Separate invocations can still compete for output files.
Use separate checkouts for concurrent agents.

For a project targeting `net9.0;net10.0`, the graph contains a separate build
for each framework. Each can hit or miss independently. The SDK still dispatches
tests for the requested frameworks. VSTest runs with `VSTestNoBuild` enabled.
Microsoft.Testing.Platform uses the SDK's internal `_MTPBuild` target.

Different build properties or switching between project and solution invocations
can produce separate entries. The plugin submits framework builds directly, so
custom build steps attached only to the outer multi-targeting build can be skipped.
For custom test targets, use `dotnet build-cache tests off` if you need the original SDK build sequence.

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
3. On Unix a user-level `ImportBefore` file reads the worktree settings.
4. `--graph-root` writes `-graph` into a `Directory.Build.rsp` in that folder, which MSBuild also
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

Each clone can override the user defaults for these switches.

```text
dotnet build-cache enable|disable [--global]      # the cache
dotnet build-cache tests on|off [--global]        # cache compilation for dotnet test
dotnet build-cache hardlinks on|off [--global]    # hard links instead of copies in bin/
dotnet build-cache worktrees on|off [--global]    # experimental relative paths on Unix
dotnet build-cache status                         # what applies here, and where it comes from
```

They are stored as lines (`cache=on|off`, `tests=on|off`, `hardlinks=on|off`, `worktrees=on|off`) in two text files:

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
