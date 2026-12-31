namespace FrpBan.Protocol;

/// <summary>Values both peers must agree on.</summary>
public static class ProtocolConstants
{
    /// <summary>Protocol version exchanged in HELLO. Peers with a different version are rejected.</summary>
    public const string Version = "2.0";

    /// <summary>The ClientType the server announces in its HELLO reply.</summary>
    public const string ServerClientType = "server";

    /// <summary>The ClientType the log-monitoring client announces in its HELLO.</summary>
    public const string ClientClientType = "frp-ban-client";

    /// <summary>Maximum ban reason length in characters, enforced by the server.</summary>
    public const int MaxReasonLength = 1024;

    /// <summary>Maximum client node name length in characters.</summary>
    public const int MaxNodeNameLength = 128;

    /// <summary>HELLO capability advertised by servers supporting paginated ban synchronization.</summary>
    public const string BanSyncCapability = "ban-sync";

    /// <summary>Maximum items requested per ban-sync frame (kept well under the 64 KiB frame limit).</summary>
    public const int MaxSyncPageSize = 200;

    /// <summary>Sanitizes an optional client node name, returning null when blank or containing control characters.</summary>
    public static string? NormalizeNodeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaxNodeNameLength)
        {
            trimmed = trimmed[..MaxNodeNameLength];
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                return null;
            }
        }

        return trimmed;
    }
}
