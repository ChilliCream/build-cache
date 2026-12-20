using System.Net.Sockets;

namespace ChilliCream.Build.Cache;

/// <summary>
/// Advisory coordination only. The daemon never supplies a cache result. After
/// either a grant or a wakeup the caller must check the store again.
/// </summary>
internal sealed class BuildLease(Socket socket) : IDisposable
{
    public void Dispose() => socket.Dispose();

    public static async Task<(BuildLease? Lease, bool Retry)> AcquireAsync(
        string path, Guid session, string key, CancellationToken token)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        var granted = false;
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), token).ConfigureAwait(false);
            using var stream = new NetworkStream(socket, ownsSocket: false);
            var request = new byte[49];
            request[0] = 1;
            session.TryWriteBytes(request.AsSpan(1, 16));
            Convert.FromHexString(key).CopyTo(request, 17);
            await stream.WriteAsync(request, token).ConfigureAwait(false);
            await stream.ReadExactlyAsync(request.AsMemory(0, 1), token).ConfigureAwait(false);
            granted = request[0] == 'G';
            return (granted ? new BuildLease(socket) : null, request[0] == 'R');
        }
        finally
        {
            if (!granted)
            {
                socket.Dispose();
            }
        }
    }
}
