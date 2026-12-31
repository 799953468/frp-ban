using System.Text.Json.Serialization;
using FrpBan.Client.Services;

namespace FrpBan.Client.Models;

internal sealed record ClientUiError(string Error);

internal sealed record ClientStatusResponse(
    ClientConnectionSnapshot Connection,
    DateTimeOffset StartedAt,
    int EnabledRules,
    int TotalRules,
    int ActiveBans,
    int PendingBans,
    int RejectedBans,
    int ExpiredBans,
    int TotalTrackedBans,
    long TotalTriggers);

internal sealed record ClientBanListResponse(
    ClientBanRecord[] Items,
    int Total,
    int Page,
    int PageSize,
    int ActiveCount,
    int PendingCount,
    int RejectedCount,
    int ExpiredCount,
    int TotalTracked,
    long TotalTriggers,
    string[] Rules,
    ClientConnectionSnapshot Connection);

internal sealed record ClientRuleExpressionDto(
    string Type,
    string? Pattern,
    string? JsonPath,
    string? JsonValue,
    string? IpJsonPath);

internal sealed record ClientRuleDto(
    string Name,
    bool Enabled,
    string SourceType,
    string SourceTarget,
    string ActionType,
    int WindowSeconds,
    int MaxMatches,
    int BanDurationSeconds,
    string Reason,
    int MaxTrackedIps,
    ClientRuleExpressionDto[] Expressions,
    int ActiveTrackedIps,
    long MatchedLines,
    long TriggeredBans,
    DateTimeOffset? LastMatchAt,
    string Yaml);

internal sealed record ClientRuleListResponse(
    ClientRuleDto[] Items,
    int EnabledCount,
    int TotalCount,
    int ActiveMonitorCount = 0,
    DateTimeOffset? LastReloadAt = null);

internal sealed record ClientRuleReloadResponse(
    bool Success,
    int EnabledCount,
    int TotalCount,
    int MonitorCount,
    string? Error,
    DateTimeOffset ReloadedAt);

internal sealed record ClientBanSyncRequest(bool? IncludeAllNodes = null);

internal sealed record ClientBanSyncResponse(
    bool Success,
    int ImportedCount,
    int UpdatedCount,
    int ReconciledRemovedCount,
    int ServerTotalCount,
    string? Error,
    DateTimeOffset SyncedAt);

internal sealed record ClientLogListResponse(
    ClientLogEntry[] Items,
    long LastId,
    int ClientBufferCount,
    int SourceBufferCount);

internal sealed record ClientLogStreamReady(long LastId);

internal sealed record ClientRuleTestRequest(
    string? Mode,
    string? RuleName,
    bool? IncludeDisabled,
    string? Yaml,
    string[]? Lines);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ClientUiError))]
[JsonSerializable(typeof(ClientStatusResponse))]
[JsonSerializable(typeof(ClientBanListResponse))]
[JsonSerializable(typeof(ClientRuleListResponse))]
[JsonSerializable(typeof(ClientRuleReloadResponse))]
[JsonSerializable(typeof(ClientBanSyncRequest))]
[JsonSerializable(typeof(ClientBanSyncResponse))]
[JsonSerializable(typeof(ClientLogListResponse))]
[JsonSerializable(typeof(ClientLogEntry))]
[JsonSerializable(typeof(ClientLogStreamReady))]
[JsonSerializable(typeof(ClientRuleTestRequest))]
[JsonSerializable(typeof(RuleTestResult))]
internal partial class ClientUiJsonContext : JsonSerializerContext
{
}
