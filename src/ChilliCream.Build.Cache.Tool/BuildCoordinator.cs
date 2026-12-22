namespace ChilliCream.Build.Cache.Tool;

/// <summary>
/// One owner per cache key. A build session may own several keys and have several
/// concurrent waits. Decline the last edge of a cycle instead of blocking both builds.
/// </summary>
internal sealed class BuildCoordinator
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Owner> _owners = [];
    private readonly HashSet<Wait> _waits = [];

    public bool HasWaiters
    {
        get
        {
            lock (_gate)
            {
                return _waits.Count > 0;
            }
        }
    }

    public string Status()
    {
        lock (_gate)
        {
            return $"Active leases: {_owners.Count}, waiting requests: {_waits.Count}";
        }
    }

    public Claim Acquire(Guid session, string key)
    {
        lock (_gate)
        {
            if (!_owners.TryGetValue(key, out var owner))
            {
                var acquired = new Owner(session);
                _owners.Add(key, acquired);
                return new Claim(() => Release(key, acquired), null);
            }

            if (WouldCycle(session, owner.Session))
            {
                return new Claim(null, null);
            }

            var wait = new Wait(session, owner);
            _waits.Add(wait);
            return new Claim(() => Cancel(wait), owner.Released.Task);
        }
    }

    private bool WouldCycle(Guid source, Guid destination)
    {
        var visited = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(destination);
        while (stack.TryPop(out var current))
        {
            if (current == source)
            {
                return true;
            }

            if (visited.Add(current))
            {
                foreach (var wait in _waits)
                {
                    if (wait.Session == current)
                    {
                        stack.Push(wait.Owner.Session);
                    }
                }
            }
        }

        return false;
    }

    private void Release(string key, Owner owner)
    {
        lock (_gate)
        {
            _owners.Remove(key);
            _waits.RemoveWhere(wait => wait.Owner == owner);
            owner.Released.TrySetResult();
        }
    }

    private void Cancel(Wait wait)
    {
        lock (_gate)
        {
            _waits.Remove(wait);
        }
    }

    private sealed class Owner(Guid session)
    {
        public Guid Session { get; } = session;
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Wait(Guid session, Owner owner)
    {
        public Guid Session { get; } = session;
        public Owner Owner { get; } = owner;
    }

    internal sealed class Claim(Action? release, Task? ready) : IDisposable
    {
        private Action? _release = release;
        public bool IsOwner => Ready is null && _release is not null;
        public Task? Ready { get; } = ready;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
