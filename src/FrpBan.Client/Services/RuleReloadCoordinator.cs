namespace FrpBan.Client.Services;

/// <summary>Outcome of a validated client rule hot-reload attempt.</summary>
public sealed record RuleReloadResult(
    bool Success,
    int EnabledCount,
    int TotalCount,
    int MonitorCount,
    string? Error,
    DateTimeOffset ReloadedAt);

/// <summary>
/// Coordinates serialized, zero-downtime rule hot reloads triggered via Web UI API or POSIX SIGHUP.
/// </summary>
public sealed class RuleReloadCoordinator(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Func<CancellationToken, Task<RuleReloadResult>>? _handler;

    /// <summary>Registers the active worker's reload handler; returns a disposable that unregisters it on shutdown.</summary>
    public IDisposable RegisterHandler(Func<CancellationToken, Task<RuleReloadResult>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Volatile.Write(ref _handler, handler);
        return new UnregisterToken(this, handler);
    }

    /// <summary>Triggers a serialized hot reload; returns a clean error result if no worker handler is active.</summary>
    public async Task<RuleReloadResult> ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var handler = Volatile.Read(ref _handler);
            if (handler is null)
            {
                return new RuleReloadResult(false, 0, 0, 0, "Rule reload is not available yet.", _time.GetUtcNow());
            }

            return await handler(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class UnregisterToken(
        RuleReloadCoordinator owner,
        Func<CancellationToken, Task<RuleReloadResult>> handler) : IDisposable
    {
        public void Dispose()
        {
            Interlocked.CompareExchange(ref owner._handler, null, handler);
        }
    }
}
