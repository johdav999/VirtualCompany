using System.Text.Json.Nodes;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class SharedAgentChatFinanceWorkflowTests
{
    [Fact]
    public void Report_status_uses_the_retained_run_and_only_links_its_company()
    {
        var companyId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var path = $"/finance/reports?companyId={companyId:D}&runId={runId:D}";
        var attempt = new ToolExecutionAttempt(Guid.NewGuid(), companyId, Guid.NewGuid(), ReportAgentToolIds.ReadRun,
            ToolActionType.Read, "finance");
        var metadata = new JsonObject { ["runId"] = runId.ToString("D"), ["status"] = "queued", ["url"] = path };
        attempt.MarkExecuted(null, new Dictionary<string, JsonNode?>()
        {
            ["payload"] = new JsonObject { ["data"] = new JsonObject { ["report"] = new JsonObject() } },
            ["metadata"] = metadata
        });

        var record = SharedAgentChatTools.ReadFinanceWorkflowRecord(attempt);
        Assert.Equal(runId, record!.Value.Id);
        Assert.Equal(FinancePlanningReferenceTypes.ReportRun, record.Value.RecordType);
        var reply = SharedAgentChatTools.RenderFinanceWorkflow(attempt, swedish: false, statusOnly: true);
        Assert.Contains("queued", reply, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(path, reply, StringComparison.Ordinal);

        var wrongCompany = Guid.NewGuid();
        metadata["url"] = $"/finance/reports?companyId={wrongCompany:D}&runId={runId:D}";
        metadata["status"] = "completed";
        attempt.MarkExecuted(null, new Dictionary<string, JsonNode?>()
        {
            ["payload"] = new JsonObject { ["data"] = new JsonObject { ["report"] = new JsonObject() } },
            ["metadata"] = metadata
        });
        Assert.Null(SharedAgentChatTools.RenderFinanceWorkflow(attempt, swedish: false));
        var completed = SharedAgentChatTools.RenderFinanceWorkflow(attempt, swedish: true, statusOnly: true);
        Assert.Contains("klar", completed, StringComparison.Ordinal);
        Assert.DoesNotContain(wrongCompany.ToString("D"), completed, StringComparison.Ordinal);
    }

    [Fact]
    public void Workflow_follow_up_requires_one_record_from_the_immediately_previous_turn()
    {
        var agentId = Guid.NewGuid();
        var latest = new SharedAgentChatRecordSet(Guid.NewGuid(), agentId, "finance", FinancePlanningReferenceTypes.SupplierBillInbox,
            "Read the supplier bill", [Guid.NewGuid()], DateTime.UtcNow, IsFromPreviousQuestion: true, FinanceWorkflow: new());
        var older = latest with { Id = Guid.NewGuid(), RecordIds = [Guid.NewGuid()], IsFromPreviousQuestion = false };
        Assert.Equal(latest, SharedAgentChatTools.PreviousFinanceWorkflow("Approve it because the supplier reference matches.", [older, latest]));
        Assert.Null(SharedAgentChatTools.PreviousFinanceWorkflow("What is its status?", [older]));
        Assert.Null(SharedAgentChatTools.PreviousFinanceWorkflow("What is its status?", [latest, latest with { Id = Guid.NewGuid() }]));
        Assert.Null(SharedAgentChatTools.PreviousFinanceWorkflow("Show all supplier bills", [latest]));
    }
}
