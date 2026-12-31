using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FrpBan.Configuration;
using FrpBan.Protocol;
using FrpBan.Protocol.Security;
using FrpBan.Protocol.Transport;
using Microsoft.Extensions.Options;

namespace FrpBan.Services;

/// <summary>Hosts bounded TLS sessions with mandatory token authentication and per-IP limits.</summary>
public sealed class TcpServerService : IHostedService, IDisposable, IAsyncDisposable
{
    private readonly ILogger<TcpServerService> _logger;
    private static readonly string[] ServerCapabilities = [ProtocolConstants.BanSyncCapability];
    private const int SyncPageByteBudget = 48 * 1024;

    private readonly PluginSettings _settings;
    private readonly IBanService _banService;
    private readonly ConnectedNodeRegistry? _nodeRegistry;
    private readonly SemaphoreSlim _connectionSlots;
    private readonly IpRateLimiter _connectionLimiter;
    private readonly IpRateLimiter _messageLimiter;
    private readonly byte[] _tokenHash;
    // Only the accept loop mutates this set. Stop waits for that loop first.
    private readonly HashSet<Task> _connections = [];
    private readonly CancellationTokenSource _stopping = new();
    private TcpListener? _listener;
    private Task? _listenerTask;
    private X509Certificate2? _serverCertificate;
    private X509Certificate2? _caCertificate;
    private SslStreamCertificateContext? _certificateContext;
    private readonly object _lifecycle = new();
    private Task? _stopTask;
    private Task? _disposeTask;

    internal IPEndPoint? LocalEndpoint => _listener?.LocalEndpoint as IPEndPoint;

    /// <summary>Creates a server using the configured connection and message limits.</summary>
    public TcpServerService(ILogger<TcpServerService> logger, IOptions<PluginSettings> settings,
        IBanService banService, ConnectedNodeRegistry? nodeRegistry = null)
    {
        _logger = logger;
        _settings = settings.Value;
        _banService = banService;
        _nodeRegistry = nodeRegistry;
        var tls = _settings.Tls ?? new TlsSettings();
        _connectionSlots = new SemaphoreSlim(tls.MaxConcurrentConnections);
        _connectionLimiter = new IpRateLimiter(tls.MaxConnectionsPerMinute);
        _messageLimiter = new IpRateLimiter(tls.MaxMessagesPerMinute);
        _tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(_settings.Token));
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var tls = _settings.Tls;
        if (tls?.Enabled != true || !tls.TcpListenerEnabled)
            return Task.CompletedTask;

        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(tls.CertificatePath))
            throw new InvalidOperationException("TLS requires CertificatePath.");

        _serverCertificate = LoadCertificate(tls.CertificatePath, tls.CertificatePassword, tls.KeyPath);
        if (!_serverCertificate.HasPrivateKey)
            throw new InvalidOperationException("The server certificate must include its private key.");
        if (tls.RequireClientCertificate && !string.IsNullOrWhiteSpace(tls.ClientCertificateAuthority))
            _caCertificate = X509CertificateLoader.LoadCertificateFromFile(tls.ClientCertificateAuthority);

        _certificateContext = SslStreamCertificateContext.Create(_serverCertificate, null);
        _listener = CreateListener(tls.ListenAddress, tls.Port);
        _listener.Start();
        _listenerTask = ListenForConnectionsAsync(_stopping.Token);
        _logger.LogInformation("TLS listener started on {Endpoint}, limit {Limit}",
            _listener.LocalEndpoint, tls.MaxConcurrentConnections);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_lifecycle)
            return (_stopTask ??= StopCoreAsync()).WaitAsync(cancellationToken);
    }

    private async Task StopCoreAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        if (_listenerTask is not null)
            await _listenerTask.ConfigureAwait(false);
        await Task.WhenAll(_connections).ConfigureAwait(false);
        _logger.LogInformation("TLS listener stopped");
    }

    private async Task ListenForConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (cancellationToken.IsCancellationRequested &&
                                       ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                _logger.LogWarning(ex, "Transient error accepting a TLS connection");
                try { await Task.Delay(1000, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                continue;
            }

            var address = IpAddressUtilities.Normalize(
                ((IPEndPoint?)client.Client.RemoteEndPoint)?.Address.ToString()) ?? "unknown";
            if (!_connectionLimiter.TryAcquire(address) || !_connectionSlots.Wait(0))
            {
                client.Dispose();
                continue;
            }
            _connections.RemoveWhere(task => task.IsCompleted);
            _connections.Add(HandleClientAsync(client, address, cancellationToken));
        }
    }

    private async Task HandleClientAsync(TcpClient client, string address, CancellationToken cancellationToken)
    {
        string? sessionId = null;
        using (client)
        {
            try
            {
                using var stream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
                var tls = _settings.Tls!;
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                handshake.CancelAfter(TimeSpan.FromSeconds(tls.HandshakeTimeoutSeconds));
                var options = new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = _certificateContext,
                    ClientCertificateRequired = tls.RequireClientCertificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                };
                if (tls.RequireClientCertificate)
                    options.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                        CertificateTrust.Validate(certificate, chain, errors, _caCertificate, serverCertificate: false);
                await stream.AuthenticateAsServerAsync(options, handshake.Token).ConfigureAwait(false);

                var first = await MessageTransport.ReadAsync(stream, handshake.Token).ConfigureAwait(false);
                if (first is not HelloMessage hello || hello.Version != ProtocolConstants.Version ||
                    !ValidateToken(hello.TokenHash))
                {
                    await WriteAsync(stream, new ErrorMessage("Invalid handshake or token"), cancellationToken);
                    return;
                }
                if (!_messageLimiter.TryAcquire(address))
                    return;

                var nodeName = ProtocolConstants.NormalizeNodeName(hello.NodeName) ?? address;
                sessionId = _nodeRegistry?.Register(nodeName, address);
                _logger.LogInformation("Authenticated TLS client node {NodeName} from {Address}", nodeName, address);

                // TLS authenticates the server. Do not echo a reusable credential back to the peer.
                await WriteAsync(
                    stream,
                    new HelloMessage(
                        ProtocolConstants.Version,
                        ProtocolConstants.ServerClientType,
                        "",
                        Capabilities: ServerCapabilities),
                    cancellationToken);

                while (!cancellationToken.IsCancellationRequested)
                {
                    using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    readTimeout.CancelAfter(TimeSpan.FromSeconds(tls.IdleTimeoutSeconds));
                    var message = await MessageTransport.ReadAsync(stream, readTimeout.Token).ConfigureAwait(false);
                    if (message is null)
                        break;
                    if (!_messageLimiter.TryAcquire(address))
                    {
                        await WriteAsync(stream, new ErrorMessage("Message rate limit exceeded"), cancellationToken);
                        break;
                    }
                    Message response;
                    switch (message)
                    {
                        case PingMessage ping:
                            if (sessionId is not null) _nodeRegistry?.RecordActivity(sessionId);
                            response = new PongMessage(ping.SequenceNumber);
                            break;
                        case BanRequestMessage ban:
                            if (sessionId is not null) _nodeRegistry?.RecordBanSubmitted(sessionId);
                            response = await HandleBanRequestAsync(ban, nodeName).ConfigureAwait(false);
                            break;
                        case SyncBansRequestMessage sync:
                            if (sessionId is not null) _nodeRegistry?.RecordActivity(sessionId);
                            response = HandleSyncBansRequest(sync, nodeName);
                            break;
                        default:
                            response = new ErrorMessage("Unexpected message type");
                            break;
                    }
                    await WriteAsync(stream, response, cancellationToken).ConfigureAwait(false);
                    if (response is ErrorMessage)
                        break;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is AuthenticationException or IOException or InvalidDataException or
                                       System.Text.Json.JsonException or InvalidOperationException or
                                       ArgumentException or KeyNotFoundException)
            {
                _logger.LogDebug(ex, "Rejected or disconnected TLS peer {Address}", address);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TLS session failed for {Address}", address);
            }
            finally
            {
                if (sessionId is not null)
                {
                    _nodeRegistry?.Unregister(sessionId);
                }

                _connectionSlots.Release();
            }
        }
    }

    private bool ValidateToken(string? tokenHash)
    {
        if (tokenHash is not { Length: 64 })
            return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(_tokenHash, Convert.FromHexString(tokenHash));
        }
        catch (FormatException) { return false; }
    }

    private async Task<Message> HandleBanRequestAsync(BanRequestMessage request, string sourceNode)
    {
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "client request" : request.Reason;
        BanStatus status;
        try
        {
            status = await _banService.BanAsync(request.Ip, reason, request.DurationSeconds, sourceNode).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Ban for {Ip} is active but could not be persisted", request.Ip);
            status = BanStatus.StorageUnavailable;
        }

        return new BanResponseMessage(status, status switch
        {
            BanStatus.Applied => $"Banned {request.Ip}",
            BanStatus.AlreadyBanned => $"IP {request.Ip} is already banned",
            BanStatus.Exempt => $"IP {request.Ip} is exempt from bans",
            BanStatus.CapacityReached => "Ban capacity reached",
            BanStatus.StorageUnavailable => "Ban is active but not yet persisted; retry later",
            _ => "Invalid IP address, reason, or duration",
        });
    }

    private SyncBansResponseMessage HandleSyncBansRequest(SyncBansRequestMessage request, string nodeName)
    {
        var activeBans = _banService.GetActiveBans();
        var filtered = new List<FrpBan.Models.BanEntry>(activeBans.Count);
        foreach (var entry in activeBans)
        {
            if (request.IncludeAllNodes ||
                string.Equals(entry.SourceNode, nodeName, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(entry);
            }
        }

        filtered.Sort(static (left, right) =>
        {
            var timeCompare = right.BannedAt.CompareTo(left.BannedAt);
            return timeCompare != 0 ? timeCompare : string.CompareOrdinal(left.Ip, right.Ip);
        });

        var totalCount = filtered.Count;
        var offset = Math.Max(0, request.Offset);
        var limit = Math.Clamp(
            request.Limit <= 0 ? ProtocolConstants.MaxSyncPageSize : request.Limit,
            1,
            ProtocolConstants.MaxSyncPageSize);

        if (offset >= totalCount)
        {
            return new SyncBansResponseMessage([], totalCount, totalCount, false);
        }

        var page = new List<SyncedBanItem>(Math.Min(limit, totalCount - offset));
        var estimatedBytes = 96; // envelope overhead
        for (var index = offset; index < totalCount && page.Count < limit; index++)
        {
            var entry = filtered[index];
            // Conservative upper bound accounting for JSON string escaping.
            var itemEstimate = 144 +
                entry.Ip.Length +
                (entry.Reason.Length * 6) +
                ((entry.SourceNode?.Length ?? 0) * 6);
            if (page.Count > 0 && estimatedBytes + itemEstimate > SyncPageByteBudget)
            {
                break;
            }

            page.Add(new SyncedBanItem(
                entry.Ip,
                entry.Reason,
                entry.BannedAt,
                entry.ExpiresAt,
                entry.SourceNode));
            estimatedBytes += itemEstimate;
        }

        var nextOffset = offset + page.Count;
        return new SyncBansResponseMessage(page.ToArray(), totalCount, nextOffset, nextOffset < totalCount);
    }

    private async Task WriteAsync(SslStream stream, Message message, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.Tls!.WriteTimeoutSeconds));
        await stream.WriteAsync(message.Serialize(), timeout.Token).ConfigureAwait(false);
    }

    private static TcpListener CreateListener(string listenAddress, int port)
    {
        var address = IPAddress.Parse(listenAddress);
        if (address.Equals(IPAddress.IPv6Any) && !Socket.OSSupportsIPv6)
        {
            address = IPAddress.Any;
        }
        var listener = new TcpListener(address, port);
        if (address.Equals(IPAddress.IPv6Any))
        {
            listener.Server.DualMode = true;
        }
        return listener;
    }

    private static X509Certificate2 LoadCertificate(string path, string? password, string? keyPath)
    {
        if (path.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".p12", StringComparison.OrdinalIgnoreCase))
            return X509CertificateLoader.LoadPkcs12FromFile(path, password);
        if (string.IsNullOrWhiteSpace(keyPath))
            throw new InvalidOperationException("PEM certificates require KeyPath.");
        return X509Certificate2.CreateFromPemFile(path, keyPath);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Drains every active session before disposing certificates and connection slots.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_lifecycle)
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _serverCertificate?.Dispose();
        _caCertificate?.Dispose();
        _stopping.Dispose();
        _connectionSlots.Dispose();
    }
}