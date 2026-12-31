using System.ComponentModel.DataAnnotations;
using FrpBan.Protocol.Security;

namespace FrpBan.Client.Configuration;

/// <summary>Opt-in browser UI settings for the client, independent of the server TLS token.</summary>
public sealed class ClientWebUiSettings
{
    /// <summary>Enables the client dashboard, live log stream, and rule tester HTTP server.</summary>
    public bool Enabled { get; set; }

    /// <summary>HTTP listener origin when WebUi is enabled (loopback by default).</summary>
    public string ListenUrl { get; set; } = "http://127.0.0.1:9001";

    /// <summary>A separate Web UI secret (32–256 printable ASCII characters without spaces), differing from ClientSettings.Token.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>Trusted socket IPs/CIDRs. Empty permits any address with a valid UI token.</summary>
    public List<string> AllowedAddresses { get; set; } = ["127.0.0.1", "::1"];

    /// <summary>Validates enabled client Web UI settings.</summary>
    /// <param name="clientToken">The TLS client token, which must not grant Web UI access.</param>
    /// <returns>Configuration errors that prevent the client from starting.</returns>
    public IEnumerable<ValidationResult> Validate(string clientToken)
    {
        if (!Enabled)
        {
            yield break;
        }

        if (!IsValidListenUrl(ListenUrl))
        {
            yield return new ValidationResult(
                "WebUi.ListenUrl must be an http:// or https:// origin with a host and port (1–65535) and no path or credentials.");
        }

        if (string.IsNullOrWhiteSpace(Token) || Token.Length is < 32 or > 256 ||
            Token.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase) ||
            Token.Any(character => character is < '!' or > '~'))
        {
            yield return new ValidationResult(
                "WebUi.Token must be a non-placeholder secret of 32–256 printable ASCII characters without spaces.");
        }

        if (string.Equals(Token, clientToken, StringComparison.Ordinal))
        {
            yield return new ValidationResult("WebUi.Token must differ from the TLS client Token.");
        }

        foreach (var result in IpNetworkList.Validate(AllowedAddresses, "WebUi.AllowedAddresses"))
        {
            yield return result;
        }
    }

    internal static bool IsValidListenUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return false;
        }

        if (string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.Port is < 1 or > 65535 || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath != "/")
        {
            return false;
        }

        // Reject explicit trailing slashes or path characters after "scheme://".
        var afterScheme = value.AsSpan(uri.Scheme.Length + 3);
        return !afterScheme.Contains('/');
    }
}
