using System.Net.Sockets;
using System.Text;
using System.Runtime.InteropServices;

namespace ChilliCream.Build.Cache.Tool;

internal sealed class BuildDaemon
{
    private readonly BuildCoordinator _coordinator = new();
    private const int MaxConnections = 1024;
    internal bool HasWaiters => _coordinator.HasWaiters;

    public static async Task<int> RunCommandAsync(string command, string path)
    {
        if (OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path))
        {
            Console.Error.WriteLine("Use an absolute Unix socket path on Linux or macOS.");
            return 2;
        }

        using var stop = new CancellationTokenSource();
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
        {
            signal.Cancel = true;
            stop.Cancel();
        });
        Console.CancelKeyPress += (_, args) =>
        {
            args.Cancel = true;
            stop.Cancel();
        };

        try
        {
            if (command == "status")
            {
                stop.CancelAfter(TimeSpan.FromSeconds(2));
                using var socket = CreateSocket();
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), stop.Token);
                using var stream = new NetworkStream(socket);
                await stream.WriteAsync("?"u8.ToArray(), stop.Token);
                var buffer = new byte[128];
                var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, stop.Token);
                if (count == 0)
                {
                    return 1;
                }

                Console.WriteLine(Encoding.ASCII.GetString(buffer, 0, count));
            }
            else
            {
                await new BuildDaemon().RunAsync(path, stop.Token);
            }

            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return command == "status" ? 1 : 0;
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"build-cache daemon: {ex.Message}");
            return 1;
        }
    }

    public async Task RunAsync(string path, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(path)!, privateMode);
        if ((File.GetUnixFileMode(directory.FullName) & ~privateMode) != 0)
        {
            throw new IOException("Use a private socket directory with mode 0700.");
        }

        using var listener = CreateSocket();
        listener.Bind(new UnixDomainSocketEndPoint(path));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen(128);
        Console.WriteLine($"Listening on {path}");
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(token);
        var handlers = new HashSet<Task>();
        try
        {
            while (true)
            {
                var client = await listener.AcceptAsync(token);
                handlers.RemoveWhere(task => task.IsCompleted);
                if (handlers.Count >= MaxConnections)
                {
                    client.Dispose();
                    continue;
                }

                handlers.Add(HandleAsync(client, shutdown.Token));
            }
        }
        finally
        {
            await shutdown.CancelAsync();
            await Task.WhenAll(handlers);
        }
    }

    private static Socket CreateSocket() => new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    private async Task HandleAsync(Socket socket, CancellationToken token)
    {
        using var client = socket;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var stream = new NetworkStream(client);
            var request = new byte[49];
            await stream.ReadExactlyAsync(request.AsMemory(0, 1), timeout.Token);
            if (request[0] == '?')
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(_coordinator.Status()), timeout.Token);
                return;
            }

            if (request[0] != 1)
            {
                return;
            }

            await stream.ReadExactlyAsync(request.AsMemory(1), timeout.Token);
            var session = new Guid(request.AsSpan(1, 16));
            var key = Convert.ToHexString(request.AsSpan(17));
            using var claim = _coordinator.Acquire(session, key);
            if (claim.IsOwner)
            {
                await stream.WriteAsync("G"u8.ToArray(), timeout.Token);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                // EOF releases the lease even if the build process crashed.
                await stream.ReadExactlyAsync(request.AsMemory(0, 1), timeout.Token);
            }
            else if (claim.Ready is { } ready)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(35));
                var disconnected = stream.ReadAsync(request, timeout.Token).AsTask();
                if (await Task.WhenAny(ready, disconnected) == ready)
                {
                    await stream.WriteAsync("R"u8.ToArray(), timeout.Token);
                    timeout.Cancel();
                }

                _ = await disconnected;
            }
            else
            {
                await stream.WriteAsync("B"u8.ToArray(), timeout.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // A short request, timeout or disconnect only ends this connection.
        }
    }
}
