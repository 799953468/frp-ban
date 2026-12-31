using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using FrpBan.Configuration;
using FrpBan.Models;
using FrpBan.Protocol;
using FrpBan.Protocol.Security;
using Microsoft.Extensions.Options;

namespace FrpBan.Services;

/// <summary>
/// Canonical IP bans with a bounded, coalescing, single-writer persistence queue backed by an
/// append-only NDJSON write-ahead log (WAL) and periodic atomic snapshot compaction.
/// As a hosted service it loads persisted bans before the TLS listener and HTTP server start.
/// </summary>
public sealed class BanService : IBanService, IHostedService, IDisposable, IAsyncDisposable
{
    private readonly PluginSettings _settings;
    private readonly ILogger<BanService> _logger;
    private readonly IpNetworkList _exemptions;
    private readonly ConcurrentDictionary<string, BanEntry> _bans = new(StringComparer.Ordinal);
    private readonly List<BanWalRecord> _pendingWalOps = [];
    private readonly string _banFilePath;
    private readonly string _walFilePath;

    private readonly Channel<byte> _changes = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite,
    });

    private readonly Timer _cleanupTimer;
    private readonly Timer _retryTimer;
    private readonly Task _persistenceTask;
    private readonly object _lifecycle = new();
    private TaskCompletionSource<Exception?>? _pendingPersistence;
    private TaskCompletionSource<Exception?>? _activePersistence;
    private Task? _disposeTask;
    private int _isDirty;
    private bool _needFullSnapshot;
    private int _walOpCount;

    internal string WalFilePath => _walFilePath;
    internal int WalOperationCount => Volatile.Read(ref _walOpCount);

    /// <summary>Creates the ban store and starts its single persistence worker.</summary>
    public BanService(IOptions<PluginSettings> settings, ILogger<BanService> logger)
    {
        _settings = settings.Value;
        _logger = logger;
        _exemptions = new IpNetworkList(_settings.ExemptAddresses, nameof(PluginSettings.ExemptAddresses));
        _banFilePath = Path.GetFullPath(_settings.BanFilePath);
        _walFilePath = _banFilePath + ".wal";
        _persistenceTask = PersistLoopAsync();
        _cleanupTimer = new Timer(CleanupExpiredBans, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
        _retryTimer = new Timer(_ =>
        {
            if (Volatile.Read(ref _isDirty) != 0)
            {
                _changes.Writer.TryWrite(0);
            }
        }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Load();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>Pending writes are flushed and compacted on disposal, after every hosted service has stopped.</remarks>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Loads active, non-exempt bans from snapshot and WAL before traffic is accepted; corrupted storage fails startup.</summary>
    public void Load()
    {
        var exemptCount = 0;

        if (File.Exists(_banFilePath))
        {
            List<BanEntry> entries;
            using (var stream = File.OpenRead(_banFilePath))
            {
                entries = JsonSerializer.Deserialize(stream, BanStoreJsonContext.Default.ListBanEntry)
                          ?? throw new InvalidDataException("Ban file must contain a JSON array.");
            }

            foreach (var entry in entries)
            {
                ApplyLoadedEntry(entry, ref exemptCount);
            }
        }

        var replayedWalOps = ReplayWal(ref exemptCount);
        Volatile.Write(ref _walOpCount, replayedWalOps);

        // Rewrite compacted snapshot after full validation when exemptions were stripped or WAL reached threshold.
        if (exemptCount > 0 || replayedWalOps >= _settings.WalCompactionThreshold)
        {
            lock (_lifecycle)
            {
                _needFullSnapshot = true;
                MarkDirty();
            }

            if (exemptCount > 0)
            {
                _logger.LogInformation("Removed {Count} persisted bans for exempt addresses", exemptCount);
            }
        }

        if (replayedWalOps > 0)
        {
            _logger.LogInformation("Loaded {Count} active bans (replayed {WalOps} WAL operations)", _bans.Count, replayedWalOps);
        }
        else
        {
            _logger.LogInformation("Loaded {Count} active bans", _bans.Count);
        }
    }

    private void ApplyLoadedEntry(BanEntry? entry, ref int exemptCount)
    {
        if (entry is null || !entry.IsActive)
        {
            return;
        }

        var ip = IpAddressUtilities.Normalize(entry.Ip);
        if (ip is null)
        {
            throw new InvalidDataException("Ban file contains an invalid IP address.");
        }

        if (IsExempt(ip))
        {
            exemptCount++;
            return;
        }

        if (!_bans.ContainsKey(ip) && _bans.Count >= _settings.MaxBanEntries)
        {
            throw new InvalidDataException("Ban file exceeds MaxBanEntries.");
        }

        var normalized = entry with { Ip = ip, SourceNode = ProtocolConstants.NormalizeNodeName(entry.SourceNode) };
        _bans.AddOrUpdate(ip, normalized, (_, previous) =>
            previous.BannedAt > normalized.BannedAt ? previous : normalized);
    }

    private int ReplayWal(ref int exemptCount)
    {
        if (!File.Exists(_walFilePath))
        {
            return 0;
        }

        var rawLines = File.ReadAllLines(_walFilePath, Encoding.UTF8);
        var lastNonEmptyIndex = -1;
        for (var i = rawLines.Length - 1; i >= 0; i--)
        {
            if (!string.IsNullOrWhiteSpace(rawLines[i]))
            {
                lastNonEmptyIndex = i;
                break;
            }
        }

        var count = 0;
        for (var i = 0; i <= lastNonEmptyIndex; i++)
        {
            var line = rawLines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            BanWalRecord? record;
            try
            {
                record = JsonSerializer.Deserialize(line, BanWalJsonContext.Default.BanWalRecord);
            }
            catch (JsonException) when (i == lastNonEmptyIndex)
            {
                // Power loss mid-append can leave a truncated trailing line; discard only that incomplete tail.
                _logger.LogWarning("Ignoring truncated trailing WAL record at line {Line} in {Path}", i + 1, _walFilePath);
                lock (_lifecycle)
                {
                    _needFullSnapshot = true;
                    MarkDirty();
                }

                break;
            }

            if (record is null)
            {
                throw new InvalidDataException($"WAL file contains a null record at line {i + 1}.");
            }

            if (string.Equals(record.Op, "ban", StringComparison.Ordinal))
            {
                if (record.Entry is null)
                {
                    throw new InvalidDataException($"WAL ban record is missing Entry at line {i + 1}.");
                }

                ApplyLoadedEntry(record.Entry, ref exemptCount);
                count++;
            }
            else if (string.Equals(record.Op, "unban", StringComparison.Ordinal))
            {
                var ip = IpAddressUtilities.Normalize(record.Ip);
                if (ip is null)
                {
                    throw new InvalidDataException($"WAL unban record contains an invalid IP at line {i + 1}.");
                }

                _bans.TryRemove(ip, out _);
                count++;
            }
            else
            {
                throw new InvalidDataException($"Unknown WAL operation '{record.Op}' at line {i + 1}.");
            }
        }

        return count;
    }

    /// <inheritdoc/>
    public bool IsExempt(string ip)
    {
        return _exemptions.Contains(ip);
    }

    /// <inheritdoc/>
    public bool IsBanned(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
        {
            return false;
        }

        if (_bans.TryGetValue(ip, out var entry))
        {
            return entry.IsActive;
        }

        var key = IpAddressUtilities.Normalize(ip);
        return key is not null && key != ip && _bans.TryGetValue(key, out entry) && entry.IsActive;
    }

    /// <inheritdoc/>
    public Task<BanStatus> BanAsync(string ip, string reason, int? durationSeconds = null, string? sourceNode = null)
    {
        var key = IpAddressUtilities.Normalize(ip);
        var duration = durationSeconds ?? _settings.DefaultBanDurationSeconds;
        if (key is null || string.IsNullOrWhiteSpace(reason) || reason.Length > ProtocolConstants.MaxReasonLength || duration < 0)
        {
            return Task.FromResult(BanStatus.Invalid);
        }

        var normalizedNode = ProtocolConstants.NormalizeNodeName(sourceNode);
        var now = DateTimeOffset.UtcNow;
        var entry = new BanEntry(key, reason.Trim(), now, duration == 0 ? null : now.AddSeconds(duration), normalizedNode);
        Task persistence;
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
            if (IsExempt(key))
            {
                _logger.LogDebug("Ignored ban request for exempt address {Ip}", key);
                return Task.FromResult(BanStatus.Exempt);
            }

            if (_bans.TryGetValue(key, out var previous))
            {
                // A ban request may extend protection, but must never shorten or undo it.
                // Retain the original reason and timestamp when its ban is stronger.
                // Still wait for persistence, so success always means the ban is durable.
                if (previous.ExpiresAt is null || entry.ExpiresAt is { } requestedExpiry && previous.ExpiresAt >= requestedExpiry)
                {
                    return CompleteAsync(WaitForPersistence(), BanStatus.AlreadyBanned);
                }
            }
            else if (_bans.Count >= _settings.MaxBanEntries)
            {
                return Task.FromResult(BanStatus.CapacityReached);
            }

            _bans[key] = entry;
            _pendingWalOps.Add(new BanWalRecord("ban", Entry: entry));
            MarkDirty();
            persistence = WaitForPersistence();
        }

        _logger.LogWarning("Banned {Ip}: {Reason}, expires {Expires}, source {SourceNode}",
            key, entry.Reason, entry.ExpiresAt, entry.SourceNode ?? "manual");
        return CompleteAsync(persistence, BanStatus.Applied);
    }

    private static async Task<BanStatus> CompleteAsync(Task persistence, BanStatus status)
    {
        await persistence.ConfigureAwait(false);
        return status;
    }

    /// <inheritdoc/>
    public Task UnbanAsync(string ip)
    {
        var key = IpAddressUtilities.Normalize(ip) ?? throw new ArgumentException("Invalid IP address.", nameof(ip));
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
            if (_bans.TryRemove(key, out _))
            {
                _pendingWalOps.Add(new BanWalRecord("unban", Ip: key));
                if (_bans.IsEmpty)
                {
                    _needFullSnapshot = true;
                }

                MarkDirty();
            }

            return WaitForPersistence();
        }
    }

    /// <inheritdoc/>
    public Task<int> UnbanBatchAsync(IEnumerable<string> ips)
    {
        ArgumentNullException.ThrowIfNull(ips);
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in ips)
        {
            var key = IpAddressUtilities.Normalize(raw) ?? throw new ArgumentException($"Invalid IP address: '{raw}'.", nameof(ips));
            normalized.Add(key);
        }

        if (normalized.Count == 0)
        {
            return Task.FromResult(0);
        }

        var removed = 0;
        Task persistence;
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
            foreach (var key in normalized)
            {
                if (_bans.TryRemove(key, out _))
                {
                    removed++;
                    _pendingWalOps.Add(new BanWalRecord("unban", Ip: key));
                }
            }

            if (removed > 0)
            {
                if (_bans.IsEmpty)
                {
                    _needFullSnapshot = true;
                }

                MarkDirty();
            }

            persistence = WaitForPersistence();
        }

        return CompleteCountAsync(persistence, removed);
    }

    private static async Task<int> CompleteCountAsync(Task persistence, int count)
    {
        await persistence.ConfigureAwait(false);
        return count;
    }

    /// <inheritdoc/>
    public IReadOnlyList<BanEntry> GetActiveBans()
    {
        return _bans.Values.Where(entry => entry.IsActive).ToArray();
    }

    // Called under _lifecycle so a request joins the batch containing its mutation.
    // Duplicate requests must also wait for an unfinished write, or retry a failed one.
    private Task WaitForPersistence()
    {
        if (Volatile.Read(ref _isDirty) == 0)
        {
            return _activePersistence is null ? Task.CompletedTask : EnsurePersistedAsync(_activePersistence.Task);
        }

        _pendingPersistence ??= new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _changes.Writer.TryWrite(0);
        return EnsurePersistedAsync(_pendingPersistence.Task);
    }

    private static async Task EnsurePersistedAsync(Task<Exception?> persistence)
    {
        var failure = await persistence.ConfigureAwait(false);
        if (failure is not null)
        {
            throw new IOException("Unable to persist ban changes; changes remain pending for retry.", failure);
        }
    }

    private void MarkDirty()
    {
        Interlocked.Exchange(ref _isDirty, 1);
        _changes.Writer.TryWrite(0);
    }

    private void CleanupExpiredBans(object? state)
    {
        lock (_lifecycle)
        {
            foreach (var pair in _bans)
            {
                // Compare both key and value so an expiry sweep cannot delete a refreshed ban.
                if (!pair.Value.IsActive && ((ICollection<KeyValuePair<string, BanEntry>>)_bans).Remove(pair))
                {
                    _needFullSnapshot = true;
                    MarkDirty();
                }
            }
        }
    }

    private async Task PersistLoopAsync()
    {
        while (await _changes.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            // Merge bursts of changes instead of scheduling a disk writer per ban.
            await Task.Delay(100).ConfigureAwait(false);
            while (_changes.Reader.TryRead(out _))
            {
            }

            await PersistAsync().ConfigureAwait(false);
        }
    }

    private async Task PersistAsync(bool forceCompact = false)
    {
        TaskCompletionSource<Exception?> completion;
        IReadOnlyList<BanEntry>? snapshot = null;
        BanWalRecord[] walBatch;
        bool compact;
        lock (_lifecycle)
        {
            // Capture the delta/snapshot and its waiters together. Later changes belong to the next batch.
            var dirty = Interlocked.Exchange(ref _isDirty, 0) != 0;
            if (!dirty && (!forceCompact || Volatile.Read(ref _walOpCount) == 0))
            {
                return;
            }

            walBatch = _pendingWalOps.Count > 0 ? _pendingWalOps.ToArray() : [];
            _pendingWalOps.Clear();

            var snapshotMissing = !File.Exists(_banFilePath);
            compact = forceCompact
                      || _needFullSnapshot
                      || _bans.IsEmpty
                      || snapshotMissing
                      || walBatch.Length == 0
                      || Volatile.Read(ref _walOpCount) + walBatch.Length >= _settings.WalCompactionThreshold;

            if (compact)
            {
                snapshot = GetActiveBans();
                _needFullSnapshot = false;
            }

            completion = _pendingPersistence ?? new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingPersistence = null;
            _activePersistence = completion;
        }

        string? temporaryPath = null;
        Exception? failure = null;
        try
        {
            if (Directory.Exists(_banFilePath))
            {
                throw new IOException($"Ban file path '{_banFilePath}' is a directory.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_banFilePath)!);

            if (compact)
            {
                temporaryPath = _banFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                                 FileShare.None, 16384, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, snapshot!, BanStoreJsonContext.Default.BanEntryArray).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }

                File.Move(temporaryPath, _banFilePath, overwrite: true);
                DeleteFileIfExists(_walFilePath);
                Volatile.Write(ref _walOpCount, 0);
            }
            else
            {
                await using (var stream = new FileStream(_walFilePath, FileMode.Append, FileAccess.Write,
                                 FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    foreach (var op in walBatch)
                    {
                        var bytes = JsonSerializer.SerializeToUtf8Bytes(op, BanWalJsonContext.Default.BanWalRecord);
                        await stream.WriteAsync(bytes).ConfigureAwait(false);
                        stream.WriteByte((byte)'\n');
                    }

                    await stream.FlushAsync().ConfigureAwait(false);
                }

                Interlocked.Add(ref _walOpCount, walBatch.Length);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            _logger.LogError(ex, "Failed to persist bans to {Path}; changes remain pending", _banFilePath);
        }
        finally
        {
            if (temporaryPath is not null)
            {
                DeleteFileIfExists(temporaryPath);
            }

            lock (_lifecycle)
            {
                if (failure is not null)
                {
                    _needFullSnapshot = true;
                    Interlocked.Exchange(ref _isDirty, 1);
                }

                _activePersistence = null;
                // Background cleanup/retry batches may have no callers to observe a faulted task.
                completion.SetResult(failure);
            }
        }
    }

    private static void DeleteFileIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Drains pending writes and compacts WAL into bans.json; repeated disposal is safe.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_lifecycle)
        {
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _cleanupTimer.DisposeAsync().ConfigureAwait(false);
        await _retryTimer.DisposeAsync().ConfigureAwait(false);
        _changes.Writer.TryComplete();
        await _persistenceTask.ConfigureAwait(false);
        await PersistAsync(forceCompact: true).ConfigureAwait(false);
        if (Volatile.Read(ref _isDirty) != 0)
        {
            throw new IOException("Unable to flush pending bans during shutdown.");
        }
    }

    /// <summary>Synchronous disposal adapter for callers without an asynchronous lifetime.</summary>
    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
