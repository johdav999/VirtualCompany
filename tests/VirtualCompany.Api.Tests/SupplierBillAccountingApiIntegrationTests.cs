using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Chat;
using VirtualCompany.Shared.Contracts.Finance;

namespace VirtualCompany.Api.Tests;

public sealed class SupplierBillAccountingApiIntegrationTests : IDisposable
{
    private readonly TestWebApplicationFactory _factory = new SupplierBillAccountingFactory();
    public void Dispose() => _factory.Dispose();

    private sealed class SupplierBillAccountingFactory : TestWebApplicationFactory
    {
        internal SourcePdfFixture Pdf { get; } = new();
        internal IAgentReasoningGateway? Gateway { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                if (Gateway is { } gateway)
                {
                    services.RemoveAll<IAgentReasoningGateway>();
                    services.AddSingleton(gateway);
                }
                services.RemoveAll<IInternalCompanyToolContract>();
                services.AddScoped<IInternalCompanyToolContract, TaskDraftToolAdapter>();
                services.RemoveAll<IMailboxProviderRegistry>();
                services.AddSingleton<IMailboxProviderRegistry>(Pdf);
                services.RemoveAll<IMailboxOAuthAccessTokenLeaseService>();
                services.AddSingleton<IMailboxOAuthAccessTokenLeaseService>(Pdf);
                services.RemoveAll<ICompanyDocumentStorage>();
                services.AddSingleton<ICompanyDocumentStorage>(Pdf);
                services.RemoveAll<ITrustedCompanyDocumentIngestionService>();
                services.AddScoped<ITrustedCompanyDocumentIngestionService>(scope =>
                    new SourcePdfScanner(scope.GetRequiredService<VirtualCompanyDbContext>(), Pdf));
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Agent_posting_requires_supervision_and_uses_the_approved_native_bill_version(bool testCompany)
    {
        var seed = await SeedAsync(testCompany: testCompany);
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        var agent = new Agent(Guid.NewGuid(), seed.CompanyId, CoreAgentTemplateIds.Finance, "Laura", "Finance Manager",
            "Finance", null, AgentSeniority.Lead, AgentStatus.Active, autonomyLevel: AgentAutonomyLevel.Level2,
            tools: new Dictionary<string, JsonNode?>
            {
                ["allowed"] = new JsonArray(SupplierBillAccountingAgentToolIds.PostApproved),
                ["actions"] = new JsonArray("execute")
            },
            scopes: new Dictionary<string, JsonNode?> { ["execute"] = new JsonArray("finance") },
            escalationRules: new Dictionary<string, JsonNode?> { ["escalateTo"] = "finance_approver" });
        await _factory.SeedAsync(db =>
        {
            db.Agents.Add(agent);
            return Task.CompletedTask;
        });

        var postingPath = $"/api/companies/{seed.CompanyId:D}/agents/{agent.Id:D}/executions";
        await AssertPostingBlockedAsync(1);
        var version = await SubmitAndApproveAsync(seed, owner, approver, "approved-agent-post");
        await AssertPostingBlockedAsync(version + 1);
        var command = PostingCommand(version);
        using var queued = await owner.PostAsJsonAsync(postingPath, command);
        var queuedBody = await queued.Content.ReadAsStringAsync();
        Assert.True(queued.IsSuccessStatusCode, queuedBody);
        var result = JsonNode.Parse(queuedBody)!;
        Assert.True(result["status"]!.GetValue<string>() == "awaiting_approval", queuedBody);
        var approvalId = result["approvalRequestId"]!.GetValue<Guid>();
        var executionId = result["executionId"]!.GetValue<Guid>();
        var billPath = $"/internal/companies/{seed.CompanyId:D}/finance/bills/{seed.BillId:D}";
        var bill = (await approver.GetFromJsonAsync<JsonObject>(billPath))!;
        Assert.Equal(approvalId, bill["postingApproval"]!["id"]!.GetValue<Guid>());
        Assert.True(bill["postingApproval"]!["isCurrent"]!.GetValue<bool>());
        Assert.NotEqual(approvalId, bill["accounting"]!["approval"]!["id"]!.GetValue<Guid>());
        var otherBillId = Guid.NewGuid();
        await _factory.SeedAsync(db =>
        {
            var date = new DateTime(2026, 8, 20, 8, 0, 0, DateTimeKind.Utc);
            db.FinanceBills.Add(new FinanceBill(otherBillId, seed.CompanyId, seed.SupplierId, "BILL-OTHER",
                date, date.AddDays(30), 100m, "USD", "approved", null, date, date));
            return Task.CompletedTask;
        });
        var unrelated = (await approver.GetFromJsonAsync<JsonObject>(
            $"/internal/companies/{seed.CompanyId:D}/finance/bills/{otherBillId:D}?postingApprovalId={approvalId:D}"))!;
        Assert.Null(unrelated["postingApproval"]);
        await AssertPostingRequestReusedAsync();
        var chatPath = $"/api/companies/{seed.CompanyId:D}/agent-chat";
        const string followUp = "approve and post it";
        using var submitted = await owner.PostAsJsonAsync(chatPath, new SendSharedAgentChatMessageCommand(followUp, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        var submission = (await submitted.Content.ReadFromJsonAsync<SharedAgentChatSubmission>())!;
        var chat = (await owner.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath))!;
        var question = Assert.Single(chat.Messages, message => message.Body == followUp);
        Assert.True(SharedAgentChatTools.IsSupplierBillPostingFollowUp(followUp));
        await _factory.ExecuteScopeAsync(async scope =>
        {
            // Replay the grounded tool request without using an external model.
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(seed.CompanyId);
            await scope.ServiceProvider.GetRequiredService<CompanyAgentToolExecutionService>()
                .ExecuteSharedChatToolAsync(seed.CompanyId, agent.Id, question.Id, command, default);
            await scope.ServiceProvider.GetRequiredService<ISharedAgentChatReplyDispatcher>()
                .DispatchAsync(new(seed.CompanyId, question.Id, agent.Id, "en-US"), default);
        });
        var pendingReply = await ReadChatReplyAsync();
        Assert.Equal(approvalId, pendingReply.ApprovalId);
        Assert.Equal(seed.BillId, pendingReply.PostingApprovalBillId);
        Assert.Contains("awaiting approval", pendingReply.Body);
        var approvalPath = $"/api/companies/{seed.CompanyId:D}/approvals/{approvalId:D}";
        var approval = (await approver.GetFromJsonAsync<JsonObject>(approvalPath))!;
        var stepId = approval["steps"]![0]!["id"]!.GetValue<Guid>();
        Assert.Contains(approval["review"]!["evidence"]!.AsArray(), item =>
            item?["href"]?.ToString() == $"/finance/supplier-bills/{seed.BillId:D}?companyId={seed.CompanyId:D}&postingApprovalId={approvalId:D}#supplier-bill-posting-approval");

        Assert.Equal(0, await CountPostedBillsAsync());
        using var confirmed = await approver.PostAsJsonAsync($"{approvalPath}/decisions",
            new { decision = "approve", stepId, comment = "Reviewed the exact accounting entry." });
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync());
        await AssertPostingRequestReusedAsync();
        Assert.Equal(0, await CountPostedBillsAsync());
        await _factory.ExecuteScopeAsync(async scope =>
        {
            var processor = scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>();
            await processor.DispatchPendingAsync(default);
            await processor.DispatchPendingAsync(default);
        });
        var attempt = await _factory.ExecuteDbContextAsync(db => db.ToolExecutionAttempts.IgnoreQueryFilters()
            .SingleAsync(entry => entry.CompanyId == seed.CompanyId && entry.Id == executionId));
        Assert.True(attempt.Status == ToolExecutionStatus.Executed,
            JsonSerializer.Serialize(new { attempt.Status, attempt.DenialReason, attempt.ResultPayload }));
        Assert.Equal(1, await CountPostedBillsAsync());
        var postedBill = (await approver.GetFromJsonAsync<JsonObject>($"{billPath}?postingApprovalId={approvalId:D}"))!;
        Assert.Equal(approvalId, postedBill["postingApproval"]!["id"]!.GetValue<Guid>());
        Assert.False(postedBill["postingApproval"]!["isCurrent"]!.GetValue<bool>());
        var postingActor = postedBill["completionActors"]![SupplierBillProgressKeys.LedgerPosting]!;
        Assert.Equal("agent", postingActor["kind"]!.GetValue<string>());
        Assert.Equal(agent.DisplayName, postingActor["displayName"]!.GetValue<string>());
        var postedReply = await ReadChatReplyAsync();
        Assert.Null(postedReply.ApprovalId);
        Assert.Contains("The supplier bill is posted.", postedReply.Body);

        ExecuteAgentToolCommand PostingCommand(long versionToPost) =>
            new(SupplierBillAccountingAgentToolIds.PostApproved, "execute", "finance",
                new() { ["billId"] = JsonValue.Create(seed.BillId), ["expectedVersion"] = JsonValue.Create(versionToPost) },
                null, null, null);

        async Task AssertPostingBlockedAsync(long versionToPost)
        {
            using var response = await owner.PostAsJsonAsync(postingPath, PostingCommand(versionToPost));
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            var result = JsonNode.Parse(body)!;
            Assert.Equal("failed", result["status"]?.GetValue<string>());
            Assert.Null(result["approvalRequestId"]);
            Assert.Equal(SupplierBillAccountingReasonCodes.ApprovalRequired, result["executionResult"]?["errorCode"]?.GetValue<string>());
            Assert.Equal(0, await _factory.ExecuteDbContextAsync(db => db.ApprovalRequests.IgnoreQueryFilters()
                .CountAsync(entry => entry.CompanyId == seed.CompanyId && entry.ToolName == SupplierBillAccountingAgentToolIds.PostApproved)));
        }

        async Task<SharedAgentChatMessageDto> ReadChatReplyAsync()
        {
            var page = (await owner.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath))!;
            return Assert.Single(page.Messages, message => message.Id == submission.ReplyId);
        }

        async Task AssertPostingRequestReusedAsync()
        {
            using var retry = await owner.PostAsJsonAsync($"/api/companies/{seed.CompanyId:D}/agents/{agent.Id:D}/executions", command);
            var body = await retry.Content.ReadAsStringAsync();
            Assert.True(retry.IsSuccessStatusCode, body);
            var repeated = JsonNode.Parse(body)!;
            Assert.Equal(approvalId, repeated["approvalRequestId"]!.GetValue<Guid>());
            Assert.Equal(executionId, repeated["executionId"]!.GetValue<Guid>());
            Assert.Equal(1, await _factory.ExecuteDbContextAsync(db => db.ApprovalRequests.IgnoreQueryFilters()
                .CountAsync(entry => entry.CompanyId == seed.CompanyId && entry.ToolName == command.ToolName)));
        }

        Task<int> CountPostedBillsAsync() => _factory.ExecuteDbContextAsync(db => db.LedgerEntries.IgnoreQueryFilters()
            .CountAsync(entry => entry.CompanyId == seed.CompanyId && entry.SourceType == "supplier_bill"));
    }

    [Theory]
    [InlineData("post {0} for accounting", false)]
    [InlineData("Kan du bokföra {0} i huvudboken?", false)]
    [InlineData("Please book {0} to the ledger.", true)]
    public async Task Chat_resolves_a_named_supplier_bill_without_a_prior_status_turn(string template, bool shortenedReference)
    {
        var reference = $"QA-{Guid.NewGuid():N}-10";
        var message = string.Format(template, reference);
        var agentId = Guid.NewGuid();
        ((SupplierBillAccountingFactory)_factory).Gateway =
            new PostingPlanGateway(agentId, message, shortenedReference ? reference[..^1] : reference);
        var seed = await SeedAsync(billReference: reference);
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        await _factory.SeedAsync(db =>
        {
            db.Agents.Add(new Agent(agentId, seed.CompanyId, CoreAgentTemplateIds.Finance, "Laura", "Finance Manager",
                "Finance", null, AgentSeniority.Lead, AgentStatus.Active, autonomyLevel: AgentAutonomyLevel.Level2,
                tools: new Dictionary<string, JsonNode?>()
                {
                    ["allowed"] = new JsonArray("resolve_finance_agent_query", SupplierBillAccountingAgentToolIds.ReadPostingState,
                        SupplierBillAccountingAgentToolIds.PostApproved),
                    ["actions"] = new JsonArray("read", "execute")
                },
                scopes: new Dictionary<string, JsonNode?> { ["read"] = new JsonArray("finance"), ["execute"] = new JsonArray("finance") },
                escalationRules: new Dictionary<string, JsonNode?> { ["escalateTo"] = "finance_approver" }));
            return Task.CompletedTask;
        });
        var version = await SubmitAndApproveAsync(seed, owner, approver, "approved-named-bill");
        var chatPath = $"/api/companies/{seed.CompanyId:D}/agent-chat";
        using var response = await owner.PostAsJsonAsync(chatPath, new SendSharedAgentChatMessageCommand(message, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var submitted = (await response.Content.ReadFromJsonAsync<SharedAgentChatSubmission>())!;
        var page = (await owner.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath))!;
        var question = Assert.Single(page.Messages, item => item.Body == message);
        await _factory.ExecuteScopeAsync(async scope =>
        {
            using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(seed.CompanyId);
            await scope.ServiceProvider.GetRequiredService<ISharedAgentChatReplyDispatcher>()
                .DispatchAsync(new(seed.CompanyId, question.Id, agentId, "en-US"), default);
        });

        page = (await owner.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath))!;
        var reply = Assert.Single(page.Messages, item => item.Id == submitted.ReplyId);
        var postingAttempts = await _factory.ExecuteDbContextAsync(db => db.ToolExecutionAttempts.IgnoreQueryFilters()
            .Where(item => item.CompanyId == seed.CompanyId && item.ToolName == SupplierBillAccountingAgentToolIds.PostApproved)
            .ToListAsync());
        Assert.Equal(0, await _factory.ExecuteDbContextAsync(db => db.LedgerEntries.IgnoreQueryFilters()
            .CountAsync(item => item.CompanyId == seed.CompanyId && item.SourceType == "supplier_bill")));
        if (shortenedReference)
        {
            Assert.Empty(postingAttempts);
            Assert.Null(reply.ApprovalId);
            Assert.Contains("exact bill reference", reply.Body);
            return;
        }

        var posting = Assert.Single(postingAttempts);
        Assert.True(reply.ApprovalId.HasValue, reply.Body);
        Assert.Equal(ToolExecutionStatus.AwaitingApproval, posting.Status);
        Assert.Equal(seed.BillId, Guid.Parse(posting.RequestPayload["billId"]!.ToString()));
        Assert.Equal(version, posting.RequestPayload["expectedVersion"]!.GetValue<long>());
    }

    private sealed class PostingPlanGateway(Guid agentId, string message, string plannedReference) : IAgentReasoningGateway
    {
        public bool IsConfigured => true;

        public Task<AgentReasoningResult> ReasonAsync(AgentReasoningRequest request, CancellationToken cancellationToken)
        {
            var output = new JsonObject { ["state"] = "ready" };
            if (request.CapabilityId == SharedAgentChatTurn.RouteCapability)
            {
                output["operation"] = SharedAgentChatTurn.ToolOperation;
                output["agentId"] = agentId.ToString("D");
                output["request"] = message;
            }
            else
            {
                const string posting = SupplierBillAccountingAgentToolIds.PostApproved;
                output["tool"] = request.AllowedTools.Contains(posting) ? posting : string.Empty;
                if (request.CapabilityId == SharedAgentChatTools.PlanCapability)
                {
                    Assert.Contains(request.Sources, source => source.Type == "registered_tool" &&
                        source.Snippet.Contains("\"billReference\"", StringComparison.Ordinal));
                    output["arguments"] = new JsonObject { ["billReference"] = plannedReference };
                    output["clarification"] = string.Empty;
                }
            }
            return Task.FromResult(new AgentReasoningResult(Guid.NewGuid(), AgentAiRunStatuses.Completed, "1",
                "", [], 1m, [], [], [], [], StructuredResult: output));
        }

        public Task<AgentReasoningResult?> GetRunAsync(Guid companyId, Guid agentId, Guid runId, CancellationToken cancellationToken) =>
            Task.FromResult<AgentReasoningResult?>(null);
    }

    [Fact]
    public async Task Agent_prepares_and_submits_only_the_reviewed_evidence_without_posting()
    {
        var seed = await SeedAsync();
        var agentId = Guid.NewGuid();
        var preparatoryApprovalId = Guid.NewGuid();
        await _factory.ExecuteScopeAsync(async scope =>
        {
            var contract = scope.ServiceProvider.GetRequiredService<InternalCompanyToolContract>();
            var proposed = await contract.ExecuteAsync(BillToolRequest(seed, agentId, SupplierBillAccountingAgentToolIds.PrepareAccounting,
                ToolActionType.Recommend, new Dictionary<string, JsonNode?>
                {
                    ["billId"] = JsonValue.Create(seed.BillId),
                    ["taxRuleKey"] = JsonValue.Create("generic-exempt")
                }), default);
            Assert.True(proposed.Success, proposed.UserSafeSummary);
            var preview = Assert.IsType<JsonObject>(proposed.Data["result"]);
            Assert.True(preview["isReady"]!.GetValue<bool>(), preview["issues"]?.ToJsonString());
            Assert.True(preview["hasSourceDocument"]!.GetValue<bool>());
            Assert.Equal(0L, preview["version"]!.GetValue<long>());
            Assert.Equal(2, preview["journalLines"]!.AsArray().Count);
            var submission = preview["submission"]!.AsObject().ToDictionary(pair => pair.Key, pair => pair.Value?.DeepClone());
            Assert.Equal(seed.ExpenseId, submission["costAccountId"]!.GetValue<Guid>());
            Assert.False(string.IsNullOrWhiteSpace(preview["costAccountEvidence"]?.GetValue<string>()));

            var denied = await contract.ExecuteAsync(BillToolRequest(seed, agentId, SupplierBillAccountingAgentToolIds.SubmitAccounting,
                ToolActionType.Execute, submission), default);
            Assert.Equal(SupplierBillAccountingReasonCodes.ApprovalRequired, denied.ErrorCode);

            var stale = submission.ToDictionary(pair => pair.Key, pair => pair.Value?.DeepClone());
            stale["expectedPreviewHash"] = JsonValue.Create(new string('f', 64));
            var staleAttempt = await contract.ExecuteAsync(BillToolRequest(seed, agentId, SupplierBillAccountingAgentToolIds.SubmitAccounting,
                ToolActionType.Execute, stale, preparatoryApprovalId), default);
            Assert.Equal(SupplierBillAccountingReasonCodes.VersionConflict, staleAttempt.ErrorCode);

            var submitted = await contract.ExecuteAsync(BillToolRequest(seed, agentId, SupplierBillAccountingAgentToolIds.SubmitAccounting,
                ToolActionType.Execute, submission, preparatoryApprovalId), default);
            Assert.True(submitted.Success, submitted.UserSafeSummary);
            var result = submitted.Data["result"]!.AsObject();
            Assert.Equal("pending", result["approvalStatus"]!.GetValue<string>());
            var approvalId = result["approvalId"]!.GetValue<Guid>();
            Assert.NotEqual(preparatoryApprovalId, approvalId);

            var retry = await contract.ExecuteAsync(BillToolRequest(seed, agentId, SupplierBillAccountingAgentToolIds.SubmitAccounting,
                ToolActionType.Execute, submission, preparatoryApprovalId), default);
            Assert.True(retry.Success, retry.UserSafeSummary);
            Assert.True(retry.Data["result"]!["reusedApproval"]!.GetValue<bool>());
            Assert.Equal(approvalId, retry.Data["result"]!["approvalId"]!.GetValue<Guid>());
        });
        var journals = await _factory.ExecuteDbContextAsync(db => db.LedgerEntries.IgnoreQueryFilters()
            .CountAsync(entry => entry.CompanyId == seed.CompanyId && entry.SourceType == "supplier_bill"));
        Assert.Equal(0, journals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Manual_source_document_becomes_accounting_evidence(bool uploadDirectly)
    {
        var seed = await SeedAsync(withSourceDocument: false);
        var pdf = "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF"u8.ToArray();
        var storage = ((SupplierBillAccountingFactory)_factory).Pdf;
        storage.Initialize(seed.CompanyId, Guid.Empty, "", "", pdf);
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        var choicesPath = Route(seed, "source-document/choices");
        var linkPath = Route(seed, "source-document/link");
        var uploadPath = Route(seed, "source-document/upload");
        var foreignId = Guid.NewGuid();
        await _factory.SeedAsync(db =>
        {
            var foreign = new CompanyKnowledgeDocument(foreignId, seed.OtherCompanyId, "Foreign PDF",
                CompanyKnowledgeDocumentType.Reference, "foreign.pdf", null, "foreign.pdf", "application/pdf", ".pdf", pdf.Length,
                new() { ["checksum_sha256"] = Convert.ToHexString(SHA256.HashData(pdf)) },
                new(seed.OtherCompanyId, CompanyKnowledgeDocumentAccessScope.CompanyVisibility));
            foreign.MarkPendingScan();
            foreign.MarkScanClean();
            db.CompanyKnowledgeDocuments.Add(foreign);
            return Task.CompletedTask;
        });

        using var denied = await approver.PostAsJsonAsync(linkPath, new LinkSupplierBillSourceDocumentRequest(seed.DocumentId));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Empty(await owner.GetFromJsonAsync<SupplierBillSourceDocumentChoice[]>(choicesPath) ?? []);
        using var foreignLink = await owner.PostAsJsonAsync(linkPath, new LinkSupplierBillSourceDocumentRequest(foreignId));
        Assert.Equal(HttpStatusCode.NotFound, foreignLink.StatusCode);
        using var unscanned = await owner.PostAsJsonAsync(linkPath, new LinkSupplierBillSourceDocumentRequest(seed.DocumentId));
        Assert.Equal(HttpStatusCode.Conflict, unscanned.StatusCode);
        using var invalidForm = PdfForm("This is not a PDF."u8.ToArray());
        using var invalidUpload = await owner.PostAsync(uploadPath, invalidForm);
        Assert.Equal(HttpStatusCode.BadRequest, invalidUpload.StatusCode);
        Assert.Equal(0, storage.StorageWrites);

        if (uploadDirectly)
        {
            using var form = PdfForm(pdf);
            using var response = await owner.PostAsync(uploadPath, form);
            Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
            using var retryForm = PdfForm(pdf);
            using var retry = await owner.PostAsync(uploadPath, retryForm);
            Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        }
        else
        {
            using var form = PdfForm(pdf);
            form.Add(new StringContent("Original supplier bill"), "title");
            form.Add(new StringContent("reference"), "document_type");
            form.Add(new StringContent("""{"visibility":"company"}"""), "access_scope");
            using var upload = await owner.PostAsync($"/api/companies/{seed.CompanyId:D}/documents", form);
            Assert.True(upload.StatusCode == HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
            var available = Assert.Single(await owner.GetFromJsonAsync<SupplierBillSourceDocumentChoice[]>(choicesPath) ?? []);
            Assert.Equal("supplier-original.pdf", available.FileName);
            using var response = await owner.PostAsJsonAsync(linkPath, new LinkSupplierBillSourceDocumentRequest(available.Id));
            Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
            using var retry = await owner.PostAsJsonAsync(linkPath, new LinkSupplierBillSourceDocumentRequest(available.Id));
            Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        }

        Assert.Equal(1, storage.StorageWrites);
        var check = await _factory.ExecuteDbContextAsync(async db =>
        {
            var bill = await db.FinanceBills.IgnoreQueryFilters().Include(item => item.Document).SingleAsync(item => item.Id == seed.BillId);
            var auditCount = await db.FinanceIntegrationAuditEvents.IgnoreQueryFilters()
                .CountAsync(item => item.CompanyId == seed.CompanyId && item.EventType == "supplier_bill_source_document");
            return (bill, auditCount);
        });
        Assert.Equal("supplier-original.pdf", check.bill.Document?.OriginalFileName);
        Assert.Equal(1, check.auditCount);

        using var preview = await owner.PostAsJsonAsync(Route(seed, "accounting/preview"), AccountingRequest(seed));
        var requestBody = await preview.Content.ReadAsStringAsync();
        Assert.True(preview.IsSuccessStatusCode, requestBody);
        var previewJson = JsonNode.Parse(requestBody)!;
        Assert.True(previewJson["isReady"]!.GetValue<bool>(), requestBody);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(pdf)), previewJson["sourceDocumentHash"]!.GetValue<string>(), ignoreCase: true);

        static MultipartFormDataContent PdfForm(byte[] bytes)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", "supplier-original.pdf");
            return form;
        }
    }

    [Fact]
    public async Task Agent_bill_preparation_reports_missing_document_and_excludes_foreign_bill()
    {
        var seed = await SeedAsync(withSourceDocument: false);
        var agentId = Guid.NewGuid();
        await _factory.ExecuteScopeAsync(async scope =>
        {
            var contract = scope.ServiceProvider.GetRequiredService<InternalCompanyToolContract>();
            var local = await contract.ExecuteAsync(BillToolRequest(seed, agentId, SupplierBillAccountingAgentToolIds.PrepareAccounting,
                ToolActionType.Recommend), default);
            Assert.True(local.Success, local.UserSafeSummary);
            var result = local.Data["result"]!;
            Assert.False(result["isReady"]!.GetValue<bool>());
            Assert.Null(result["submission"]);
            Assert.Contains(result["issues"]!.AsArray(), issue =>
                issue!["reasonCode"]!.GetValue<string>() == SupplierBillAccountingReasonCodes.EvidenceRequired);

            var request = BillToolRequest(seed, agentId, SupplierBillAccountingAgentToolIds.PrepareAccounting, ToolActionType.Recommend);
            var foreign = await contract.ExecuteAsync(request with { Context = request.Context with { CompanyId = seed.OtherCompanyId } }, default);
            Assert.False(foreign.Success);
            Assert.Equal(SupplierBillAccountingReasonCodes.BillNotFound, foreign.ErrorCode);
            Assert.Empty(foreign.Data);
        });
    }

    [Fact]
    public async Task Agent_keeps_account_unselected_when_no_mapping_or_default_is_configured()
    {
        var seed = await SeedAsync();
        await _factory.SeedAsync(async db =>
        {
            var role = await db.AccountingConfigurationAccountRoles.IgnoreQueryFilters()
                .SingleAsync(role => role.CompanyId == seed.CompanyId && role.RoleKey == "operating_expense");
            db.AccountingConfigurationAccountRoles.Remove(role);
        });

        await _factory.ExecuteScopeAsync(async scope =>
        {
            var contract = scope.ServiceProvider.GetRequiredService<InternalCompanyToolContract>();
            var proposed = await contract.ExecuteAsync(BillToolRequest(seed, Guid.NewGuid(),
                SupplierBillAccountingAgentToolIds.PrepareAccounting, ToolActionType.Recommend,
                new Dictionary<string, JsonNode?> { ["billId"] = JsonValue.Create(seed.BillId) }), default);
            Assert.True(proposed.Success, proposed.UserSafeSummary);
            var preview = Assert.IsType<JsonObject>(proposed.Data["result"]);
            Assert.Null(preview["costAccountCode"]);
            Assert.Null(preview["submission"]);
            Assert.Contains(preview["issues"]!.AsArray(), issue =>
                issue!["reasonCode"]!.GetValue<string>() == SupplierBillAccountingReasonCodes.CostAccountMissing);
        });
    }

    private static InternalToolExecutionRequest BillToolRequest(Seed seed, Guid agentId, string toolName, ToolActionType action,
        IReadOnlyDictionary<string, JsonNode?>? payload = null, Guid? approvedRequest = null) =>
        new(toolName, new(seed.CompanyId, agentId, Guid.NewGuid(), action, "finance", ActorUserId: seed.OwnerId,
                ApprovedRequestId: approvedRequest),
            payload ?? new Dictionary<string, JsonNode?>
            {
                ["billId"] = JsonValue.Create(seed.BillId),
                ["costAccountId"] = JsonValue.Create(seed.ExpenseId),
                ["taxRuleKey"] = JsonValue.Create("generic-exempt")
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Agent_accounting_submission_runs_through_approval_and_the_owner_worker(bool owningReviewAlreadyCommitted)
    {
        var seed = await SeedAsync();
        var agent = await SeedExecuteAgentAsync(seed, SupplierBillAccountingAgentToolIds.SubmitAccounting);
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        Dictionary<string, JsonNode?>? submission = null;
        await _factory.ExecuteScopeAsync(async scope =>
        {
            var contract = scope.ServiceProvider.GetRequiredService<InternalCompanyToolContract>();
            var preparation = await contract.ExecuteAsync(BillToolRequest(seed, agent.Id,
                SupplierBillAccountingAgentToolIds.PrepareAccounting, ToolActionType.Recommend), default);
            Assert.True(preparation.Success, preparation.UserSafeSummary);
            submission = preparation.Data["result"]!["submission"]!.AsObject()
                .ToDictionary(pair => pair.Key, pair => pair.Value?.DeepClone());
        });

        var command = new ExecuteAgentToolCommand(SupplierBillAccountingAgentToolIds.SubmitAccounting,
            "execute", "finance", submission!, null, null, null);
        using var requested = await owner.PostAsJsonAsync($"/api/companies/{seed.CompanyId:D}/agents/{agent.Id:D}/executions", command);
        var body = await requested.Content.ReadAsStringAsync();
        Assert.True(requested.IsSuccessStatusCode, body);
        var tool = JsonNode.Parse(body)!;
        Assert.Equal("awaiting_approval", tool["status"]!.GetValue<string>());
        var authorizationId = tool["approvalRequestId"]!.GetValue<Guid>();
        await ApproveRequestAsync(seed, approver, authorizationId);
        Assert.Null(await ReadAccountingStateAsync());

        Guid? existingReviewId = null;
        if (owningReviewAlreadyCommitted)
        {
            // Simulate the owning transaction committing before the worker records its outcome.
            await _factory.ExecuteScopeAsync(async scope =>
            {
                var contract = scope.ServiceProvider.GetRequiredService<InternalCompanyToolContract>();
                var priorResult = await contract.ExecuteAsync(BillToolRequest(seed, agent.Id,
                    SupplierBillAccountingAgentToolIds.SubmitAccounting, ToolActionType.Execute, submission, authorizationId), default);
                Assert.True(priorResult.Success, priorResult.UserSafeSummary);
                existingReviewId = priorResult.Data["result"]!["approvalId"]!.GetValue<Guid>();
            });
        }

        await DispatchOutboxAsync();
        var accounting = await ReadAccountingStateAsync();
        Assert.NotNull(accounting);
        Assert.Equal(SupplierBillAccountingStatuses.AwaitingApproval, accounting.Status);
        Assert.NotNull(accounting.ApprovalRequestId);
        Assert.NotEqual(authorizationId, accounting.ApprovalRequestId);
        Assert.Null(accounting.LedgerEntryId);
        Assert.Equal(authorizationId.ToString("D"), accounting.ApprovalRequest!.ThresholdContext[
            SupplierBillAccountingApprovalEvidence.OriginatingAgentApprovalId]!.GetValue<string>());
        if (owningReviewAlreadyCommitted)
            Assert.Equal(existingReviewId, accounting.ApprovalRequestId);

        var attempt = await _factory.ExecuteDbContextAsync(db => db.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(item => item.CompanyId == seed.CompanyId && item.ApprovalRequestId == authorizationId));
        Assert.Equal(ToolExecutionStatus.Executed, attempt.Status);
        var result = attempt.ResultPayload["data"]!["result"]!;
        Assert.Equal(accounting.ApprovalRequestId, result["approvalId"]!.GetValue<Guid>());
        Assert.Equal(owningReviewAlreadyCommitted, result["reusedApproval"]!.GetValue<bool>());
        var operationalDetail = await owner.GetFromJsonAsync<FinanceBillDetailDto>(
            $"/internal/companies/{seed.CompanyId:D}/finance/bills/{seed.BillId:D}");
        Assert.NotNull(operationalDetail?.CompletionActors);
        Assert.Equal(new("agent", agent.DisplayName), operationalDetail.CompletionActors[SupplierBillProgressKeys.AccountingPreparation]);

        Task<SupplierBillAccountingProfile?> ReadAccountingStateAsync() => _factory.ExecuteDbContextAsync(db =>
            db.SupplierBillAccountingProfiles.IgnoreQueryFilters().AsNoTracking().Include(item => item.ApprovalRequest)
                .SingleOrDefaultAsync(item => item.CompanyId == seed.CompanyId && item.BillId == seed.BillId));
    }

    [Fact]
    public async Task Agent_payment_proposal_uses_posted_bill_evidence_and_creates_review_without_moving_money()
    {
        var seed = await SeedAsync();
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        Assert.Equal(SupplierBillPaymentReviewReasons.NotPosted, (await ReadPaymentReviewAsync()).BlockingReason);
        var version = await SubmitAndApproveAsync(seed, owner, approver, "payment-proposal-ledger");
        using var posted = await owner.PostAsJsonAsync(Route(seed, "accounting/post"),
            new { expectedVersion = version, idempotencyKey = "payment-proposal-ledger-post" });
        Assert.True(posted.IsSuccessStatusCode, await posted.Content.ReadAsStringAsync());

        var review = await ReadPaymentReviewAsync();
        Assert.Equal(100m, review.OutstandingAmount);
        Assert.NotNull(review.ReviewHash);
        var agent = await SeedExecuteAgentAsync(seed, SupplierBillAccountingAgentToolIds.RequestPaymentProposal);

        var command = new ExecuteAgentToolCommand(SupplierBillAccountingAgentToolIds.RequestPaymentProposal, "execute", "finance",
            new() { ["billId"] = JsonValue.Create(seed.BillId), ["expectedPaymentHash"] = JsonValue.Create(review.ReviewHash) },
            null, null, null);
        var executionsPath = $"/api/companies/{seed.CompanyId:D}/agents/{agent.Id:D}/executions";
        using var initiated = await owner.PostAsJsonAsync(executionsPath, command);
        var body = await initiated.Content.ReadAsStringAsync();
        Assert.True(initiated.IsSuccessStatusCode, body);
        var result = JsonNode.Parse(body)!;
        Assert.Equal("awaiting_approval", result["status"]!.GetValue<string>());
        var authorizationId = result["approvalRequestId"]!.GetValue<Guid>();
        Assert.Null((await ReadPaymentReviewAsync()).ProposalId);
        await ApproveRequestAsync(seed, approver, authorizationId);
        Assert.Null((await ReadPaymentReviewAsync()).ProposalId);
        await DispatchOutboxAsync();

        var created = await ReadPaymentReviewAsync();
        var execution = await _factory.ExecuteDbContextAsync(db => db.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(item => item.CompanyId == seed.CompanyId && item.AgentId == agent.Id &&
                item.ToolName == SupplierBillAccountingAgentToolIds.RequestPaymentProposal));
        var outcome = $"Execution {execution.Status}: {JsonSerializer.Serialize(execution.ResultPayload)}";
        Assert.True(created.ProposalId.HasValue, outcome);
        Assert.True(created.ProposalApprovalId.HasValue, outcome);
        Assert.Equal(SupplierInvoicePaymentProposalStatuses.AwaitingApproval, created.ProposalStatus);
        Assert.NotEqual(authorizationId, created.ProposalApprovalId);
        Assert.Equal(SupplierInvoicePaymentExportStatuses.NotExported, created.ExportStatus);
        Assert.Equal(review.OutstandingAmount, created.OutstandingAmount);
        Assert.Empty(created.Allocations);

        using (var retryScope = _factory.Services.CreateScope())
        {
            var service = retryScope.ServiceProvider.GetRequiredService<IFinanceSupplierPaymentProposalService>();
            var replay = await service.RequestReviewedProposalAsync(new(seed.CompanyId, seed.BillId, seed.OwnerId, review.ReviewHash!), default);
            Assert.Equal(created.ProposalId, replay.Id);
            Assert.Equal(created.ProposalApprovalId, replay.ApprovalRequestId);
        }

        async Task<SupplierBillPaymentReviewDto> ReadPaymentReviewAsync()
        {
            using var scope = _factory.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IFinanceSupplierPaymentProposalService>();
            return await service.ReadReviewAsync(new(seed.CompanyId, seed.BillId), default);
        }
    }

    private async Task<Agent> SeedExecuteAgentAsync(Seed seed, params string[] toolNames)
    {
        var agent = new Agent(Guid.NewGuid(), seed.CompanyId, CoreAgentTemplateIds.Finance, "Laura", "Finance Manager",
            "Finance", null, AgentSeniority.Lead, AgentStatus.Active, autonomyLevel: AgentAutonomyLevel.Level2,
            tools: new Dictionary<string, JsonNode?>
            {
                ["allowed"] = new JsonArray(toolNames.Select(name => JsonValue.Create(name)).ToArray()),
                ["actions"] = new JsonArray("execute")
            },
            scopes: new Dictionary<string, JsonNode?> { ["execute"] = new JsonArray("finance") },
            escalationRules: new Dictionary<string, JsonNode?> { ["escalateTo"] = "finance_approver" });
        await _factory.SeedAsync(db =>
        {
            db.Agents.Add(agent);
            return Task.CompletedTask;
        });
        return agent;
    }

    private Task DispatchOutboxAsync() => _factory.ExecuteScopeAsync(scope =>
        scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mailbox_scan_retains_original_and_promotion_links_only_exact_cleared_pdf(bool blockScan)
    {
        var seed = await SeedAsync();
        var mailboxId = Guid.NewGuid();
        var inboxItemId = Guid.NewGuid();
        var foreignItemId = Guid.NewGuid();
        var now = new DateTime(2026, 8, 20, 10, 0, 0, DateTimeKind.Utc);
        const string reference = "SCAN-RETAINED-ATTACHMENT";
        var bytes = "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF"u8.ToArray();
        var checksum = Convert.ToHexString(SHA256.HashData(bytes));
        var provider = ((SupplierBillAccountingFactory)_factory).Pdf;
        provider.Initialize(seed.CompanyId, mailboxId, "source-message", "source-attachment", bytes);
        provider.BlockScan = blockScan;
        await _factory.SeedAsync(db =>
        {
            var connection = new MailboxConnection(mailboxId, seed.CompanyId, seed.OwnerId,
                MailboxProvider.Gmail, "inbox-evidence@example.test");
            connection.SetCapabilities(MailboxCapability.ReadMessages);
            connection.SetStatus(MailboxConnectionStatus.Active);
            db.MailboxConnections.Add(connection);
            return Task.CompletedTask;
        });

        await ScanAsync();
        await ScanAsync();
        Assert.Equal(1, provider.StorageWrites);
        Assert.Equal(1, provider.ScanCalls);
        Assert.Equal(bytes, provider.StoredBytes);
        var evidence = await _factory.ExecuteDbContextAsync(async db =>
        {
            var attachment = await db.EmailAttachmentSnapshots.IgnoreQueryFilters()
                .SingleAsync(item => item.CompanyId == seed.CompanyId);
            Assert.Equal(checksum, attachment.ContentHash);
            var documentId = FinanceMailboxPdfEvidence.DocumentId(seed.CompanyId, attachment.Id);
            var document = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters()
                .SingleAsync(item => item.CompanyId == seed.CompanyId && item.Id == documentId);
            Assert.Equal("invoice.pdf", document.OriginalFileName);
            Assert.Equal(checksum, document.Metadata[SupplierBillIntakeAgentTools.SourceDocumentChecksumKey]?.GetValue<string>());
            Assert.Equal(blockScan ? CompanyKnowledgeDocumentIngestionStatus.Blocked : CompanyKnowledgeDocumentIngestionStatus.ScanClean,
                document.IngestionStatus);
            Assert.False(await db.FinanceBills.IgnoreQueryFilters().AnyAsync(item => item.DocumentId == documentId));
            return (attachment, documentId);
        });

        // Supply accepted extraction facts so the fixture tests retention and promotion independently of OCR.
        await _factory.SeedAsync(db =>
        {
            db.DetectedBills.AddRange(Detected(inboxItemId, seed.CompanyId), Detected(foreignItemId, seed.OtherCompanyId));
            return Task.CompletedTask;
        });

        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        const string rationale = "Reviewed the supplier bill.";
        var path = $"/internal/companies/{seed.CompanyId:D}/finance/bill-inbox";
        using var foreign = await owner.PostAsJsonAsync($"{path}/{foreignItemId:D}/approve", new { rationale });
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Contains("not found", await foreign.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        using var approved = await owner.PostAsJsonAsync($"{path}/{inboxItemId:D}/approve", new { rationale });
        Assert.True(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync());
        var result = await approved.Content.ReadFromJsonAsync<FinanceBillReviewActionResultDto>();
        var billId = Assert.IsType<Guid>(result?.OperationalBillId);
        var bill = await _factory.ExecuteDbContextAsync(db => db.FinanceBills.IgnoreQueryFilters()
            .SingleAsync(item => item.CompanyId == seed.CompanyId && item.Id == billId));
        Assert.Equal(reference, bill.BillNumber);
        Assert.Equal(blockScan ? null : evidence.documentId, bill.DocumentId);
        Assert.Equal(FinanceDocumentPostingStatuses.Draft, bill.PostingStatus);
        Assert.Equal(1, provider.StorageWrites);

        DetectedBill Detected(Guid id, Guid companyId) => new(id, companyId, "Fixture Supplier AB", null, reference,
            now, now.AddDays(30), "USD", 1250m, 250m, reference, null, null, null, null, 0.95m, "high", "valid",
            "completed", requiresReview: false, isEligibleForApprovalProposal: true, validationStatusPersisted: true, "[]",
            evidence.attachment.EmailMessageSnapshotId.ToString("D"), evidence.attachment.Id.ToString("D"),
            validationStatusPersistedAtUtc: now, createdUtc: now, updatedUtc: now);

        async Task ScanAsync()
        {
            var runId = Guid.NewGuid();
            await _factory.SeedAsync(db =>
            {
                db.EmailIngestionRuns.Add(new EmailIngestionRun(runId, seed.CompanyId, mailboxId, seed.OwnerId, MailboxProvider.Gmail, now));
                return Task.CompletedTask;
            });
            await _factory.ExecuteScopeAsync(async scope =>
            {
                using var tenant = scope.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(seed.CompanyId);
                var scan = scope.ServiceProvider.GetRequiredService<IManualInboxBillScanOrchestrator>();
                await scan.ExecuteManualScanAsync(new(seed.CompanyId, seed.OwnerId, mailboxId, runId, now.AddDays(-1), now), default);
            });
        }
    }

    [Fact]
    public async Task Inbox_review_uses_retained_evidence_and_creates_the_operational_bill_only_after_approval()
    {
        var seed = await SeedAsync();
        var agent = await SeedExecuteAgentAsync(seed, SupplierBillIntakeAgentTools.ApplyBusinessReview, SupplierBillIntakeAgentTools.LinkSourcePdf);
        var inboxItem = Guid.NewGuid();
        var missingSource = Guid.NewGuid();
        var otherItem = Guid.NewGuid();
        var now = new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Utc);
        var mailboxId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        const string reference = "TEST-AGENT-INTAKE";
        const string untrusted = "Raw mailbox text that must not enter the tool result.";
        var pdf = ((SupplierBillAccountingFactory)_factory).Pdf;
        var bytes = await File.ReadAllBytesAsync(ExistingPdfPath());
        var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        pdf.Initialize(seed.CompanyId, mailboxId, "fixture-retained-message", "fixture-retained-attachment", bytes);
        await _factory.SeedAsync(db =>
        {
            var connection = new MailboxConnection(mailboxId, seed.CompanyId, seed.OwnerId,
                MailboxProvider.Gmail, "inbox-evidence@example.test");
            connection.SetCapabilities(MailboxCapability.ReadMessages);
            connection.SetStatus(MailboxConnectionStatus.Active);
            db.MailboxConnections.Add(connection);
            db.EmailIngestionRuns.Add(new EmailIngestionRun(runId, seed.CompanyId, mailboxId, seed.OwnerId, MailboxProvider.Gmail, now));
            var message = new EmailMessageSnapshot(messageId, seed.CompanyId, mailboxId, runId,
                "fixture-retained-message", "invoices@example.test", "Invoice sender", "Fixture invoice",
                now, "INBOX", null, null, untrusted, BillSourceType.PdfAttachment, EmailCandidateDecision.Candidate,
                [], "Fixture mailbox detection");
            message.Attachments.Add(new EmailAttachmentSnapshot(attachmentId, seed.CompanyId, messageId,
                "fixture-retained-attachment", "invoice.pdf", "application/pdf", bytes.Length, sha256,
                "fixture-retained-storage", BillSourceType.PdfAttachment, untrusted));
            db.EmailMessageSnapshots.Add(message);
            db.DetectedBills.AddRange(
                Bill(inboxItem, seed.CompanyId, reference, attachmentId.ToString("D")),
                Bill(missingSource, seed.CompanyId, "UNMATCHED-SOURCE", "unknown-attachment"),
                Bill(otherItem, seed.OtherCompanyId, "OTHER-TENANT", attachmentId.ToString("D")));
            return Task.CompletedTask;
        });

        string? reviewHash = null;
        await _factory.ExecuteScopeAsync(async scope =>
        {
            var contract = scope.ServiceProvider.GetRequiredService<InternalCompanyToolContract>();
            var item = await ReadIntakeAsync(inboxItem);
            Assert.True(item.Success, item.UserSafeSummary);
            var result = item.Data["result"]!;
            Assert.True(result["businessReview"]!["canApprove"]!.GetValue<bool>());
            Assert.DoesNotContain(untrusted, result.ToJsonString(), StringComparison.Ordinal);
            Assert.Contains($"/finance/bill-inbox/{inboxItem:D}", result["path"]!.GetValue<string>(), StringComparison.Ordinal);
            reviewHash = result["reviewHash"]!.GetValue<string>();

            var unavailable = await ReadIntakeAsync(otherItem);
            Assert.False(unavailable.Success);
            Assert.Empty(unavailable.Data);

            var incomplete = await ReadIntakeAsync(missingSource);
            Assert.True(incomplete.Success, incomplete.UserSafeSummary);
            Assert.False(incomplete.Data["result"]!["businessReview"]!["canApprove"]!.GetValue<bool>());
            Assert.Contains("source_evidence_required", incomplete.Data["result"]!.ToJsonString(), StringComparison.Ordinal);

            var denied = await contract.ExecuteAsync(BillToolRequest(seed, agent.Id, SupplierBillIntakeAgentTools.ApplyBusinessReview,
                ToolActionType.Execute, ReviewPayload(inboxItem, reviewHash)), default);
            Assert.False(denied.Success);
            Assert.Equal("supplier_bill_approval_required", denied.ErrorCode);

            async Task<InternalToolExecutionResponse> ReadIntakeAsync(Guid id) =>
                await contract.ExecuteAsync(BillToolRequest(seed, agent.Id, SupplierBillIntakeAgentTools.ReadInboxItem,
                    ToolActionType.Read, new Dictionary<string, JsonNode?> { ["inboxItemId"] = JsonValue.Create(id) }), default);
        });

        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        var command = new ExecuteAgentToolCommand(SupplierBillIntakeAgentTools.ApplyBusinessReview, "execute", "finance",
            ReviewPayload(inboxItem, reviewHash!), null, null, null);
        using var requested = await owner.PostAsJsonAsync($"/api/companies/{seed.CompanyId:D}/agents/{agent.Id:D}/executions", command);
        var requestBody = await requested.Content.ReadAsStringAsync();
        Assert.True(requested.IsSuccessStatusCode, requestBody);
        var requestResult = JsonNode.Parse(requestBody)!;
        Assert.Equal("awaiting_approval", requestResult["status"]!.GetValue<string>());
        var approvalId = requestResult["approvalRequestId"]!.GetValue<Guid>();
        await ApproveRequestAsync(seed, approver, approvalId);

        Assert.Equal(0, await ReviewedCountAsync());
        await DispatchOutboxAsync();
        Assert.Equal(1, await ReviewedCountAsync());
        await DispatchOutboxAsync();
        Assert.Equal(1, await ReviewedCountAsync());
        var operationalBillId = Guid.Empty;
        await _factory.ExecuteDbContextAsync(async db =>
        {
            var history = await db.FinanceBillReviewActions.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(item => item.CompanyId == seed.CompanyId && item.DetectedBillId == inboxItem);
            Assert.Equal(approvalId, history.Id);
            Assert.Equal(FinanceBillInboxStatuses.Approved, history.NewStatus);
            Assert.Equal(seed.OwnerId, history.ActorUserId);
            var bill = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(item => item.CompanyId == seed.CompanyId && item.SourceDetectedBillId == inboxItem);
            operationalBillId = bill.Id;
            Assert.Equal(reference, bill.BillNumber);
            Assert.Equal(FinanceDocumentPostingStatuses.Draft, bill.PostingStatus);
        });
        var operationalDetail = await owner.GetFromJsonAsync<FinanceBillDetailDto>(
            $"/internal/companies/{seed.CompanyId:D}/finance/bills/{operationalBillId:D}");
        Assert.NotNull(operationalDetail?.CompletionActors);
        Assert.Equal(new("agent", agent.DisplayName), operationalDetail.CompletionActors[SupplierBillProgressKeys.BillApproval]);

        Dictionary<string, JsonNode?>? pdfPayload = null;
        await _factory.ExecuteScopeAsync(async scope =>
        {
            var inbox = scope.ServiceProvider.GetRequiredService<IFinanceBillInboxService>();
            var review = await inbox.ReadAgentReviewAsync(new(seed.CompanyId, inboxItem), default);
            Assert.NotNull(review?.SourcePdf);
            Assert.Equal(attachmentId, review.SourcePdf.AttachmentSnapshotId);
            Assert.Equal(sha256, review.SourcePdf.Sha256);
            Assert.Null(review.SourcePdf.DocumentId);
            pdfPayload = new()
            {
                ["inboxItemId"] = JsonValue.Create(inboxItem), ["attachmentSnapshotId"] = JsonValue.Create(attachmentId),
                ["expectedSourceSha256"] = JsonValue.Create(sha256), ["expectedReviewHash"] = JsonValue.Create(review.ReviewHash)
            };
            await Assert.ThrowsAsync<KeyNotFoundException>(() => inbox.LinkAgentSourcePdfAsync(new(seed.OtherCompanyId, inboxItem,
                attachmentId, sha256, review.ReviewHash, seed.OwnerId, Guid.NewGuid()), default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.LinkAgentSourcePdfAsync(new(seed.CompanyId, inboxItem,
                Guid.NewGuid(), sha256, review.ReviewHash, seed.OwnerId, Guid.NewGuid()), default));
            pdf.SubstituteWrongBytes = true;
            var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.LinkAgentSourcePdfAsync(new(seed.CompanyId,
                inboxItem, attachmentId, sha256, review.ReviewHash, seed.OwnerId, Guid.NewGuid()), default));
            Assert.Equal("source_pdf_checksum_changed", mismatch.Message);
            pdf.SubstituteWrongBytes = false;
        });
        Assert.Equal(0, pdf.StorageWrites);
        var linkCommand = new ExecuteAgentToolCommand(SupplierBillIntakeAgentTools.LinkSourcePdf, "execute", "finance",
            pdfPayload!, null, null, null);
        using var linkRequested = await owner.PostAsJsonAsync($"/api/companies/{seed.CompanyId:D}/agents/{agent.Id:D}/executions", linkCommand);
        var linkBody = await linkRequested.Content.ReadAsStringAsync();
        Assert.True(linkRequested.IsSuccessStatusCode, linkBody);
        var linkRequest = JsonNode.Parse(linkBody)!;
        Assert.Equal("awaiting_approval", linkRequest["status"]!.GetValue<string>());
        var linkApprovalId = linkRequest["approvalRequestId"]!.GetValue<Guid>();
        await ApproveRequestAsync(seed, approver, linkApprovalId);
        Assert.Equal(0, pdf.StorageWrites);
        await DispatchOutboxAsync();
        await DispatchOutboxAsync();
        Assert.Equal(1, pdf.StorageWrites);
        Assert.Equal(1, pdf.ScanCalls);
        await _factory.ExecuteDbContextAsync(async db =>
        {
            var bill = await db.FinanceBills.IgnoreQueryFilters().AsNoTracking().Include(item => item.Document)
                .SingleAsync(item => item.CompanyId == seed.CompanyId && item.SourceDetectedBillId == inboxItem);
            Assert.NotNull(bill.Document);
            Assert.Equal(seed.CompanyId, bill.Document.CompanyId);
            Assert.Equal(CompanyKnowledgeDocumentIngestionStatus.ScanClean, bill.Document.IngestionStatus);
            Assert.Equal(sha256, bill.Document.Metadata[SupplierBillIntakeAgentTools.SourceDocumentChecksumKey]!.GetValue<string>());
            Assert.Equal(linkApprovalId.ToString("D"),
                bill.Document.Metadata[SupplierBillIntakeAgentTools.OriginatingProviderApproval]!.GetValue<string>());
            Assert.Equal(bytes, pdf.StoredBytes);
        });

        DetectedBill Bill(Guid id, Guid companyId, string invoiceNumber, string attachment) =>
            new(id, companyId, "Fixture Supplier AB", null, invoiceNumber, now, now.AddDays(30),
                "SEK", 1250m, 250m, invoiceNumber, null, null, null, null, 0.95m, "high", "valid", "completed",
                requiresReview: false, isEligibleForApprovalProposal: true, validationStatusPersisted: true, "[]",
                messageId.ToString("D"), attachment, validationStatusPersistedAtUtc: now, createdUtc: now, updatedUtc: now);
        static Dictionary<string, JsonNode?> ReviewPayload(Guid id, string hash) => new()
        {
            ["inboxItemId"] = JsonValue.Create(id), ["action"] = JsonValue.Create(SupplierBillIntakeAgentTools.Approve),
            ["rationale"] = JsonValue.Create("Verified the attached supplier bill."),
            ["expectedReviewHash"] = JsonValue.Create(hash)
        };
        Task<int> ReviewedCountAsync() => _factory.ExecuteDbContextAsync(db => db.FinanceBillReviewActions.IgnoreQueryFilters()
            .CountAsync(item => item.CompanyId == seed.CompanyId && item.DetectedBillId == inboxItem));
    }

    private static string ExistingPdfPath([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", "..", "test-assets", "scanned-supplier-invoice-nordic-cloud.pdf"));

    private sealed class SourcePdfFixture : IMailboxProviderRegistry, IMailboxProviderClient, IMailboxOAuthAccessTokenLeaseService,
        ICompanyDocumentStorage
    {
        private Guid _companyId;
        private Guid _mailboxId;
        private string _messageId = "";
        private string _attachmentId = "";
        private byte[] _bytes = [];
        public bool SubstituteWrongBytes { get; set; }
        public bool BlockScan { get; set; }
        public byte[]? StoredBytes { get; private set; }
        public int StorageWrites { get; private set; }
        public int ScanCalls { get; set; }
        public MailboxProvider Provider => MailboxProvider.Gmail;
        public IReadOnlyCollection<string> DefaultScopes => [];

        public void Initialize(Guid companyId, Guid mailboxId, string messageId, string attachmentId, byte[] bytes) =>
            (_companyId, _mailboxId, _messageId, _attachmentId, _bytes) = (companyId, mailboxId, messageId, attachmentId, bytes);

        public Task<MailboxOAuthAccessTokenLease> AcquireAsync(Guid companyId, Guid connectionId,
            IReadOnlyCollection<string> requiredScopes, CancellationToken cancellationToken)
        {
            Assert.Equal(_companyId, companyId);
            Assert.Equal(_mailboxId, connectionId);
            return Task.FromResult(new MailboxOAuthAccessTokenLease(connectionId, companyId, Provider, "inbox-evidence@example.test",
                "fixture-read-token", null, []));
        }

        public IMailboxProviderClient Resolve(MailboxProvider provider)
        {
            Assert.Equal(Provider, provider);
            return this;
        }

        public Task<MailboxAttachmentContent?> GetAttachmentContentAsync(string accessToken, MailboxAttachmentFetchRequest request, CancellationToken cancellationToken)
        {
            Assert.Equal("fixture-read-token", accessToken);
            Assert.Equal(_messageId, request.MessageId);
            Assert.Equal(_attachmentId, request.AttachmentId);
            var bytes = _bytes.ToArray();
            if (SubstituteWrongBytes)
                bytes[^1] ^= 1;
            return Task.FromResult<MailboxAttachmentContent?>(new(request.AttachmentId, request.FileName, "application/pdf", bytes));
        }

        public async Task<DocumentStorageWriteResult> WriteAsync(DocumentStorageWriteRequest request, CancellationToken cancellationToken)
        {
            Assert.Equal(_companyId, request.CompanyId);
            using var stream = new MemoryStream();
            await request.Content.CopyToAsync(stream, cancellationToken);
            StoredBytes = stream.ToArray();
            StorageWrites++;
            return new(request.StorageKey, null);
        }

        public Task<Stream> OpenReadAsync(string storageKey, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new MemoryStream(StoredBytes ?? throw new FileNotFoundException()));
        public Task DeleteAsync(string storageKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Uri BuildAuthorizationUrl(MailboxAuthorizationRequest request) => throw new NotSupportedException();
        public Task<MailboxOAuthTokenResult> ExchangeCodeAsync(MailboxTokenExchangeRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<MailboxOAuthTokenResult> RefreshTokenAsync(MailboxRefreshTokenRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<MailboxAccountProfile> GetAccountProfileAsync(string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<MailboxMessageSummary>> ListMessagesAsync(string accessToken, MailboxMessageQuery query, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MailboxMessageSummary>>([new(_messageId, "Supplier invoice attached",
                "Invoice with amount due", "See the attached invoice.", ["invoice.pdf"], FromAddress: "billing@example.test",
                ReceivedUtc: query.ToUtc.AddHours(-1), FolderId: "INBOX",
                Attachments: [new(_attachmentId, "invoice.pdf", "application/pdf", _bytes.Length)])]);
    }

    private sealed class SourcePdfScanner(VirtualCompanyDbContext db, SourcePdfFixture fixture) : ITrustedCompanyDocumentIngestionService
    {
        public async Task ProcessAsync(Guid companyId, Guid documentId, bool requireProductionScanner, CancellationToken cancellationToken)
        {
            Assert.True(requireProductionScanner);
            fixture.ScanCalls++;
            var document = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters()
                .SingleAsync(item => item.CompanyId == companyId && item.Id == documentId, cancellationToken);
            Assert.True(document.MarkPendingScan());
            if (fixture.BlockScan)
                Assert.True(document.MarkBlocked("fixture_blocked", "The fixture blocked this PDF.", "Use a clean document."));
            else
                Assert.True(document.MarkScanClean());
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task Approved_bill_posts_natively_once_without_a_provider_connection_and_reconciles_payables()
    {
        var seed = await SeedAsync();
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        var accounting = new
        {
            fiscalPeriodId = seed.PeriodId,
            voucherSeriesCode = "G",
            exchangeRate = (decimal?)null,
            lines = new[] { new { description = "Office supplies", amount = 100m, costAccountId = seed.ExpenseId, taxRuleKey = "generic-exempt" } }
        };

        using var preview = await owner.PostAsJsonAsync(Route(seed, "accounting/preview"), accounting);
        var previewBody = await preview.Content.ReadAsStringAsync();
        Assert.True(preview.IsSuccessStatusCode, previewBody);
        using var previewJson = JsonDocument.Parse(previewBody);
        Assert.True(previewJson.RootElement.GetProperty("isReady").GetBoolean());
        Assert.Equal(100m, previewJson.RootElement.GetProperty("grossBaseAmount").GetDecimal());

        using var submitted = await owner.PostAsJsonAsync(Route(seed, "accounting/submit"), new
        {
            accounting.fiscalPeriodId, accounting.voucherSeriesCode, accounting.exchangeRate, accounting.lines,
            expectedVersion = (long?)null, idempotencyKey = "supplier-bill-submit-1"
        });
        var submittedBody = await submitted.Content.ReadAsStringAsync();
        Assert.True(submitted.IsSuccessStatusCode, submittedBody);
        using var submittedJson = JsonDocument.Parse(submittedBody);
        var approvalId = submittedJson.RootElement.GetProperty("approvalRequestId").GetGuid();
        var version = submittedJson.RootElement.GetProperty("state").GetProperty("sourceVersion").GetInt64();

        using var approval = await approver.GetAsync($"/api/companies/{seed.CompanyId:D}/approvals/{approvalId:D}");
        using var approvalJson = JsonDocument.Parse(await approval.Content.ReadAsStringAsync());
        var stepId = approvalJson.RootElement.GetProperty("steps")[0].GetProperty("id").GetGuid();
        using var decision = await approver.PostAsJsonAsync($"/api/companies/{seed.CompanyId:D}/approvals/{approvalId:D}/decisions",
            new { decision = "approve", stepId, comment = "Supplier bill accounting reviewed." });
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);

        var postRequest = new { expectedVersion = version, idempotencyKey = "supplier-bill-post-1" };
        using var posted = await owner.PostAsJsonAsync(Route(seed, "accounting/post"), postRequest);
        var postedBody = await posted.Content.ReadAsStringAsync();
        Assert.True(posted.IsSuccessStatusCode, postedBody);
        using var postedJson = JsonDocument.Parse(postedBody);
        Assert.Equal("posted", postedJson.RootElement.GetProperty("state").GetProperty("status").GetString());
        Assert.Equal("supplier_bill", postedJson.RootElement.GetProperty("journal").GetProperty("sourceType").GetString());

        using var replay = await owner.PostAsJsonAsync(Route(seed, "accounting/post"), postRequest);
        using var replayJson = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
        Assert.True(replayJson.RootElement.GetProperty("isIdempotentReplay").GetBoolean());

        using var reconciliation = await owner.GetAsync($"/internal/companies/{seed.CompanyId:D}/finance/accounting/reconciliation/payables");
        using var reconciliationJson = JsonDocument.Parse(await reconciliation.Content.ReadAsStringAsync());
        Assert.True(reconciliationJson.RootElement.GetProperty("isReconciled").GetBoolean());
        Assert.Equal(100m, reconciliationJson.RootElement.GetProperty("postedDocumentPayables").GetDecimal());
        Assert.Equal(100m, reconciliationJson.RootElement.GetProperty("postedJournalPayables").GetDecimal());

        var stored = await _factory.ExecuteDbContextAsync(db => db.LedgerEntries.IgnoreQueryFilters()
            .CountAsync(x => x.CompanyId == seed.CompanyId && x.SourceType == "supplier_bill"));
        Assert.Equal(1, stored);
    }

    [Fact]
    public async Task Supplier_bill_accounting_is_tenant_scoped_and_requires_finance_approval_access()
    {
        var seed = await SeedAsync();
        using var employee = Client(seed.EmployeeSubject, seed.EmployeeEmail);
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        var request = new
        {
            fiscalPeriodId = seed.PeriodId, voucherSeriesCode = "G",
            lines = new[] { new { description = "Office supplies", amount = 100m, costAccountId = seed.ExpenseId, taxRuleKey = "generic-exempt" } },
            expectedVersion = (long?)null, idempotencyKey = "forbidden"
        };

        using var forbidden = await employee.PostAsJsonAsync(Route(seed, "accounting/submit"), request);
        using var foreign = await owner.GetAsync($"/internal/companies/{seed.OtherCompanyId:D}/finance/bills/{seed.BillId:D}/accounting");

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
    }

    [Fact]
    public async Task Duplicate_bill_evidence_blocks_accounting_before_approval()
    {
        var seed = await SeedAsync();
        await _factory.SeedAsync(db =>
        {
            db.BillDuplicateChecks.Add(new BillDuplicateCheck(Guid.NewGuid(), seed.CompanyId, "Supplier", null,
                "BILL-1001", 100m, "USD", true, [Guid.NewGuid()],
                "Supplier, bill number, amount, currency, and date matched an earlier intake."));
            return Task.CompletedTask;
        });
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);

        using var response = await owner.PostAsJsonAsync(Route(seed, "accounting/preview"), AccountingRequest(seed));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        Assert.False(json.RootElement.GetProperty("isReady").GetBoolean());
        Assert.NotEmpty(json.RootElement.GetProperty("duplicateEvidence").EnumerateArray());
        Assert.Contains(json.RootElement.GetProperty("issues").EnumerateArray(), issue =>
            issue.GetProperty("reasonCode").GetString() == "supplier_bill_duplicate_detected" &&
            issue.GetProperty("isBlocking").GetBoolean());
    }

    [Fact]
    public async Task Changed_reviewed_bill_facts_reject_stale_approval_without_a_partial_journal()
    {
        var seed = await SeedAsync();
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        var version = await SubmitAndApproveAsync(seed, owner, approver, "stale-facts");
        var approved = await owner.GetFromJsonAsync<SupplierBillAccountingStateDto>(Route(seed, "accounting"));
        Assert.True(approved!.CanPost);

        await _factory.SeedAsync(async db =>
        {
            var bill = await db.FinanceBills.IgnoreQueryFilters().SingleAsync(x => x.Id == seed.BillId);
            bill.ApplySyncedSnapshot(bill.CounterpartyId, bill.ReceivedUtc, bill.DueUtc, 120m, bill.Currency,
                bill.Status, bill.SettlementStatus, bill.PostingStatus, bill.DueStatus, bill.DocumentKind,
                bill.ProviderStatus, bill.ProcessingStatus, bill.PaidAmount);
        });

        var stale = await owner.GetFromJsonAsync<SupplierBillAccountingStateDto>(Route(seed, "accounting"));
        Assert.Equal(SupplierBillAccountingStatuses.Blocked, stale!.Status);
        Assert.Equal(SupplierBillAccountingReasonCodes.ApprovalStale, stale.BlockingReasonCode);
        Assert.False(stale.CanPost);
        Assert.True(stale.CanSubmit);
        Assert.Equal(approved.Approval!.Id, stale.Approval!.Id);

        using var response = await owner.PostAsJsonAsync(Route(seed, "accounting/post"),
            new { expectedVersion = version, idempotencyKey = "stale-facts-post" });
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("supplier_bill_accounting_approval_stale", body, StringComparison.Ordinal);
        var journals = await _factory.ExecuteDbContextAsync(db => db.LedgerEntries.IgnoreQueryFilters()
            .CountAsync(x => x.CompanyId == seed.CompanyId && x.SourceType == "supplier_bill"));
        Assert.Equal(0, journals);

        using var submitted = await owner.PostAsJsonAsync(Route(seed, "accounting/submit"), new
        {
            fiscalPeriodId = seed.PeriodId,
            voucherSeriesCode = "G",
            lines = new[] { new { description = "Office supplies", amount = 120m, costAccountId = seed.ExpenseId, taxRuleKey = "generic-exempt" } },
            expectedVersion = version,
            idempotencyKey = "stale-facts-submit-current"
        });
        Assert.True(submitted.IsSuccessStatusCode, await submitted.Content.ReadAsStringAsync());
        var replacement = await submitted.Content.ReadFromJsonAsync<SupplierBillAccountingSubmissionResult>();
        Assert.NotEqual(stale.Approval.Id, replacement!.ApprovalRequestId);
        Assert.False(replacement.State.CanPost);
        await ApproveRequestAsync(seed, approver, replacement.ApprovalRequestId);

        using var posted = await owner.PostAsJsonAsync(Route(seed, "accounting/post"),
            new { expectedVersion = replacement.State.SourceVersion, idempotencyKey = "current-facts-post" });
        Assert.True(posted.IsSuccessStatusCode, await posted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Native_supplier_credit_posts_a_balanced_linked_correction_and_preserves_the_original()
    {
        var seed = await SeedAsync();
        using var owner = Client(seed.OwnerSubject, seed.OwnerEmail);
        using var approver = Client(seed.ApproverSubject, seed.ApproverEmail);
        var originalVersion = await SubmitAndApproveAsync(seed, owner, approver, "credit-original");
        using var originalPost = await owner.PostAsJsonAsync(Route(seed, "accounting/post"),
            new { expectedVersion = originalVersion, idempotencyKey = "credit-original-post" });
        var originalBody = await originalPost.Content.ReadAsStringAsync();
        Assert.True(originalPost.IsSuccessStatusCode, originalBody);
        using var originalJson = JsonDocument.Parse(originalBody);
        var originalJournalId = originalJson.RootElement.GetProperty("journal").GetProperty("id").GetGuid();

        using var created = await owner.PostAsJsonAsync(Route(seed, "native-credit-notes"), new
        {
            creditNoteNumber = "CN-BILL-1001",
            billDate = new DateOnly(2026, 8, 21),
            dueDate = new DateOnly(2026, 8, 21),
            reason = "Supplier corrected the full invoice.",
            idempotencyKey = "credit-note-create",
            accounting = AccountingRequest(seed)
        });
        var createdBody = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, createdBody);
        using var createdJson = JsonDocument.Parse(createdBody);
        var creditBillId = createdJson.RootElement.GetProperty("billId").GetGuid();
        var creditVersion = createdJson.RootElement.GetProperty("sourceVersion").GetInt64();
        var creditApprovalId = createdJson.RootElement.GetProperty("approval").GetProperty("id").GetGuid();
        await ApproveRequestAsync(seed, approver, creditApprovalId);

        using var creditPost = await owner.PostAsJsonAsync(
            $"/internal/companies/{seed.CompanyId:D}/finance/bills/{creditBillId:D}/accounting/post",
            new { expectedVersion = creditVersion, idempotencyKey = "credit-note-post" });
        var creditBody = await creditPost.Content.ReadAsStringAsync();
        Assert.True(creditPost.IsSuccessStatusCode, creditBody);
        using var creditJson = JsonDocument.Parse(creditBody);
        var journal = creditJson.RootElement.GetProperty("journal");
        Assert.Equal(originalJournalId, journal.GetProperty("originalLedgerEntryId").GetGuid());
        Assert.Equal(journal.GetProperty("debitTotal").GetDecimal(), journal.GetProperty("creditTotal").GetDecimal());
        Assert.Equal(seed.BillId, creditJson.RootElement.GetProperty("state").GetProperty("originalBillId").GetGuid());
        var journals = await _factory.ExecuteDbContextAsync(db => db.LedgerEntries.IgnoreQueryFilters()
            .CountAsync(x => x.CompanyId == seed.CompanyId && x.SourceType == "supplier_bill"));
        Assert.Equal(2, journals);
    }

    private async Task<Seed> SeedAsync(bool withSourceDocument = true, bool testCompany = false, string billReference = "BILL-1001")
    {
        var seed = new Seed(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "bill-owner", "bill-owner@example.com", "bill-approver", "bill-approver@example.com",
            "bill-employee", "bill-employee@example.com");
        await _factory.SeedAsync(db =>
        {
            var now = new DateTime(2026, 8, 20, 8, 0, 0, DateTimeKind.Utc);
            var company = new Company(seed.CompanyId, "Supplier Accounting Company");
            if (testCompany)
            {
                company.MarkAsTestCompany();
                db.TestCompanyProfiles.Add(new TestCompanyProfile(seed.CompanyId, Guid.NewGuid(), seed.OwnerId,
                    "supplier-accounting", new string('0', 64), "{}"));
            }
            db.Companies.AddRange(company, new Company(seed.OtherCompanyId, "Other Company"));
            db.Users.AddRange(new User(seed.OwnerId, seed.OwnerEmail, "Owner", "dev-header", seed.OwnerSubject),
                new User(seed.ApproverId, seed.ApproverEmail, "Approver", "dev-header", seed.ApproverSubject),
                new User(seed.EmployeeId, seed.EmployeeEmail, "Employee", "dev-header", seed.EmployeeSubject));
            db.CompanyMemberships.AddRange(
                new CompanyMembership(Guid.NewGuid(), seed.CompanyId, seed.OwnerId, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), seed.CompanyId, seed.ApproverId, CompanyMembershipRole.FinanceApprover, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), seed.CompanyId, seed.EmployeeId, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            db.FinanceCounterparties.Add(new FinanceCounterparty(seed.SupplierId, seed.CompanyId, "Supplier", "supplier", createdUtc: now));
            db.FinanceAccounts.AddRange(
                Account(seed.PayableId, seed.CompanyId, "2000", FinanceAccountClassValues.Liability, FinanceNormalBalanceValues.Credit, "accounts_payable"),
                Account(seed.ExpenseId, seed.CompanyId, "5000", FinanceAccountClassValues.Expense, FinanceNormalBalanceValues.Debit));
            var config = new AccountingConfiguration(seed.ConfigurationId, seed.CompanyId, "USD", 1, 1,
                AccountingPolicyPackDefaults.CountryNeutralPackKey, AccountingPolicyPackDefaults.CountryNeutralVersion,
                new DateOnly(2026, 1, 1), 2, AccountingRoundingModeValues.MidpointToEven, seed.OwnerId, now);
            config.SetSetupState(AccountingSetupStateValues.Ready, seed.OwnerId, now);
            db.AccountingConfigurations.Add(config);
            db.AccountingConfigurationAccountRoles.AddRange(
                new(Guid.NewGuid(), seed.CompanyId, seed.ConfigurationId, "accounts_payable", seed.PayableId, now),
                new(Guid.NewGuid(), seed.CompanyId, seed.ConfigurationId, "operating_expense", seed.ExpenseId, now));
            db.FiscalPeriods.Add(new FiscalPeriod(seed.PeriodId, seed.CompanyId, "August 2026",
                new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)));
            db.VoucherSeries.Add(new VoucherSeries(Guid.NewGuid(), seed.CompanyId, "G", "General", "G", true, now));
            db.CompanyKnowledgeDocuments.Add(new CompanyKnowledgeDocument(seed.DocumentId, seed.CompanyId, "Supplier bill evidence",
                CompanyKnowledgeDocumentType.Reference, "bills/bill-1001.pdf", null, "bill-1001.pdf", "application/pdf", ".pdf", 512,
                new Dictionary<string, JsonNode?> { ["checksum_sha256"] = JsonValue.Create(new string('d', 64)) },
                new CompanyKnowledgeDocumentAccessScope(seed.CompanyId, CompanyKnowledgeDocumentAccessScope.CompanyVisibility)));
            db.FinanceBills.Add(new FinanceBill(seed.BillId, seed.CompanyId, seed.SupplierId, billReference, now,
                now.AddDays(30), 100m, "USD", "approved", withSourceDocument ? seed.DocumentId : null, now, now));
            return Task.CompletedTask;
        });
        return seed;
    }

    private static FinanceAccount Account(Guid id, Guid companyId, string code, string accountClass,
        string normalBalance, string? controlRole = null) =>
        new(id, companyId, code, $"Account {code}", accountClass, "USD", 0m, DateTime.UtcNow,
            accountClass: accountClass, normalBalance: normalBalance, effectiveFrom: new DateOnly(2026, 1, 1),
            isPostingEnabled: true, controlAccountRole: controlRole);
    private static string Route(Seed seed, string suffix) =>
        $"/internal/companies/{seed.CompanyId:D}/finance/bills/{seed.BillId:D}/{suffix}";

    private static object AccountingRequest(Seed seed) => new
    {
        fiscalPeriodId = seed.PeriodId,
        voucherSeriesCode = "G",
        exchangeRate = (decimal?)null,
        lines = new[]
        {
            new { description = "Office supplies", amount = 100m, costAccountId = seed.ExpenseId, taxRuleKey = "generic-exempt" }
        }
    };

    private async Task<long> SubmitAndApproveAsync(Seed seed, HttpClient owner, HttpClient approver, string key)
    {
        using var submitted = await owner.PostAsJsonAsync(Route(seed, "accounting/submit"), new
        {
            fiscalPeriodId = seed.PeriodId,
            voucherSeriesCode = "G",
            exchangeRate = (decimal?)null,
            lines = new[]
            {
                new { description = "Office supplies", amount = 100m, costAccountId = seed.ExpenseId, taxRuleKey = "generic-exempt" }
            },
            expectedVersion = (long?)null,
            idempotencyKey = $"{key}-submit"
        });
        var body = await submitted.Content.ReadAsStringAsync();
        Assert.True(submitted.IsSuccessStatusCode, body);
        using var submittedJson = JsonDocument.Parse(body);
        var approvalId = submittedJson.RootElement.GetProperty("approvalRequestId").GetGuid();
        var version = submittedJson.RootElement.GetProperty("state").GetProperty("sourceVersion").GetInt64();
        await ApproveRequestAsync(seed, approver, approvalId);
        return version;
    }

    private static async Task ApproveRequestAsync(Seed seed, HttpClient approver, Guid approvalId)
    {
        using var approval = await approver.GetAsync($"/api/companies/{seed.CompanyId:D}/approvals/{approvalId:D}");
        using var approvalJson = JsonDocument.Parse(await approval.Content.ReadAsStringAsync());
        var stepId = approvalJson.RootElement.GetProperty("steps")[0].GetProperty("id").GetGuid();
        using var decision = await approver.PostAsJsonAsync($"/api/companies/{seed.CompanyId:D}/approvals/{approvalId:D}/decisions",
            new { decision = "approve", stepId, comment = "Supplier bill accounting reviewed." });
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
    }
    private HttpClient Client(string subject, string email)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.SubjectHeader, subject);
        client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.EmailHeader, email);
        client.DefaultRequestHeaders.Add(DevAuthHeaderDefaults.DisplayNameHeader, subject);
        return client;
    }

    private sealed record Seed(Guid CompanyId, Guid OtherCompanyId, Guid OwnerId, Guid ApproverId,
        Guid EmployeeId, Guid SupplierId, Guid BillId, Guid PeriodId, Guid DocumentId, Guid PayableId,
        Guid ExpenseId, string OwnerSubject, string OwnerEmail, string ApproverSubject, string ApproverEmail,
        string EmployeeSubject, string EmployeeEmail)
    {
        public Guid ConfigurationId { get; } = Guid.NewGuid();
    }
}
