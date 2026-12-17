using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace VirtualCompany.Recorder.Capture;

internal static class PreviewServer
{
    private const int Port = 52739;
    private const int MaxFrameBytes = 256 * 1024;

    public static async Task<WebApplication> StartAsync(Func<string, CancellationToken, Task<(bool Authorized, byte[]? Frame)>> read)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, Port);
            server.Limits.MaxConcurrentConnections = 12;
            server.Limits.MaxRequestHeadersTotalSize = 8192;
            server.Limits.MaxRequestBodySize = 0;
            server.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(10);
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
        });
        var app = builder.Build();
        app.MapMethods("/preview", ["GET", "OPTIONS"], async (HttpContext context) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Host.Host != "127.0.0.1" || context.Request.Host.Port != Port || !IsWebOrigin(origin))
            {
                context.Response.StatusCode = 403;
                return;
            }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Vary = "Origin";
            context.Response.Headers.AccessControlAllowOrigin = origin;
            if (HttpMethods.IsOptions(context.Request.Method))
            {
                context.Response.Headers.AccessControlAllowMethods = "GET";
                context.Response.Headers.AccessControlAllowHeaders = "Authorization";
                context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
                context.Response.StatusCode = 204;
                return;
            }

            var authorization = context.Request.Headers.Authorization.ToString();
            const string prefix = "Bearer ";
            if (authorization.Length != prefix.Length + 32 || !authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !authorization[prefix.Length..].All(Uri.IsHexDigit))
            {
                context.Response.StatusCode = 401;
                return;
            }
            var result = await read(authorization[prefix.Length..], context.RequestAborted);
            if (!result.Authorized) context.Response.StatusCode = 401;
            else if (result.Frame is not { Length: > 0 and <= MaxFrameBytes }) context.Response.StatusCode = 204;
            else
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.ContentType = "image/jpeg";
                context.Response.ContentLength = result.Frame.Length;
                await context.Response.Body.WriteAsync(result.Frame, context.RequestAborted);
            }
        });
        try { await app.StartAsync(); }
        catch { await app.DisposeAsync(); throw; }
        return app;
    }

    private static bool IsWebOrigin(string origin) => Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
        (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) &&
        uri.GetLeftPart(UriPartial.Authority).Equals(origin, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(uri.UserInfo);
}
