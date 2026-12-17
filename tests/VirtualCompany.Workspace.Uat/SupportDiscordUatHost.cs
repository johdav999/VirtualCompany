using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Support;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Auth;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Support;

// Explicit disposable acceptance host. No real Discord calls or credentials.
internal static class SupportDiscordUatHost
{
    public static async Task RunAsync(string[] args)
    {
        using var factory = new SupportDiscordFixture(reasoning: new ControlledIntakeReasoning());
        await factory.SeedCompanyAsync();
        await factory.ExecuteDbContextAsync(async db =>
        {
            db.Agents.Add(new(Guid.NewGuid(), SupportDiscordFixture.Company, "discord-uat", "Support agent",
                "Support", "Support", null, AgentSeniority.Senior));
            await db.SaveChangesAsync();
        });
        var customerProfile = Environment.GetEnvironmentVariable("SUPPORT_CUSTOMER_UAT") == "1"
            ? await SupportCustomerUatFixture.SeedAsync(factory) : null;
        using var api = factory.CreateClient(new() { AllowAutoRedirect = false });
        var builder = WebApplication.CreateBuilder(args); builder.Logging.ClearProviders(); var app = builder.Build();
        app.Run((RequestDelegate)(async context =>
        {
            if (customerProfile is not null && context.Request.Path == "/_uat/customer-profile")
            {
                if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address)) { context.Response.StatusCode = 403; return; }
                context.Response.Headers.CacheControl = "no-store";
                await Results.Json(customerProfile).ExecuteAsync(context); return;
            }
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
                if (context.Request.Path == "/_uat/discord/restrict")
                {
                    factory.Discord.SettingsFailure = new("discord_intake_read_permissions", "Read Message History is missing.",
                        permissionIssue: new(SupportDiscordFixture.Lobby, "customer-support", "channel", ["read_message_history"]));
                    context.Response.StatusCode = 204; return;
                }
                if (context.Request.Path == "/_uat/discord/restore") { factory.Discord.SettingsFailure = null; context.Response.StatusCode = 204; return; }
                if (context.Request.Path == "/_uat/discord/automatic-intake")
                {
                    var now = DateTimeOffset.UtcNow;
                    var id = DiscordSupportIds.EndOfMillisecond(now);
                    const string post = "Account access stopped working after the update.";
                    factory.Discord.Messages[SupportDiscordFixture.Lobby] =
                        [new(id, SupportDiscordFixture.Customer, post, null, false, [], now.UtcDateTime, IntakeText: post)];
                    await factory.ExecuteScopeAsync(scope => scope.ServiceProvider.GetRequiredService<SupportDiscordChannelIntake>().ProcessAsync(default));
                    await factory.TickAsync();
                    var caseId = await factory.ExecuteDbContextAsync(db => db.SupportDiscordTickets.IgnoreQueryFilters().Select(x => x.SupportCaseId).SingleAsync());
                    await Results.Json(new { caseId }).ExecuteAsync(context); return;
                }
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

    private sealed class ControlledIntakeReasoning : IAgentReasoningGateway
    {
        public bool IsConfigured => true;
        public Task<AgentReasoningResult> ReasonAsync(AgentReasoningRequest request, CancellationToken cancellationToken)
        {
            var result = request.CapabilityId == "support.discord_intake"
                ? new JsonObject { ["state"] = "ready", ["decision"] = "support", ["confidence"] = 0.96m }
                : null;
            return Task.FromResult(new AgentReasoningResult(Guid.NewGuid(),
                result is null ? AgentAiRunStatuses.Failed : AgentAiRunStatuses.Completed, "1.0", "Controlled provider response.",
                [], 0.96m, [], [], [], [], StructuredResult: result));
        }

        public Task<AgentReasoningResult?> GetRunAsync(Guid companyId, Guid agentId, Guid runId, CancellationToken cancellationToken) =>
            Task.FromResult<AgentReasoningResult?>(null);
    }
}
