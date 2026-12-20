# Coordinate concurrent builds with a host daemon

**Experimental, opt-in, tested on Linux.** Use this when several trusted agents
build the same projects at the same time. They need access to one Unix socket
and the same persistent cache store. They can have separate filesystems for
their checkouts and outputs. The daemon runs outside the agents and survives
when a container exits.

For example, two workers both need a library that is missing from the store.
The first compiles it. The second waits for publication, checks the entry and
restores the outputs into its own checkout. Each worker still runs its own
tests. Projects with different keys can build concurrently.

## Run the daemon

Use the tool and plugin built from this branch. Start one foreground process
per trusted group of builds. Choose a short path under a private directory.

```sh
export ChilliCreamBuildCacheDaemonSocket="$HOME/.cache/build-cache/run/build.sock"
dotnet build-cache daemon run --socket "$ChilliCreamBuildCacheDaemonSocket"
```

In another terminal, set the same environment variable for the builds.

```sh
export ChilliCreamBuildCacheDaemonSocket="$HOME/.cache/build-cache/run/build.sock"
dotnet build-cache daemon status --socket "$ChilliCreamBuildCacheDaemonSocket"
dotnet build -v:n
```

The status command reports the number of active leases and waiting requests.
Stop the foreground process with Ctrl+C. Unset the variable to disable
coordination. Existing cache settings still apply, including graph mode and
the [worktree sharing option](developers.md#sharing-entries-across-linked-worktrees).
Separate checkout paths need matching portable keys to share results.

The server creates its socket directory with mode 0700 and the socket with
mode 0600. It refuses to bind in a directory accessible to other users.
After an unclean shutdown, check that no daemon is listening before removing
a stale socket. A failed connection falls back to ordinary local compilation.

## Run ephemeral Linux containers

Start the daemon on the host as above. Give each worker its own clean checkout
of the same repository, mounted at the same path inside each container. Use the
[package setup](build-machines.md) with the plugin from this branch and a
`Directory.Build.rsp` containing `-graph`. The example assumes a Linux Docker
host and a container user mapped to the same UID as the daemon.

```sh
socket_dir=$(dirname "$ChilliCreamBuildCacheDaemonSocket")
store="$HOME/.cache/build-cache/example-repo"
mkdir -p -m 700 "$store"

build_agent() {
  docker run --rm --user "$(id -u):$(id -g)" \
    -e HOME=/tmp \
    -v "$socket_dir:/run/build-cache:ro" \
    -v "$store:/cache" \
    -v "$1:/src" -w /src \
    -e ChilliCreamBuildCacheDaemonSocket=/run/build-cache/build.sock \
    -e ChilliCreamBuildCacheRoot=/cache \
    mcr.microsoft.com/dotnet/sdk:11.0 dotnet build -v:n
}

build_agent "$PWD/checkout-a" &
first=$!
build_agent "$PWD/checkout-b" &
second=$!
wait "$first"
wait "$second"
```

The two checkouts must each contain usable Git metadata. A linked worktree's
`.git` file can point outside the mounted directory. Use independent clones
or make those Git paths available inside the container. Keep SDK versions,
package paths, configuration and inputs consistent.

Look for `reused concurrent build` on the waiting worker. A very short build
may finish before the second lookup and produce an ordinary hit. A socket
alone cannot deliver outputs. Both workers must see the same published files.

**Trust boundary.** A writer to the store can supply executable code to other
workers. Give untrusted pull requests separate stores and sockets from trusted
builds. Mount only the dedicated socket directory. The daemon accepts no paths,
commands or artifact content from clients.

## Failure behavior

| Event | Behavior |
|---|---|
| Existing hit | The plugin serves it without contacting the daemon. |
| Cacheable miss in ReadWrite mode | The plugin requests a lease for the entry key and checks the store again on grant. |
| Someone else owns the key | Wait asynchronously, then recheck target coverage and blobs. If nothing usable appeared, compete for a new lease. |
| Owner fails, exits or cannot publish | Closing the connection wakes waiters. A successful owner holds the connection through the atomic entry write. |
| A wait would create a cycle between sessions | The daemon declines that wait. The caller can build independently. |
| Unavailable daemon, lost connection or 30-second wait budget exhausted | The caller can build independently. Duplicate compilation is possible. |
| Build cancellation | The waiting lookup propagates cancellation. |
| Other cache modes or no socket configured | Existing behavior applies. |

The daemon keeps only in-memory state. Each request uses one connection.
A five-minute lease limit bounds abandoned ownership. There is no guarantee
of exactly one compilation. The daemon neither schedules MSBuild workers nor
protects two processes writing to the same checkout.

## Design for agents without shared storage

This section describes future work. The current client only supports a Unix
socket with shared storage. A remote adapter would need to do the following.

1. Authenticate each agent over TLS and authorize reads and writes separately
   within a repository and trust boundary.
2. Look up a manifest by cache key. Fetch only missing content-addressed blobs,
   verify their hashes, and validate destinations before local materialization.
3. On a miss, obtain a time-limited lease or wait for a publication event.
   Use an owner token so an expired owner cannot overwrite a newer result.
4. Upload missing blobs before committing the manifest. Wake waiters only after
   the manifest is readable. Recover from expired leases and interrupted uploads.

The same coordinator can track owners and waits independently of transport.
Remote artifact transfer, TCP listeners and Windows named pipes are outside
this prototype.
