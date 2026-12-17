using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Caching.Memory;

namespace VirtualCompany.Web.Services;

internal sealed class LocalAccountSessions(IConfiguration configuration, IWebHostEnvironment environment, IMemoryCache cache)
{
    internal const string AccountPath = "/account";
    internal const string SelectPath = "/account/select";
    internal const string LogoutPath = "/account/logout";
    private const string CookieName = "VirtualCompany.LocalAccount";
    private const string DefaultAccount = "default";
    private static readonly object RequestSessionKey = new();
    private static readonly string[] ExternalIdentityHeaders =
        ["Authorization", "X-Dev-Auth-Subject", "X-Dev-Auth-Email", "X-Dev-Auth-DisplayName", "X-Dev-Auth-Provider"];

    internal bool IsAvailable(HttpContext? context) =>
        environment.IsDevelopment() && context?.Connection.RemoteIpAddress is { } address &&
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) &&
        Uri.TryCreate($"http://{context.Request.Host}/", UriKind.Absolute, out var host) && host.IsLoopback &&
        !ExternalIdentityHeaders.Any(header => context.Request.Headers.ContainsKey(header));

    internal LocalAccountSession? GetRequestSession(HttpContext? context) =>
        context?.Items[RequestSessionKey] as LocalAccountSession;

    internal IReadOnlyList<LocalAccount> GetAccounts()
    {
        var accounts = new List<LocalAccount> { new(DefaultAccount, DevelopmentAuthSettings.FromConfiguration(configuration)) };
        // The offline demo store has one fixed identity.
        if (GetConfiguredApiAddress() is null)
        {
            return accounts;
        }

        var identities = new HashSet<(string?, string)> { (accounts[0].Identity.Provider, accounts[0].Identity.Subject) };
        foreach (var section in configuration.GetSection("DevelopmentAuth:Accounts").GetChildren())
        {
            if (string.Equals(section.Key, DefaultAccount, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(section["Subject"]) ||
                string.IsNullOrWhiteSpace(section["Email"]) ||
                string.IsNullOrWhiteSpace(section["DisplayName"]))
            {
                continue;
            }

            var identity = DevelopmentAuthSettings.FromConfiguration(configuration, section.Path);
            if (identities.Add((identity.Provider, identity.Subject)))
            {
                accounts.Add(new LocalAccount(section.Key, identity));
            }
        }

        return accounts;
    }

    internal async Task UseSessionAsync(HttpContext context, Func<Task> next)
    {
        if (!IsAvailable(context))
        {
            await next();
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        LocalAccountSession? session;
        if (!context.Request.Cookies.TryGetValue(GetCookieName(context), out var sessionId))
        {
            session = StartSession(context, GetAccounts()[0]);
        }
        else
        {
            cache.TryGetValue(CacheKey(sessionId), out session);
        }

        context.Items[RequestSessionKey] = session;
        if (session is null && !context.Request.Path.StartsWithSegments(AccountPath))
        {
            if (HttpMethods.IsGet(context.Request.Method) &&
                (context.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(context.Request.Headers["Sec-Fetch-Dest"], "document", StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.Redirect(ReturnUrlNavigation.AppendReturnUrl(AccountPath,
                    context.Request.Path + context.Request.QueryString));
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }
            return;
        }

        await next();
    }

    internal async Task<IResult> ChangeAsync(HttpContext context, IAntiforgery antiforgery, bool signOut)
    {
        if (!IsAvailable(context))
        {
            return Results.NotFound();
        }

        if (!await antiforgery.IsRequestValidAsync(context))
        {
            return Results.BadRequest();
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var returnUrl = ReturnUrlNavigation.NormalizeLocalReturnUrl(form["returnUrl"]) ?? "/";
        if (signOut)
        {
            EndSession(context);
            WriteCookie(context, "signed-out");
            return Results.LocalRedirect(ReturnUrlNavigation.AppendReturnUrl(AccountPath, returnUrl));
        }

        var account = GetAccounts().FirstOrDefault(candidate => candidate.Key == form["account"]);
        if (account is null)
        {
            return Results.BadRequest();
        }

        EndSession(context);
        StartSession(context, account);
        return Results.LocalRedirect(returnUrl);
    }

    internal HttpMessageHandler GuardTransport(LocalAccountSession session) => new SessionTransport(cache, session);

    private LocalAccountSession StartSession(HttpContext context, LocalAccount account)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        // All choices on this host must use the same explicitly configured API.
        // A stopped test API must not make a local account fall through to a different API.
        var apiAddress = GetAccounts().Count > 1 ? GetConfiguredApiAddress() : null;
        var session = new LocalAccountSession(id, account, apiAddress);
        cache.Set(CacheKey(id), session, TimeSpan.FromHours(12));
        WriteCookie(context, id);
        return session;
    }

    private void EndSession(HttpContext context)
    {
        if (GetRequestSession(context) is { } session)
        {
            cache.Remove(CacheKey(session.Id));
        }
    }

    private static string CacheKey(string id) => $"{CookieName}:{id}";
    private static string GetCookieName(HttpContext context) => $"{CookieName}.{context.Request.Host.Port ?? (context.Request.IsHttps ? 443 : 80)}";

    private Uri? GetConfiguredApiAddress() =>
        Uri.TryCreate(configuration["ApiBaseUrl"], UriKind.Absolute, out var uri) &&
        uri.IsLoopback && uri.Scheme is "http" or "https" ? uri : null;

    private static void WriteCookie(HttpContext context, string value) =>
        context.Response.Cookies.Append(GetCookieName(context), value, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Secure = context.Request.IsHttps
        });

    private sealed class SessionTransport(IMemoryCache cache, LocalAccountSession session)
        : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            cache.TryGetValue(CacheKey(session.Id), out _)
                ? base.SendAsync(request, cancellationToken)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }
}

internal sealed record LocalAccount(string Key, DevelopmentAuthSettings Identity);
internal sealed record LocalAccountSession(string Id, LocalAccount Account, Uri? ApiBaseAddress);
