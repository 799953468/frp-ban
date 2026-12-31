using System.Text.Json;

namespace FrpBan.Protocol;

/// <summary>
/// Paginated request sent by a client to synchronize active bans from the server.
/// </summary>
public sealed record SyncBansRequestMessage(
    int Offset = 0,
    int Limit = ProtocolConstants.MaxSyncPageSize,
    bool IncludeAllNodes = false
) : Message(MessageType.SyncBansRequest)
{
    protected override byte[] SerializeBody()
    {
        return JsonSerializer.SerializeToUtf8Bytes(this, ProtocolJsonContext.Default.SyncBansRequestMessage);
    }

    public static Message FromBody(ReadOnlySpan<byte> body)
    {
        return DeserializeJson(body, ProtocolJsonContext.Default.SyncBansRequestMessage);
    }
}
