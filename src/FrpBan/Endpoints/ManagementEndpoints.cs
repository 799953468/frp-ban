using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FrpBan.Configuration;
using FrpBan.Models;
using FrpBan.Protocol;
using FrpBan.Protocol.Security;
using FrpBan.Protocol.Web;
using FrpBan.Services;
using Microsoft.Extensions.Options;

namespace FrpBan.Endpoints;

/// <summary>Hosts the embedded management page and authenticated ban-management API.</summary>
public static class ManagementEndpoints
{
    private const int MaxBatchRemoveCount = 500;

    /// <summary>Registers opt-in management routes and authorizes requests before reading their bodies.</summary>
    /// <param name="app">The server application.</param>
    public static void MapManagementEndpoints(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<IOptions<PluginSettings>>().Value;
        if (!settings.WebUi.Enabled)
        {
            return;
        }

        var errors = settings.WebUi.Validate(settings.Token).Select(result => result.ErrorMessage!).ToArray();
        if (errors.Length != 0)
        {
            throw new OptionsValidationException(nameof(PluginSettings), typeof(PluginSettings), errors);
        }

        var allowedAddresses = new IpNetworkList(settings.WebUi.AllowedAddresses, "WebUi.AllowedAddresses");
        var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(settings.WebUi.Token));
        var limiter = new IpRateLimiter(120);

        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/admin", StringComparison.OrdinalIgnoreCase))
            {
                await next(context);
                return;
            }

            var isApi = context.Request.Path.StartsWithSegments("/admin/api", StringComparison.OrdinalIgnoreCase);
            context.Response.Headers.CacheControl = isApi ? "no-store" : "no-cache";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; connect-src 'self'; " +
                "img-src 'self' data:; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

            var address = context.Connection.RemoteIpAddress;
            if (address is null || (!allowedAddresses.IsEmpty && !allowedAddresses.Contains(address)))
            {
                await Error("Management access is not allowed from this address.", StatusCodes.Status403Forbidden).ExecuteAsync(context);
                return;
            }

            if (isApi)
            {
                if (!limiter.TryAcquire(IpAddressUtilities.Normalize(address.ToString())!))
                {
                    context.Response.Headers.RetryAfter = "60";
                    await Error("Too many management requests. Try again in one minute.", StatusCodes.Status429TooManyRequests).ExecuteAsync(context);
                    return;
                }

                if (!IsAuthorized(context, tokenHash))
                {
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    await Error("Enter a valid management token.", StatusCodes.Status401Unauthorized).ExecuteAsync(context);
                    return;
                }
            }

            await next(context);
        });

        var html = PrecompressedAsset.FromText(ReadAsset("index.html"), "text/html; charset=utf-8");
        var css = PrecompressedAsset.FromText(ReadAsset("app.css"), "text/css; charset=utf-8");
        var javascript = PrecompressedAsset.FromText(ReadAsset("app.js"), "text/javascript; charset=utf-8");

        app.MapGet("/admin", (HttpContext context) =>
        {
            if (!context.Request.Path.Value!.EndsWith('/'))
            {
                return Results.Redirect(context.Request.PathBase + "/admin/");
            }

            return ServeAsset(context, html);
        });
        app.MapGet("/admin/app.css", (HttpContext context) => ServeAsset(context, css));
        app.MapGet("/admin/app.js", (HttpContext context) => ServeAsset(context, javascript));
        app.MapGet("/admin/api/bans", ListBans);
        app.MapGet("/admin/api/nodes", ListNodes);
        app.MapPost("/admin/api/bans", CreateBanAsync);
        app.MapPost("/admin/api/bans/batch-remove", BatchRemoveBansAsync);
        app.MapDelete("/admin/api/bans/{ip}", RemoveBanAsync);
    }

    private static IResult ServeAsset(HttpContext context, PrecompressedAsset asset)
    {
        context.Response.Headers.ETag = asset.ETag;
        context.Response.Headers.Vary = "Accept-Encoding";
        if (asset.MatchesIfNoneMatch(context.Request.Headers.IfNoneMatch.ToString()))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        var (payload, encoding) = asset.SelectRepresentation(context.Request.Headers.AcceptEncoding.ToString());
        if (encoding is not null)
        {
            context.Response.Headers.ContentEncoding = encoding;
        }

        return Results.Bytes(payload, asset.ContentType);
    }

    private static bool IsAuthorized(HttpContext context, byte[] expectedHash)
    {
        var headers = context.Request.Headers.Authorization;
        if (headers.Count != 1)
        {
            return false;
        }

        var header = headers[0];
        if (header is null || header.Length is < 39 or > 263 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(header.AsSpan(7).ToString()));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    private static IResult ListBans(
        HttpContext context,
        IBanService bans,
        IOptions<PluginSettings> options,
        ConnectedNodeRegistry? nodeRegistry = null)
    {
        var query = context.Request.Query;
        var search = query["search"].ToString().Trim();
        var kind = query["kind"].ToString();
        var node = query["node"].ToString().Trim();
        if (search.Length > 256 || node.Length > ProtocolConstants.MaxNodeNameLength ||
            kind is not ("" or "all" or "temporary" or "permanent") ||
            !TryReadPositiveInt(query["page"].ToString(), 1, int.MaxValue, out var page) ||
            !TryReadPositiveInt(query["pageSize"].ToString(), 25, 100, out var pageSize))
        {
            return Error("Invalid search, kind, node, page, or pageSize (maximum 100).", StatusCodes.Status400BadRequest);
        }

        var active = bans.GetActiveBans();
        var knownNodes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in active)
        {
            if (!string.IsNullOrWhiteSpace(entry.SourceNode))
            {
                knownNodes.Add(entry.SourceNode);
            }
        }

        if (nodeRegistry is not null)
        {
            foreach (var connected in nodeRegistry.GetConnectedNodes())
            {
                knownNodes.Add(connected.NodeName);
            }
        }

        var filtered = active.Where(entry =>
                (kind != "permanent" || entry.ExpiresAt is null) &&
                (kind != "temporary" || entry.ExpiresAt is not null) &&
                (node.Length == 0
                 || (node == "__manual__" && string.IsNullOrWhiteSpace(entry.SourceNode))
                 || string.Equals(entry.SourceNode, node, StringComparison.OrdinalIgnoreCase)) &&
                (search.Length == 0
                 || entry.Ip.Contains(search, StringComparison.OrdinalIgnoreCase)
                 || entry.Reason.Contains(search, StringComparison.OrdinalIgnoreCase)
                 || (entry.SourceNode?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
            .OrderByDescending(entry => entry.BannedAt)
            .ThenBy(entry => entry.Ip, StringComparer.Ordinal)
            .ToArray();
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(filtered.Length / (double)pageSize)));
        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        var response = new BanListResponse(
            items,
            filtered.Length,
            page,
            pageSize,
            active.Count,
            active.Count(entry => entry.ExpiresAt is null),
            options.Value.DefaultBanDurationSeconds,
            knownNodes.ToArray());
        return Results.Json(response, ManagementJsonContext.Default.BanListResponse);
    }

    private static IResult ListNodes(ConnectedNodeRegistry? nodeRegistry = null)
    {
        var nodes = nodeRegistry?.GetConnectedNodes() ?? [];
        return Results.Json(new ConnectedNodesResponse(nodes, nodes.Length), ManagementJsonContext.Default.ConnectedNodesResponse);
    }

    private static async Task<IResult> CreateBanAsync(HttpContext context, IBanService bans)
    {
        if (!context.Request.HasJsonContentType())
        {
            return Error("Send an application/json request body.", StatusCodes.Status415UnsupportedMediaType);
        }

        CreateBanRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync(ManagementJsonContext.Default.CreateBanRequest, context.RequestAborted);
        }
        catch (JsonException)
        {
            return Error("The ban request must contain valid JSON.", StatusCodes.Status400BadRequest);
        }

        if (request is null)
        {
            return InvalidBanRequest();
        }

        BanStatus status;
        try
        {
            status = await bans.BanAsync(request.Ip ?? string.Empty, request.Reason ?? string.Empty, request.DurationSeconds);
        }
        catch (IOException)
        {
            return Error("Ban changes could not be saved. Check server storage and retry.", StatusCodes.Status503ServiceUnavailable);
        }

        return status switch
        {
            BanStatus.Applied or BanStatus.AlreadyBanned => Results.NoContent(),
            BanStatus.Exempt => Error("This address is exempt from bans. Check ExemptAddresses in the server configuration.", StatusCodes.Status409Conflict),
            BanStatus.CapacityReached => Error("Ban capacity reached. Remove an existing ban before adding another.", StatusCodes.Status409Conflict),
            _ => InvalidBanRequest(),
        };
    }

    private static async Task<IResult> BatchRemoveBansAsync(HttpContext context, IBanService bans)
    {
        if (!context.Request.HasJsonContentType())
        {
            return Error("Send an application/json request body.", StatusCodes.Status415UnsupportedMediaType);
        }

        BatchRemoveBansRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync(ManagementJsonContext.Default.BatchRemoveBansRequest, context.RequestAborted);
        }
        catch (JsonException)
        {
            return Error("The batch-remove request must contain valid JSON.", StatusCodes.Status400BadRequest);
        }

        if (request?.Ips is null || request.Ips.Length == 0 || request.Ips.Length > MaxBatchRemoveCount)
        {
            return Error($"Provide between 1 and {MaxBatchRemoveCount} IP addresses to remove.", StatusCodes.Status400BadRequest);
        }

        var normalized = new List<string>(request.Ips.Length);
        foreach (var raw in request.Ips)
        {
            var ip = IpAddressUtilities.Normalize(raw);
            if (ip is null)
            {
                return Error($"Provide valid IP addresses only (invalid entry: '{raw}').", StatusCodes.Status400BadRequest);
            }

            normalized.Add(ip);
        }

        try
        {
            var removed = await bans.UnbanBatchAsync(normalized).ConfigureAwait(false);
            return Results.Json(
                new BatchRemoveBansResponse(removed, normalized.Count),
                ManagementJsonContext.Default.BatchRemoveBansResponse);
        }
        catch (IOException)
        {
            return Error("Ban changes could not be saved. Check server storage and retry.", StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static IResult InvalidBanRequest() => Error(
        "Provide a valid IP address, a reason of 1–1024 characters, and a non-negative duration in seconds.",
        StatusCodes.Status400BadRequest);

    private static async Task<IResult> RemoveBanAsync(string ip, IBanService bans)
    {
        var normalized = IpAddressUtilities.Normalize(ip);
        if (normalized is null)
        {
            return Error("Provide a valid IP address.", StatusCodes.Status400BadRequest);
        }

        try
        {
            await bans.UnbanAsync(normalized);
        }
        catch (IOException)
        {
            return Error("Ban changes could not be saved. Check server storage and retry.", StatusCodes.Status503ServiceUnavailable);
        }

        return Results.NoContent();
    }

    private static bool TryReadPositiveInt(string value, int defaultValue, int maxValue, out int result)
    {
        if (string.IsNullOrEmpty(value))
        {
            result = defaultValue;
            return true;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= 1 && result <= maxValue;
    }

    private static IResult Error(string message, int statusCode) =>
        Results.Json(new ManagementError(message), ManagementJsonContext.Default.ManagementError, statusCode: statusCode);

    private static string ReadAsset(string name)
    {
        using var stream = typeof(ManagementEndpoints).Assembly.GetManifestResourceStream($"FrpBan.WebUi.{name}")
                           ?? throw new InvalidOperationException($"Missing embedded management asset '{name}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
