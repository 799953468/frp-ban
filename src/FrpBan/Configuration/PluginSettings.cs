using System.ComponentModel.DataAnnotations;
using FrpBan.Protocol.Security;

namespace FrpBan.Configuration;

/// <summary>
/// Configuration settings for the frp-ban plugin server.
/// Bind via appsettings.json section "PluginSettings".
/// </summary>
public sealed class PluginSettings : IValidatableObject
{
    /// <summary>
    /// Bearer token required for TLS client authentication.
    /// </summary>
    [Required]
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Path to the JSON file used to persist the ban list across restarts.
    /// </summary>
    public string BanFilePath { get; set; } = "/var/lib/frp-ban/bans.json";

    /// <summary>
    /// Path to the main application log file (managed by Serilog).
    /// Used for general application logging with automatic rotation.
    /// </summary>
    public string AppLogPath { get; set; } = "/var/log/frp-ban/frp-ban-.log";

    /// <summary>
    /// IP addresses or CIDR prefixes allowed to call the frps plugin endpoint
    /// (POST /handler). Typically only localhost. Empty list = allow all.
    /// </summary>
    public List<string> AllowedPluginAddresses { get; set; } = ["127.0.0.1", "::1"];

    /// <summary>
    /// IP addresses or CIDR networks exempt from all bans. Empty means no exemptions.
    /// Loaded at startup; changes require a server restart.
    /// </summary>
    public List<string> ExemptAddresses { get; set; } = [];

    /// <summary>
    /// Default ban duration in seconds. 0 means permanent.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int DefaultBanDurationSeconds { get; set; } = 3600;

    /// <summary>Maximum distinct stored bans to bound memory and persistence size.</summary>
    [Range(1, 1000000)]
    public int MaxBanEntries { get; set; } = 100000;

    /// <summary>Number of incremental WAL mutations appended before compacting back into bans.json.</summary>
    [Range(1, 100000)]
    public int WalCompactionThreshold { get; set; } = 256;

    /// <summary>Optional browser management UI and its separate authentication settings.</summary>
    public WebUiSettings WebUi { get; set; } = new();

    /// <summary>
    /// TLS/TCP configuration settings for client-server communication.
    /// </summary>
    public TlsSettings? Tls { get; set; }

    /// <inheritdoc/>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        return Validate();
    }

    /// <summary>Returns every configuration error; used by <see cref="PluginSettingsValidator"/> at startup.</summary>
    public IEnumerable<ValidationResult> Validate()
    {
        if (string.IsNullOrWhiteSpace(Token) || Token.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase) || Token.Length < 32)
        {
            yield return new ValidationResult("Token must be a non-placeholder secret of at least 32 characters.", [nameof(Token)]);
        }

        if (string.IsNullOrWhiteSpace(BanFilePath))
        {
            yield return new ValidationResult("BanFilePath is required.", [nameof(BanFilePath)]);
        }

        if (DefaultBanDurationSeconds < 0)
        {
            yield return new ValidationResult("DefaultBanDurationSeconds cannot be negative.");
        }

        if (MaxBanEntries is < 1 or > 1000000)
        {
            yield return new ValidationResult("MaxBanEntries must be between 1 and 1000000.");
        }

        if (WalCompactionThreshold is < 1 or > 100000)
        {
            yield return new ValidationResult("WalCompactionThreshold must be between 1 and 100000.");
        }

        foreach (var result in IpNetworkList.Validate(AllowedPluginAddresses, nameof(AllowedPluginAddresses)))
        {
            yield return result;
        }

        foreach (var result in IpNetworkList.Validate(ExemptAddresses, nameof(ExemptAddresses)))
        {
            yield return result;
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

        if (Tls is not null)
        {
            foreach (var result in Tls.Validate())
            {
                yield return result;
            }
        }
    }
}

/// <summary>
/// TLS/TCP configuration for secure client-server communication.
/// </summary>
public sealed class TlsSettings : IValidatableObject
{
    /// <summary>
    /// Enable TLS for client-server communication.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Enable TCP listener for client connections (binary protocol).
    /// </summary>
    public bool TcpListenerEnabled { get; set; } = true;

    /// <summary>
    /// Port for TCP listener with TLS (e.g., 9443).
    /// </summary>
    public int Port { get; set; } = 9443;

    /// <summary>
    /// IP address for the TLS listener. The default "::" accepts IPv6 and IPv4 (dual-stack),
    /// falling back to 0.0.0.0 when the host has no IPv6 support.
    /// </summary>
    public string ListenAddress { get; set; } = "::";

    /// <summary>
    /// Path to the server TLS certificate file (.pfx or .pem).
    /// </summary>
    public string? CertificatePath { get; set; }

    /// <summary>
    /// Password for the certificate file (if using .pfx).
    /// </summary>
    public string? CertificatePassword { get; set; }

    /// <summary>
    /// Path to the private key file (if using .pem certificate).
    /// </summary>
    public string? KeyPath { get; set; }

    /// <summary>
    /// Require client certificates for mutual TLS (mTLS).
    /// </summary>
    public bool RequireClientCertificate { get; set; }

    /// <summary>
    /// Path to the CA certificate for validating client certificates (mTLS).
    /// </summary>
    public string? ClientCertificateAuthority { get; set; }

    /// <summary>Maximum number of simultaneous TLS sessions.</summary>
    public int MaxConcurrentConnections { get; set; } = 100;

    /// <summary>Maximum new connections per IP in a one-minute window.</summary>
    public int MaxConnectionsPerMinute { get; set; } = 10;

    /// <summary>Maximum protocol messages per IP in a one-minute window.</summary>
    public int MaxMessagesPerMinute { get; set; } = 120;

    /// <summary>Deadline covering both TLS and HELLO authentication.</summary>
    public int HandshakeTimeoutSeconds { get; set; } = 10;

    /// <summary>Deadline to receive each subsequent complete frame.</summary>
    public int IdleTimeoutSeconds { get; set; } = 90;

    /// <summary>Deadline to send a response.</summary>
    public int WriteTimeoutSeconds { get; set; } = 10;

    /// <inheritdoc/>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        return Validate();
    }

    /// <summary>Returns every configuration error; used by <see cref="PluginSettingsValidator"/> at startup.</summary>
    public IEnumerable<ValidationResult> Validate()
    {
        if (Port is < 1 or > 65535 || MaxConcurrentConnections is < 1 or > 10000 ||
            MaxConnectionsPerMinute < 1 || MaxMessagesPerMinute < 1 ||
            HandshakeTimeoutSeconds is < 1 or > 300 || IdleTimeoutSeconds is < 1 or > 86400 ||
            WriteTimeoutSeconds is < 1 or > 300)
        {
            yield return new ValidationResult("Invalid TLS port, limits, or timeouts.");
        }

        if (!System.Net.IPAddress.TryParse(ListenAddress, out _))
        {
            yield return new ValidationResult($"Invalid TLS ListenAddress: '{ListenAddress}'.");
        }

        if (Enabled && TcpListenerEnabled && string.IsNullOrWhiteSpace(CertificatePath))
        {
            yield return new ValidationResult("TLS requires a server CertificatePath.");
        }
    }
}