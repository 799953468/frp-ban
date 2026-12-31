using System.Runtime.InteropServices;
using FrpBan.Client.Configuration;
using FrpBan.Client.Matching;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FrpBan.Client.Services;

/// <summary>
/// Runs the client: shared log-source monitors, the ban delivery queue, the connection supervisor,
/// and zero-downtime rule hot-reloading via SIGHUP or the Web UI API.
/// Monitors start immediately so attacks during a server outage are queued rather than missed.
/// If any core component or active monitor fails, or reconnection attempts run out, the process
/// exits with code 1 so the service manager can restart it.
/// </summary>
public sealed class ClientWorker(
    IOptions<ClientSettings> settings,
    RulesLoader rulesLoader,
    RuleMatchEngine matchEngine,
    ClientConnectionService connection,
    BanDeliveryService delivery,
    ILoggerFactory loggerFactory,
    IHostApplicationLifetime lifetime,
    ILogger<ClientWorker> logger,
    ClientStateRegistry? stateRegistry = null,
    LiveLogBuffer? logBuffer = null,
    RuleReloadCoordinator? reloadCoordinator = null,
    BanSyncCoordinator? banSyncCoordinator = null) : BackgroundService
{
    private readonly ClientSettings _settings = settings.Value;
    private readonly object _monitorLock = new();
    private CancellationTokenSource? _monitorsCts;
    private Task[] _monitorTasks = [];
    private TaskCompletionSource<Exception>? _monitorFailure;

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "FrpBan client failed and will stop");
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var allRules = rulesLoader.LoadRules(_settings.RulesPath);
        var enabledRules = allRules.Where(rule => rule.Enabled).ToList();
        if (enabledRules.Count == 0)
            throw new InvalidOperationException("No valid enabled rules were loaded.");

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var monitorLogger = loggerFactory.CreateLogger<LogMonitor>();
        var activeLogBuffer = _settings.WebUi.Enabled ? logBuffer : null;
        var monitorFailure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        _monitorFailure = monitorFailure;

        async Task EnqueueAsync(IReadOnlyList<BanMatch> matches)
        {
            foreach (var match in matches)
                await delivery.EnqueueAsync(match, stopping.Token).ConfigureAwait(false);
        }

        Task[] StartMonitorGroup(IReadOnlyList<CompiledRule> rules, CancellationTokenSource groupCts, out int monitorCount)
        {
            var monitors = LogMonitor.CreateGrouped(
                rules, matchEngine, EnqueueAsync, monitorLogger, activeLogBuffer, stateRegistry);
            monitorCount = monitors.Count;
            var tasks = new Task[monitors.Count];
            for (var i = 0; i < monitors.Count; i++)
            {
                var monitor = monitors[i];
                tasks[i] = RunSupervisedMonitorAsync(monitor, groupCts.Token, stopping.Token, monitorFailure);
            }

            return tasks;
        }

        var initialGroupCts = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        var initialTasks = StartMonitorGroup(enabledRules, initialGroupCts, out var initialMonitorCount);
        lock (_monitorLock)
        {
            _monitorsCts = initialGroupCts;
            _monitorTasks = initialTasks;
        }

        stateRegistry?.SetRules(allRules, initialMonitorCount);
        logger.LogInformation("Started {MonitorCount} shared log monitor(s) covering {RuleCount} enabled rule(s)",
            initialMonitorCount, enabledRules.Count);

        async Task<RuleReloadResult> HandleReloadAsync(CancellationToken requestCancellation)
        {
            requestCancellation.ThrowIfCancellationRequested();
            List<CompiledRule> reloadedAll;
            try
            {
                reloadedAll = rulesLoader.LoadRules(_settings.RulesPath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Rule hot reload failed while reading rules; keeping existing rules active");
                return new RuleReloadResult(false, 0, 0, stateRegistry?.ActiveMonitorCount ?? 0, ex.Message, DateTimeOffset.UtcNow);
            }

            var reloadedEnabled = reloadedAll.Where(rule => rule.Enabled).ToList();
            if (reloadedEnabled.Count == 0)
            {
                const string message = "Hot reload aborted: no valid enabled rules were found; keeping existing rules active.";
                logger.LogWarning(message);
                return new RuleReloadResult(false, 0, reloadedAll.Count, stateRegistry?.ActiveMonitorCount ?? 0, message, DateTimeOffset.UtcNow);
            }

            CancellationTokenSource? oldCts;
            Task[] oldTasks;
            lock (_monitorLock)
            {
                oldCts = _monitorsCts;
                oldTasks = _monitorTasks;
            }

            if (oldCts is not null)
            {
                await oldCts.CancelAsync().ConfigureAwait(false);
                await DrainAsync(oldTasks).ConfigureAwait(false);
                oldCts.Dispose();
            }

            var nextCts = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            var nextTasks = StartMonitorGroup(reloadedEnabled, nextCts, out var nextMonitorCount);
            lock (_monitorLock)
            {
                _monitorsCts = nextCts;
                _monitorTasks = nextTasks;
            }

            stateRegistry?.SetRules(reloadedAll, nextMonitorCount, isReload: true);
            logger.LogInformation(
                "Hot-reloaded {EnabledCount}/{TotalCount} rules across {MonitorCount} shared monitor(s)",
                reloadedEnabled.Count, reloadedAll.Count, nextMonitorCount);

            return new RuleReloadResult(
                true,
                reloadedEnabled.Count,
                reloadedAll.Count,
                nextMonitorCount,
                null,
                DateTimeOffset.UtcNow);
        }

        using var reloadRegistration = reloadCoordinator?.RegisterHandler(HandleReloadAsync);
        using var sighupRegistration = RegisterSighup(reloadCoordinator, stopping.Token);

        var coreComponents = new List<Task>
        {
            delivery.RunAsync(stopping.Token),
            SuperviseConnectionAsync(stopping.Token),
            monitorFailure.Task,
        };

        var first = await Task.WhenAny(coreComponents).ConfigureAwait(false);
        try
        {
            if (first == monitorFailure.Task)
            {
                var failure = await monitorFailure.Task.ConfigureAwait(false);
                throw failure;
            }

            await first.ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("A client component stopped unexpectedly.");
        }
        finally
        {
            await stopping.CancelAsync().ConfigureAwait(false);
            CancellationTokenSource? activeMonitorsCts;
            Task[] activeMonitors;
            lock (_monitorLock)
            {
                activeMonitorsCts = _monitorsCts;
                activeMonitors = _monitorTasks;
                _monitorsCts = null;
                _monitorTasks = [];
            }

            if (activeMonitorsCts is not null)
            {
                await activeMonitorsCts.CancelAsync().ConfigureAwait(false);
                await DrainAsync(activeMonitors).ConfigureAwait(false);
                activeMonitorsCts.Dispose();
            }

            await DrainAsync(coreComponents.Where(component => component != first && component != monitorFailure.Task))
                .ConfigureAwait(false);
        }
    }

    private static async Task RunSupervisedMonitorAsync(
        LogMonitor monitor,
        CancellationToken groupToken,
        CancellationToken appToken,
        TaskCompletionSource<Exception> monitorFailure)
    {
        try
        {
            await monitor.StartAsync(groupToken).ConfigureAwait(false);
            if (!groupToken.IsCancellationRequested && !appToken.IsCancellationRequested)
            {
                monitorFailure.TrySetResult(new InvalidOperationException("A log monitor stopped unexpectedly."));
            }
        }
        catch (OperationCanceledException) when (groupToken.IsCancellationRequested || appToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            monitorFailure.TrySetResult(ex);
        }
    }

    private IDisposable? RegisterSighup(RuleReloadCoordinator? coordinator, CancellationToken stoppingToken)
    {
        if (coordinator is null || OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
            {
                context.Cancel = true;
                logger.LogInformation("Received SIGHUP; triggering rule hot reload");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await coordinator.ReloadAsync(stoppingToken).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "SIGHUP rule reload failed");
                    }
                }, stoppingToken);
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Connects, health-checks with PING, and reconnects with backoff until retries run out.</summary>
    private async Task SuperviseConnectionAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wasConnected = connection.IsConnected;
            if (!wasConnected)
            {
                if (!await connection.ConnectAsync(cancellationToken).ConfigureAwait(false))
                {
                    await WaitBeforeRetryAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (banSyncCoordinator is not null && connection.ServerSupportsBanSync)
                {
                    try
                    {
                        await banSyncCoordinator.SyncAsync(includeAllNodes: false, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Automatic ban sync after connect failed");
                    }
                }
            }

            await Task.Delay(_settings.Reconnection.HealthCheckIntervalMs, cancellationToken).ConfigureAwait(false);
            if (!await connection.SendPingAsync(cancellationToken).ConfigureAwait(false))
            {
                connection.Disconnect();
                await WaitBeforeRetryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task WaitBeforeRetryAsync(CancellationToken cancellationToken)
    {
        if (!await connection.WaitBeforeRetryAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Maximum reconnection attempts reached.");
    }

    private async Task DrainAsync(IEnumerable<Task> components)
    {
        foreach (var component in components)
        {
            try
            {
                await component.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Component stopped with an error during shutdown");
            }
        }
    }
}
