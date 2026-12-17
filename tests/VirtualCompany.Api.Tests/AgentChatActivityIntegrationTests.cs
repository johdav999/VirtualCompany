using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Companies;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class AgentChatActivityIntegrationTests : IDisposable
{
    private readonly ActivityFactory factory = new();

    [Fact]
    public async Task Autonomous_activity_uses_durable_work_and_respects_company_and_department_access()
    {
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var otherAgentId = Guid.NewGuid();
        var owner = new User(Guid.NewGuid(), "chat-activity-owner@example.com", "Owner", "dev-header", "chat-activity-owner");
        var employee = new User(Guid.NewGuid(), "chat-activity-member@example.com", "Member", "dev-header", "chat-activity-member");
        var task = new WorkTask(Guid.NewGuid(), companyId, "finance.invoice_review", "Review invoice 2", null,
            WorkTaskPriority.High, agentId, null, "agent", agentId, sourceType: WorkTaskSourceTypes.Agent,
            status: WorkTaskStatus.InProgress);
        var oldNarrationIdentity = FormattableString.Invariant(
            $"{companyId:N}/{agentId:N}/task:{task.Id:N}/{TodayAgentStates.Working}/{task.UpdatedUtc.Ticks}");
        var oldNarrationKey = $"agent-chat-activity:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldNarrationIdentity)))}";
        var oldNarration = new AgentOrchestrationRun(companyId, agentId, null, "agent_chat_activity_narration",
            "1", "1", "1", oldNarrationKey);
        oldNarration.Complete(AgentAiRunStatuses.Completed, "fixture", "fixture", 1,
            "Po punoj rishikimin e faturës 2. Ky punim është në proces.", "{}", "[]", null, null, 0);
        var run = new AgentOrchestrationRun(companyId, agentId, null, AgentCapabilityIds.FinanceOperatingCadence,
            "1", "1", "1", "autonomous-cadence");
        run.Complete(AgentAiRunStatuses.Completed, "fixture", "fixture", 1, "Restricted result", "{}", "[]", null, null, 0);

        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(new Company(companyId, "Chat Company"), new Company(otherCompanyId, "Another Chat Company"));
            db.Users.AddRange(owner, employee);
            db.CompanyMemberships.AddRange(
                new CompanyMembership(Guid.NewGuid(), companyId, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), companyId, employee.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            db.Agents.AddRange(
                new Agent(agentId, companyId, "finance", "Finley", "Finance", "Finance", null, AgentSeniority.Lead, AgentStatus.Active),
                new Agent(otherAgentId, otherCompanyId, "finance", "Other Finley", "Finance", "Finance", null, AgentSeniority.Lead, AgentStatus.Active));
            db.WorkTasks.AddRange(
                task,
                new WorkTask(Guid.NewGuid(), otherCompanyId, "finance.close", "Other company close", null, WorkTaskPriority.High,
                    otherAgentId, null, "agent", otherAgentId, sourceType: WorkTaskSourceTypes.Agent, status: WorkTaskStatus.Completed));
            db.AgentOrchestrationRuns.AddRange(run, oldNarration,
                new AgentOrchestrationRun(companyId, agentId, owner.Id, "private_interactive",
                    "1", "1", "1", "private-run"));
            return Task.CompletedTask;
        });

        using var ownerClient = CreateClient("chat-activity-owner");
        using var employeeClient = CreateClient("chat-activity-member");
        var url = $"/api/companies/{companyId:D}/agent-chat/activity";

        var activity = Assert.IsType<AgentChatActivityDto[]>(await ownerClient.GetFromJsonAsync<AgentChatActivityDto[]>(url));
        var taskUpdate = Assert.Single(activity);
        Assert.Equal($"task:{task.Id:N}", taskUpdate.Id);
        Assert.Equal(agentId, taskUpdate.AgentId);
        Assert.Contains(companyId.ToString("D"), taskUpdate.WorkUrl);
        Assert.Equal(DateTimeKind.Utc, taskUpdate.OccurredAt.Kind);
        Assert.Equal(TodayAgentStates.Working, taskUpdate.Status);
        Assert.Equal("I’m working on “Review invoice 2”.", taskUpdate.Body);
        Assert.Empty((await employeeClient.GetFromJsonAsync<AgentChatActivityDto[]>(url))!);
        using var crossCompany = await ownerClient.GetAsync($"/api/companies/{otherCompanyId:D}/agent-chat/activity");
        Assert.Equal(HttpStatusCode.Forbidden, crossCompany.StatusCode);

        var refreshed = (await ownerClient.GetFromJsonAsync<AgentChatActivityDto[]>(url))!;
        Assert.Equal(activity, refreshed);

        foreach (var (culture, body) in new[]
        {
            ("es-ES", "Estoy trabajando en «Review invoice 2»."),
            ("fr-FR", "Je travaille sur « Review invoice 2 »."),
            ("sv-SE", "Jag arbetar med ”Review invoice 2”.")
        })
        {
            ownerClient.DefaultRequestHeaders.AcceptLanguage.Clear();
            ownerClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd(culture);
            var localized = Assert.Single((await ownerClient.GetFromJsonAsync<AgentChatActivityDto[]>(url))!);
            Assert.Equal(taskUpdate with { Body = body }, localized);
        }
        Assert.Empty(factory.Provider.Requests);

        await factory.SeedAsync(async db =>
        {
            var stored = await db.WorkTasks.IgnoreQueryFilters().SingleAsync(item => item.CompanyId == companyId && item.Id == task.Id);
            stored.UpdateStatus(WorkTaskStatus.Completed);
        });
        var completed = Assert.Single((await ownerClient.GetFromJsonAsync<AgentChatActivityDto[]>(url))!);
        Assert.Equal(taskUpdate.Id, completed.Id);
        Assert.Equal(TodayAgentStates.Completed, completed.Status);
        Assert.Equal("Uppgiften ”Review invoice 2” är markerad som slutförd.", completed.Body);
    }

    [Fact]
    public async Task Repeated_mailbox_classifications_and_scheduled_analyses_do_not_appear_as_work()
    {
        var companyId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var owner = new User(Guid.NewGuid(), "review-owner@example.com", "Owner", "dev-header", "review-owner");
        var task = new WorkTask(Guid.NewGuid(), companyId, "support.case_review", "Review the case backlog",
            null, WorkTaskPriority.Normal, agentId, null, "agent", agentId, sourceType: WorkTaskSourceTypes.Agent);
        task.UpdateStatus(WorkTaskStatus.Completed);
        var scan = new WorkTask(Guid.NewGuid(), companyId, MailboxInboxScanCorrelation.TaskType, "Scan Gmail inbox for supplier bills",
            null, WorkTaskPriority.Normal, agentId, null, "agent", agentId, sourceType: WorkTaskSourceTypes.Agent);
        scan.UpdateStatus(WorkTaskStatus.Completed);
        var classifications = Enumerable.Range(0, 60).Select(index =>
        {
            var run = new AgentOrchestrationRun(companyId, agentId, null, AgentCapabilityIds.SupportTriageAnalysis,
                "1", "mailbox", "1", $"classification-{index}");
            run.Complete(index % 2 == 0 ? AgentAiRunStatuses.NeedsReview : AgentAiRunStatuses.Completed,
                "fixture", "fixture", 0.9m, "Classified an inbound message", """{"action":"ignore"}""", "[]", null, null, 0);
            return run;
        }).ToArray();
        var cadence = new AgentOrchestrationRun(companyId, agentId, null, AgentCapabilityIds.SupportOperatingCadence,
            "1", "support-role-v1:daily", "1", "scheduled-review");
        cadence.Complete(AgentAiRunStatuses.NeedsReview, "fixture", "fixture", 0.9m,
            "Consider reviewing a case", """{"nextActions":[{"title":"Review a case","actionType":"recommend"}]}""",
            """["support-case:fixture"]""", null, null, 0);
        await factory.SeedAsync(db =>
        {
            db.Companies.Add(new Company(companyId, "Support Review Company"));
            db.Users.Add(owner);
            db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), companyId, owner.Id,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            db.Agents.Add(new Agent(agentId, companyId, "support", "Ben", "Support Manager", "Support", null,
                AgentSeniority.Lead, AgentStatus.Active));
            db.AgentOrchestrationRuns.AddRange(classifications);
            db.AgentOrchestrationRuns.Add(cadence);
            db.WorkTasks.AddRange(task, scan, new WorkTask(Guid.NewGuid(), companyId, "support.case_review", "Queued case review",
                null, WorkTaskPriority.Normal, agentId, null, "agent", agentId, sourceType: WorkTaskSourceTypes.Agent));
            return Task.CompletedTask;
        });

        using var client = CreateClient("review-owner");
        var url = $"/api/companies/{companyId:D}/agent-chat/activity";
        var finished = Assert.Single((await client.GetFromJsonAsync<AgentChatActivityDto[]>(url))!);
        Assert.Equal($"task:{task.Id:N}", finished.Id);
        Assert.Equal(TodayAgentStates.Completed, finished.Status);
        Assert.Equal("The task “Review the case backlog” is marked complete.", finished.Body);
        Assert.Equal($"/agents/work/task/{task.Id:D}?companyId={companyId:D}", finished.WorkUrl);
        Assert.Equal(finished, Assert.Single((await client.GetFromJsonAsync<AgentChatActivityDto[]>(url))!));
        Assert.Empty(factory.Provider.Requests);

        client.DefaultRequestHeaders.AcceptLanguage.Clear();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("sv-SE");
        var localized = Assert.Single((await client.GetFromJsonAsync<AgentChatActivityDto[]>(url))!);
        Assert.Equal(finished.Id, localized.Id);
        Assert.Equal("Uppgiften ”Review the case backlog” är markerad som slutförd.", localized.Body);
    }

    [Fact]
    public async Task Finance_execution_is_shown_once_and_no_effect_is_not_reported_as_completion()
    {
        var companyId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var owner = new User(Guid.NewGuid(), "finance-activity-owner@example.com", "Owner", "dev-header", "finance-activity-owner");
        var task = new WorkTask(Guid.NewGuid(), companyId, "finance.close", "Post the reviewed close",
            null, WorkTaskPriority.Normal, agentId, null, "agent", agentId);
        task.UpdateStatus(WorkTaskStatus.Completed);
        var now = DateTime.UtcNow;
        var hash = new string('a', 64);
        var grant = new FinanceAutonomyGrant(Guid.NewGuid(), companyId, agentId, FinanceAgentCoverageCapabilityIds.DailyCash, now);
        var version = new FinanceAutonomyGrantVersion(Guid.NewGuid(), companyId, grant.Id, grant.ReserveNextVersion(now),
            FinanceAutonomyLevel.ScheduledBoundedExecute, [FinanceAutonomyTriggers.Schedule], ["execute"],
            ["test_tool"], 10, null, 2, null, "UTC", "00:00", "23:59", 60, "no_confirmation", "owner",
            now.AddMinutes(-1), now.AddDays(1), "catalogue-v1", hash, "authority-v1", hash, owner.Id, now, false);

        FinanceAutonomyRun CompletedRun(string key, Guid? taskId, bool effect)
        {
            var run = new FinanceAutonomyRun(Guid.NewGuid(), companyId, agentId, grant.CapabilityId, grant.Id, version.Id, 1,
                FinanceAutonomyTriggers.Schedule, key, now, now.AddHours(1), null, null, key, key, key,
                "{}", hash, now, "{}", hash, "v1", "{}", hash, "policy-v1", "catalogue-v1", "authority-v1", hash,
                null, taskId, null, null, null, null, now);
            run.Transition(FinanceAutonomyRunStatus.Validating, "validated", null, now);
            run.Transition(FinanceAutonomyRunStatus.Running, "started", null, now);
            if (effect)
                run.MarkCompletedEffect(now);
            run.Transition(FinanceAutonomyRunStatus.Completed, "complete",
                effect ? "The authorized finance action was recorded." : "The check found nothing to process.", now);
            return run;
        }

        var standalone = CompletedRun("standalone", null, true);
        await factory.SeedAsync(db =>
        {
            db.Companies.Add(new Company(companyId, "Finance Activity Company"));
            db.Users.Add(owner);
            db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), companyId, owner.Id,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            db.Agents.Add(new Agent(agentId, companyId, "finance", "Finley", "Finance Manager", "Finance", null,
                AgentSeniority.Lead, AgentStatus.Active));
            db.AddRange(task, grant, version, standalone, CompletedRun("linked", task.Id, true), CompletedRun("no-effect", null, false));
            return Task.CompletedTask;
        });

        using var client = CreateClient("finance-activity-owner");
        var activity = (await client.GetFromJsonAsync<AgentChatActivityDto[]>($"/api/companies/{companyId:D}/agent-chat/activity"))!;
        Assert.Equal(2, activity.Length);
        Assert.Contains(activity, update => update.Id == $"task:{task.Id:N}");
        var runUpdate = Assert.Single(activity, update => update.Id == $"finance-run:{standalone.Id:N}");
        Assert.Equal(TodayAgentStates.Completed, runUpdate.Status);
        Assert.Equal("A completed action was recorded for “Cash position review”.", runUpdate.Body);
    }

    private HttpClient CreateClient(string subject)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.SubjectHeader, subject);
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.EmailHeader, $"{subject}@example.com");
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.DisplayNameHeader, subject);
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        return client;
    }

    public void Dispose() => factory.Dispose();

    private sealed class ActivityFactory : TestWebApplicationFactory
    {
        public OpenAiFixture Provider { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.PostConfigure<SharedAgentAiOptions>(options =>
                {
                    options.Enabled = true;
                    options.ApiKey = "fixture";
                });
                services.AddHttpClient(SharedAgentReasoningGateway.ClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => Provider);
            });
        }
    }

    private sealed class OpenAiFixture : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/v1/chat/completions", request.RequestUri!.AbsolutePath);
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            const string providerResult = """{"resultVersion":"1","summary":"Jag ser över bokslutet.","confidence":1}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = providerResult } } } })
            };
        }
    }
}
