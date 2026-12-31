using System.ComponentModel.DataAnnotations;

namespace FrpBan.Client.Configuration;

/// <summary>
/// Configuration settings for the frp-ban client.
/// Bind via appsettings.json section "ClientSettings".
/// </summary>
public sealed class ClientSettings : IValidatableObject
{
    /// <summary>
    /// Server address (hostname or IP) for client connection.
    /// </summary>
    public string ServerAddress { get; set; } = "localhost";

    /// <summary>
    /// Server port for TCP listener.
    /// </summary>
    public int ServerPort { get; set; } = 9443;

    /// <summary>
    /// Bearer token for API authentication (same as server token).
    /// </summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Optional human-readable identifier for this client node sent in HELLO for server-side attribution.
    /// Defaults to the host's machine name when omitted.
    /// </summary>
    public string? NodeName { get; set; }

    /// <summary>
    /// TLS/HTTPS configuration for client-side certificate validation and authentication.
    /// </summary>
    public ClientTlsSettings Tls { get; set; } = new();

    /// <summary>
    /// Reconnection policy settings.
    /// </summary>
    public ReconnectionSettings Reconnection { get; set; } = new();

    /// <summary>
    /// Path to rules configuration file (YAML).
    /// </summary>
    public string? RulesPath { get; set; }

    /// <summary>
    /// Application log path (for file logging).
    /// </summary>
    public string? AppLogPath { get; set; }

    /// <summary>
    /// Optional path for persisting tracked client bans across restarts.
    /// Null defaults to a sibling <c>ban-history.json</c> next to <see cref="AppLogPath"/> when set;
    /// an empty string disables disk persistence.
    /// </summary>
    public string? BanHistoryPath { get; set; }

    /// <summary>Deadline for TCP, TLS and HELLO together.</summary>
    public int ConnectionTimeoutSeconds { get; set; } = 15;

    /// <summary>Deadline for a queued protocol request and its response.</summary>
    public int RequestTimeoutSeconds { get; set; } = 10;

    /// <summary>Maximum queued bans retained in memory during a connection outage.</summary>
    public int MaxPendingBans { get; set; } = 1024;

    /// <summary>Optional embedded Web UI for viewing bans, streaming live logs, and testing rules.</summary>
    public ClientWebUiSettings WebUi { get; set; } = new();

    /// <summary>Resolves the effective local ban-history JSON path, or null when persistence is disabled.</summary>
    public string? ResolveBanHistoryPath()
    {
        if (BanHistoryPath is not null)
        {
            return string.IsNullOrWhiteSpace(BanHistoryPath) ? null : BanHistoryPath.Trim();
        }

        if (string.IsNullOrWhiteSpace(AppLogPath))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(AppLogPath));
        return string.IsNullOrWhiteSpace(directory)
            ? "ban-history.json"
            : Path.Combine(directory, "ban-history.json");
    }

    /// <inheritdoc/>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        return Validate();
    }

    /// <summary>Returns every configuration error; used by <see cref="ClientSettingsValidator"/> at startup.</summary>
    public IEnumerable<ValidationResult> Validate()
    {
        if (string.IsNullOrWhiteSpace(ServerAddress) || ServerPort is < 1 or > 65535)
        {
            yield return new ValidationResult("A valid server address and port are required.");
        }

        if (string.IsNullOrWhiteSpace(Token) || Token.Length < 32 || Token.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
        {
            yield return new ValidationResult("Token must be a non-placeholder secret of at least 32 characters.");
        }

        if (!string.IsNullOrWhiteSpace(NodeName) &&
            (NodeName.Trim().Length > FrpBan.Protocol.ProtocolConstants.MaxNodeNameLength ||
             NodeName.Trim().Any(char.IsControl)))
        {
            yield return new ValidationResult(
                $"NodeName must be at most {FrpBan.Protocol.ProtocolConstants.MaxNodeNameLength} characters and contain no control characters.",
                [nameof(NodeName)]);
        }

        if (Tls is null)
        {
            yield return new ValidationResult("Tls must be a configuration object.");
        }

        if (ConnectionTimeoutSeconds is < 1 or > 300 || RequestTimeoutSeconds is < 1 or > 300)
        {
            yield return new ValidationResult("Connection and request timeouts must be between 1 and 300 seconds.");
        }

        if (MaxPendingBans is < 1 or > 100000)
        {
            yield return new ValidationResult("MaxPendingBans must be between 1 and 100000.");
        }

        if (Reconnection is null || Reconnection.InitialDelayMs < 1 ||
            Reconnection.MaxDelayMs < Reconnection.InitialDelayMs || Reconnection.MaxRetries < -1 ||
            !double.IsFinite(Reconnection.BackoffMultiplier) || Reconnection.BackoffMultiplier is < 1 or > 100 ||
            Reconnection.HealthCheckIntervalMs < 1)
        {
            yield return new ValidationResult("Invalid reconnection policy.");
        }

        if (WebUi is null)
        {
            yield return new ValidationResult("WebUi must be a configuration object.");
        }
        else
        {
            foreach (var result in WebUi.Validate(Token))
            {
                yield return result;
            }
        }
    }
}

/// <summary>
/// TLS configuration for the client. TLS is always on; these settings control trust and client certificates.
/// </summary>
public sealed class ClientTlsSettings
{
    /// <summary>
    /// Path to the client certificate file (.pfx).
    /// </summary>
    public string? ClientCertificatePath { get; set; }

    /// <summary>
    /// Password for the client certificate file (.pfx).
    /// </summary>
    public string? ClientCertificatePassword { get; set; }

    /// <summary>
    /// Path to CA certificate for server validation.
    /// </summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>
    /// Allow self-signed certificates (development only).
    /// </summary>
    public bool AllowSelfSignedCertificates { get; set; }

    /// <summary>
    /// Validate server certificate (should be true for production).
    /// </summary>
    public bool ValidateServerCertificate { get; set; } = true;
}

/// <summary>
/// Reconnection policy configuration.
/// </summary>
public sealed class ReconnectionSettings
{
    /// <summary>
    /// Maximum number of retries (-1 = infinite).
    /// </summary>
    public int MaxRetries { get; set; } = -1;

    /// <summary>
    /// Initial delay in milliseconds before first retry.
    /// </summary>
    public int InitialDelayMs { get; set; } = 1000;

    /// <summary>
    /// Maximum delay in milliseconds between retries.
    /// </summary>
    public int MaxDelayMs { get; set; } = 30000;

    /// <summary>
    /// Backoff multiplier (e.g., 2.0 = exponential backoff).
    /// </summary>
    public double BackoffMultiplier { get; set; } = 2.0;

    /// <summary>
    /// Health check interval in milliseconds (PING).
    /// </summary>
    public int HealthCheckIntervalMs { get; set; } = 30000;
}