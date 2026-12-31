using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FrpBan.Protocol.Web;

/// <summary>
/// Immutable, startup-precompressed static Web UI asset with strong SHA-256 ETag and
/// Accept-Encoding negotiation (Brotli, Gzip, or uncompressed identity).
/// </summary>
public sealed class PrecompressedAsset
{
    private const int MinCompressBytes = 256;

    /// <summary>HTTP Content-Type header value (including charset).</summary>
    public string ContentType { get; }

    /// <summary>Quoted strong ETag derived from the uncompressed UTF-8 asset bytes.</summary>
    public string ETag { get; }

    /// <summary>Uncompressed UTF-8 asset bytes.</summary>
    public byte[] Raw { get; }

    /// <summary>Gzip-compressed bytes when smaller than <see cref="Raw"/>; otherwise null.</summary>
    public byte[]? Gzip { get; }

    /// <summary>Brotli-compressed bytes when smaller than <see cref="Raw"/>; otherwise null.</summary>
    public byte[]? Brotli { get; }

    private PrecompressedAsset(string contentType, byte[] raw, byte[]? gzip, byte[]? brotli, string eTag)
    {
        ContentType = contentType;
        Raw = raw;
        Gzip = gzip;
        Brotli = brotli;
        ETag = eTag;
    }

    /// <summary>Encodes UTF-8 text and precompresses Brotli and Gzip variants once at startup.</summary>
    public static PrecompressedAsset FromText(string content, string contentType)
    {
        var raw = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexStringLower(SHA256.HashData(raw).AsSpan(0, 16));
        var eTag = $"\"{hash}\"";

        byte[]? gzip = null;
        byte[]? brotli = null;
        if (raw.Length >= MinCompressBytes)
        {
            var gz = CompressGzip(raw);
            if (gz.Length < raw.Length)
            {
                gzip = gz;
            }

            var br = CompressBrotli(raw);
            if (br.Length < raw.Length)
            {
                brotli = br;
            }
        }

        return new PrecompressedAsset(contentType, raw, gzip, brotli, eTag);
    }

    /// <summary>Returns true when an HTTP <c>If-None-Match</c> header matches <see cref="ETag"/>.</summary>
    public bool MatchesIfNoneMatch(string? ifNoneMatch)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatch))
        {
            return false;
        }

        foreach (var segment in ifNoneMatch.Split(','))
        {
            var candidate = segment.Trim();
            if (candidate == "*")
            {
                return true;
            }

            if (candidate.StartsWith("W/", StringComparison.Ordinal))
            {
                candidate = candidate[2..].Trim();
            }

            if (string.Equals(candidate, ETag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Selects the best precompressed representation allowed by <c>Accept-Encoding</c>.</summary>
    public (byte[] Payload, string? EncodingName) SelectRepresentation(string? acceptEncoding)
    {
        if (string.IsNullOrWhiteSpace(acceptEncoding))
        {
            return (Raw, null);
        }

        var allowsBr = Brotli is not null && AcceptsEncoding(acceptEncoding, "br");
        if (allowsBr)
        {
            return (Brotli!, "br");
        }

        var allowsGzip = Gzip is not null && AcceptsEncoding(acceptEncoding, "gzip");
        if (allowsGzip)
        {
            return (Gzip!, "gzip");
        }

        return (Raw, null);
    }

    private static bool AcceptsEncoding(string header, string token)
    {
        foreach (var part in header.Split(','))
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var semi = trimmed.IndexOf(';');
            var name = (semi >= 0 ? trimmed[..semi] : trimmed).Trim();
            if (!name.Equals(token, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (semi < 0)
            {
                return true;
            }

            // Respect q=0 rejection (e.g. "br;q=0").
            var parameters = trimmed[(semi + 1)..];
            foreach (var param in parameters.Split(';'))
            {
                var p = param.Trim();
                if (p.StartsWith("q=", StringComparison.OrdinalIgnoreCase))
                {
                    return !double.TryParse(p.AsSpan(2), System.Globalization.CultureInfo.InvariantCulture, out var q) || q > 0;
                }
            }

            return true;
        }

        return false;
    }

    private static byte[] CompressGzip(byte[] raw)
    {
        using var output = new MemoryStream(raw.Length / 3);
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(raw, 0, raw.Length);
        }

        return output.ToArray();
    }

    private static byte[] CompressBrotli(byte[] raw)
    {
        using var output = new MemoryStream(raw.Length / 4);
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(raw, 0, raw.Length);
        }

        return output.ToArray();
    }
}
