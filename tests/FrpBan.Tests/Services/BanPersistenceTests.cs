using FrpBan.Protocol;
using System.Text.Json;
using FrpBan.Configuration;
using FrpBan.Models;
using FrpBan.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FrpBan.Tests.Services;

public class BanPersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "frp-ban-tests-" + Guid.NewGuid());

    private string BanFile
    {
        get
        {
            return Path.Combine(_directory, "bans.json");
        }
    }

    private BanService Create(int capacity = 100000, int walCompactionThreshold = 256)
    {
        return new BanService(Options.Create(new PluginSettings
        {
            BanFilePath = BanFile,
            MaxBanEntries = capacity,
            WalCompactionThreshold = walCompactionThreshold,
        }), NullLogger<BanService>.Instance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3600)]
    public async Task BanAsync_CompletesOnlyAfterBanCanBeReloaded(int durationSeconds)
    {
        await using (var service = Create())
        {
            await service.BanAsync("192.0.2.1", "Persisted before acknowledgment", durationSeconds);
            var expected = Assert.Single(service.GetActiveBans());

            // Do not dispose the original store: shutdown must not be needed to save a successful request.
            await using (var restored = Create())
            {
                restored.Load();
                Assert.True(restored.IsBanned(expected.Ip));
                Assert.Equal(expected, Assert.Single(restored.GetActiveBans()));
            }
        }
    }

    [Fact]
    public async Task DuplicateBan_WaitsForPendingPersistence()
    {
        await using (var service = Create())
        {
            var first = service.BanAsync("192.0.2.1", "Original permanent ban", 0);
            var duplicate = service.BanAsync("192.0.2.1", "Shorter duplicate", 3600);
            await duplicate;

            await using (var restored = Create())
            {
                restored.Load();
                Assert.Equal("Original permanent ban", Assert.Single(restored.GetActiveBans()).Reason);
            }

            await first;
        }
    }

    [Fact]
    public async Task UnbanAsync_CompletesOnlyAfterRemovalCanBeReloaded()
    {
        await using (var service = Create())
        {
            await service.BanAsync("192.0.2.1", "Remove this ban", 0);
            await service.UnbanAsync("192.0.2.1");

            Assert.Empty(JsonSerializer.Deserialize<List<BanEntry>>(await File.ReadAllTextAsync(BanFile))!);
            await using (var restored = Create())
            {
                restored.Load();
                Assert.False(restored.IsBanned("192.0.2.1"));
            }
        }
    }

    [Fact]
    public async Task FailedBanPersistence_IsReportedAndDuplicateRequestRetries()
    {
        Directory.CreateDirectory(BanFile);
        await using (var service = Create())
        {
            await Assert.ThrowsAsync<IOException>(() => service.BanAsync("192.0.2.1", "Keep protection", 0));
            Assert.True(service.IsBanned("192.0.2.1"));
            Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));

            Directory.Delete(BanFile);
            await service.BanAsync("192.0.2.1", "Retry", 3600);
            await using (var restored = Create())
            {
                restored.Load();
                Assert.Equal("Keep protection", Assert.Single(restored.GetActiveBans()).Reason);
            }
        }
    }

    [Fact]
    public async Task FailedUnbanPersistence_IsReportedAndRepeatedRemovalRetries()
    {
        await using (var service = Create())
        {
            await service.BanAsync("192.0.2.1", "Original", 0);
            var original = await File.ReadAllTextAsync(BanFile);
            var backup = Path.Combine(_directory, "previous.json");
            File.Move(BanFile, backup);
            Directory.CreateDirectory(BanFile);

            await Assert.ThrowsAsync<IOException>(() => service.UnbanAsync("192.0.2.1"));
            Assert.False(service.IsBanned("192.0.2.1"));
            Assert.Equal(original, await File.ReadAllTextAsync(backup));

            Directory.Delete(BanFile);
            File.Move(backup, BanFile);
            await service.UnbanAsync("192.0.2.1");
            await using (var restored = Create())
            {
                restored.Load();
                Assert.Empty(restored.GetActiveBans());
            }
        }
    }

    [Fact]
    public async Task ConcurrentChanges_AreFullyFlushedAndReloadable()
    {
        await using (var service = Create())
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, 500), async (i, _) =>
            {
                await service.BanAsync($"198.51.{i / 256}.{i % 256}", $"test-{i}", 0);
            });
            await using (var restored = Create())
            {
                restored.Load();
                Assert.Equal(500, restored.GetActiveBans().Count);
            }

            Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        }

        // After clean disposal, WAL is compacted into bans.json.
        var compacted = JsonSerializer.Deserialize<List<BanEntry>>(await File.ReadAllTextAsync(BanFile))!;
        Assert.Equal(500, compacted.Count);
        Assert.False(File.Exists(BanFile + ".wal"));
    }

    [Fact]
    public async Task WalAppendsWithoutRewritingSnapshot_ReplaysAfterCrashAndCompactsAtThreshold()
    {
        await using (var service = Create(walCompactionThreshold: 4))
        {
            // First ban creates bans.json snapshot.
            await service.BanAsync("198.51.100.1", "initial", 0, "node-a");
            var snapshotBefore = await File.ReadAllTextAsync(BanFile);
            Assert.False(File.Exists(service.WalFilePath));

            // Subsequent bans append to WAL without rewriting bans.json.
            await service.BanAsync("198.51.100.2", "wal-1", 3600, "node-b");
            await service.BanAsync("198.51.100.3", "wal-2", 3600, "node-b");
            Assert.True(File.Exists(service.WalFilePath));
            Assert.Equal(snapshotBefore, await File.ReadAllTextAsync(BanFile));

            // Crash recovery (without disposing original service) replays snapshot + WAL.
            await using (var crashedRecovery = Create(walCompactionThreshold: 4))
            {
                crashedRecovery.Load();
                Assert.Equal(3, crashedRecovery.GetActiveBans().Count);
                Assert.Equal("node-b", crashedRecovery.GetActiveBans().Single(b => b.Ip == "198.51.100.2").SourceNode);
            }

            // Reaching threshold compacts back into bans.json and removes WAL.
            await service.BanAsync("198.51.100.4", "wal-3", 3600, "node-a");
            await service.BanAsync("198.51.100.5", "wal-4", 3600, "node-a");
            Assert.False(File.Exists(service.WalFilePath));
            var compacted = JsonSerializer.Deserialize<List<BanEntry>>(await File.ReadAllTextAsync(BanFile))!;
            Assert.Equal(5, compacted.Count);
        }
    }

    [Fact]
    public async Task WalTornTrailingLine_IsSafelyIgnoredOnRecovery()
    {
        await using (var service = Create(walCompactionThreshold: 100))
        {
            await service.BanAsync("198.51.100.1", "snap", 0);
            await service.BanAsync("198.51.100.2", "complete-wal", 0);
            await File.AppendAllTextAsync(service.WalFilePath, "{\"op\":\"ban\",\"entry\":{\"Ip\":\"198.51.100.3\"");

            await using var restored = Create(walCompactionThreshold: 100);
            restored.Load();
            Assert.True(restored.IsBanned("198.51.100.1"));
            Assert.True(restored.IsBanned("198.51.100.2"));
            Assert.False(restored.IsBanned("198.51.100.3"));
        }
    }

    [Fact]
    public async Task UnbanBatchAsync_RemovesMultipleEntriesInOnePersistedBatch()
    {
        await using var service = Create(walCompactionThreshold: 100);
        await service.BanAsync("198.51.100.1", "r1", 0);
        await service.BanAsync("198.51.100.2", "r2", 0);
        await service.BanAsync("198.51.100.3", "r3", 0);

        var removed = await service.UnbanBatchAsync(["198.51.100.1", "198.51.100.3", "198.51.100.99"]);
        Assert.Equal(2, removed);

        await using var restored = Create();
        restored.Load();
        Assert.Equal("198.51.100.2", Assert.Single(restored.GetActiveBans()).Ip);
    }

    [Fact]
    public async Task Shutdown_DrainsPendingRequestsAndCanBeRepeated()
    {
        var service = Create();
        var pending = new List<Task>();
        for (var index = 0; index < 100; index++)
        {
            pending.Add(service.BanAsync($"192.0.2.{index}", "Pending at shutdown", 0));
        }

        await service.DisposeAsync();
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10));
        await service.DisposeAsync();

        await using (var restored = Create())
        {
            restored.Load();
            Assert.Equal(100, restored.GetActiveBans().Count);
        }
    }

    [Fact]
    public async Task Load_RestoresOriginalExpiryAndSkipsExpiredBans()
    {
        var now = DateTimeOffset.UtcNow;
        var permanent = new BanEntry("192.0.2.1", "Permanent", now.AddDays(-1), null);
        var temporary = new BanEntry("2001:db8::1", "Temporary", now.AddMinutes(-30), now.AddMinutes(30));
        var expired = new BanEntry("192.0.2.2", "Expired while stopped", now.AddHours(-2), now.AddHours(-1));
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(BanFile, JsonSerializer.Serialize(new[] { permanent, temporary, expired }));

        await using (var restored = Create())
        {
            restored.Load();
            Assert.Equal(2, restored.GetActiveBans().Count);
            Assert.Contains(permanent, restored.GetActiveBans());
            Assert.Contains(temporary, restored.GetActiveBans());
            Assert.False(restored.IsBanned(expired.Ip));
        }
    }

    [Theory]
    [InlineData("2001:0db8:0000:0000:0000:0000:0000:0001", "2001:db8::1")]
    [InlineData("::ffff:192.0.2.1", "192.0.2.1")]
    public async Task CanonicalAddresses_CannotBypassBans(string input, string lookup)
    {
        await using var service = Create();
        await service.BanAsync(input, "test", 0);
        Assert.True(service.IsBanned(lookup));
        await service.UnbanAsync(lookup);
        Assert.False(service.IsBanned(input));
    }

    [Fact]
    public async Task InvalidInput_DoesNotCreateBans()
    {
        await using var service = Create();
        Assert.Equal(BanStatus.Invalid, await service.BanAsync("not-an-ip", "test"));
        Assert.Equal(BanStatus.Invalid, await service.BanAsync("192.0.2.1", "test", -1));
        Assert.Empty(service.GetActiveBans());
    }

    [Fact]
    public async Task Capacity_RejectsNewEntriesButAllowsRefreshingExistingBan()
    {
        await using var service = Create(capacity: 1);
        await service.BanAsync("192.0.2.1", "first");
        Assert.Equal(BanStatus.CapacityReached, await service.BanAsync("192.0.2.2", "second"));
        await service.BanAsync("192.0.2.1", "updated");
        Assert.Equal("updated", Assert.Single(service.GetActiveBans()).Reason);
    }

    [Fact]
    public async Task CorruptedStorage_DoesNotSilentlyEraseProtection()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(BanFile, "{broken");
        await using var service = Create();
        Assert.Throws<JsonException>(() => service.Load());
        Assert.Equal("{broken", await File.ReadAllTextAsync(BanFile));
    }

    [Fact]
    public async Task NullDuration_UsesConfiguredDefault()
    {
        await using var service = Create();
        await service.BanAsync("192.0.2.1", "test", null);
        var entry = Assert.Single(service.GetActiveBans());
        Assert.Equal(TimeSpan.FromHours(1), entry.ExpiresAt - entry.BannedAt);
    }

    [Fact]
    public async Task FailedFinalFlush_IsReportedWithoutOverwritingOtherFiles()
    {
        Directory.CreateDirectory(_directory);
        var blocked = Path.Combine(_directory, "blocked");
        await File.WriteAllTextAsync(blocked, "unchanged");
        var service = new BanService(Options.Create(new PluginSettings
        {
            BanFilePath = Path.Combine(blocked, "bans.json"),
        }), NullLogger<BanService>.Instance);
        await Assert.ThrowsAsync<IOException>(() => service.BanAsync("192.0.2.1", "test"));
        await Assert.ThrowsAsync<IOException>(() => service.DisposeAsync().AsTask());
        Assert.Equal("unchanged", await File.ReadAllTextAsync(blocked));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}