using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace PocketPlayer;

/// <summary>
/// Local-network HTTPS API server handling pairing, PC media state/commands, and phone reverse control.
/// </summary>
internal static class RelayServer
{
    public static WebApplication Create(Identity identity, Media media, PhoneRemote phone, bool development, IPEndPoint listenAddress)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 1024;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(8);
            options.Listen(listenAddress, endpoint =>
            {
                endpoint.Protocols = HttpProtocols.Http1;
                endpoint.UseHttps(identity.Certificate);
            });
        });

        var app = builder.Build();
        ConfigureSecurityMiddleware(app, identity, development);
        MapPairingEndpoints(app, identity);
        MapMediaEndpoints(app, identity, media);
        MapPhoneEndpoints(app, phone);
        MapHubEndpoints(app, identity);
        return app;
    }

    private static void ConfigureSecurityMiddleware(WebApplication app, Identity identity, bool development)
    {
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var remote = context.Connection.RemoteIpAddress;
            if (context.Request.Headers.ContainsKey("Origin") || remote is null ||
                !(Network.IsLocalV4(remote) || development && IPAddress.IsLoopback(remote)))
            {
                context.Response.StatusCode = 403;
                return;
            }
            if (context.Request.Path != "/pair/request" && context.Request.Path != "/pair/result" &&
                !identity.Authenticate(BearerToken(context)))
            {
                context.Response.StatusCode = 401;
                return;
            }
            if ((context.Request.Path == "/phone/exchange" || context.Request.Path == "/hub/clipboard") &&
                context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = context.Request.Path == "/hub/clipboard"
                    ? SystemHub.ClipboardLimit * 6 + 1024 : 108000;
            }
            await next(context);
        });
    }

    private static void MapPairingEndpoints(WebApplication app, Identity identity)
    {
        app.MapPost("/pair/request", (PairRequest request) =>
            PairReply(identity, identity.RequestPair(request.Code, request.Id, request.Device)));
        app.MapPost("/pair/result", (PairResult request) =>
            PairReply(identity, identity.PairResult(request.Id)));
        app.MapPost("/disconnect", (HttpContext context) =>
            identity.Forget(BearerToken(context)) ? Results.NoContent() : Results.Unauthorized());
    }

    private static void MapMediaEndpoints(WebApplication app, Identity identity, Media media)
    {
        app.MapGet("/ping", () => Results.NoContent());
        app.MapPost("/volume", async (VolumeRequest request, HttpContext context, CancellationToken stop) =>
        {
            if (request.Level is not (>= 0 and <= 100)) return Results.BadRequest();
            var token = BearerToken(context);
            if (!identity.Authenticate(token)) return Results.Unauthorized();
            return await media.SetVolume(request.Level.Value, () => identity.Authenticate(token), stop)
                ? Results.NoContent() : Results.BadRequest();
        });
        app.MapGet("/state", async (long? revision, HttpContext context, CancellationToken stop) =>
        {
            var state = await media.Read(revision ?? 0, stop);
            return identity.Authenticate(BearerToken(context)) ? Results.Json(state) : Results.Unauthorized();
        });
        app.MapGet("/art/{id}", (string id) =>
            media.Artwork(id) is byte[] bytes ? Results.File(bytes, "image/jpeg") : Results.NotFound());
        app.MapPost("/command", async (Command request, HttpContext context, CancellationToken stop) =>
        {
            try
            {
                return await media.Send(request.Id, request.Action, request.PositionMs, BearerToken(context)!, stop)
                    ? Results.NoContent() : Results.StatusCode(409);
            }
            catch (System.Runtime.InteropServices.COMException) { return Results.StatusCode(409); }
        });
        app.MapPost("/theme", (ThemeRequest request, HttpContext context) =>
        {
            if (!identity.SetTheme(request.Theme, BearerToken(context))) return Results.BadRequest();
            media.RefreshAppearance();
            return Results.NoContent();
        });
        app.MapPost("/accent", (AccentRequest request, HttpContext context) =>
        {
            if (!identity.SetAccent(request.Accent, BearerToken(context))) return Results.BadRequest();
            media.RefreshAppearance();
            return Results.NoContent();
        });
    }

    private static void MapPhoneEndpoints(WebApplication app, PhoneRemote phone)
    {
        app.MapPost("/phone/exchange", (PhoneRemote.PhoneReport report, HttpContext context) =>
            phone.Exchange(BearerToken(context), report) is { } commands
                ? Results.Json(new { commands }) : Results.Unauthorized());
        app.MapGet("/phone/commands", async (HttpContext context, CancellationToken stop) =>
            await phone.ReadCommands(BearerToken(context), stop) is { } commands
                ? Results.Json(new { commands }) : Results.Unauthorized());
    }

    private static void MapHubEndpoints(WebApplication app, Identity identity)
    {
        app.MapPost("/hub/action", (HubActionRequest request) =>
            SystemHub.ExecuteAction(request.Action) ? Results.NoContent() : Results.BadRequest());
        app.MapPost("/hub/clipboard", (ClipboardRequest request) =>
        {
            if (request.OpenUrl) return SystemHub.OpenUrl(request.Text) ? Results.NoContent() : Results.BadRequest();
            return SystemHub.SetClipboardText(request.Text) ? Results.NoContent() : Results.BadRequest();
        });
        app.MapGet("/hub/clipboard", () =>
        {
            if (SystemHub.GetClipboardText() is not { } text) return Results.StatusCode(503);
            if (text.Length > SystemHub.ClipboardLimit) return Results.StatusCode(413);
            return Results.Json(new { text });
        });
        app.MapGet("/hub/audio", () => Results.Json(new { devices = AudioOutputs.List() }));
        app.MapPost("/hub/audio", (AudioSelectRequest request) =>
            AudioOutputs.SetDefault(request.Id) ? Results.NoContent() : Results.BadRequest());
        app.MapGet("/hub/audio/stream", async (HttpContext context, CancellationToken stop) =>
        {
            if (identity.AudioLifetime(BearerToken(context)) is not { } lifetime)
            {
                context.Response.StatusCode = 401;
                return;
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, lifetime);
            using var abort = lifetime.Register(context.Abort);
            await AudioStream.StreamToAsync(context, linked.Token);
        });
    }

    private static IResult PairReply(Identity identity, Identity.PairAttempt? attempt) =>
        attempt is null ? Results.StatusCode(403) : Results.Json(new
        {
            attempt.Status, attempt.Check, attempt.Token, computer = Environment.MachineName,
            theme = identity.Theme, accent = identity.Accent, syncAppearance = identity.SyncAppearance
        });

    private static string? BearerToken(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : null;
    }

    private sealed record PairRequest(string Code, string Id, string Device);
    private sealed record PairResult(string Id);
    private sealed record ThemeRequest(string Theme);
    private sealed record VolumeRequest(int? Level);
    private sealed record AccentRequest(string Accent);
    private sealed record Command(string Id, string Action, long? PositionMs = null);
    private sealed record HubActionRequest(string Action);
    private sealed record ClipboardRequest(string Text, bool OpenUrl = false);
    private sealed record AudioSelectRequest(string Id);
}
