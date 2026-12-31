using FrpBan.Client.Configuration;
using FrpBan.Client.Matching;
using FrpBan.Client.Services;
using FrpBan.Protocol;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Xunit;

namespace FrpBan.Tests.Services;

public sealed class ClientWebUiServicesTests
{
    private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    [Fact]
    public void BanTracker_TracksLifecycleExpiryAndPreservesStrongerBan()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero));
        var tracker = new ClientBanTracker(maxEntries: 100, timeProvider: clock);
        var match = new BanMatch("::ffff:192.0.2.10", 300, "SSH brute force", "SSH Brute Force");

        tracker.RecordQueued(match);
        var queued = tracker.GetSnapshot();
        Assert.Equal(1, queued.PendingCount);
        Assert.Equal(0, queued.ActiveCount);
        Assert.Equal("192.0.2.10", Assert.Single(queued.Items).Ip);
        Assert.Equal("Pending", queued.Items[0].DeliveryStatus);

        tracker.RecordRetrying(match, "Waiting for server connection");
        var retrying = Assert.Single(tracker.GetSnapshot().Items);
        Assert.Equal("Retrying", retrying.DeliveryStatus);
        Assert.Equal("pending", retrying.EffectiveState);
        Assert.Equal("Waiting for server connection", retrying.ServerMessage);

        tracker.RecordOutcome(match, BanStatus.Applied, "Banned 192.0.2.10");
        var applied = tracker.GetSnapshot();
        Assert.Equal(1, applied.ActiveCount);
        Assert.Equal(0, applied.PendingCount);
        var record = Assert.Single(applied.Items);
        Assert.Equal("active", record.EffectiveState);
        Assert.Equal("Applied", record.DeliveryStatus);
        Assert.Equal(clock.GetUtcNow().AddSeconds(300), record.ExpiresAt);

        // Permanent upgrade beats temporary ban; subsequent shorter ban does not downgrade it.
        var permanent = new BanMatch("192.0.2.10", 0, "Permanent rule", "Permanent SSH");
        tracker.RecordQueued(permanent);
        tracker.RecordOutcome(permanent, BanStatus.Applied, "Banned 192.0.2.10");
        var weaker = new BanMatch("192.0.2.10", 60, "Shorter rule", "Short Rule");
        tracker.RecordQueued(weaker);
        tracker.RecordOutcome(weaker, BanStatus.AlreadyBanned, "Already banned");

        var afterWeaker = Assert.Single(tracker.GetSnapshot().Items);
        Assert.True(afterWeaker.IsPermanent);
        Assert.Null(afterWeaker.ExpiresAt);
        Assert.Equal("Permanent rule", afterWeaker.Reason);
        Assert.Equal(3, afterWeaker.TriggerCount);

        // Separate temporary ban transitions cleanly to expired once time advances.
        var temp = new BanMatch("198.51.100.5", 60, "Temp ban", "Temp Rule");
        tracker.RecordQueued(temp);
        tracker.RecordOutcome(temp, BanStatus.Applied, "Banned 198.51.100.5");
        clock.Advance(TimeSpan.FromSeconds(61));

        var afterExpiry = tracker.GetSnapshot();
        Assert.Equal(1, afterExpiry.ActiveCount);
        Assert.Equal(1, afterExpiry.ExpiredCount);
        Assert.Equal("expired", afterExpiry.Items.Single(i => i.Ip == "198.51.100.5").EffectiveState);
    }

    [Fact]
    public void BanTracker_TracksRejectionsEvictsExpiredFirstAndSupportsCancelQueued()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero));
        var tracker = new ClientBanTracker(maxEntries: 2, timeProvider: clock);

        var temp = new BanMatch("192.0.2.1", 10, "Temp", "Rule A");
        tracker.RecordQueued(temp);
        tracker.RecordOutcome(temp, BanStatus.Applied, "ok");

        var exempt = new BanMatch("192.0.2.2", 300, "Exempt test", "Rule B");
        tracker.RecordQueued(exempt);
        tracker.RecordOutcome(exempt, BanStatus.Exempt, "IP is exempt");
        Assert.Equal(1, tracker.GetSnapshot().RejectedCount);

        clock.Advance(TimeSpan.FromSeconds(30));

        // Adding a 3rd entry at capacity 2 should evict the expired entry first.
        var pending = new BanMatch("192.0.2.3", 60, "New pending", "Rule C");
        tracker.RecordQueued(pending);
        var snapshot = tracker.GetSnapshot();
        Assert.Equal(2, snapshot.TotalTracked);
        Assert.DoesNotContain(snapshot.Items, i => i.Ip == "192.0.2.1");
        Assert.Contains(snapshot.Items, i => i.Ip == "192.0.2.3" && i.EffectiveState == "pending");

        // Cancelling an unaccepted queue write removes the lone pending entry cleanly.
        tracker.CancelQueued(pending);
        Assert.DoesNotContain(tracker.GetSnapshot().Items, i => i.Ip == "192.0.2.3");
    }

    [Fact]
    public void LiveLogBuffer_IsolatesClientAndSourceBuffersAndStreamsWithoutGaps()
    {
        var buffer = new LiveLogBuffer(clientCapacity: 5, sourceCapacity: 3, maxSubscribers: 2);
        var c1 = buffer.RecordClientLog("Information", "ClientWorker", "Started");
        for (var i = 1; i <= 10; i++)
        {
            buffer.RecordSourceLine("SSH Brute Force", "/var/log/auth.log", $"line {i}",
                matchedIps: i == 10 ? ["192.0.2.10"] : null, banTriggered: i == 10, detail: i == 10 ? "1/1" : null);
        }

        // Noisy source traffic must not evict client operational logs.
        var clientOnly = buffer.Query(stream: "client");
        Assert.Equal(c1.Id, Assert.Single(clientOnly.Items).Id);
        Assert.Equal(1, clientOnly.ClientBufferCount);
        Assert.Equal(3, clientOnly.SourceBufferCount);

        // Matched-only + search filters work over the merged stream.
        var matched = buffer.Query(stream: "all", matchedOnly: true, search: "192.0.2.10");
        var matchedEntry = Assert.Single(matched.Items);
        Assert.Equal("Ban", matchedEntry.Level);
        Assert.True(matchedEntry.BanTriggered);

        // Atomic subscription captures snapshot and delivers subsequent events.
        Assert.True(buffer.TrySubscribe("all", afterId: c1.Id, initialLimit: 50, out var sub1));
        Assert.True(buffer.TrySubscribe("client", afterId: null, initialLimit: 50, out var sub2));
        Assert.False(buffer.TrySubscribe("all", afterId: null, initialLimit: 50, out _));

        using (var firstSub = sub1!)
        using (var secondSub = sub2!)
        {
            Assert.Equal(3, firstSub.InitialEntries.Length);
            var live = buffer.RecordClientLog("Warning", "ClientConnectionService", "Reconnecting");
            Assert.True(firstSub.Reader.TryRead(out var received1));
            Assert.Equal(live.Id, received1!.Id);
            Assert.True(secondSub.Reader.TryRead(out var received2));
            Assert.Equal(live.Id, received2!.Id);
        }

        // Disposing releases subscriber slots.
        Assert.True(buffer.TrySubscribe("all", afterId: null, initialLimit: 10, out var sub3));
        sub3!.Dispose();
    }

    [Fact]
    public void ClientLogSink_CapturesSerilogEventsWithShortSourceContextAndException()
    {
        var buffer = new LiveLogBuffer();
        using var logger = new LoggerConfiguration()
            .WriteTo.Sink(new ClientLogSink(buffer))
            .CreateLogger();

        logger.ForContext("SourceContext", "FrpBan.Client.Services.ClientConnectionService")
            .Error(new InvalidOperationException("handshake failed"), "Failed for {Host}", "frps.example");

        var entry = Assert.Single(buffer.Query(stream: "client").Items);
        Assert.Equal("Error", entry.Level);
        Assert.Equal("ClientConnectionService", entry.Source);
        Assert.Contains("frps.example", entry.Message);
        Assert.Equal("InvalidOperationException: handshake failed", entry.Detail);
    }

    [Fact]
    public void RuleTestService_EvaluatesLoadedRulesWithoutMutatingLiveCounters()
    {
        var rule = CompiledRule.Compile(new BanRule
        {
            Name = "SSH Threshold",
            Enabled = true,
            LogSource = new LogSource { Type = "file", Path = "/var/log/auth.log" },
            Matching = [new MatchExpression { Type = "regex", Pattern = @"Failed password .* from (?<ip>\S+) port \d+" }],
            Action = new BanAction
            {
                Type = "threshold",
                MaxMatches = 3,
                WindowSeconds = 300,
                BanDurationSeconds = 3600,
                Reason = "SSH brute force",
            },
        });
        var registry = new ClientStateRegistry();
        registry.SetRules([rule]);
        var matchEngine = new RuleMatchEngine(NullLogger<RuleMatchEngine>.Instance);
        var tester = new RuleTestService(registry);

        // Seed 1 live match first.
        Assert.Empty(matchEngine.ProcessLogLine("Failed password for root from 192.0.2.50 port 22", rule));
        Assert.Equal(1, rule.GetActiveTrackedCount(DateTimeOffset.UtcNow));

        // Dry-run 3 matching lines + 1 invalid IP capture + 1 non-matching line.
        var result = tester.Execute(new RuleTestInput(
            Mode: "loaded",
            RuleName: "SSH Threshold",
            IncludeDisabled: true,
            Yaml: null,
            Lines:
            [
                "Failed password for root from 192.0.2.50 port 1001",
                "Failed password for root from 192.0.2.50:22 port 1002",
                "Failed password for root from ::ffff:192.0.2.50 port 1003",
                "Accepted password for alice from 192.0.2.50 port 1004",
                "Failed password for root from 192.0.2.50 port 1005",
            ]), out var validationError);

        Assert.Null(validationError);
        Assert.NotNull(result);
        Assert.True(result!.Valid);
        Assert.Equal(5, result.TotalLines);
        Assert.Equal(3, result.MatchedLineCount);
        Assert.Equal(["192.0.2.50"], result.UniqueMatchedIps);

        var ban = Assert.Single(result.TriggeredBans);
        Assert.Equal("192.0.2.50", ban.Ip);
        Assert.Equal(5, ban.TriggerLineNumber);
        Assert.True(ban.WouldTriggerInLive);

        // Line 2 captured "192.0.2.50:22" (with port), surfaced as a rejected non-IP capture.
        var line2 = result.LineResults[1];
        Assert.False(line2.Matched);
        Assert.Contains("192.0.2.50:22", Assert.Single(line2.Matches).RejectedCaptures);

        // Live counter must be completely untouched: 1 more live line should NOT ban yet (needs 2 more).
        Assert.Empty(matchEngine.ProcessLogLine("Failed password for root from 192.0.2.50 port 22", rule));
        Assert.Single(matchEngine.ProcessLogLine("Failed password for root from 192.0.2.50 port 22", rule));
    }

    [Fact]
    public void RuleTestService_ValidatesCustomYamlAndRoundTripsSerializedRules()
    {
        var original = new BanRule
        {
            Name = "JSON Auth",
            Enabled = false,
            LogSource = new LogSource { Type = "file", Path = "/var/log/app.jsonl" },
            Matching =
            [
                new MatchExpression
                {
                    Type = "json",
                    JsonPath = "status",
                    JsonValue = "401",
                    IpJsonPath = "client.ip",
                },
            ],
            Action = new BanAction
            {
                Type = "immediate",
                BanDurationSeconds = 1800,
                Reason = "API unauthorized",
            },
        };
        var yaml = RulesYamlSerializer.Serialize(original);
        var tester = new RuleTestService(new ClientStateRegistry());

        var result = tester.Execute(new RuleTestInput(
            Mode: "yaml",
            RuleName: null,
            IncludeDisabled: true,
            Yaml: yaml,
            Lines: [@"{""status"":401,""client"":{""ip"":""2001:db8::9""}}"]), out var validationError);

        Assert.Null(validationError);
        Assert.True(result!.Valid);
        Assert.Contains(result.Warnings, w => w.Contains("disabled", StringComparison.OrdinalIgnoreCase));
        var ban = Assert.Single(result.TriggeredBans);
        Assert.Equal("2001:db8::9", ban.Ip);
        Assert.False(ban.WouldTriggerInLive);

        // Unknown YAML keys and missing (?<ip>...) produce structured compile errors instead of 500s.
        var badYaml = """
            rules:
              - name: "Broken"
                logSource:
                  type: "file"
                  path: "/var/log/test.log"
                matching:
                  - type: "regex"
                    pattern: "Failed from (\\S+)"
                action:
                  type: "immediate"
                  banDurationSeconds: 60
                  reason: "bad"
            """;
        var invalid = tester.Execute(new RuleTestInput("yaml", null, true, badYaml, ["line"]), out var badErr);
        Assert.Null(badErr);
        Assert.False(invalid!.Valid);
        Assert.Contains(invalid.Errors, e => e.Contains("(?<ip>", StringComparison.Ordinal));
    }

    [Fact]
    public void RuleTestService_RejectsOutOfBoundsRequests()
    {
        var tester = new RuleTestService(new ClientStateRegistry());

        Assert.Null(tester.Execute(new RuleTestInput("unknown", null, false, null, ["a"]), out var err1));
        Assert.NotNull(err1);

        Assert.Null(tester.Execute(new RuleTestInput("loaded", null, false, null, []), out var err2));
        Assert.NotNull(err2);

        var tooManyLines = Enumerable.Repeat("line", RuleTestService.MaxSampleLines + 1).ToArray();
        Assert.Null(tester.Execute(new RuleTestInput("loaded", null, false, null, tooManyLines), out var err3));
        Assert.NotNull(err3);

        Assert.Null(tester.Execute(new RuleTestInput("yaml", null, true, "", ["line"]), out var err4));
        Assert.NotNull(err4);
    }
}
