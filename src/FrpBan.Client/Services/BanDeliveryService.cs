using System.Threading.Channels;
using FrpBan.Client.Configuration;
using FrpBan.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FrpBan.Client.Services;

/// <summary>Buffers pending bans with bounded memory and delivers them in order once connected.</summary>
public sealed class BanDeliveryService
{
    private readonly ClientConnectionService _connection;
    private readonly ILogger<BanDeliveryService> _logger;
    private readonly ClientBanTracker? _tracker;
    private readonly Channel<BanMatch> _pending;
    private readonly TimeSpan _retryDelay;

    /// <summary>Creates a single-consumer delivery queue with backpressure.</summary>
    public BanDeliveryService(ClientConnectionService connection, IOptions<ClientSettings> settings,
        ILogger<BanDeliveryService> logger, ClientBanTracker? tracker = null)
    {
        _connection = connection;
        _logger = logger;
        _tracker = tracker;
        _retryDelay = TimeSpan.FromMilliseconds(settings.Value.Reconnection.InitialDelayMs);
        _pending = Channel.CreateBounded<BanMatch>(new BoundedChannelOptions(settings.Value.MaxPendingBans)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
    }

    /// <summary>Queues a ban, waiting when the configured memory budget is full.</summary>
    public async ValueTask EnqueueAsync(BanMatch match, CancellationToken cancellationToken)
    {
        _tracker?.RecordQueued(match);
        try
        {
            await _pending.Writer.WriteAsync(match, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _tracker?.CancelQueued(match);
            throw;
        }
    }

    /// <summary>
    /// Delivers queued bans until shutdown. A ban stays at the head of the queue across transport
    /// failures and retryable server statuses; terminal statuses (exempt, invalid, capacity) drop it.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await foreach (var match in _pending.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var ban = new BanRequestMessage(match.Ip, match.Reason, match.DurationSeconds);
            while (true)
            {
                if (!_connection.IsConnected)
                {
                    _tracker?.RecordRetrying(match, "Waiting for server connection");
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var response = await _connection.SendBanWithDetailsAsync(ban, cancellationToken).ConfigureAwait(false);
                if (response is null)
                {
                    _tracker?.RecordRetrying(match, "Connection interrupted; retrying");
                    continue;
                }

                if (response.Status.IsRetryable())
                {
                    _tracker?.RecordRetrying(match, response.Message);
                    await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                _tracker?.RecordOutcome(match, response.Status, response.Message);
                if (response.Status.IsSuccess())
                {
                    _logger.LogInformation("Ban {Status} for {Ip} ({Rule}): {Message}",
                        response.Status, match.Ip, match.RuleName ?? "Rule", response.Message);
                }
                else
                {
                    _logger.LogWarning("Dropping queued ban for {Ip}: server returned {Status}", ban.Ip, response.Status);
                }

                break;
            }
        }
    }
}
