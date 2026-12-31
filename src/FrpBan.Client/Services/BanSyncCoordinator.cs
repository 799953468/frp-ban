using Microsoft.Extensions.Logging;

namespace FrpBan.Client.Services;

/// <summary>Outcome of a server-to-client ban synchronization attempt.</summary>
public sealed record BanSyncResult(
    bool Success,
    int ImportedCount,
    int UpdatedCount,
    int ReconciledRemovedCount,
    int ServerTotalCount,
    string? Error,
    DateTimeOffset SyncedAt);

/// <summary>
/// Serializes automatic reconnect synchronization and on-demand Web UI synchronization
/// against the server's active ban set.
/// </summary>
public sealed class BanSyncCoordinator(
    ClientConnectionService connection,
    ClientBanTracker banTracker,
    ILogger<BanSyncCoordinator> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Pulls active bans from the server and reconciles local tracking.</summary>
    public async Task<BanSyncResult> SyncAsync(bool includeAllNodes, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (!connection.IsConnected)
            {
                return new BanSyncResult(false, 0, 0, 0, 0, "Client is not connected to the server.", now);
            }

            if (!connection.ServerSupportsBanSync)
            {
                return new BanSyncResult(false, 0, 0, 0, 0, "Connected server does not support ban synchronization.", now);
            }

            var items = await connection.SyncBansAsync(includeAllNodes, cancellationToken).ConfigureAwait(false);
            if (items is null)
            {
                return new BanSyncResult(false, 0, 0, 0, 0, "Ban synchronization exchange failed or timed out.", DateTimeOffset.UtcNow);
            }

            var summary = banTracker.ReconcileFromServer(items, includeAllNodes, connection.NodeName);
            logger.LogInformation(
                "Synchronized active bans from server (scope={Scope}): {ServerTotal} active, +{Imported} imported, {Updated} updated, {Removed} reconciled removed",
                includeAllNodes ? "all-nodes" : "this-node",
                summary.ServerTotalCount,
                summary.ImportedCount,
                summary.UpdatedCount,
                summary.ReconciledRemovedCount);

            return new BanSyncResult(
                true,
                summary.ImportedCount,
                summary.UpdatedCount,
                summary.ReconciledRemovedCount,
                summary.ServerTotalCount,
                null,
                summary.SyncedAt);
        }
        finally
        {
            _gate.Release();
        }
    }
}
