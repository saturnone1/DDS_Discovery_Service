namespace DDSDiscoveryService;

public sealed class HealthState
{
    private readonly object _gate = new();
    private readonly Dictionary<int, long> _backpressureByDomain = [];

    public bool ListenersStarted { get; private set; }

    public DateTimeOffset LastRelayTick { get; private set; } = DateTimeOffset.MinValue;

    public DateTimeOffset LastGossipSuccess { get; private set; } = DateTimeOffset.MinValue;

    public DateTimeOffset LastGossipAttempt { get; private set; } = DateTimeOffset.MinValue;

    public long SendFailureCount { get; private set; }

    public long BackpressureCount { get; private set; }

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

    public void IncrementSendFailure()
    {
        lock (_gate)
            SendFailureCount++;
    }

    public void IncrementBackpressure(int domainId)
    {
        lock (_gate)
        {
            BackpressureCount++;
            _backpressureByDomain[domainId] = _backpressureByDomain.GetValueOrDefault(domainId) + 1;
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
                BackpressureCount,
                _backpressureByDomain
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
    long BackpressureCount,
    IReadOnlyDictionary<int, long> BackpressureByDomain);
