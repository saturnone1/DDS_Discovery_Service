namespace DDSDiscoveryService;

public sealed class HealthState
{
    private readonly object _gate = new();
    private readonly Dictionary<int, long> _backpressureByDomain = [];
    private readonly Dictionary<int, long> _loopbackDropsByDomain = [];

    public bool ListenersStarted { get; private set; }

    public DateTimeOffset LastRelayTick { get; private set; } = DateTimeOffset.MinValue;

    public DateTimeOffset LastGossipSuccess { get; private set; } = DateTimeOffset.MinValue;

    public DateTimeOffset LastGossipAttempt { get; private set; } = DateTimeOffset.MinValue;

    public long SendFailureCount { get; private set; }

    public DateTimeOffset LastSendFailure { get; private set; } = DateTimeOffset.MinValue;

    public long BackpressureCount { get; private set; }

    public DateTimeOffset LastBackpressure { get; private set; } = DateTimeOffset.MinValue;

    public long LoopbackDropCount { get; private set; }

    public void MarkListenersStarted()
    {
        lock (_gate)
            ListenersStarted = true;
    }

    public void MarkRelayTick(DateTimeOffset now)
    {
        lock (_gate)
            LastRelayTick = now;
    }

    public void MarkGossipAttempt(DateTimeOffset now)
    {
        lock (_gate)
            LastGossipAttempt = now;
    }

    public void MarkGossipSuccess(DateTimeOffset now)
    {
        lock (_gate)
            LastGossipSuccess = now;
    }

    public void IncrementSendFailure(DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            SendFailureCount++;
            LastSendFailure = now ?? DateTimeOffset.UtcNow;
        }
    }

    public void IncrementBackpressure(int domainId, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            BackpressureCount++;
            LastBackpressure = now ?? DateTimeOffset.UtcNow;
            _backpressureByDomain[domainId] = _backpressureByDomain.GetValueOrDefault(domainId) + 1;
        }
    }

    public void IncrementLoopbackDrop(int domainId)
    {
        lock (_gate)
        {
            LoopbackDropCount++;
            _loopbackDropsByDomain[domainId] = _loopbackDropsByDomain.GetValueOrDefault(domainId) + 1;
        }
    }

    public HealthSnapshot Snapshot()
    {
        lock (_gate)
            return new HealthSnapshot(
                ListenersStarted,
                LastRelayTick,
                LastGossipSuccess,
                LastGossipAttempt,
                SendFailureCount,
                LastSendFailure,
                BackpressureCount,
                LastBackpressure,
                LoopbackDropCount,
                _backpressureByDomain
                    .OrderBy(pair => pair.Key)
                    .ToDictionary(pair => pair.Key, pair => pair.Value),
                _loopbackDropsByDomain
                    .OrderBy(pair => pair.Key)
                    .ToDictionary(pair => pair.Key, pair => pair.Value));
    }
}

public sealed record HealthSnapshot(
    bool ListenersStarted,
    DateTimeOffset LastRelayTick,
    DateTimeOffset LastGossipSuccess,
    DateTimeOffset LastGossipAttempt,
    long SendFailureCount,
    DateTimeOffset LastSendFailure,
    long BackpressureCount,
    DateTimeOffset LastBackpressure,
    long LoopbackDropCount,
    IReadOnlyDictionary<int, long> BackpressureByDomain,
    IReadOnlyDictionary<int, long> LoopbackDropsByDomain);
