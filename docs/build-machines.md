# Reuse project outputs on build machines

See the [build and test compatibility matrix](compatibility.md) for verified commands,
runners and target frameworks.

When trusted agents build the same projects concurrently, try the
[experimental host daemon](build-daemon.md) to coordinate cache misses across containers.

Imagine four test jobs that all need the same library. If each one starts by compiling
the whole solution, the compiler competes with the test processes. There are two ways
to avoid that work. Pick the one that fits what the jobs need.

| Situation | How to run it |
|---|---|
| Several test suites in one workspace | Build the solution once. Run each suite with `--no-build` using the same configuration. |
| Independent jobs need the exact files from one build | Publish the build outputs as workflow artifacts, including the files the test runner needs. |
| Each job builds its own project graph | Persist the project cache. A job can restore matching projects and compile the others. |
| Disposable VMs with a shared volume | Mount the store at a consistent path. Use a private checkout in each VM at the same absolute path. |
| Jobs with different trust levels | Isolate stores and credentials. A build can execute code restored from a cache. |

A cache lookup can miss, and eviction can remove old entries. Use artifacts for an exact
handoff. The cache serves subsequent builds that can compile on a miss.

## 1. Register the plugin in the repository

The user-level CLI install stays inactive in CI. Check in the plugin reference so each
runner loads the same version. Put this in the root `Directory.Build.props`, merging
the item group into any existing project element.

```xml
<Project>
  <ItemGroup>
    <PackageReference Include="ChilliCream.Build.Cache" Version="0.1.0" PrivateAssets="all" />
  </ItemGroup>
</Project>
```

If you use Central Package Management, move the version into a
`PackageVersion` item in `Directory.Packages.props` and omit `Version` here.

Put the following line in the root `Directory.Build.rsp`. The nearest response file
wins, so check for a closer file if only some projects use graph mode.

```text
-graph
```

## 2. Decide what survives a job

A persistent checkout can keep the default store under the Git common directory.
For a clean checkout, point `ChilliCreamBuildCacheRoot` at a writable directory outside
the workspace. On disposable runners, mount persistent storage there before the job.
The plugin uses ordinary files. It does not provision storage or transport a cache
between hosts.

```text
Job A in VM 1                          Job B in VM 2
/work/repo  (private checkout)         /work/repo  (private checkout)
    |                                      |
    +------- /mnt/cache/my-repo -----------+
             persistent shared store
             v1/entries   project results
             v1/cas       unique file contents
```

The two VMs see the same checkout path but write to independent working directories.
Never run overlapping builds in the same physical checkout. On a single host with
different checkout paths, expect separate entries for each path.

Use a filesystem that supports atomic moves within the store. Concurrent builds can
publish entries while others read them. Two jobs that miss at the same time may both
compile the project. If many jobs start together, a prerequisite build can populate
the store before they fan out.

## 3. Build once and run the tests

Run these commands from the checkout. Substitute your solution and test project names.
Keep the SDK, configuration and package directory consistent between jobs.

```bash
set -euo pipefail
export ChilliCreamBuildCacheRoot=/mnt/cache/my-repo
dotnet restore MyApp.sln
dotnet build MyApp.sln -c Release --no-restore -v:n
dotnet test tests/Unit/Unit.csproj -c Release --no-build
dotnet test tests/Integration/Integration.csproj -c Release --no-build
```

Both test projects must be part of the build. Match any target framework and runtime
options too. A hit supplies build outputs. Tests still execute. Standalone `dotnet test`
also caches compilation for supported single-framework and multi-targeted projects. A separate build
lets multiple test commands reuse the same outputs with `--no-build`.

### GitHub Actions example

Add this step after checkout and SDK setup on a trusted Linux runner with persistent
storage mounted at `/mnt/cache`. Set the environment for the entire build step.

```yaml
- name: Build and test
  shell: bash
  env:
    ChilliCreamBuildCacheRoot: /mnt/cache/my-repo
    ChilliCreamBuildCacheMaxSizeInMegabytes: "20480"
  run: |
    dotnet restore MyApp.sln
    dotnet build MyApp.sln --no-restore -c Release -v:n
    dotnet test MyApp.sln --no-build -c Release
```

## 4. Choose who populates the cache

Set `ChilliCreamBuildCacheMode` for the whole build. Start with the default.

| Mode | On a matching entry | On a missing entry | Typical use |
|---|---|---|---|
| `ReadWrite` | Restore | Build and store | Trusted builds that share a store |
| `WriteOnly` | Build and publish | Build and publish | Populate a store without consuming hits |
| `ReadOnly` | Restore | Build without publishing | Consumers that should leave project entries alone |
| `Verify` | Build and compare | Build and store | Check reproducibility against known entries |

`ReadOnly` controls publication of project entries. The plugin can still update access
times, diagnostic state, file hashes and hard-link sources. Give it a writable store.
For jobs that must have no write access to a trusted cache, use an isolated copy or a
separate store. An MSBuild property cannot enforce permissions.

For a verification job, start from a clean checkout with matching inputs. Run
`dotnet build MyApp.sln -c Release -p:ChilliCreamBuildCacheMode=Verify`. The log reports
the number compared and the number that differ. Inspect the JSON under `v1/verify/`.
If differences should block a release, check the findings in a separate CI step. A
successful build alone doesn't establish that the comparison passed.

## 5. Prove that a fresh runner can reuse a build

Run `bash docs/ci-demo.sh` from this repository with Bash, Git, .NET 11 and NuGet
access. It builds a two-project application in temporary clones with `CI=true` and
the published 0.1.0 plugin. Each job starts with a fresh checkout of the same commit.
The script checks the application output after each build.

| Fresh checkout | Mode | Observed result |
|---|---|---|
| First job at the original path | `WriteOnly` | 2 misses, 2 entries stored |
| Second job at the original path | `ReadOnly` | 2 hits, 0 misses |
| Same commit at a different path | `ReadOnly` | 0 hits, 2 misses |
| Original path again | `Verify` | 2 projects compared, 0 differences |

The demo exercises cache reuse on one machine. Repeat the first two steps on your
own runners to verify mounts and path consistency across hosts.

## 6. Diagnose a slow run

Start with `dotnet build MyApp.sln -c Release -v:n -p:ChilliCreamBuildCacheExplain=true`.
Capture the log on both the producer and consumer. Run with the same settings twice
to get detailed property comparisons. Review diagnostic output before sharing it.

| Observation | What to check |
|---|---|
| No cache summary | Check the package import, graph mode, Git checkout and any project opt-out. |
| Every job starts cold | Confirm the configured store survives cleanup. Compare absolute checkout and NuGet paths, plugin version, MSBuild, runtime identifier and environment. |
| Every commit invalidates projects | CI normally preserves source revision information. Projects that query it include the commit in their keys. Keep provenance for release builds. Test same-commit reuse first. |
| Many hits, large copy counts | Check whether the workspace and link sources share a mount. Compare restore time and bytes with compile time. |
| A project repeatedly misses | Look for a changed input, dependency, missing blob or target absent from the previous result. Inspect `not stored` messages too. |
| Tests still wait a long time | Separate queue, restore, compilation and test times. Look for redundant builds inside test jobs and CPU contention across jobs. |

Use the hit count divided by hits plus misses for the cacheable request hit rate. Track
requests outside the cache separately. Compare CPU seconds, time to test results and
p95 job duration at similar concurrency. Include the first fill and any cost of moving
the cache between machines.

## 7. Limit storage and restore traffic

Set `ChilliCreamBuildCacheMaxSizeInMegabytes` for the shared store. The default is
20,480 MiB. Builds that store entries check the limit at the end of a build. Eviction
aims for 80% of the limit. Allow headroom for concurrent writes and recently created files.

The following setup requires the local link feature added after version 0.1.0. Keep the shared store on its
persistent mount and put writable link sources on the checkout's filesystem. On a
Linux runner where `RUNNER_TEMP` shares that filesystem, set these in the same shell
before building.

```bash
export ChilliCreamBuildCacheRoot=/mnt/cache/my-repo
links=$(mktemp -d "${RUNNER_TEMP:?}/build-links.XXXXXXXX")
export ChilliCreamBuildCacheLinksRoot="$links"
dotnet build MyApp.sln -c Release -v:n
```

For 100 projects needing the same 1 MiB DLL with matching timestamps and permissions,
one local copy can back 100 MiB of logical outputs. The log reports local source bytes
and bytes linked separately. Intermediate files still receive independent copies.
Use a private directory per job and let the runner clean it up. Shared eviction does
not manage that directory.

See the [settings and storage reference](reference.md) for key inputs, file timestamps
and the effect of changing the cache salt.
