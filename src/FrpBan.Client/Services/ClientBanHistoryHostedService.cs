using FrpBan.Client.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FrpBan.Client.Services;

/// <summary>
/// Loads persisted client ban history at startup, coalesces mutations into debounced atomic disk writes,
/// and flushes pending changes on graceful shutdown so restarts preserve ban tracking.
/// </summary>
public sealed class ClientBanHistoryHostedService(
    IOptions<ClientSettings> settings,
    ClientBanTracker banTracker,
    ILogger<ClientBanHistoryHostedService> logger) : IHostedService, IAsyncDisposable
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(500);

    private readonly SemaphoreSlim _signal = new(0, 1);
    private CancellationTokenSource? _cts;
    private Task? _writerTask;
    private string? _historyPath;
    private long _savedVersion;

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _historyPath = settings.Value.ResolveBanHistoryPath();
        if (string.IsNullOrWhiteSpace(_historyPath))
        {
            return Task.CompletedTask;
        }

        banTracker.LoadFromFile(_historyPath, logger);
        _savedVersion = banTracker.Version;
        banTracker.Changed += OnTrackerChanged;

        _cts = new CancellationTokenSource();
        _writerTask = RunWriterLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        banTracker.Changed -= OnTrackerChanged;

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        if (_writerTask is not null)
        {
            try
            {
                await _writerTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        await FlushIfDirtyAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        banTracker.Changed -= OnTrackerChanged;
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            _cts.Dispose();
            _cts = null;
        }

        _signal.Dispose();
    }

    private void OnTrackerChanged()
    {
        if (_signal.CurrentCount == 0)
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task RunWriterLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(SaveDebounce, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await FlushIfDirtyAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task FlushIfDirtyAsync(CancellationToken cancellationToken)
    {
        var path = _historyPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var currentVersion = banTracker.Version;
        if (currentVersion == _savedVersion)
        {
            return;
        }

        try
        {
            await banTracker.SaveToFileAsync(path, cancellationToken).ConfigureAwait(false);
            _savedVersion = currentVersion;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not persist client ban history to {Path}", path);
        }
    }
}
