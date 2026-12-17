using System.Net;
using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Notifications;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed partial class SharedAgentChatIntegrationTests
{
    [Fact]
    public Task Any_authorized_agent_can_prepare_edit_and_submit_the_same_email_for_approval() => VerifyMailboxReviewAsync(factory);

    [ApiSqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Mailbox_approval_commits_before_delivery_admission_on_SQL_Server()
    {
        using var sqlHost = new SharedChatFactory(TestWebApplicationFactory.CreateIsolatedSqlServerConnection());
        await VerifyMailboxReviewAsync(sqlHost);
    }

    private async Task VerifyMailboxReviewAsync(SharedChatFactory host)
    {
        const string recipient = "customer@example.net";
        const string subject = "Workshop follow-up";
        const string originalBody = "Thank you for joining the workshop.";
        const string updatedBody = "Thanks for joining the workshop. Could you share a suitable meeting time?";
        const string createQuestion = "Prepare a connected-inbox email to the workshop customer.";
        const string editQuestion = "Edit it to ask for a suitable meeting time.";
        const string sendQuestion = "Send it.";
        const string newSendQuestion = "Send a new email with the agenda to customer@example.net from sender@example.com.";
        const string blockedSendQuestion = "Send a follow-up email to customer@example.net from sender@example.com.";
        const string statusQuestion = "What is the delivery status of that email?";
        var company = new Company(Guid.NewGuid(), "Mailbox Chat Company");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var reviewer = new User(Guid.NewGuid(), "reviewer@example.com", "Reviewer", "dev-header", "mail-reviewer");
        var alex = MailboxAgent(company.Id, CoreAgentTemplateIds.Sales, "Alex", "Sales");
        var maya = MailboxAgent(company.Id, CoreAgentTemplateIds.Marketing, "Maya", "Marketing");
        var sender = MailboxFor(owner.Id, "sender@example.com", MailboxPurpose.Finance);
        var otherSender = MailboxFor(owner.Id, "other-sender@example.com", MailboxPurpose.Sales);
        var reviewerSender = MailboxFor(reviewer.Id, "reviewer@example.com", MailboxPurpose.Support);
        var transport = new RecordingMailboxTransport();
        host.AgentMailTransport = transport;

        await host.SeedAsync(db =>
        {
            db.AddRange(company, owner, reviewer, alex, maya, sender, otherSender, reviewerSender,
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, reviewer.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            return Task.CompletedTask;
        });

        host.Gateway.Plan = request =>
        {
            var question = CurrentQuestion(request);
            var previousQuestion = question == editQuestion ? createQuestion : editQuestion;
            var set = question is createQuestion or newSendQuestion or blockedSendQuestion ? null : request.Sources.Single(source => source.Type == "previous_tool_record_set" &&
                source.Snippet.Contains(previousQuestion, StringComparison.Ordinal));
            return Route(question is sendQuestion or newSendQuestion or blockedSendQuestion ? SharedAgentChatTurn.MailboxSendOperation : SharedAgentChatTurn.MailboxDraftOperation,
                question == editQuestion ? maya.Id : alex.Id, question, recordSetId: set?.Id);
        };
        host.Gateway.PlanTool = request =>
        {
            var question = Assert.Single(request.Sources, source => source.Type == "current_chat_message").Snippet;
            if (question is not (sendQuestion or newSendQuestion or blockedSendQuestion))
                Assert.DoesNotContain(AgentMailboxEmailTools.SendDraft, request.AllowedTools);

            return question switch
            {
                createQuestion => Plan(AgentMailboxEmailTools.CreateDraft, new JsonObject
                {
                    ["senderEmail"] = sender.EmailAddress,
                    ["recipient"] = recipient,
                    ["subject"] = subject,
                    ["body"] = originalBody
                }),
                editQuestion => Plan(AgentMailboxEmailTools.EditDraft, new JsonObject
                {
                    ["draftId"] = Guid.NewGuid().ToString("D"),
                    ["expectedVersion"] = 77,
                    ["body"] = updatedBody
                }),
                sendQuestion => Plan(AgentMailboxEmailTools.SendDraft, new JsonObject()),
                newSendQuestion => Plan(AgentMailboxEmailTools.CreateDraft, new JsonObject
                {
                    ["senderEmail"] = sender.EmailAddress,
                    ["recipient"] = recipient,
                    ["subject"] = "Workshop agenda",
                    ["body"] = "We will review the workshop outcomes on Friday."
                }),
                blockedSendQuestion => Plan(AgentMailboxEmailTools.CreateDraft, new JsonObject
                {
                    ["senderEmail"] = sender.EmailAddress,
                    ["recipient"] = recipient,
                    ["subject"] = "Workshop follow-up note",
                    ["body"] = "Thank you for attending.\n\n[Your Name]\n[Your Company]"
                }),
                statusQuestion => Plan(AgentMailboxEmailTools.GetDraft, new JsonObject()),
                _ => throw new InvalidOperationException("Unexpected test question.")
            };
        };

        using var ownerClient = CreateClient(owner.AuthSubject, host);
        using var reviewerClient = CreateClient(reviewer.AuthSubject, host);
        var chatPath = $"/api/companies/{company.Id:D}/agent-chat";
        var created = await AskAsync(createQuestion, alex.Id);
        Assert.Contains(originalBody, created.Body);
        Assert.Contains(sender.EmailAddress, created.Body);
        Assert.Null(created.ApprovalId);

        var edited = await AskAsync(editQuestion, maya.Id);
        Assert.Equal(maya.Id, edited.SenderId);
        Assert.Contains(updatedBody, edited.Body);
        Assert.DoesNotContain(originalBody, edited.Body);

        await host.ExecuteScopeAsync(async scope =>
        {
            var service = scope.ServiceProvider.GetRequiredService<IAgentEmailDraftService>();
            var draft = Assert.Single(await service.ListDraftsAsync(company.Id, owner.Id, default));
            Assert.Equal(2, draft.Version);
            Assert.Null(await service.GetDraftAsync(company.Id, reviewer.Id, draft.DraftId, default));
            var stale = await Assert.ThrowsAsync<AgentEmailDraftException>(() => service.EditAsync(company.Id, owner.Id,
                draft.DraftId, 1, new(null, null, null, "Stale copy"), default));
            Assert.Equal("mailbox_email_draft_stale", stale.ReasonCode);
            var unapproved = await Assert.ThrowsAsync<AgentEmailDraftException>(() => service.QueueSendAsync(company.Id,
                owner.Id, draft.DraftId, draft.Version, Guid.NewGuid(), default));
            Assert.Equal("mailbox_email_approval_required", unapproved.ReasonCode);
        });

        var pending = await AskAsync(sendQuestion, alex.Id);
        Assert.True(pending.ApprovalId.HasValue, pending.Body);
        var approvalId = pending.ApprovalId.Value;
        Assert.Empty(transport.Requests);
        var stepId = Guid.Empty;
        await host.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var approval = await db.ApprovalRequests.IgnoreQueryFilters().Include(item => item.Steps)
                .SingleAsync(item => item.CompanyId == company.Id && item.Id == approvalId);
            Assert.Equal(owner.Id, approval.RequestedByUserId);
            stepId = Assert.Single(approval.Steps).Id;
        });
        var approvalPath = $"/api/companies/{company.Id:D}/approvals/{approvalId:D}";
        var inbox = await reviewerClient.GetFromJsonAsync<NotificationInboxDto>($"/api/companies/{company.Id:D}/inbox");
        Assert.Contains(inbox!.PendingApprovals, item => item.Id == approvalId && item.ActionToolName == AgentMailboxEmailTools.SendDraft);
        var approvalDto = Assert.IsType<ApprovalRequestDto>(await reviewerClient.GetFromJsonAsync<ApprovalRequestDto>(approvalPath));
        var review = Assert.IsType<ApprovalReviewDto>(approvalDto.Review);
        Assert.False(review.ProposalChanged);
        Assert.Contains(review.Comparison, field => field.Key == "sender" && field.Proposed == sender.EmailAddress);
        Assert.Contains(review.Comparison, field => field.Key == "recipient" && field.Proposed == recipient);
        Assert.Contains(review.Comparison, field => field.Key == "subject" && field.Proposed == subject);
        Assert.Contains(review.Comparison, field => field.Key == "body" && field.Proposed == updatedBody);
        using var approved = await reviewerClient.PostAsJsonAsync($"{approvalPath}/decisions",
            new { decision = "approve", stepId, comment = "Reviewed the workshop email.", reviewToken = review.Token });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Empty(transport.Requests);
        var queuedPage = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath));
        Assert.Contains("Status: Queued for delivery", Assert.Single(queuedPage.Messages, message => message.Id == pending.Id).Body);
        await host.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var queued = await db.AgentEmailDrafts.IgnoreQueryFilters()
                .SingleAsync(item => item.CompanyId == company.Id && item.ApprovalRequestId == approvalId);
            Assert.Equal(AgentEmailDraftStatus.Queued, queued.Status);
            Assert.False(await db.AgentExecutionAdmissions.IgnoreQueryFilters().AnyAsync(item =>
                item.CompanyId == company.Id && item.Boundary == "agent_email_delivery"));
        });
        await DispatchAsync(host);
        await DispatchAsync(host);
        await DispatchAsync(host);

        var sent = Assert.Single(transport.Requests);
        Assert.Equal(sender.Id, sent.ConnectionId);
        Assert.Equal(owner.Id, sent.UserId);
        Assert.Equal(sender.EmailAddress, sent.SenderAddress);
        Assert.Equal(recipient, sent.Recipient);
        Assert.Equal(subject, sent.Subject);
        Assert.Equal(updatedBody, sent.Body);
        Assert.False(string.IsNullOrWhiteSpace(sent.IdempotencyKey));

        var sentPage = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath));
        var originalReply = Assert.Single(sentPage.Messages, message => message.Id == pending.Id);
        Assert.Contains("Status: Sent (accepted by the mail provider)", originalReply.Body);
        Assert.DoesNotContain("Queued for delivery", originalReply.Body);
        var reviewerPage = Assert.IsType<SharedAgentChatPageDto>(await reviewerClient.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath));
        Assert.DoesNotContain(reviewerPage.Messages, message => message.Id == pending.Id);

        var sentApproval = Assert.IsType<ApprovalRequestDto>(await reviewerClient.GetFromJsonAsync<ApprovalRequestDto>(approvalPath));
        Assert.Equal("Sent (accepted by the mail provider)", sentApproval.Review!.ExecutionStatus);
        var delivery = await AskAsync(statusQuestion, alex.Id);
        Assert.Contains("Status: Sent (accepted by the mail provider)", delivery.Body);
        Assert.Single(transport.Requests);

        var newEmail = await AskAsync(newSendQuestion, alex.Id);
        Assert.True(newEmail.ApprovalId.HasValue, newEmail.Body);
        Assert.Contains("Workshop agenda", newEmail.Body);
        Assert.Single(transport.Requests);

        var blocked = await AskAsync(blockedSendQuestion, alex.Id);
        Assert.Null(blocked.ApprovalId);
        Assert.Contains("The draft still contains placeholders", blocked.Body);
        Assert.Contains("Workshop follow-up note", blocked.Body);
        Assert.Single(transport.Requests);
        await host.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var draft = await db.AgentEmailDrafts.IgnoreQueryFilters()
                .SingleAsync(item => item.CompanyId == company.Id && item.Subject == "Workshop follow-up note");
            Assert.Equal(AgentEmailDraftStatus.Draft, draft.Status);
            Assert.Null(draft.ApprovalRequestId);
            Assert.Equal(2, await db.ApprovalRequests.IgnoreQueryFilters().CountAsync(item => item.CompanyId == company.Id));
        });

        MailboxConnection MailboxFor(Guid userId, string address, MailboxPurpose purpose)
        {
            var connection = new MailboxConnection(Guid.NewGuid(), company.Id, userId, MailboxProvider.StandardEmail, address, purpose: purpose);
            connection.SetCapabilities(MailboxCapability.SendMessages);
            connection.SetStatus(MailboxConnectionStatus.Active);
            return connection;
        }

        async Task<SharedAgentChatMessageDto> AskAsync(string question, Guid agentId)
        {
            using var accepted = await ownerClient.PostAsJsonAsync(chatPath, new SendSharedAgentChatMessageCommand(question, agentId, Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            await DispatchAsync(host);
            var page = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(chatPath));
            return page.Messages[^1];
        }

        static JsonObject Plan(string name, JsonObject arguments) => new()
        {
            ["state"] = "ready", ["tool"] = name, ["arguments"] = arguments, ["clarification"] = ""
        };
    }

    [Theory]
    [InlineData(false, true, null, "open", false)]
    [InlineData(true, true, null, "open", false)]
    [InlineData(true, false, null, "open", false)]
    [InlineData(true, true, "2", "open", false)]
    [InlineData(false, false, "2", "open", false)]
    [InlineData(true, true, "404", "open", false)]
    [InlineData(true, true, "2", "draft", false)]
    [InlineData(false, false, "2", "cancelled", false)]
    [InlineData(true, true, "2", "open", true)]
    [InlineData(true, true, "2", "draft", true)]
    public async Task Mailbox_request_verifies_the_named_invoice_before_creating_a_draft_or_approval(
        bool fromChatDraft, bool withRecordSet, string? explicitNumberOutsideHistory, string invoice2Status, bool prepareOnly)
    {
        const string listQuestion = "Show overdue customer invoices.";
        const string draftQuestion = "Prepare one outreach email each invoice that is overdue.";
        const string retainedBody = "Hello, could you confirm whether invoice 1 has been paid?\n\nThank you,\nLaura";
        const string retainedSubject = "Payment enquiry for invoice 1";
        var mailOperation = prepareOnly ? SharedAgentChatTurn.MailboxDraftOperation : SharedAgentChatTurn.MailboxSendOperation;
        var requestQuestion = explicitNumberOutsideHistory is { } number
            ? $"{(prepareOnly ? "prepare" : "send")} email for invoice {number} to customer@example.net"
            : fromChatDraft ? "Send the invoice 1 email to customer@example.net"
                : "Send an email about the first invoice to customer@example.net.";
        var reusePriorDraft = fromChatDraft && explicitNumberOutsideHistory is null;
        const string financeTool = "resolve_finance_agent_query";
        var company = new Company(Guid.NewGuid(), "Invoice Mail Company");
        var owner = new User(Guid.NewGuid(), "invoice-owner@example.com", "Owner", "dev-header", "invoice-mail-owner");
        var reviewer = new User(Guid.NewGuid(), "invoice-reviewer@example.com", "Reviewer", "dev-header", "invoice-mail-reviewer");
        var laura = MailboxAgent(company.Id, CoreAgentTemplateIds.Finance, "Laura", "Finance");
        var now = DateTime.UtcNow;
        company.SetFinanceSeedStatus(FinanceSeedingState.Seeded, now, now);
        var customer = new FinanceCounterparty(Guid.NewGuid(), company.Id, "Example customer", "customer", "customer@example.net");
        var invoice = new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id, fromChatDraft ? "1" : "INV-106", now.AddDays(-50),
            now.AddDays(-29), 413.75m, "SEK", "open");
        var other = new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id, fromChatDraft ? "5" : "INV-207", now.AddDays(-50),
            now.AddDays(fromChatDraft ? -35 : -22), 600m, "SEK", "open");
        var nextInvoice = new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id, "2", now.AddDays(-3),
            now.AddDays(15), 219.50m, "SEK", invoice2Status);
        var otherCompany = new Company(Guid.NewGuid(), "Other Invoice Mail Company");
        var otherCustomer = new FinanceCounterparty(Guid.NewGuid(), otherCompany.Id, "Other customer", "customer");
        var foreignInvoice = new FinanceInvoice(Guid.NewGuid(), otherCompany.Id, otherCustomer.Id, "404", now.AddDays(-3),
            now.AddDays(15), 999.99m, "SEK", "open");
        var sender = new MailboxConnection(Guid.NewGuid(), company.Id, owner.Id, MailboxProvider.StandardEmail, "invoices@example.com");
        sender.SetCapabilities(MailboxCapability.SendMessages);
        sender.SetStatus(MailboxConnectionStatus.Active);
        var transport = new RecordingMailboxTransport();
        factory.AgentMailTransport = transport;
        await factory.SeedAsync(db =>
        {
            db.AddRange(company, owner, reviewer, laura, customer, invoice, other, nextInvoice, sender, otherCompany, otherCustomer, foreignInvoice,
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, reviewer.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            return Task.CompletedTask;
        });

        factory.Gateway.Plan = request =>
        {
            var question = CurrentQuestion(request);
            if (question == listQuestion)
                return Route(SharedAgentChatTurn.ToolOperation, laura.Id, question);

            if (question == draftQuestion)
            {
                var previousList = Assert.Single(request.Sources, source => source.Type == "previous_tool_record_set");
                return Route(SharedAgentChatTurn.ComposeOperation, laura.Id, question, recordSetId: previousList.Id);
            }

            Assert.Equal(requestQuestion, question);
            if (!withRecordSet && explicitNumberOutsideHistory is not null)
            {
                Assert.DoesNotContain(request.Sources, source => source.Type == "previous_tool_record_set");
                return Route(mailOperation, laura.Id, question);
            }

            var previous = Assert.Single(request.Sources, source => source.Type == "previous_tool_record_set" &&
                source.Snippet.Contains(fromChatDraft ? draftQuestion : listQuestion, StringComparison.Ordinal));
            var references = JsonNode.Parse(previous.Snippet)!["References"]!.AsArray();
            var expectedReferences = fromChatDraft ? new[] { "5", "1" } : new[] { "INV-106", "INV-207" };
            Assert.Equal(expectedReferences, references.Select(node => node!.GetValue<string>()));
            // Reproduce the live router classifying an explicit send as a draft and pointing to a different invoice.
            var routedOperation = explicitNumberOutsideHistory == "2" ? SharedAgentChatTurn.MailboxDraftOperation : mailOperation;
            var result = Route(routedOperation, laura.Id, question, recordSetId: withRecordSet ? previous.Id : null);
            result["recordPosition"] = !fromChatDraft || withRecordSet ? 1 : 0;
            return result;
        };
        factory.Gateway.SelectTool = request => new() { ["state"] = "ready", ["tool"] =
            request.AllowedTools.Contains(financeTool) ? financeTool : AgentMailboxEmailTools.CreateDraft };
        factory.Gateway.PlanTool = request =>
        {
            var question = Assert.Single(request.Sources, source => source.Type == "current_chat_message").Snippet;
            if (question == listQuestion)
                return new() { ["state"] = "ready", ["tool"] = financeTool, ["clarification"] = "",
                    ["arguments"] = new JsonObject { ["queryText"] = FinanceAgentQueryIntents.WhichCustomersAreOverdue } };

            Assert.Single(request.Sources, source => source.Type == "authorized_invoice_email");
            return new() { ["state"] = "ready", ["tool"] = AgentMailboxEmailTools.CreateDraft, ["clarification"] = "",
                ["arguments"] = new JsonObject { ["recipient"] = "customer@example.net", ["subject"] = "Unverified reminder",
                    ["body"] = "Pay now to avoid service interruption." } };
        };
        factory.Gateway.AnswerTool = _ => new() { ["state"] = "ready", ["answer"] = "Two overdue invoices." };
        factory.Gateway.DraftInvoices = _ => new()
        {
            ["state"] = "ready",
            ["drafts"] = new JsonArray(
                new JsonObject { ["recordId"] = invoice.Id.ToString("D"), ["subject"] = retainedSubject, ["body"] = retainedBody },
                new JsonObject { ["recordId"] = other.Id.ToString("D"), ["subject"] = "Follow-up on invoice 5", ["body"] = "Could you check invoice 5?" })
        };

        using var ownerClient = CreateClient(owner.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        if (fromChatDraft || withRecordSet)
        {
            using var listed = await ownerClient.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(listQuestion, null, Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Accepted, listed.StatusCode);
            await DispatchAsync();
        }
        if (fromChatDraft)
        {
            using var drafted = await ownerClient.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(draftQuestion, null, Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Accepted, drafted.StatusCode);
            await DispatchAsync();
            var draftPage = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
            Assert.Contains(retainedSubject, draftPage.Messages[^1].Body);
            Assert.Null(draftPage.Messages[^1].ApprovalId);
        }
        await factory.SeedAsync(db =>
        {
            db.Add(new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id, "NEW-OLDER", now.AddDays(-50),
                now.AddDays(-40), 999m, "SEK", "open"));
            return Task.CompletedTask;
        });

        using var asked = await ownerClient.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(requestQuestion, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        await DispatchAsync();
        var page = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        var response = page.Messages[^1];
        var refusal = (explicitNumberOutsideHistory, invoice2Status) switch
        {
            ("404", _) => "couldn’t verify customer invoice 404 in this company",
            ("2", "draft") => "Invoice 2 is still a draft",
            ("2", "cancelled") => "Invoice 2 has been cancelled",
            _ => null
        };
        if (refusal is not null)
        {
            Assert.Equal(laura.Id, response.SenderId);
            Assert.Contains(refusal, response.Body);
            if (invoice2Status == "draft")
                Assert.Contains($"/finance/invoices/{nextInvoice.Id:D}?companyId={company.Id:D}", response.Body);
            Assert.Null(response.ApprovalId);
            Assert.Empty(transport.Requests);
            await factory.ExecuteScopeAsync(async scope =>
            {
                var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
                Assert.False(await db.AgentEmailDrafts.IgnoreQueryFilters().AnyAsync(item => item.CompanyId == company.Id));
            });
            return;
        }

        var selectedInvoice = explicitNumberOutsideHistory is null ? invoice : nextInvoice;
        var expectedContent = reusePriorDraft ? retainedBody : explicitNumberOutsideHistory is null ? "SEK 413.75" : "SEK 219.50";
        Assert.Equal(laura.Id, response.SenderId);
        Assert.Contains(reusePriorDraft ? retainedSubject : $"invoice {selectedInvoice.InvoiceNumber}", response.Body);
        Assert.Contains(expectedContent, response.Body);
        if (!reusePriorDraft)
            Assert.Contains(selectedInvoice.DueUtc.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("en-US")), response.Body);
        Assert.DoesNotContain("NEW-OLDER", response.Body);
        Assert.DoesNotContain(fromChatDraft ? "invoice 5" : other.InvoiceNumber, response.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("service interruption", response.Body);
        Assert.Empty(transport.Requests);
        if (prepareOnly)
        {
            Assert.Null(response.ApprovalId);
            Assert.Contains("Draft for review", response.Body);
            await factory.ExecuteScopeAsync(async scope =>
            {
                var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
                var draft = await db.AgentEmailDrafts.IgnoreQueryFilters().SingleAsync(item => item.CompanyId == company.Id);
                Assert.Contains("invoice 2", draft.Subject);
                Assert.Null(draft.ApprovalRequestId);
            });
            return;
        }

        Assert.True(response.ApprovalId.HasValue, response.Body);
        using var reviewerClient = CreateClient(reviewer.AuthSubject);
        var approvalPath = $"/api/companies/{company.Id:D}/approvals/{response.ApprovalId:D}";
        var approval = Assert.IsType<ApprovalRequestDto>(await reviewerClient.GetFromJsonAsync<ApprovalRequestDto>(approvalPath));
        var review = Assert.IsType<ApprovalReviewDto>(approval.Review);
        Assert.Contains(review.Comparison, field => field.Proposed?.Contains(expectedContent,
            StringComparison.Ordinal) == true);
        var stepId = Guid.Empty;
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            stepId = (await db.ApprovalRequests.IgnoreQueryFilters().Include(item => item.Steps)
                .SingleAsync(item => item.CompanyId == company.Id && item.Id == response.ApprovalId)).Steps.Single().Id;
        });
        using var approved = await reviewerClient.PostAsJsonAsync($"{approvalPath}/decisions",
            new { decision = "approve", stepId, comment = "Reviewed invoice details.", reviewToken = review.Token });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        await DispatchAsync();
        await DispatchAsync();
        var delivery = Assert.Single(transport.Requests);
        if (reusePriorDraft)
        {
            Assert.Equal(retainedBody, delivery.Body);
            Assert.Equal(retainedSubject, delivery.Subject);
        }
        else
            Assert.Contains($"invoice {selectedInvoice.InvoiceNumber}", delivery.Body);
    }

    private static Agent MailboxAgent(Guid companyId, string template, string name, string department) =>
        new(Guid.NewGuid(), companyId, template, name, $"{department} Manager", department,
            null, AgentSeniority.Lead, AgentStatus.Active, AgentAutonomyLevel.Level2,
            escalationRules: new Dictionary<string, JsonNode?> { ["escalateTo"] = JsonValue.Create("owner") });

    private sealed class RecordingMailboxTransport : IAgentMailboxDeliveryTransport
    {
        public List<AgentMailboxDeliveryRequest> Requests { get; } = [];

        public Task<MailboxSubmissionResult> SendAsync(AgentMailboxDeliveryRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new MailboxSubmissionResult(MailboxSubmissionOutcome.Accepted, "message-1", "provider-1", null, null));
        }
    }
}
