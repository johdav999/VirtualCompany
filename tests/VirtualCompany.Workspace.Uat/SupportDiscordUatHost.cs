using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Auth;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;

// Explicit disposable acceptance host. No real Discord calls or credentials.
internal static class SupportDiscordUatHost
{
    public static async Task RunAsync(string[] args)
    {
        using var factory = new SupportDiscordFixture(); await factory.SeedCompanyAsync();
        using var api = factory.CreateClient(new() { AllowAutoRedirect = false });
        var builder = WebApplication.CreateBuilder(args); builder.Logging.ClearProviders(); var app = builder.Build();
        app.Run((RequestDelegate)(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/_uat/discord"))
            {
                if (context.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)) { context.Response.StatusCode = 403; return; }
                if (context.Request.Path == "/_uat/discord/profile")
                {
                    var tickets = await factory.ExecuteDbContextAsync(db => db.SupportDiscordTickets.IgnoreQueryFilters().Select(x => new { x.SupportCaseId, x.ChannelId, x.ProvisionState }).ToArrayAsync());
                    await Results.Json(new { company = SupportDiscordFixture.Company, other = SupportDiscordFixture.Other, provider = "controlled external Discord boundary", database = "disposable SQLite", tickets, factory.Discord.Creates, factory.Discord.Posts }).ExecuteAsync(context); return;
                }
                if (context.Request.Method != "POST") { context.Response.StatusCode = 405; return; }
                if (context.Request.Path == "/_uat/discord/connect") { await factory.ConnectAsync(); context.Response.StatusCode = 204; return; }
                if (context.Request.Path == "/_uat/discord/intake") { var id = await factory.CreateTicketAsync(); await Results.Json(new { caseId = id }).ExecuteAsync(context); return; }
                if (context.Request.Path == "/_uat/discord/tick") { await factory.TickAsync(); context.Response.StatusCode = 204; return; }
                if (context.Request.Path == "/_uat/discord/lost-ack") { factory.Discord.LosePostAcknowledgement = true; context.Response.StatusCode = 204; return; }
                if (context.Request.Path == "/_uat/discord/dispatch")
                {
                    await factory.ExecuteScopeAsync(s => s.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default)); context.Response.StatusCode = 204; return;
                }
                if (context.Request.Path == "/_uat/discord/prepare-reply")
                {
                    var caseId = await factory.ExecuteDbContextAsync(db => db.SupportDiscordTickets.IgnoreQueryFilters().Select(x => x.SupportCaseId).SingleAsync());
                    await factory.QueueReplyAsync(caseId); context.Response.StatusCode = 204; return;
                }
                context.Response.StatusCode = 404; return;
            }
            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), context.Request.Path + context.Request.QueryString);
            if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) request.Content = new StreamContent(context.Request.Body);
            foreach (var header in context.Request.Headers.Where(x => !string.Equals(x.Key, "Host", StringComparison.OrdinalIgnoreCase)))
                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && request.Content is not null) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            using var response = await api.SendAsync(request, context.RequestAborted); context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers.Concat(response.Content.Headers)) context.Response.Headers[header.Key] = header.Value.ToArray();
            context.Response.Headers.Remove("transfer-encoding"); await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }));
        await app.RunAsync();
    }
}
