using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FrpBan.Client.Configuration;
using FrpBan.Client.Matching;
using FrpBan.Client.Models;
using FrpBan.Client.Services;
using FrpBan.Protocol;
using FrpBan.Protocol.Security;
using FrpBan.Protocol.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FrpBan.Client.Endpoints;

/// <summary>Hosts the embedded client Web UI and authenticated observability / rule-testing API.</summary>
public static class ClientUiEndpoints
{
    private static readonly TimeSpan SseKeepaliveInterval = TimeSpan.FromSeconds(15);

    /// <summary>Registers opt-in client Web UI routes with address allowlisting, rate limiting, and bearer authentication.</summary>
    public static void MapClientUiEndpoints(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<IOptions<ClientSettings>>().Value;
        if (!settings.WebUi.Enabled)
        {
            return;
        }

        var errors = settings.WebUi.Validate(settings.Token).Select(result => result.ErrorMessage!).ToArray();
        if (errors.Length != 0)
        {
            throw new OptionsValidationException(nameof(ClientSettings), typeof(ClientSettings), errors);
        }

        var allowedAddresses = new IpNetworkList(settings.WebUi.AllowedAddresses, "WebUi.AllowedAddresses");
        var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(settings.WebUi.Token));
        var limiter = new IpRateLimiter(120);

        app.Use(async (context, next) =>
        {
            var isApi = context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);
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
                await Error("Client Web UI access is not allowed from this address.", StatusCodes.Status403Forbidden)
                    .ExecuteAsync(context);
                return;
            }

            if (isApi)
            {
                if (!limiter.TryAcquire(IpAddressUtilities.Normalize(address.ToString())!))
                {
                    context.Response.Headers.RetryAfter = "60";
                    await Error("Too many requests. Try again in one minute.", StatusCodes.Status429TooManyRequests)
                        .ExecuteAsync(context);
                    return;
                }

                if (!IsAuthorized(context, tokenHash))
                {
                    context.Response.Headers.WWWAuthenticate = "Bearer";
                    await Error("Enter a valid client Web UI token.", StatusCodes.Status401Unauthorized)
                        .ExecuteAsync(context);
                    return;
                }
            }

            await next(context);
        });

        var html = PrecompressedAsset.FromText(ReadAsset("index.html"), "text/html; charset=utf-8");
        var css = PrecompressedAsset.FromText(ReadAsset("app.css"), "text/css; charset=utf-8");
        var javascript = PrecompressedAsset.FromText(ReadAsset("app.js"), "text/javascript; charset=utf-8");

        app.MapGet("/", (HttpContext context) => ServeAsset(context, html));
        app.MapGet("/app.css", (HttpContext context) => ServeAsset(context, css));
        app.MapGet("/app.js", (HttpContext context) => ServeAsset(context, javascript));
        app.MapGet("/api/status", GetStatus);
        app.MapGet("/api/bans", ListBans);
        app.MapPost("/api/bans/sync", SyncBansAsync);
        app.MapGet("/api/rules", ListRules);
        app.MapPost("/api/rules/reload", ReloadRulesAsync);
        app.MapGet("/api/logs", ListLogs);
        app.MapGet("/api/logs/stream", StreamLogsAsync);
        app.MapPost("/api/rules/test", TestRulesAsync);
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
        if (header is null || header.Length is < 39 or > 263 ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(header.AsSpan(7).ToString()));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    private static IResult GetStatus(
        ClientConnectionService connection,
        ClientBanTracker bans,
        ClientStateRegistry registry)
    {
        var banSnapshot = bans.GetSnapshot();
        var rules = registry.GetRules();
        var enabledRules = rules.Count(rule => rule.Enabled);
        var response = new ClientStatusResponse(
            connection.GetConnectionStatus(),
            registry.StartedAt,
            enabledRules,
            rules.Count,
            banSnapshot.ActiveCount,
            banSnapshot.PendingCount,
            banSnapshot.RejectedCount,
            banSnapshot.ExpiredCount,
            banSnapshot.TotalTracked,
            banSnapshot.TotalTriggers);
        return Results.Json(response, ClientUiJsonContext.Default.ClientStatusResponse);
    }

    private static IResult ListBans(
        HttpContext context,
        ClientBanTracker bans,
        ClientStateRegistry registry,
        ClientConnectionService connection)
    {
        var query = context.Request.Query;
        var search = query["search"].ToString().Trim();
        var status = query["status"].ToString();
        var rule = query["rule"].ToString().Trim();

        if (search.Length > 256 || rule.Length > 256 ||
            status is not ("" or "all" or "active" or "pending" or "rejected" or "expired") ||
            !TryReadPositiveInt(query["page"].ToString(), 1, int.MaxValue, out var page) ||
            !TryReadPositiveInt(query["pageSize"].ToString(), 25, 100, out var pageSize))
        {
            return Error("Invalid search, status, rule, page, or pageSize (maximum 100).", StatusCodes.Status400BadRequest);
        }

        var snapshot = bans.GetSnapshot();
        var filtered = snapshot.Items.Where(entry =>
                (status is "" or "all" || string.Equals(entry.EffectiveState, status, StringComparison.Ordinal)) &&
                (rule.Length == 0 || string.Equals(entry.RuleName, rule, StringComparison.Ordinal)) &&
                (search.Length == 0 ||
                 entry.Ip.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                 entry.RuleName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                 entry.Reason.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                 (entry.ServerMessage?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)))
            .OrderByDescending(entry => entry.LastTriggeredAt)
            .ThenBy(entry => entry.Ip, StringComparer.Ordinal)
            .ToArray();

        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(filtered.Length / (double)pageSize)));
        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        var ruleNames = registry.GetRules()
            .Select(item => item.Name)
            .Concat(snapshot.Items.Select(item => item.RuleName))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        var response = new ClientBanListResponse(
            items,
            filtered.Length,
            page,
            pageSize,
            snapshot.ActiveCount,
            snapshot.PendingCount,
            snapshot.RejectedCount,
            snapshot.ExpiredCount,
            snapshot.TotalTracked,
            snapshot.TotalTriggers,
            ruleNames,
            connection.GetConnectionStatus());
        return Results.Json(response, ClientUiJsonContext.Default.ClientBanListResponse);
    }

    private static IResult ListRules(ClientStateRegistry registry)
    {
        var snapshots = registry.GetRuleSnapshots();
        var items = snapshots.Select(snapshot =>
        {
            var rule = snapshot.Rule;
            var def = rule.Definition;
            return new ClientRuleDto(
                rule.Name,
                rule.Enabled,
                def.LogSource.Type,
                rule.SourceKind == LogSourceKind.File
                    ? def.LogSource.Path ?? string.Empty
                    : def.LogSource.Service ?? string.Empty,
                def.Action.Type,
                def.Action.WindowSeconds,
                def.Action.MaxMatches,
                def.Action.BanDurationSeconds,
                def.Action.Reason,
                def.MaxTrackedIps,
                def.Matching.Select(expr => new ClientRuleExpressionDto(
                    expr.Type,
                    expr.Pattern,
                    expr.JsonPath,
                    expr.JsonValue,
                    expr.IpJsonPath)).ToArray(),
                snapshot.ActiveTrackedIps,
                snapshot.MatchedLines,
                snapshot.TriggeredBans,
                snapshot.LastMatchAt,
                RulesYamlSerializer.Serialize(def));
        }).ToArray();

        var response = new ClientRuleListResponse(
            items,
            items.Count(item => item.Enabled),
            items.Length,
            registry.ActiveMonitorCount,
            registry.LastRulesReloadAt);
        return Results.Json(response, ClientUiJsonContext.Default.ClientRuleListResponse);
    }

    private static async Task<IResult> SyncBansAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var coordinator = context.RequestServices.GetService<BanSyncCoordinator>();
        if (coordinator is null)
        {
            return Error("Ban synchronization is not configured in this host.", StatusCodes.Status503ServiceUnavailable);
        }

        var includeAllNodes = false;
        if (context.Request.ContentLength is > 0 ||
            string.Equals(context.Request.Headers.TransferEncoding.ToString(), "chunked", StringComparison.OrdinalIgnoreCase))
        {
            ClientBanSyncRequest? body;
            try
            {
                body = await JsonSerializer.DeserializeAsync(
                    context.Request.Body,
                    ClientUiJsonContext.Default.ClientBanSyncRequest,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Error("Invalid JSON request body.", StatusCodes.Status400BadRequest);
            }

            includeAllNodes = body?.IncludeAllNodes == true;
        }

        var result = await coordinator.SyncAsync(includeAllNodes, cancellationToken).ConfigureAwait(false);
        var payload = new ClientBanSyncResponse(
            result.Success,
            result.ImportedCount,
            result.UpdatedCount,
            result.ReconciledRemovedCount,
            result.ServerTotalCount,
            result.Error,
            result.SyncedAt);

        return Results.Json(
            payload,
            ClientUiJsonContext.Default.ClientBanSyncResponse,
            statusCode: result.Success ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> ReloadRulesAsync(
        HttpContext context,
        RuleReloadCoordinator? reloadCoordinator = null)
    {
        if (reloadCoordinator is null)
        {
            return Error("Rule hot reload is not configured.", StatusCodes.Status503ServiceUnavailable);
        }

        var result = await reloadCoordinator.ReloadAsync(context.RequestAborted).ConfigureAwait(false);
        var dto = new ClientRuleReloadResponse(
            result.Success,
            result.EnabledCount,
            result.TotalCount,
            result.MonitorCount,
            result.Error,
            result.ReloadedAt);
        return Results.Json(
            dto,
            ClientUiJsonContext.Default.ClientRuleReloadResponse,
            statusCode: result.Success ? StatusCodes.Status200OK : StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult ListLogs(HttpContext context, LiveLogBuffer buffer)
    {
        var query = context.Request.Query;
        var stream = query["stream"].ToString();
        if (stream.Length == 0) stream = "all";
        var level = query["level"].ToString().Trim();
        var rule = query["rule"].ToString().Trim();
        var search = query["search"].ToString().Trim();
        var matchedOnlyRaw = query["matchedOnly"].ToString();

        if (stream is not ("all" or "client" or "source") ||
            level.Length > 32 || rule.Length > 256 || search.Length > 256 ||
            !TryReadOptionalNonNegativeLong(query["afterId"].ToString(), out var afterId) ||
            !TryReadPositiveInt(query["limit"].ToString(), 200, 1000, out var limit) ||
            !TryReadOptionalBool(matchedOnlyRaw, out var matchedOnly))
        {
            return Error("Invalid log query parameters.", StatusCodes.Status400BadRequest);
        }

        var result = buffer.Query(
            stream,
            level.Length == 0 ? null : level,
            rule.Length == 0 ? null : rule,
            search.Length == 0 ? null : search,
            matchedOnly,
            afterId,
            limit);
        var response = new ClientLogListResponse(
            result.Items,
            result.LastId,
            result.ClientBufferCount,
            result.SourceBufferCount);
        return Results.Json(response, ClientUiJsonContext.Default.ClientLogListResponse);
    }

    private static async Task StreamLogsAsync(
        HttpContext context,
        LiveLogBuffer buffer,
        IHostApplicationLifetime lifetime)
    {
        var query = context.Request.Query;
        var stream = query["stream"].ToString();
        if (stream.Length == 0) stream = "all";

        if (stream is not ("all" or "client" or "source") ||
            !TryReadOptionalNonNegativeLong(query["afterId"].ToString(), out var afterId) ||
            !TryReadOptionalRangeInt(query["initialLimit"].ToString(), 300, 0, 1000, out var initialLimit))
        {
            await Error("Invalid log stream parameters.", StatusCodes.Status400BadRequest).ExecuteAsync(context);
            return;
        }

        if (!buffer.TrySubscribe(stream, afterId, initialLimit, out var subscription) || subscription is null)
        {
            context.Response.Headers.RetryAfter = "5";
            await Error("Too many live log streams are open. Close another tab and try again.", StatusCodes.Status429TooManyRequests)
                .ExecuteAsync(context);
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            lifetime.ApplicationStopping);
        var ct = linked.Token;

        using (subscription)
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/event-stream; charset=utf-8";
            context.Response.Headers["X-Accel-Buffering"] = "no";

            try
            {
                var lastSentId = afterId ?? 0;
                foreach (var entry in subscription.InitialEntries)
                {
                    if (entry.Id <= lastSentId) continue;
                    lastSentId = entry.Id;
                    await WriteLogEventAsync(context.Response, entry, ct).ConfigureAwait(false);
                }

                var readyPayload = JsonSerializer.Serialize(
                    new ClientLogStreamReady(lastSentId),
                    ClientUiJsonContext.Default.ClientLogStreamReady);
                await context.Response.WriteAsync($"event: ready\ndata: {readyPayload}\n\n", ct).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);

                var readTask = subscription.Reader.WaitToReadAsync(ct).AsTask();
                while (!ct.IsCancellationRequested)
                {
                    using var keepaliveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var keepaliveTask = Task.Delay(SseKeepaliveInterval, keepaliveCts.Token);
                    var completed = await Task.WhenAny(readTask, keepaliveTask).ConfigureAwait(false);
                    if (completed == keepaliveTask)
                    {
                        if (ct.IsCancellationRequested) break;
                        await context.Response.WriteAsync(": keepalive\n\n", ct).ConfigureAwait(false);
                        await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
                        continue;
                    }

                    await keepaliveCts.CancelAsync().ConfigureAwait(false);
                    if (!await readTask.ConfigureAwait(false))
                    {
                        break;
                    }

                    var wrote = false;
                    while (subscription.Reader.TryRead(out var entry))
                    {
                        if (entry.Id <= lastSentId) continue;
                        lastSentId = entry.Id;
                        await WriteLogEventAsync(context.Response, entry, ct).ConfigureAwait(false);
                        wrote = true;
                    }

                    if (wrote)
                    {
                        await context.Response.Body.FlushAsync(ct).ConfigureAwait(false);
                    }

                    readTask = subscription.Reader.WaitToReadAsync(ct).AsTask();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
        }
    }

    private static async Task<IResult> TestRulesAsync(HttpContext context, RuleTestService tester)
    {
        if (!context.Request.HasJsonContentType())
        {
            return Error("Send an application/json request body.", StatusCodes.Status415UnsupportedMediaType);
        }

        ClientRuleTestRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync(
                ClientUiJsonContext.Default.ClientRuleTestRequest,
                context.RequestAborted);
        }
        catch (JsonException)
        {
            return Error("The rule test request must contain valid JSON.", StatusCodes.Status400BadRequest);
        }

        if (request is null)
        {
            return Error("The rule test request body cannot be empty.", StatusCodes.Status400BadRequest);
        }

        var input = new RuleTestInput(
            Mode: string.IsNullOrWhiteSpace(request.Mode) ? "loaded" : request.Mode.Trim(),
            RuleName: request.RuleName,
            IncludeDisabled: request.IncludeDisabled ?? !string.IsNullOrWhiteSpace(request.RuleName),
            Yaml: request.Yaml,
            Lines: request.Lines ?? []);

        var result = tester.Execute(input, out var validationError);
        if (validationError is not null || result is null)
        {
            return Error(validationError ?? "Invalid rule test request.", StatusCodes.Status400BadRequest);
        }

        return Results.Json(result, ClientUiJsonContext.Default.RuleTestResult);
    }

    private static async Task WriteLogEventAsync(HttpResponse response, ClientLogEntry entry, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(entry, ClientUiJsonContext.Default.ClientLogEntry);
        await response.WriteAsync($"id: {entry.Id}\nevent: log\ndata: {json}\n\n", ct).ConfigureAwait(false);
    }

    private static bool TryReadPositiveInt(string value, int fallback, int maximum, out int result)
    {
        if (value.Length == 0)
        {
            result = fallback;
            return true;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) &&
               result >= 1 && result <= maximum;
    }

    private static bool TryReadOptionalRangeInt(string value, int fallback, int minimum, int maximum, out int result)
    {
        if (value.Length == 0)
        {
            result = fallback;
            return true;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) &&
               result >= minimum && result <= maximum;
    }

    private static bool TryReadOptionalNonNegativeLong(string value, out long? result)
    {
        if (value.Length == 0)
        {
            result = null;
            return true;
        }

        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
        {
            result = parsed;
            return true;
        }

        result = null;
        return false;
    }

    private static bool TryReadOptionalBool(string value, out bool result)
    {
        if (value.Length == 0)
        {
            result = false;
            return true;
        }

        if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1")
        {
            result = true;
            return true;
        }

        if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) || value == "0")
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }

    private static IResult Error(string message, int statusCode)
    {
        return Results.Json(new ClientUiError(message), ClientUiJsonContext.Default.ClientUiError, statusCode: statusCode);
    }

    private static string ReadAsset(string name)
    {
        using var stream = typeof(ClientUiEndpoints).Assembly.GetManifestResourceStream("FrpBan.Client.WebUi." + name)
                           ?? throw new InvalidOperationException("Missing embedded client Web UI asset: " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
