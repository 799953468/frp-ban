using FrpBan.Client.Configuration;
using FrpBan.Client.Endpoints;
using FrpBan.Client.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Serilog;

namespace FrpBan.Client.Services;

/// <summary>
/// Hosts the opt-in client Web UI HTTP listener inside the client generic host.
/// When <see cref="ClientWebUiSettings.Enabled"/> is false, no HTTP server or socket is started.
/// </summary>
public sealed class ClientWebUiHostedService(
    IOptions<ClientSettings> settings,
    ClientConnectionService connection,
    ClientBanTracker banTracker,
    ClientStateRegistry stateRegistry,
    LiveLogBuffer logBuffer,
    RuleTestService ruleTester,
    ILogger<ClientWebUiHostedService> logger,
    RuleReloadCoordinator? reloadCoordinator = null,
    BanSyncCoordinator? banSyncCoordinator = null) : IHostedService, IAsyncDisposable
{
    /// <summary>Maximum HTTP request body size (128 KiB, sized for dry-run rule testing payloads).</summary>
    public const long MaxRequestBodySize = 131_072;

    private WebApplication? _app;

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var webUi = settings.Value.WebUi;
        if (!webUi.Enabled)
        {
            return;
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(Log.Logger, dispose: false);
        builder.WebHost.UseUrls(webUi.ListenUrl);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = MaxRequestBodySize);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ClientUiJsonContext.Default);
        });
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(connection);
        builder.Services.AddSingleton(banTracker);
        builder.Services.AddSingleton(stateRegistry);
        builder.Services.AddSingleton(logBuffer);
        builder.Services.AddSingleton(ruleTester);
        if (reloadCoordinator is not null)
        {
            builder.Services.AddSingleton(reloadCoordinator);
        }
        if (banSyncCoordinator is not null)
        {
            builder.Services.AddSingleton(banSyncCoordinator);
        }

        var app = builder.Build();
        app.MapClientUiEndpoints();
        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            _app = app;
            logger.LogInformation("Client Web UI listening on {ListenUrl}", webUi.ListenUrl);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }
}
