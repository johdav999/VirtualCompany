using System.Net.Http.Json;
using System.Text.Json;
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

public sealed class FinanceFollowUpIntegrationTests
{
    [Fact]
    public async Task Cash_timing_review_creates_one_company_task_and_keeps_source_balance_and_date()
    {
        using var factory = new NativeFinanceToolsFactory();
        var company = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var suffix = company.ToString("N");
        var ownerSubject = $"owner-{suffix}";
        var reviewerSubject = $"reviewer-{suffix}";
        var now = DateTime.UtcNow.Date;
        var vendor = new FinanceCounterparty(Guid.NewGuid(), company, "Supplier", "vendor");
        var bill = new FinanceBill(Guid.NewGuid(), company, vendor.Id, $"Bill-{suffix}", now.AddDays(-1), now.AddDays(1), 130m, "SEK", "open");
        var cash = new FinanceAccount(Guid.NewGuid(), company, "1930", "Cash", "asset", "SEK", 0m, now.AddDays(-30));
        var agent = new Agent(Guid.NewGuid(), company, CoreAgentTemplateIds.Finance, "Finance agent", "Finance Manager",
            "Finance", null, AgentSeniority.Lead, AgentStatus.Active, autonomyLevel: AgentAutonomyLevel.Level2,
            tools: new Dictionary<string, JsonNode?>()
            {
                ["allowed"] = new JsonArray(FinanceCashOverviewAgentToolIds.ReviewFollowUp, FinanceCashOverviewAgentToolIds.CreateFollowUp,
                    FinanceCashOverviewAgentToolIds.ReadFollowUp, FinanceCashOverviewAgentToolIds.UpdateFollowUp),
                ["actions"] = new JsonArray("read", "execute")
            },
            scopes: new Dictionary<string, JsonNode?> { ["read"] = new JsonArray("finance"), ["execute"] = new JsonArray("finance") },
            escalationRules: new Dictionary<string, JsonNode?> { ["escalateTo"] = "finance_approver" });
        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(new Company(company, "Cash workflow"), new Company(foreign, "Separate company"));
            db.Users.AddRange(new User(owner, $"{ownerSubject}@example.com", "Owner", "dev-header", ownerSubject),
                new User(reviewer, $"{reviewerSubject}@example.com", "Reviewer", "dev-header", reviewerSubject));
            db.CompanyMemberships.AddRange(
                new(Guid.NewGuid(), company, owner, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new(Guid.NewGuid(), company, reviewer, CompanyMembershipRole.FinanceApprover, CompanyMembershipStatus.Active));
            db.FinanceCounterparties.Add(vendor);
            db.FinanceBills.Add(bill);
            db.FinanceAccounts.Add(cash);
            db.FinanceBalances.Add(new(Guid.NewGuid(), company, cash.Id, now, 100m, "SEK"));
            var accounting = new AccountingConfiguration(Guid.NewGuid(), company, "SEK", 1, 1,
                AccountingPolicyPackDefaults.CountryNeutralPackKey, AccountingPolicyPackDefaults.CountryNeutralVersion,
                DateOnly.FromDateTime(now.AddDays(-30)), 2, AccountingRoundingModeValues.MidpointToEven, owner, now);
            accounting.SetSetupState(AccountingSetupStateValues.Ready, owner, now);
            db.AccountingConfigurations.Add(accounting);
            db.Agents.Add(agent);
            return Task.CompletedTask;
        });

        using var requestClient = Client(ownerSubject);
        using var reviewClient = Client(reviewerSubject);
        var endpoint = $"/api/companies/{company:D}/agents/{agent.Id:D}/executions";
        var parameters = new Dictionary<string, JsonNode?>
        {
            ["recordId"] = bill.Id.ToString("D"), ["recordType"] = "supplier_bill",
            ["scenarioDate"] = DateOnly.FromDateTime(now.AddDays(4)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
        };
        var requested = await Call(requestClient, FinanceCashOverviewAgentToolIds.ReviewFollowUp, "read", parameters);
        var previewAttempt = await Attempt(requested);
        var preview = Result(previewAttempt);
        Assert.Equal(130m, preview["remainingAmount"]!.GetValue<decimal>());
        Assert.Equal(-30m, preview["comparison"]!["days"]![1]!["baseline"]!.GetValue<decimal>());
        Assert.Equal(100m, preview["comparison"]!["days"]![1]!["scenario"]!.GetValue<decimal>());
        Assert.Equal(0, await TaskCount());

        InternalToolExecutionResponse? foreignState = null;
        await factory.ExecuteScopeAsync(async scope =>
        {
            var contract = scope.ServiceProvider.GetRequiredService<InternalCompanyToolContract>();
            foreignState = await contract.ExecuteAsync(new(FinanceCashOverviewAgentToolIds.ReviewFollowUp,
                new(foreign, agent.Id, Guid.NewGuid(), ToolActionType.Read, "finance", ActorUserId: owner), parameters), default);
        });
        Assert.NotNull(foreignState);
        Assert.False(foreignState.Success);
        Assert.Empty(foreignState.Data);

        parameters["expectedReviewHash"] = preview["reviewHash"]!.DeepClone();
        var pending = await Call(requestClient, FinanceCashOverviewAgentToolIds.CreateFollowUp, "execute", parameters);
        Assert.Equal("awaiting_approval", pending["status"]!.ToString());
        Assert.Equal(0, await TaskCount());
        await ApproveAndRun(pending);
        var created = Result(await Attempt(pending));
        var taskId = created["taskId"]!.GetValue<Guid>();
        Assert.Contains(taskId.ToString("D"), created["href"]!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(agent.Id, created["assignedAgentId"]!.GetValue<Guid>());
        Assert.Equal(1, await TaskCount());

        var read = Result(await Attempt(await Call(requestClient, FinanceCashOverviewAgentToolIds.ReadFollowUp, "read",
            new() { ["taskId"] = taskId.ToString("D") })));
        var completion = await Call(requestClient, FinanceCashOverviewAgentToolIds.UpdateFollowUp, "execute", new()
        {
            ["taskId"] = taskId.ToString("D"), ["action"] = "complete",
            ["expectedUpdatedAt"] = read["updatedAt"]!.DeepClone(), ["completionNote"] = "Reviewed the payment date with the supplier."
        });
        await ApproveAndRun(completion);
        Assert.Equal("completed", Result(await Attempt(completion))["status"]!.ToString());
        var untouched = await factory.ExecuteDbContextAsync(db => db.FinanceBills.IgnoreQueryFilters()
            .SingleAsync(row => row.CompanyId == company && row.Id == bill.Id));
        Assert.Equal(bill.DueUtc, untouched.DueUtc);
        Assert.Equal(bill.PaidAmount, untouched.PaidAmount);
        Assert.Equal(1, await TaskCount());

        HttpClient Client(string subject)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.SubjectHeader, subject);
            client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.EmailHeader, $"{subject}@example.com");
            client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.DisplayNameHeader, subject);
            return client;
        }

        async Task<JsonObject> Call(HttpClient client, string tool, string action, Dictionary<string, JsonNode?> payload)
        {
            using var response = await client.PostAsJsonAsync(endpoint, new ExecuteAgentToolCommand(tool, action, "finance", payload, null, null, null));
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            return JsonNode.Parse(body)!.AsObject();
        }

        async Task ApproveAndRun(JsonObject pendingAttempt)
        {
            var approvalId = pendingAttempt["approvalRequestId"]!.GetValue<Guid>();
            var uri = $"/api/companies/{company:D}/approvals/{approvalId:D}";
            var approval = await reviewClient.GetFromJsonAsync<JsonObject>(uri);
            var stepId = approval!["steps"]![0]!["id"]!.GetValue<Guid>();
            using var confirmed = await reviewClient.PostAsJsonAsync($"{uri}/decisions",
                new { decision = "approve", stepId, comment = "Reviewed the exact Finance follow-up." });
            Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync());
            await factory.ExecuteScopeAsync(async scope =>
            {
                var processor = scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>();
                await processor.DispatchPendingAsync(default);
                await processor.DispatchPendingAsync(default);
            });
        }

        Task<ToolExecutionAttempt> Attempt(JsonObject response) => factory.ExecuteDbContextAsync(db =>
            db.ToolExecutionAttempts.IgnoreQueryFilters().SingleAsync(row =>
                row.CompanyId == company && row.Id == response["executionId"]!.GetValue<Guid>()));

        Task<int> TaskCount() => factory.ExecuteDbContextAsync(db => db.WorkTasks.IgnoreQueryFilters()
            .CountAsync(row => row.CompanyId == company && row.Type == FinanceCashOverviewAgentToolIds.FollowUpTaskType));
    }

    private static JsonObject Result(ToolExecutionAttempt attempt)
    {
        Assert.True(attempt.Status == ToolExecutionStatus.Executed,
            JsonSerializer.Serialize(new { attempt.Status, attempt.DenialReason, attempt.ResultPayload }));
        return attempt.ResultPayload["payload"]!["data"]!["result"]!.AsObject();
    }

    private sealed class NativeFinanceToolsFactory : TestWebApplicationFactory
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
