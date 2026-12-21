# Our coding agents kept the CPUs at 100%. What could we stop compiling?

Give a coding agent a Git worktree and it can edit, build and test without disturbing
your checkout. Give a dozen agents their own worktrees and they still share the CPUs.

That caught up with us quickly. Suddenly we had dozens of builds running in parallel.
Our CPUs stayed at 100%. On our build machines, tests that used
to give us quick feedback took ages to finish. While one agent was waiting for a test
result, others were already compiling their next changes.

We wanted to keep the agents working in parallel. When an agent changes one library,
how much of the solution do we actually need to compile again?

## Give tests room to run

Imagine an agent edits a library, tries a different implementation, then goes back to
the first one. MSBuild can skip work when current outputs are up to date. But the files
in `bin/` and `obj/` now belong to the second implementation. The first build already
produced the files the agent needs. We wanted to keep them around.

That's why we built ChilliCream.Build.Cache.
It plugs into `dotnet build` and remembers outputs for each set of project inputs.
When the agent goes back to the first implementation, MSBuild can restore those outputs
and skip the compiler. Across many simultaneous builds, every skipped compilation
leaves CPU time available for other work, including tests.

**A new worktree starts cold by default.** Linked Git worktrees share
the store, but compiled files can contain absolute paths, so each checkout path gets
its own cache entries. An agent benefits when it builds repeatedly in its worktree.
If you create a new path for every build and immediately discard it, you pay to fill
the cache without getting that reuse. For deterministic C# graphs on Windows and
Unix (`true` mode), see the [experimental worktree sharing mode](developers.md#sharing-entries-across-linked-worktrees).

On disposable CI runners, persist the store between jobs and use a consistent checkout
path inside each runner. Only allow trusted builds to write to a shared store.

## How a build survives the machine that ran it

On a build machine the first problem is what happens when the job ends. A fresh VM
gives the next job an empty workspace. It also throws away the files MSBuild would
normally use to skip work.

We tried a small experiment with an application and a library. We put the cache outside
the checkout and set `CI=true`. The first job ran in `WriteOnly` mode. It compiled and
stored both projects. We moved the checkout aside, cloned the same commit into the
original location and ran a second job in `ReadOnly` mode. It restored both projects,
and the application printed the expected result.

Then we changed one thing. We cloned into a different directory. **Both projects
missed**, even though we used the same commit and store. That's why we recommend a
stable path inside each runner and persistent storage outside the disposable checkout.

The [CI demo](ci-demo.sh) also runs a verification build. The [build machine guide](build-machines.md)
walks through the package setup, how to separate build and test steps, and what to
measure before rolling it out to a fleet.

## Why we used the project cache API directly

[Microsoft's MSBuildCache](https://github.com/microsoft/MSBuildCache) uses
`/reportfileaccesses` to observe the files a build reads and writes. The
[MSBuild project cache specification](https://github.com/dotnet/msbuild/blob/main/documentation/specs/project-cache.md)
describes that tracing mechanism for x64 MSBuild.exe on Windows. Our Linux and macOS
runners use `dotnet build`.

We could still use the same project cache API. We compute keys from evaluated projects,
source files, configuration, the toolchain and dependencies. The tradeoff is that a
custom task can read something the plugin cannot see. If a generator reads an external
file, make it a tracked input or exclude the affected project from caching.

## How much compilation can one edit skip?

We generated 12 libraries and one project that references all of them. After we changed
one library, **MSBuild compiled two projects and restored the other 11**. The changed
library got a new cache key. Its dependent project's key changed too, because a project's
key includes the keys of its dependencies.

We timed one build at a time to isolate the cost of restoring those files. This experiment
doesn't measure CPU saturation or how long tests took under concurrent load.

| Inputs after removing outputs | Cache disabled | Cache populated | Projects restored |
|---|---:|---:|---:|
| Same source | 2.72 s | 1.00 s | 13 of 13 |
| One library changed | 1.87 s | 1.37 s | 11 of 13 |

Each time is the median of five runs. The **first build with an empty cache took 4.54 s**
in a single run. It compiled the projects and stored their outputs. If a workspace or
runner never reuses those entries, it pays the cost without getting the benefit.

We measured elapsed time for `dotnet build --no-restore` on Linux with an AMD Ryzen 9
9950X, .NET SDK 11.0.101 and package version 0.1.0. We restored NuGet packages once,
warmed the compiler and alternated which configuration ran first. Both configurations
used graph mode and imported the same package. We toggled the cache plugin with
`ChilliCreamBuildCacheEnabled`.

Before every timed build, we removed each project's `bin/` and `obj/Debug/` directories
while retaining the NuGet restore files. All runs used the same checkout path. Each library
contained 200 generated record types. The changed-input trials added or edited one class
in one library, with the same edit for each pair of builds.

Times varied. For the one-library edit the ranges overlapped, from 1.59 to 5.08 seconds
with caching disabled and 0.73 to 1.99 seconds with caching enabled. The sample measures
clean rebuilds of a synthetic project graph. An incremental build with intact outputs or
a run dominated by tests can behave quite differently.

## Where the files go

The cache stores a file once per content hash. When several projects need the same DLL,
the plugin can create hard links from their `bin/` directories to a writable copy on the
same filesystem. The original stored content stays separate. Replace linked outputs
when changing them, since an in-place write affects every path to that file. Intermediate
files in `obj/` get independent copies.

## Try it on a developer machine

Use a Git repository with a single project or solution at its root. The
CLI installs MSBuild
imports for your user. The enable command sets up graph builds in this checkout if needed.

```sh
dotnet tool install --global ChilliCream.Build.Cache.Tool
dotnet build-cache install
dotnet build-cache enable
dotnet build
dotnet clean
dotnet build
```

Check the second build's summary for hits. Then edit one library and run
`dotnet build -p:ChilliCreamBuildCacheExplain=true` to see which keys changed.
If a custom build task reads undeclared inputs, verify the restored outputs before
relying on the cache. Run `dotnet build-cache disable` to turn it off for the checkout.

## Measure the wait for test results

For our original problem, the clock starts when an agent requests a build and stops
when it gets a test result. To measure that on your machines, replay the same edits in
the same worktrees with caching disabled and enabled. Keep the number of agents fixed.
Include the first build in each worktree and record how many projects each build restores.

Compare total CPU time across the builds and the median and slowest test turnaround.
A machine can still show 100% CPU while finishing more work. What matters to the agent
is how soon it can act on the result.
