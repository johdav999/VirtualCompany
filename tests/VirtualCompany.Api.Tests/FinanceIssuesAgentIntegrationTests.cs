using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class FinanceIssuesAgentIntegrationTests
{
    [Fact]
    public async Task Laura_tracks_only_company_issues_and_verifies_resolution_at_the_source()
    {
        using var factory = new NativeToolsFactory();
        var company = new Company(Guid.NewGuid(), "Finance issue company");
        var otherCompany = new Company(Guid.NewGuid(), "Independent company");
        var owner = new User(Guid.NewGuid(), "issue-owner@example.com", "Owner", "dev-header", "issue-owner");
        var reviewer = new User(Guid.NewGuid(), "issue-reviewer@example.com", "Reviewer", "dev-header", "issue-reviewer");
        var now = DateTime.UtcNow;
        var account = new FinanceAccount(Guid.NewGuid(), company.Id, "1930", "Cash", "asset", "SEK", 0m, now);
        var otherAccount = new FinanceAccount(Guid.NewGuid(), otherCompany.Id, "1930", "Cash", "asset", "SEK", 0m, now);
        var bank = new CompanyBankAccount(Guid.NewGuid(), company.Id, account.Id, "Bank", "Test bank", "****0189", "SEK");
        var otherBank = new CompanyBankAccount(Guid.NewGuid(), otherCompany.Id, otherAccount.Id, "Bank", "Test bank", "****0190", "SEK");
        var row = new BankTransaction(Guid.NewGuid(), company.Id, bank.Id, now, now, 123m, "SEK", "Payout", "Customer");
        var foreign = new BankTransaction(Guid.NewGuid(), otherCompany.Id, otherBank.Id, now, now, 456m, "SEK", "Foreign", "Customer");
        var agent = new Agent(Guid.NewGuid(), company.Id, CoreAgentTemplateIds.Finance, "Finance agent", "Finance Manager",
            "Finance", null, AgentSeniority.Lead, AgentStatus.Active, autonomyLevel: AgentAutonomyLevel.Level2,
            tools: new Dictionary<string, JsonNode?>()
            {
                ["allowed"] = new JsonArray(FinanceIssueAgentToolIds.Reads.Concat(FinanceIssueAgentToolIds.Commands)
                    .Select(tool => (JsonNode?)JsonValue.Create(tool)).ToArray()),
                ["actions"] = new JsonArray("read", "execute")
            },
            scopes: new Dictionary<string, JsonNode?> { ["read"] = new JsonArray("finance"), ["execute"] = new JsonArray("finance") },
            escalationRules: new Dictionary<string, JsonNode?> { ["escalateTo"] = "finance_approver" });
        await factory.SeedAsync(db =>
        {
            db.AddRange(company, otherCompany, owner, reviewer, account, otherAccount, bank, otherBank, row, foreign, agent,
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, reviewer.Id, CompanyMembershipRole.FinanceApprover, CompanyMembershipStatus.Active));
            return Task.CompletedTask;
        });

        using var ownerClient = Client(owner);
        using var reviewClient = Client(reviewer);
        var path = $"/api/companies/{company.Id:D}/agents/{agent.Id:D}/executions";
        var queue = Result(await InvokeAsync(FinanceIssueAgentToolIds.List, "read", new()));
        var listed = Assert.Single(queue["items"]!.AsArray())!;
        Assert.Equal(row.Id, listed["sourceId"]!.GetValue<Guid>());
        Assert.Contains(row.Id.ToString("D"), listed["sourceHref"]!.ToString());

        var foreignResult = await InvokeAsync(FinanceIssueAgentToolIds.Inspect, "read", new()
        {
            ["kind"] = FinanceIssueKinds.UnmatchedEntry, ["sourceId"] = JsonValue.Create(foreign.Id)
        });
        Assert.Equal("failed", foreignResult["status"]!.ToString());

        var pending = await InvokeAsync(FinanceIssueAgentToolIds.Track, "execute", new()
        {
            ["kind"] = FinanceIssueKinds.UnmatchedEntry, ["sourceId"] = JsonValue.Create(row.Id),
            ["expectedEvidenceHash"] = listed["evidenceHash"]!.DeepClone()
        });
        Assert.Equal("awaiting_approval", pending["status"]!.ToString());
        Assert.Equal(0, await TaskCountAsync());
        var recorded = Result(await ApproveAsync(pending));
        var taskId = recorded["taskId"]!.GetValue<Guid>();
        Assert.False(recorded["resolutionVerified"]!.GetValue<bool>());
        Assert.Equal("Finance agent", recorded["owner"]!.ToString());
        Assert.Equal(1, await TaskCountAsync());

        var premature = await UpdateAsync(recorded);
        Assert.Equal("failed", (await ApproveAsync(premature))["status"]!.ToString());
        await factory.SeedAsync(async db =>
        {
            var source = await db.BankTransactions.IgnoreQueryFilters()
                .SingleAsync(item => item.CompanyId == company.Id && item.Id == row.Id);
            source.ApplyReconciliation(Math.Abs(source.Amount), now.AddMinutes(1));
        });

        var checkedSource = Result(await InvokeAsync(FinanceIssueAgentToolIds.Inspect, "read",
            new() { ["taskId"] = JsonValue.Create(taskId) }));
        Assert.True(checkedSource["resolutionVerified"]!.GetValue<bool>());
        Assert.Equal("completed", Result(await ApproveAsync(await UpdateAsync(checkedSource)))["taskStatus"]!.ToString());
        Assert.Equal(1, await TaskCountAsync());

        Task<JsonObject> UpdateAsync(JsonNode evidence) => InvokeAsync(FinanceIssueAgentToolIds.Update, "execute", new()
        {
            ["taskId"] = JsonValue.Create(taskId), ["action"] = "complete", ["decisionNote"] = "Matched to the confirmed bank entry.",
            ["expectedEvidenceHash"] = evidence["evidenceHash"]!.DeepClone(), ["expectedUpdatedAt"] = evidence["taskUpdatedAt"]!.DeepClone()
        });

        Task<int> TaskCountAsync() => factory.ExecuteDbContextAsync(db => db.WorkTasks.IgnoreQueryFilters()
            .CountAsync(task => task.CompanyId == company.Id && task.Type == FinanceIssueAgentToolIds.WorkType));

        HttpClient Client(User user)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.SubjectHeader, user.AuthSubject);
            client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.EmailHeader, user.Email);
            client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.DisplayNameHeader, user.DisplayName);
            return client;
        }

        async Task<JsonObject> InvokeAsync(string tool, string action, Dictionary<string, JsonNode?> args)
        {
            using var response = await ownerClient.PostAsJsonAsync(path, new ExecuteAgentToolCommand(tool, action, "finance", args, null, null, null));
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            var execution = JsonNode.Parse(body)!.AsObject();
            return execution["status"]?.ToString() == "executed"
                ? await ReadAttemptAsync(execution)
                : execution;
        }

        async Task<JsonObject> ApproveAsync(JsonObject pendingResult)
        {
            var approvalId = pendingResult["approvalRequestId"]!.GetValue<Guid>();
            var endpoint = $"/api/companies/{company.Id:D}/approvals/{approvalId:D}";
            var review = await reviewClient.GetFromJsonAsync<JsonObject>(endpoint);
            using var response = await reviewClient.PostAsJsonAsync($"{endpoint}/decisions", new
            {
                decision = "approve", stepId = review!["steps"]![0]!["id"]!.GetValue<Guid>(), comment = "Reviewed the source evidence."
            });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            await factory.ExecuteScopeAsync(async scope =>
            {
                var processor = scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>();
                await processor.DispatchPendingAsync(default);
            });
            return await ReadAttemptAsync(pendingResult);
        }

        async Task<JsonObject> ReadAttemptAsync(JsonObject execution)
        {
            var id = execution["executionId"]!.GetValue<Guid>();
            var attempt = await factory.ExecuteDbContextAsync(db => db.ToolExecutionAttempts.IgnoreQueryFilters()
                .SingleAsync(item => item.CompanyId == company.Id && item.Id == id));
            return new JsonObject
            {
                ["status"] = attempt.Status.ToStorageValue(),
                ["resultPayload"] = new JsonObject(attempt.ResultPayload.Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone())))
            };
        }
    }

    private static JsonObject Result(JsonObject response)
    {
        Assert.True(response["status"]?.ToString() == "executed", response.ToJsonString());
        return response["resultPayload"]!["payload"]!["data"]!["result"]!.AsObject();
    }

    private sealed class NativeToolsFactory : TestWebApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IInternalCompanyToolContract>();
                services.AddScoped<IInternalCompanyToolContract, TaskDraftToolAdapter>();
            });
        }
    }
}
