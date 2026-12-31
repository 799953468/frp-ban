using System.Text.Json.Serialization;
using FrpBan.Services;

namespace FrpBan.Models;

internal sealed record CreateBanRequest(string? Ip, string? Reason, int? DurationSeconds);

internal sealed record BatchRemoveBansRequest(string[]? Ips);

internal sealed record BatchRemoveBansResponse(int RemovedCount, int RequestedCount);

internal sealed record ManagementError(string Error);

internal sealed record BanListResponse(
    BanEntry[] Items,
    int Total,
    int Page,
    int PageSize,
    int ActiveCount,
    int PermanentCount,
    int DefaultBanDurationSeconds,
    string[] Nodes);

internal sealed record ConnectedNodesResponse(
    ConnectedNodeSnapshot[] Items,
    int Count);

// Keep the browser API's camelCase contract separate from the persistence format.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CreateBanRequest))]
[JsonSerializable(typeof(BatchRemoveBansRequest))]
[JsonSerializable(typeof(BatchRemoveBansResponse))]
[JsonSerializable(typeof(ManagementError))]
[JsonSerializable(typeof(BanListResponse))]
[JsonSerializable(typeof(ConnectedNodesResponse))]
internal partial class ManagementJsonContext : JsonSerializerContext
{
}
