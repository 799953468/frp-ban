using System.Text.Json;
using System.Text.Json.Serialization;

namespace FrpBan.Protocol;

/// <summary>One active ban entry transmitted during server-to-client synchronization.</summary>
public sealed record SyncedBanItem(
    [property: JsonRequired] string Ip,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] DateTimeOffset BannedAt,
    DateTimeOffset? ExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceNode = null);

/// <summary>
/// Paginated response containing active server bans for reconciliation on the client.
/// </summary>
public sealed record SyncBansResponseMessage(
    [property: JsonRequired] SyncedBanItem[] Items,
    int TotalCount,
    int NextOffset,
    bool HasMore
) : Message(MessageType.SyncBansResponse)
{
    protected override byte[] SerializeBody()
    {
        return JsonSerializer.SerializeToUtf8Bytes(this, ProtocolJsonContext.Default.SyncBansResponseMessage);
    }

    public static Message FromBody(ReadOnlySpan<byte> body)
    {
        return DeserializeJson(body, ProtocolJsonContext.Default.SyncBansResponseMessage);
    }
}
