using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FrpBan.Client.Configuration;
using FrpBan.Client.Endpoints;
using FrpBan.Client.Matching;
using FrpBan.Client.Models;
using FrpBan.Client.Services;
using FrpBan.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FrpBan.Tests.Handlers;

public sealed class ClientUiEndpointTests
{
    private const string ClientToken = "test-client-token-with-at-least-32-characters";
    private const string UiToken = "test-client-ui-token-with-at-least-32-characters";

    [Theory]
    [InlineData("/")]
    [InlineData("/app.js")]
    [InlineData("/app.css")]
    [InlineData("/api/status")]
    [InlineData("/api/bans")]
    [InlineData("/api/rules")]
    [InlineData("/api/logs")]
    [InlineData("/api/logs/stream")]
    public async Task DisabledClientWebUi_DoesNotExposeRoutes(string path)
    {
        await using var server = await TestClientUiServer.StartAsync(settings => { settings.WebUi.Enabled = false; });
        using var response = await server.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/status")]
    [InlineData("/api/bans")]
    [InlineData("/api/rules")]
    [InlineData("/api/logs")]
    [InlineData("/api/logs/stream")]
    [InlineData("/API/BANS")]
    public async Task MissingToken_IsRejectedWithBearerChallenge(string path)
    {
        await using var server = await TestClientUiServer.StartAsync(authenticate: false);
        using var response = await server.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
    }

    [Fact]
    public async Task MissingTokenOnPost_IsRejectedBeforeBodyParsing()
    {
        await using var server = await TestClientUiServer.StartAsync(authenticate: false);
        using var response = await server.Client.PostAsync("/api/rules/test",
            new StringContent("{broken", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/status")]
    [InlineData("GET", "/api/bans")]
    [InlineData("GET", "/api/logs")]
    [InlineData("POST", "/api/rules/test")]
    public async Task TlsClientToken_CannotAccessClientWebUiApi(string method, string path)
    {
        await using var server = await TestClientUiServer.StartAsync();
        server.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ClientToken);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await server.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task TokenInQueryString_DoesNotAuthenticate()
    {
        await using var server = await TestClientUiServer.StartAsync(authenticate: false);
        using var response = await server.Client.GetAsync("/api/logs/stream?token=" + UiToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/app.js")]
    [InlineData("/api/bans")]
    public async Task DisallowedSocketAddress_CannotSpoofForwardingHeaders(string path)
    {
        await using var server = await TestClientUiServer.StartAsync(
            settings => { settings.WebUi.AllowedAddresses = ["192.0.2.0/24"]; });
        server.Client.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.1");
        using var response = await server.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("/", "text/html", "Client console")]
    [InlineData("/app.js", "text/javascript", "textContent")]
    [InlineData("/app.css", "text/css", ":focus-visible")]
    public async Task EmbeddedAssets_AreServedWithSecurityHeaders(string path, string mediaType, string expected)
    {
        await using var server = await TestClientUiServer.StartAsync(authenticate: false);
        using var response = await server.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType!.MediaType);
        Assert.Contains(expected, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl!.NoCache);
        Assert.NotNull(response.Headers.ETag);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());

        using var conditional = new HttpRequestMessage(HttpMethod.Get, path);
        conditional.Headers.TryAddWithoutValidation("If-None-Match", response.Headers.ETag.Tag);
        using var notModified = await server.Client.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);

        using var gzReq = new HttpRequestMessage(HttpMethod.Get, path);
        gzReq.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
        using var gzResp = await server.Client.SendAsync(gzReq);
        Assert.Equal(HttpStatusCode.OK, gzResp.StatusCode);
        Assert.Contains("gzip", gzResp.Content.Headers.ContentEncoding);
        await using var gzStream = new System.IO.Compression.GZipStream(
            await gzResp.Content.ReadAsStreamAsync(),
            System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gzStream, Encoding.UTF8);
        Assert.Contains(expected, await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task ReloadRulesEndpoint_InvokesCoordinatorAndReportsSuccessOrFailure()
    {
        await using var server = await TestClientUiServer.StartAsync();

        using var statusResp = await server.Client.GetAsync("/api/status");
        Assert.True(statusResp.Headers.CacheControl!.NoStore);

        using var reg1 = server.ReloadCoordinator.RegisterHandler(_ =>
            Task.FromResult(new RuleReloadResult(true, 4, 5, 2, null, DateTimeOffset.UtcNow)));
        using var okResp = await server.Client.PostAsync("/api/rules/reload", content: null);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var okBody = await okResp.Content.ReadFromJsonAsync<ClientRuleReloadResponse>();
        Assert.True(okBody!.Success);
        Assert.Equal(4, okBody.EnabledCount);
        Assert.Equal(2, okBody.MonitorCount);

        using var reg2 = server.ReloadCoordinator.RegisterHandler(_ =>
            Task.FromResult(new RuleReloadResult(false, 0, 0, 2, "Invalid YAML rule", DateTimeOffset.UtcNow)));
        using var errResp = await server.Client.PostAsync("/api/rules/reload", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, errResp.StatusCode);
        var errBody = await errResp.Content.ReadFromJsonAsync<ClientRuleReloadResponse>();
        Assert.False(errBody!.Success);
        Assert.Contains("Invalid YAML", errBody.Error);
    }

    [Fact]
    public async Task AuthenticationAttempts_AreRateLimited()
    {
        await using var server = await TestClientUiServer.StartAsync(authenticate: false);
        for (var i = 0; i < 120; i++)
        {
            using var attempt = await server.Client.GetAsync("/api/status");
            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }

        using var blocked = await server.Client.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(60), blocked.Headers.RetryAfter!.Delta);
    }

    [Fact]
    public async Task StatusBansAndRulesEndpoints_ReturnFilteredTrackedState()
    {
        await using var server = await TestClientUiServer.StartAsync();

        var appliedMatch = new BanMatch("192.0.2.10", 3600, "SSH brute force detected", "SSH Brute Force");
        server.Tracker.RecordQueued(appliedMatch);
        server.Tracker.RecordOutcome(appliedMatch, BanStatus.Applied, "Banned 192.0.2.10");

        var exemptMatch = new BanMatch("198.51.100.7", 1800, "Invalid user", "Invalid User SSH");
        server.Tracker.RecordQueued(exemptMatch);
        server.Tracker.RecordOutcome(exemptMatch, BanStatus.Exempt, "IP 198.51.100.7 is exempt");

        var pendingMatch = new BanMatch("2001:db8::5", 0, "Queued attack", "SSH Brute Force");
        server.Tracker.RecordQueued(pendingMatch);

        var status = await server.Client.GetFromJsonAsync<ClientStatusResponse>("/api/status");
        Assert.NotNull(status);
        Assert.Equal(1, status!.ActiveBans);
        Assert.Equal(1, status.PendingBans);
        Assert.Equal(1, status.RejectedBans);
        Assert.Equal(3, status.TotalTriggers);
        Assert.Equal(1, status.EnabledRules);
        Assert.Equal(2, status.TotalRules);

        var activeOnly = await server.Client.GetFromJsonAsync<ClientBanListResponse>("/api/bans?status=active");
        Assert.Equal("192.0.2.10", Assert.Single(activeOnly!.Items).Ip);
        Assert.Equal(1, activeOnly.Total);

        var byRule = await server.Client.GetFromJsonAsync<ClientBanListResponse>("/api/bans?rule=Invalid+User+SSH");
        Assert.Equal("198.51.100.7", Assert.Single(byRule!.Items).Ip);

        var search = await server.Client.GetFromJsonAsync<ClientBanListResponse>("/api/bans?search=2001:db8");
        Assert.Equal("2001:db8::5", Assert.Single(search!.Items).Ip);

        var rules = await server.Client.GetFromJsonAsync<ClientRuleListResponse>("/api/rules");
        Assert.Equal(2, rules!.TotalCount);
        Assert.Equal(1, rules.EnabledCount);
        Assert.All(rules.Items, item => Assert.Contains("rules:", item.Yaml));

        using var badQuery = await server.Client.GetAsync("/api/bans?status=bogus");
        Assert.Equal(HttpStatusCode.BadRequest, badQuery.StatusCode);
    }

    [Fact]
    public async Task LiveLogStream_StreamsSnapshotAndRealTimeEntriesOverAuthenticatedSse()
    {
        await using var server = await TestClientUiServer.StartAsync();
        var initial = server.Logs.RecordClientLog("Information", "ClientWorker", "Initial startup log");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/logs/stream?stream=all&initialLimit=50");
        using var response = await server.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var events = new List<(string Event, string Data)>();
        async Task ReadUntilAsync(Func<bool> predicate)
        {
            var currentEvent = "";
            var dataBuilder = new StringBuilder();
            while (!predicate())
            {
                var line = await reader.ReadLineAsync(cts.Token);
                Assert.NotNull(line);
                if (line!.StartsWith("event:", StringComparison.Ordinal))
                {
                    currentEvent = line[6..].Trim();
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (dataBuilder.Length > 0) dataBuilder.Append('\n');
                    dataBuilder.Append(line[5..].TrimStart());
                }
                else if (line.Length == 0 && dataBuilder.Length > 0)
                {
                    events.Add((currentEvent, dataBuilder.ToString()));
                    currentEvent = "";
                    dataBuilder.Clear();
                }
            }
        }

        await ReadUntilAsync(() => events.Any(e => e.Event == "ready"));
        var firstLog = JsonSerializer.Deserialize<ClientLogEntry>(
            events.First(e => e.Event == "log").Data,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal(initial.Id, firstLog!.Id);

        // Publish a live source line while the stream is open and verify immediate delivery.
        var live = server.Logs.RecordSourceLine("SSH Brute Force", "/var/log/auth.log",
            "Failed password for root from 203.0.113.9 port 2222 ssh2",
            matchedIps: ["203.0.113.9"], banTriggered: true, detail: "5/5 -> ban (3600s)");

        await ReadUntilAsync(() => events.Count(e => e.Event == "log") >= 2);
        var streamedLog = JsonSerializer.Deserialize<ClientLogEntry>(
            events.Last(e => e.Event == "log").Data,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal(live.Id, streamedLog!.Id);
        Assert.Equal("Ban", streamedLog.Level);
        Assert.Equal(["203.0.113.9"], streamedLog.MatchedIps ?? []);
    }

    [Fact]
    public async Task RuleTestEndpoint_RunsIsolatedDryRunAndValidatesErrors()
    {
        await using var server = await TestClientUiServer.StartAsync();

        var lines = Enumerable.Repeat(
            "Dec 31 10:00:00 host sshd[1]: Failed password for root from 198.51.100.42 port 50000 ssh2", 5).ToArray();
        using var response = await server.Client.PostAsJsonAsync("/api/rules/test", new
        {
            mode = "loaded",
            ruleName = "SSH Brute Force",
            lines,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<RuleTestResult>();
        Assert.NotNull(result);
        Assert.True(result!.Valid);
        Assert.Equal(5, result.MatchedLineCount);
        var ban = Assert.Single(result.TriggeredBans);
        Assert.Equal("198.51.100.42", ban.Ip);
        Assert.Equal(5, ban.TriggerLineNumber);

        // Dry run must NEVER add bans to the live tracker or mutate rule threshold state.
        Assert.Equal(0, server.Tracker.GetSnapshot().TotalTracked);
        Assert.Equal(0, server.Registry.FindRule("SSH Brute Force")!.GetActiveTrackedCount(DateTimeOffset.UtcNow));

        // Non-JSON and invalid JSON requests are rejected cleanly.
        using var nonJson = await server.Client.PostAsync("/api/rules/test", new StringContent("mode=loaded"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, nonJson.StatusCode);

        using var badJson = await server.Client.PostAsync("/api/rules/test",
            new StringContent("{broken", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);

        using var oversized = await server.Client.PostAsJsonAsync("/api/rules/test", new
        {
            mode = "yaml",
            yaml = new string('a', 140_000),
            lines = new[] { "line" },
        });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
    }

    [Fact]
    public async Task FileLogMonitor_FeedsLiveLogsRuleCountersAndBanTracker()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "frp-ban-client-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var logFile = Path.Combine(tempDir, "auth.log");
        await File.WriteAllTextAsync(logFile, string.Empty);

        try
        {
            var rule = CompiledRule.Compile(new BanRule
            {
                Name = "File SSH Test",
                Enabled = true,
                LogSource = new LogSource { Type = "file", Path = logFile },
                Matching = [new MatchExpression { Type = "regex", Pattern = @"Failed password for [^\r\n]* from (?<ip>\S+) port [0-9]+ ssh2" }],
                Action = new BanAction
                {
                    Type = "threshold",
                    WindowSeconds = 300,
                    MaxMatches = 2,
                    BanDurationSeconds = 1800,
                    Reason = "SSH test ban",
                },
            });

            var registry = new ClientStateRegistry();
            registry.SetRules([rule]);
            var logs = new LiveLogBuffer();
            var tracker = new ClientBanTracker();
            var engine = new RuleMatchEngine(NullLogger<RuleMatchEngine>.Instance);
            var settings = Options.Create(new ClientSettings { Token = ClientToken });
            using var connection = new ClientConnectionService(settings, NullLogger<ClientConnectionService>.Instance);
            var delivery = new BanDeliveryService(connection, settings, NullLogger<BanDeliveryService>.Instance, tracker);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var monitor = LogMonitor.Create(
                rule,
                engine,
                async matches =>
                {
                    foreach (var match in matches)
                    {
                        await delivery.EnqueueAsync(match, cts.Token);
                    }
                },
                NullLogger<LogMonitor>.Instance,
                logs,
                registry);

            var monitorTask = monitor.StartAsync(cts.Token);
            try
            {
                await Task.Delay(150, cts.Token);
                await File.AppendAllTextAsync(logFile,
                    "Accepted publickey for alice from 198.51.100.1 port 1000 ssh2\n" +
                    "Failed password for root from 203.0.113.88 port 50001 ssh2\n" +
                    "Failed password for root from 203.0.113.88 port 50002 ssh2\n",
                    cts.Token);

                while (tracker.GetSnapshot().PendingCount == 0)
                {
                    await Task.Delay(25, cts.Token);
                }

                var ban = Assert.Single(tracker.GetSnapshot().Items);
                Assert.Equal("203.0.113.88", ban.Ip);
                Assert.Equal("File SSH Test", ban.RuleName);
                Assert.Equal("pending", ban.EffectiveState);

                var sourceLogs = logs.Query(stream: "source").Items;
                Assert.Equal(3, sourceLogs.Length);
                Assert.Equal("Line", sourceLogs[0].Level);
                Assert.Equal("Match", sourceLogs[1].Level);
                Assert.Equal("Ban", sourceLogs[2].Level);
                Assert.True(sourceLogs[2].BanTriggered);

                var ruleSnap = Assert.Single(registry.GetRuleSnapshots());
                Assert.Equal(2, ruleSnap.MatchedLines);
                Assert.Equal(1, ruleSnap.TriggeredBans);
            }
            finally
            {
                await cts.CancelAsync();
                await monitorTask;
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class TestClientUiServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ClientConnectionService _connection;
        public HttpClient Client { get; }
        public ClientBanTracker Tracker { get; }
        public ClientStateRegistry Registry { get; }
        public LiveLogBuffer Logs { get; }
        public RuleReloadCoordinator ReloadCoordinator { get; }

        private TestClientUiServer(
            WebApplication app,
            ClientConnectionService connection,
            ClientBanTracker tracker,
            ClientStateRegistry registry,
            LiveLogBuffer logs,
            RuleReloadCoordinator reloadCoordinator)
        {
            _app = app;
            _connection = connection;
            Tracker = tracker;
            Registry = registry;
            Logs = logs;
            ReloadCoordinator = reloadCoordinator;
            var address = app.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses.Single();
            Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(address),
                Timeout = TimeSpan.FromSeconds(10),
            };
        }

        public static async Task<TestClientUiServer> StartAsync(
            Action<ClientSettings>? configure = null,
            bool authenticate = true)
        {
            var settings = new ClientSettings
            {
                ServerAddress = "frps.example.com",
                ServerPort = 9443,
                Token = ClientToken,
                WebUi = new ClientWebUiSettings { Enabled = true, Token = UiToken },
            };
            configure?.Invoke(settings);

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, 0);
                options.Limits.MaxRequestBodySize = ClientWebUiHostedService.MaxRequestBodySize;
            });

            var tracker = new ClientBanTracker();
            var registry = new ClientStateRegistry();
            registry.SetRules([
                CompiledRule.Compile(new BanRule
                {
                    Name = "SSH Brute Force",
                    Enabled = true,
                    LogSource = new LogSource { Type = "file", Path = "/var/log/auth.log" },
                    Matching = [new MatchExpression { Type = "regex", Pattern = @"Failed password for [^\r\n]* from (?<ip>\S+) port [0-9]+ ssh2" }],
                    Action = new BanAction
                    {
                        Type = "threshold",
                        WindowSeconds = 600,
                        MaxMatches = 5,
                        BanDurationSeconds = 3600,
                        Reason = "SSH brute force detected",
                    },
                }),
                CompiledRule.Compile(new BanRule
                {
                    Name = "Invalid User SSH",
                    Enabled = false,
                    LogSource = new LogSource { Type = "file", Path = "/var/log/auth.log" },
                    Matching = [new MatchExpression { Type = "regex", Pattern = @"Invalid user [^\r\n]* from (?<ip>\S+) port [0-9]+" }],
                    Action = new BanAction
                    {
                        Type = "threshold",
                        WindowSeconds = 300,
                        MaxMatches = 3,
                        BanDurationSeconds = 1800,
                        Reason = "Invalid SSH user",
                    },
                }),
            ]);
            var logs = new LiveLogBuffer();
            var reloadCoordinator = new RuleReloadCoordinator();
            var connection = new ClientConnectionService(Options.Create(settings), NullLogger<ClientConnectionService>.Instance);
            var syncCoordinator = new BanSyncCoordinator(connection, tracker, NullLogger<BanSyncCoordinator>.Instance);
            var tester = new RuleTestService(registry);

            builder.Services.AddSingleton(Options.Create(settings));
            builder.Services.AddSingleton(connection);
            builder.Services.AddSingleton(tracker);
            builder.Services.AddSingleton(registry);
            builder.Services.AddSingleton(logs);
            builder.Services.AddSingleton(reloadCoordinator);
            builder.Services.AddSingleton(syncCoordinator);
            builder.Services.AddSingleton(tester);

            var app = builder.Build();
            try
            {
                app.MapClientUiEndpoints();
                await app.StartAsync();
                var server = new TestClientUiServer(app, connection, tracker, registry, logs, reloadCoordinator);
                if (authenticate)
                {
                    server.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", UiToken);
                }

                return server;
            }
            catch
            {
                await app.DisposeAsync();
                connection.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
            _connection.Dispose();
        }
    }

    [Fact]
    public async Task SyncBansEndpoint_RequiresAuthAndReturns503WhenDisconnected()
    {
        await using var unauth = await TestClientUiServer.StartAsync(authenticate: false);
        var unauthResponse = await unauth.Client.PostAsync("/api/bans/sync", content: null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResponse.StatusCode);

        await using var authed = await TestClientUiServer.StartAsync();
        using var invalidBody = new StringContent("{bad", Encoding.UTF8, "application/json");
        var badResponse = await authed.Client.PostAsync("/api/bans/sync", invalidBody);
        Assert.Equal(HttpStatusCode.BadRequest, badResponse.StatusCode);

        var disconnected = await authed.Client.PostAsync("/api/bans/sync", content: null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, disconnected.StatusCode);
        using var json = JsonDocument.Parse(await disconnected.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
    }
}
