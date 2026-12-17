using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Chat;
using VirtualCompany.Application.Cockpit;
using VirtualCompany.Application.Finance;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared;
using VirtualCompany.Shared.Contracts.Chat;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed partial class SharedAgentChatIntegrationTests : IDisposable
{
    private readonly SharedChatFactory factory = new();

    [Fact]
    public async Task Invoice_status_checks_supplier_and_customer_records_within_the_active_company()
    {
        var company = new Company(Guid.NewGuid(), "Invoice Status");
        var foreign = new Company(Guid.NewGuid(), "Other Invoice Status");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var finance = new Agent(Guid.NewGuid(), company.Id, CoreAgentTemplateIds.Finance, "Morgan", "Finance Manager", "Finance",
            null, AgentSeniority.Lead, AgentStatus.Active);
        var supplier = new FinanceCounterparty(Guid.NewGuid(), company.Id, "Sample supplier", "supplier", null);
        var customer = new FinanceCounterparty(Guid.NewGuid(), company.Id, "Sample customer", "customer", null);
        var foreignSupplier = new FinanceCounterparty(Guid.NewGuid(), foreign.Id, "Other supplier", "supplier", null);
        var today = DateTime.UtcNow.Date;
        var bill = new FinanceBill(Guid.NewGuid(), company.Id, supplier.Id, "BILL-814", today, today.AddDays(10),
            1250m, "SEK", "approved", postingStatus: FinanceDocumentPostingStatuses.Draft);
        var sharedBill = new FinanceBill(Guid.NewGuid(), company.Id, supplier.Id, "MATCH-8", today, today.AddDays(10),
            250m, "SEK", "approved", postingStatus: FinanceDocumentPostingStatuses.Draft);
        var invoice = new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id, "MATCH-8", today, today.AddDays(10),
            400m, "SEK", "open");
        var foreignBill = new FinanceBill(Guid.NewGuid(), foreign.Id, foreignSupplier.Id, "OTHER-814", today, today.AddDays(10),
            500m, "SEK", "approved", postingStatus: FinanceDocumentPostingStatuses.Draft);
        company.SetFinanceSeedStatus(FinanceSeedingState.Seeded, today, today);
        await factory.SeedAsync(db =>
        {
            db.AddRange(company, foreign, owner, finance, supplier, customer, foreignSupplier, bill, sharedBill, invoice, foreignBill,
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            return Task.CompletedTask;
        });
        factory.Gateway.Plan = request => Route("reply", finance.Id, CurrentQuestion(request));

        using var client = CreateClient(owner.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        async Task<SharedAgentChatMessageDto> AskAsync(string question)
        {
            using var response = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(question, null, Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            await DispatchAsync();
            var page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
            return page.Messages[^1];
        }

        var answer = await AskAsync("What is status of this invoice bill-814");
        Assert.Equal(finance.Id, answer.SenderId);
        Assert.Null(answer.InvoiceFollowUp);
        Assert.Contains("Supplier bill BILL-814", answer.Body);
        Assert.Contains("Bill review approved", answer.Body);
        Assert.Contains("Unposted", answer.Body);
        Assert.Contains($"/finance/supplier-bills/{bill.Id:D}?companyId={company.Id:D}", answer.Body);

        var unprepared = await AskAsync("Post it to accounting");
        Assert.Equal(finance.Id, unprepared.SenderId);
        Assert.Contains("The bill’s business review is complete", unprepared.Body);
        Assert.Contains("The next step is to prepare the accounting entry", unprepared.Body);
        Assert.Contains($"/finance/supplier-bills/{bill.Id:D}?companyId={company.Id:D}#native-accounting-heading", unprepared.Body);
        Assert.Null(unprepared.ApprovalId);
        var retry = await AskAsync("Post it to accounting");
        Assert.Equal(unprepared.Body, retry.Body);

        var ambiguous = await AskAsync("What is the status of invoice MATCH-8?");
        Assert.Contains("More than one invoice matches", ambiguous.Body);
        Assert.DoesNotContain("/finance/", ambiguous.Body);

        var customerAnswer = await AskAsync("What is the status of customer invoice MATCH-8?");
        Assert.Contains($"/finance/invoices/{invoice.Id:D}?companyId={company.Id:D}", customerAnswer.Body);
        var postingStatus = await AskAsync("Did it post?");
        Assert.Equal(finance.Id, postingStatus.SenderId);
        Assert.Contains($"/finance/invoices/{invoice.Id:D}?companyId={company.Id:D}", postingStatus.Body);
        Assert.Null(postingStatus.ApprovalId);
        var unrelated = await AskAsync("Post it to accounting");
        Assert.Contains($"/finance/invoices/{invoice.Id:D}?companyId={company.Id:D}", unrelated.Body);
        Assert.Null(unrelated.ApprovalId);

        var unavailable = await AskAsync("What is the status of supplier invoice OTHER-814?");
        Assert.Contains("couldn’t find", unavailable.Body);
        Assert.DoesNotContain(foreignBill.Id.ToString(), unavailable.Body);
        Assert.DoesNotContain("Other supplier", unavailable.Body);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Invoice_follow_up_binds_the_previous_private_record_set_and_reads_current_collections_evidence(
        bool routedToMailbox, bool withRecordSet)
    {
        var company = new Company(Guid.NewGuid(), "Collections Chat");
        var foreign = new Company(Guid.NewGuid(), "Other Collections");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var peer = new User(Guid.NewGuid(), "collections-chat-peer@example.com", "Peer", "dev-header", "collections-chat-peer");
        var finance = new Agent(Guid.NewGuid(), company.Id, CoreAgentTemplateIds.Finance, "Morgan", "Finance Manager", "Finance",
            null, AgentSeniority.Lead, AgentStatus.Active);
        var customer = new FinanceCounterparty(Guid.NewGuid(), company.Id, "Sample customer", "customer", "sample@example.com");
        var now = DateTime.UtcNow;
        var foreignCustomer = new FinanceCounterparty(Guid.NewGuid(), foreign.Id, "Other customer", "customer", "other@example.com");
        var foreignInvoice = new FinanceInvoice(Guid.NewGuid(), foreign.Id, foreignCustomer.Id, "FOREIGN",
            now.AddDays(-50), now.AddDays(-25), 999m, "SEK", "open");
        var invoices = Enumerable.Range(1, 3).Select(number => new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id,
            $"INV-{number}", now.AddDays(-50), now.AddDays(-30 + number), 100m * number, "SEK", "open")).ToArray();
        company.SetFinanceSeedStatus(FinanceSeedingState.Seeded, now, now);
        await factory.SeedAsync(db =>
        {
            db.AddRange(company, owner, peer, finance, customer,
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, peer.Id, CompanyMembershipRole.Admin, CompanyMembershipStatus.Active));
            db.AddRange(foreign, foreignCustomer, foreignInvoice);
            db.FinanceInvoices.AddRange(invoices);
            return Task.CompletedTask;
        });

        const string list = "show overdue customer invoices";
        const string followUp = "what is the next step for each of the invoices";
        const string draftRequest = "prepare one outreach email each invoice that is overdue";
        const string tool = "resolve_finance_agent_query";
        factory.Gateway.Plan = request =>
        {
            var question = CurrentQuestion(request);
            if (question == draftRequest)
            {
                var previous = Assert.Single(request.Sources, source => source.Type == "previous_tool_record_set" &&
                    source.Snippet.Contains(followUp, StringComparison.Ordinal));
                return Route(routedToMailbox ? SharedAgentChatTurn.MailboxDraftOperation : SharedAgentChatTurn.ComposeOperation,
                    finance.Id, question, recordSetId: withRecordSet ? previous.Id : null);
            }
            if (question == followUp)
            {
                var previous = Assert.Single(request.Sources, source => source.Type == "previous_tool_record_set");
                Assert.Contains(list, previous.Snippet);
                Assert.Contains(finance.Id.ToString(), previous.Snippet);
            }
            return Route(SharedAgentChatTurn.ToolOperation, finance.Id, question);
        };
        factory.Gateway.SelectTool = request => new() { ["state"] = "ready",
            ["tool"] = request.AllowedTools.Contains(tool) ? tool : "" };
        factory.Gateway.PlanTool = request =>
        {
            var question = Assert.Single(request.Sources, source => source.Type == "current_chat_message").Snippet;
            var output = new JsonObject { ["state"] = "ready", ["tool"] = tool, ["clarification"] = "" };
            if (question == list)
            {
                output["arguments"] = new JsonObject { ["queryText"] = "which_customers_are_overdue" };
                return output;
            }
            Assert.NotEqual(draftRequest, question);
            var set = Assert.Single(request.Sources, source => source.Type == "previous_tool_record_set");
            output["recordSetId"] = set.Id;
            output["arguments"] = new JsonObject
            {
                ["queryText"] = "review_customer_invoice_follow_up",
                // A supplied array cannot override the referenced record set.
                ["invoiceIds"] = new JsonArray(JsonValue.Create(foreignInvoice.Id))
            };
            return output;
        };
        factory.Gateway.DraftInvoices = request =>
        {
            var evidence = JsonNode.Parse(string.Concat(request.Sources.Where(source => source.Type == "authorized_tool_result")
                .Select(source => source.Snippet)))!;
            var items = evidence["result"]!["items"]!.AsArray();
            Assert.Equal(invoices.Select(invoice => invoice.Id.ToString()), items.Select(item => item!["recordId"]!.GetValue<string>()));
            Assert.False(evidence["externalProviderHistoryVerified"]!.GetValue<bool>());
            Assert.Null(items[1]!["outstanding"]);
            Assert.Null(items[2]!["outstanding"]);
            Assert.Null(items[2]!["recordedPaid"]);
            Assert.Null(items[2]!["provider"]);
            Assert.True(items[2]!["needsPaymentReconciliation"]!.GetValue<bool>());
            Assert.Empty(request.AllowedTools);
            var output = new JsonObject { ["state"] = "ready", ["drafts"] = new JsonArray(items.Reverse().Select(item => (JsonNode)new JsonObject
            {
                ["recordId"] = item!["recordId"]!.DeepClone(),
                ["subject"] = $"Payment enquiry for {item["reference"]!.GetValue<string>()}",
                ["body"] = "Could you confirm the payment status?"
            }).ToArray()) };
            Assert.True(ToolJsonSchemaValidator.Validate(output, request.StructuredResultSchema!, out var errors), string.Join(" ", errors));
            return output;
        };
        factory.Gateway.AnswerTool = request =>
        {
            var evidence = JsonNode.Parse(string.Concat(request.Sources.Where(source => source.Type == "authorized_tool_result")
                .Select(source => source.Snippet)))!;
            var items = evidence["result"]!["items"]!.AsArray();
            Assert.Equal(invoices.Select(invoice => invoice.Id.ToString()), items.Select(item => item!["recordId"]!.GetValue<string>()));
            var question = Assert.Single(request.Sources, source => source.Type == "resolved_chat_request").Snippet;
            if (question == list)
                return new() { ["state"] = "ready", ["answer"] = "Three overdue invoices." };

            var dispute = items[0]!;
            Assert.Equal("open", dispute["disputeStatus"]!.GetValue<string>());
            Assert.Contains("dispute", dispute["nextStep"]!.GetValue<string>());
            var reminder = items[1]!;
            Assert.Equal(30m, reminder["recentPayments"]![0]!["allocatedAmount"]!.GetValue<decimal>());
            Assert.Equal(170m, reminder["outstanding"]!.GetValue<decimal>());
            Assert.Equal("awaiting_approval", reminder["recentReminders"]![0]!["draftStatus"]!.GetValue<string>());
            Assert.Contains("existing reminder draft", reminder["nextStep"]!.GetValue<string>());
            Assert.Contains("recorded promise", items[2]!["nextStep"]!.GetValue<string>());
            return new() { ["state"] = "ready", ["answer"] = string.Join("\n", items.Select(item =>
                $"{item!["reference"]!.GetValue<string>()}: {item["nextStep"]!.GetValue<string>()}")) };
        };

        using var client = CreateClient(owner.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        using var first = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(list, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await DispatchAsync();
        var prior = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal("Three overdue invoices.", prior.Messages[^1].Body);
        var card = Assert.IsType<SharedAgentChatOverdueInvoices>(prior.Messages[^1].OverdueInvoices);
        Assert.Equal(3, card.InvoiceCount);
        Assert.Equal("Sample customer", card.SingleCustomer);
        Assert.Equal(new SharedAgentChatInvoiceTotal("SEK", 600m), Assert.Single(card.Totals));
        Assert.Equal(invoices.Select(x => x.Id), card.Invoices.Select(x => x.InvoiceId));
        Assert.Null(prior.Messages[^1].InvoiceFollowUp);

        await factory.SeedAsync(db =>
        {
            var dispute = new CustomerCollectionCase(Guid.NewGuid(), company.Id, customer.Id, invoices[0].Id, now);
            dispute.RecordDispute(50m, "Quantity disputed", owner.Id, null, now);
            var reminder = new CustomerCollectionCase(Guid.NewGuid(), company.Id, customer.Id, invoices[1].Id, now);
            var promise = new CustomerCollectionCase(Guid.NewGuid(), company.Id, customer.Id, invoices[2].Id, now);
            promise.RecordPromise(300m, DateOnly.FromDateTime(now.AddDays(3)), owner.Id, null, now);
            var payment = new Payment(Guid.NewGuid(), company.Id, "incoming", 30m, "SEK", now.AddDays(-1), "ach", "completed", "partial");
            db.AddRange(dispute, reminder, promise, payment,
                new PaymentAllocation(Guid.NewGuid(), company.Id, payment.Id, invoices[1].Id, null, 30m, "SEK"),
                new CustomerReminderDraft(Guid.NewGuid(), company.Id, reminder.Id, invoices[1].Id, customer.Id, null,
                    1, "sample@example.com", "Reminder", "Draft reminder", 170m, "SEK", "hash", "draft", true, null, owner.Id, now),
                new FinanceInvoice(Guid.NewGuid(), company.Id, customer.Id, "NEW-OVERDUE", now.AddDays(-20), now.AddDays(-1), 400m, "SEK", "open"));
            return Task.CompletedTask;
        });
        using var second = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(followUp, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        await DispatchAsync();
        var page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(finance.Id, page.Messages[^1].SenderId);
        Assert.Contains("INV-1: Resolve the recorded dispute", page.Messages[^1].Body);
        Assert.Contains("INV-2: Review the existing reminder draft", page.Messages[^1].Body);
        Assert.Contains("INV-3: Check the recorded promise date", page.Messages[^1].Body);
        Assert.DoesNotContain("NEW-OVERDUE", page.Messages[^1].Body);
        Assert.Null(page.Messages[^1].OverdueInvoices);
        var followUpCard = Assert.IsType<SharedAgentChatInvoiceFollowUp>(page.Messages[^1].InvoiceFollowUp);
        Assert.InRange(followUpCard.ObservedDate, DateOnly.FromDateTime(now), DateOnly.FromDateTime(DateTime.UtcNow));
        Assert.Equal(0, followUpCard.UnavailableCount);
        Assert.Equal(invoices.Select(x => x.Id), followUpCard.Invoices.Select(x => x.InvoiceId));
        var reminderRow = followUpCard.Invoices[1];
        Assert.Equal("INV-2", reminderRow.Reference);
        Assert.Equal("Sample customer", reminderRow.Customer);
        Assert.Equal(DateOnly.FromDateTime(invoices[1].DueUtc), reminderRow.DueDate);
        Assert.Equal(170m, reminderRow.Outstanding);
        Assert.Equal("SEK", reminderRow.Currency);
        Assert.Equal(invoices[1].SettlementStatus, reminderRow.SettlementStatus);
        Assert.Contains("Resolve the recorded dispute", followUpCard.Invoices[0].NextStep);
        Assert.Contains("Review the existing reminder draft", reminderRow.NextStep);
        Assert.Contains("Check the recorded promise date", followUpCard.Invoices[2].NextStep);

        await factory.SeedAsync(async db =>
        {
            var payment = new Payment(Guid.NewGuid(), company.Id, "incoming", 20m, "SEK", now, "ach", "completed", "recent");
            db.AddRange(payment, new PaymentAllocation(Guid.NewGuid(), company.Id, payment.Id, invoices[1].Id, null, 20m, "SEK"));
            var invoice = await db.FinanceInvoices.IgnoreQueryFilters().SingleAsync(row => row.Id == invoices[2].Id);
            db.Entry(invoice).Property("ProviderKey").CurrentValue = "fortnox";
            var pending = new Payment(Guid.NewGuid(), company.Id, "incoming", 777m, "SEK", now, "ach", "pending", "pending");
            db.AddRange(pending, new PaymentAllocation(Guid.NewGuid(), company.Id, pending.Id, invoice.Id, null, 777m, "SEK"));
        });
        using var third = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(draftRequest, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, third.StatusCode);
        await DispatchAsync();
        var draftPage = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        var draft = draftPage.Messages[^1];
        Assert.Equal(finance.Id, draft.SenderId);
        Assert.Null(draft.InvoiceFollowUp);
        Assert.Null(draft.ApprovalId);
        Assert.Contains("Verify the latest balances, posted payments and prior reminders in Fortnox", draft.Body);
        Assert.Contains("Reconcile the recorded payments for INV-2, INV-3", draft.Body);
        Assert.DoesNotContain("777", draft.Body);
        Assert.Equal(3, draft.Body.Split("Subject: Payment enquiry for ", StringSplitOptions.None).Length - 1);
        foreach (var invoice in invoices)
            Assert.Contains($"Subject: Payment enquiry for {invoice.InvoiceNumber}", draft.Body);
        Assert.True(draft.Body.IndexOf("Subject: Payment enquiry for INV-1", StringComparison.Ordinal) <
            draft.Body.IndexOf("Subject: Payment enquiry for INV-3", StringComparison.Ordinal));
        Assert.DoesNotContain("NEW-OVERDUE", draft.Body);

        using var peerClient = CreateClient(peer.AuthSubject);
        var peerPage = Assert.IsType<SharedAgentChatPageDto>(await peerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.DoesNotContain(peerPage.Messages, message => message.Id == page.Messages[^1].Id || message.InvoiceFollowUp is not null);
        Assert.DoesNotContain(peerPage.Messages, message => message.Id == draft.Id);

        await factory.ExecuteScopeAsync(async scope =>
        {
            var history = await scope.ServiceProvider.GetRequiredService<ICustomerCollectionsService>()
                .GetInvoiceFollowUpAsync(company.Id, [invoices[0].Id, foreignInvoice.Id], default);
            Assert.Equal(1, history.UnavailableCount);
            Assert.Equal(invoices[0].Id, Assert.Single(history.Items).RecordId);
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.Equal(1, await db.CustomerReminderDrafts.IgnoreQueryFilters().CountAsync(row => row.CompanyId == company.Id));
            Assert.False(await db.CustomerReminderDeliveries.IgnoreQueryFilters().AnyAsync(row => row.CompanyId == company.Id));
            var attempts = await db.ToolExecutionAttempts.IgnoreQueryFilters().Where(row => row.CompanyId == company.Id).ToListAsync();
            Assert.Equal(3, attempts.Count);
            Assert.All(attempts, attempt => Assert.Equal(ToolActionType.Read, attempt.ActionType));
            var current = attempts.MaxBy(attempt => attempt.CreatedUtc)!;
            Assert.Equal(150m, current.ResultPayload["payload"]!["data"]!["result"]!["items"]![1]!["outstanding"]!.GetValue<decimal>());
            Assert.Equal("pending", current.ResultPayload["payload"]!["data"]!["result"]!["items"]![2]!["recentPayments"]![0]!["paymentStatus"]!.GetValue<string>());
        });
        await factory.SeedAsync(async db =>
        {
            var membership = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company.Id && x.UserId == owner.Id);
            membership.UpdateRole(CompanyMembershipRole.Employee);
        });
        var afterRevocation = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.All(afterRevocation.Messages, message =>
        {
            Assert.Null(message.OverdueInvoices);
            Assert.Null(message.InvoiceFollowUp);
        });
        Assert.DoesNotContain(afterRevocation.Messages, message => message.Body.Contains("Subject: Payment enquiry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Writing_requests_can_fall_back_to_chat_without_executing_a_tool()
    {
        var company = new Company(Guid.NewGuid(), "General Writing Chat");
        var user = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var sales = new Agent(Guid.NewGuid(), company.Id, CoreAgentTemplateIds.Sales, "Alex", "Sales Manager", "Sales",
            null, AgentSeniority.Lead, AgentStatus.Active, AgentAutonomyLevel.Level2,
            tools: new Dictionary<string, JsonNode?>
            {
                ["allowed"] = new JsonArray(JsonValue.Create("tasks.get"), JsonValue.Create("tasks.update_status")),
                ["actions"] = new JsonArray(JsonValue.Create("read"), JsonValue.Create("execute"))
            },
            scopes: new Dictionary<string, JsonNode?>
            {
                ["read"] = new JsonArray(JsonValue.Create("tasks")),
                ["execute"] = new JsonArray(JsonValue.Create("tasks"))
            });
        await factory.SeedAsync(db =>
        {
            db.AddRange(company, user, sales, new CompanyMembership(Guid.NewGuid(), company.Id, user.Id,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            return Task.CompletedTask;
        });

        const string question = "Write a short update for the sales team about how we'll review the launch plan next week.";
        factory.Gateway.Plan = request => Route(SharedAgentChatTurn.ComposeOperation, sales.Id, CurrentQuestion(request));
        factory.Gateway.PlanTool = request =>
        {
            Assert.Contains("tasks.get", request.AllowedTools);
            Assert.DoesNotContain("tasks.update_status", request.AllowedTools);
            Assert.DoesNotContain("execute", request.AllowedActionTypes);
            return new() { ["state"] = "ready", ["tool"] = "tasks.update_status", ["arguments"] = new JsonObject(),
                ["clarification"] = "" };
        };
        const string draft = "Draft\n\nHi team, next week we’ll review the launch plan and agree on owners and next steps.";
        factory.Gateway.AnswerTool = request =>
        {
            Assert.Equal(sales.Id, request.AgentId);
            Assert.Empty(request.AllowedTools);
            Assert.DoesNotContain(request.Sources, source => source.Type == "authorized_tool_result");
            Assert.Contains(request.Sources, source => source.Type == "current_chat_message" && source.Snippet == question);
            return new() { ["state"] = "ready", ["answer"] = draft };
        };

        using var client = CreateClient(user.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        using var response = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(question, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await DispatchAsync();
        var page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(sales.Id, page.Messages[^1].SenderId);
        Assert.Equal(draft, page.Messages[^1].Body);
        Assert.Null(page.Messages[^1].ApprovalId);
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.False(await db.ToolExecutionAttempts.IgnoreQueryFilters().AnyAsync(row => row.CompanyId == company.Id));
        });
    }

    [Fact]
    public async Task Only_the_requester_can_receive_a_tool_answer_before_the_single_reply_is_saved()
    {
        var company = new Company(Guid.NewGuid(), "Streaming Company");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var peer = new User(Guid.NewGuid(), "shared-chat-member@example.com", "Peer", "dev-header", "shared-chat-member");
        var agent = new Agent(Guid.NewGuid(), company.Id, CoreAgentTemplateIds.Finance, "Laura", "Finance Manager", "Finance",
            null, AgentSeniority.Lead, AgentStatus.Active);
        var now = DateTime.UtcNow;
        var account = new FinanceAccount(Guid.NewGuid(), company.Id, "1930", "Cash", "asset", "SEK", 0m, now.AddDays(-2));
        company.SetFinanceSeedStatus(FinanceSeedingState.Seeded, now, now);
        await factory.SeedAsync(db =>
        {
            db.AddRange(company, owner, peer, agent, account,
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, peer.Id, CompanyMembershipRole.Admin, CompanyMembershipStatus.Active),
                new FinanceBalance(Guid.NewGuid(), company.Id, account.Id, now.AddDays(-1), 200m, "SEK"));
            return Task.CompletedTask;
        });

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var route = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var planTool = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeAnswer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string answer = "Available cash is SEK 200.";
        factory.Gateway.BeforeReasoning = (request, ct) => request.CapabilityId switch
        {
            SharedAgentChatTurn.RouteCapability => route.Task.WaitAsync(ct),
            SharedAgentChatTools.PlanCapability => planTool.Task.WaitAsync(ct),
            _ => Task.CompletedTask
        };
        factory.Gateway.Plan = request => Route(SharedAgentChatTurn.ToolOperation, agent.Id, CurrentQuestion(request));
        factory.Gateway.SelectTool = request => new() { ["state"] = "ready",
            ["tool"] = request.AllowedTools.Contains("get_cash_balance") ? "get_cash_balance" : "" };
        factory.Gateway.PlanTool = _ => new() { ["state"] = "ready", ["tool"] = "get_cash_balance",
            ["arguments"] = new JsonObject(), ["clarification"] = "" };
        factory.Gateway.AnswerTool = _ => new() { ["state"] = "ready", ["answer"] = answer };
        factory.Gateway.StreamAnswer = async (request, field, update, ct) =>
        {
            Assert.Equal(SharedAgentChatTools.AnswerCapability, request.CapabilityId);
            Assert.Equal("answer", field);
            Assert.Empty(request.AllowedTools);
            Assert.Empty(request.AllowedActionTypes);
            Assert.Contains(request.Sources, source => source.Type == "authorized_tool_result" && source.Snippet.Contains("200"));
            await writeAnswer.Task.WaitAsync(deadline.Token);
            await update("Available cash is", ct);
            await finish.Task.WaitAsync(deadline.Token);
        };

        using var sender = CreateClient(owner.AuthSubject);
        using var other = CreateClient(peer.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        var command = new SendSharedAgentChatMessageCommand("What is our available cash?", null, Guid.NewGuid());
        using var sent = await sender.PostAsJsonAsync(path, command, JsonSerializerOptions.Web, deadline.Token);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        var submission = Assert.IsType<SharedAgentChatSubmission>(
            await sent.Content.ReadFromJsonAsync<SharedAgentChatSubmission>(deadline.Token));

        var streamPath = $"{path}/answers/{command.ClientRequestId:D}/stream";
        var progressPath = $"{streamPath}?includeProgress=true";
        using var rejected = await other.GetAsync(progressPath, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        using var response = await sender.GetAsync(progressPath, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(deadline.Token));
        using var legacyResponse = await sender.GetAsync(streamPath, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        using var legacyReader = new StreamReader(await legacyResponse.Content.ReadAsStreamAsync(deadline.Token));
        var job = DispatchAsync();
        try
        {
            var routing = await ReadUpdateAsync(reader, deadline.Token);
            Assert.Equal(SharedAgentChatProgressPhase.Routing, routing.Progress);
            Assert.Null(routing.AgentId);
            Assert.Equal(submission.ReplyId, routing.ReplyId);
            Assert.Empty(routing.Text);
            route.TrySetResult();

            var assigned = await ReadUpdateAsync(reader, deadline.Token);
            Assert.Equal(SharedAgentChatProgressPhase.ReviewingRequest, assigned.Progress);
            Assert.Equal(agent.Id, assigned.AgentId);
            Assert.Equal(submission.ReplyId, assigned.ReplyId);
            Assert.Empty(assigned.Text);
            planTool.TrySetResult();

            var preparing = await ReadUpdateAsync(reader, deadline.Token);
            if (preparing.Progress == SharedAgentChatProgressPhase.CheckingRecords)
                preparing = await ReadUpdateAsync(reader, deadline.Token);
            Assert.Equal(SharedAgentChatProgressPhase.PreparingReply, preparing.Progress);
            Assert.Equal(agent.Id, preparing.AgentId);
            Assert.Empty(preparing.Text);
            writeAnswer.TrySetResult();

            var preview = await ReadUpdateAsync(reader, deadline.Token);
            Assert.Equal(submission.ReplyId, preview.ReplyId);
            Assert.Equal(agent.Id, preview.AgentId);
            Assert.Equal("Available cash is", preview.Text);
            Assert.Null(preview.Progress);
            Assert.False(preview.IsComplete);
            Assert.Equal(preview, await ReadUpdateAsync(legacyReader, deadline.Token));
            var pending = Assert.IsType<SharedAgentChatPageDto>(await sender.GetFromJsonAsync<SharedAgentChatPageDto>(path, deadline.Token));
            Assert.DoesNotContain(pending.Messages, message => message.Id == preview.ReplyId);

            finish.TrySetResult();
            var completed = await ReadUpdateAsync(reader, deadline.Token);
            Assert.True(completed.IsComplete);
            Assert.Equal(preview.ReplyId, completed.ReplyId);
            Assert.Empty(completed.Text);
            var saved = Assert.IsType<SharedAgentChatPageDto>(await sender.GetFromJsonAsync<SharedAgentChatPageDto>(path, deadline.Token));
            Assert.Equal(answer, Assert.Single(saved.Messages, message => message.Id == preview.ReplyId).Body);
        }
        finally
        {
            route.TrySetResult();
            planTool.TrySetResult();
            writeAnswer.TrySetResult();
            finish.TrySetResult();
            await job;
        }
    }

    private static async Task<SharedAgentChatAnswerUpdate> ReadUpdateAsync(StreamReader reader, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
            if (line.StartsWith("data:", StringComparison.Ordinal))
                return JsonSerializer.Deserialize<SharedAgentChatAnswerUpdate>(line[5..], JsonSerializerOptions.Web)!;
        throw new EndOfStreamException("No chat update arrived.");
    }

    [Fact]
    public async Task Shared_chat_dispatches_once_per_turn_and_only_shares_company_transcript()
    {
        var company = new Company(Guid.NewGuid(), "Shared Chat Company");
        var otherCompany = new Company(Guid.NewGuid(), "Different Chat Company");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var member = new User(Guid.NewGuid(), "shared-chat-member@example.com", "Member", "dev-header", "shared-chat-member");
        var finance = AgentFor(company.Id, "Finley", AgentStatus.Active);
        var sales = AgentFor(company.Id, "Sierra", AgentStatus.Active);
        var paused = AgentFor(company.Id, "Noah", AgentStatus.Paused);
        var otherAgent = AgentFor(otherCompany.Id, "Other agent", AgentStatus.Active);
        var privateThread = new Conversation(Guid.NewGuid(), company.Id, ChatChannelTypes.DirectAgent, null, owner.Id, finance.Id);
        factory.Gateway.Plan = request => Route("reply", sales.Id, CurrentQuestion(request));

        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(company, otherCompany);
            db.Users.AddRange(owner, member);
            db.CompanyMemberships.AddRange(
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, member.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            db.Agents.AddRange(finance, sales, paused, otherAgent);
            db.Conversations.Add(privateThread);
            db.Messages.Add(new Message(Guid.NewGuid(), company.Id, privateThread.Id, ChatSenderTypes.User,
                owner.Id, ChatMessageTypes.Text, "Private chat content"));
            return Task.CompletedTask;
        });

        using var ownerClient = CreateClient(owner.AuthSubject);
        using var memberClient = CreateClient(member.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        var foreignPath = $"/api/companies/{otherCompany.Id:D}/agent-chat";
        var broadcast = new SendSharedAgentChatMessageCommand("What should the team discuss?", null, Guid.NewGuid());

        using var deniedRead = await ownerClient.GetAsync(foreignPath);
        Assert.Equal(HttpStatusCode.Forbidden, deniedRead.StatusCode);
        using var deniedWrite = await ownerClient.PostAsJsonAsync(foreignPath, broadcast);
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);
        using var foreignRecipient = await ownerClient.PostAsJsonAsync(path, broadcast with { AgentId = otherAgent.Id });
        Assert.Equal(HttpStatusCode.BadRequest, foreignRecipient.StatusCode);
        using var pausedRecipient = await ownerClient.PostAsJsonAsync(path, broadcast with { AgentId = paused.Id });
        Assert.Equal(HttpStatusCode.BadRequest, pausedRecipient.StatusCode);

        using var broadcastResponse = await ownerClient.PostAsJsonAsync(path, broadcast);
        Assert.Equal(HttpStatusCode.Accepted, broadcastResponse.StatusCode);
        using var retry = await ownerClient.PostAsJsonAsync(path, broadcast);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        using var mismatch = await ownerClient.PostAsJsonAsync(path, broadcast with { Body = "Different message" });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        await DispatchAsync();

        var firstPage = Assert.IsType<SharedAgentChatPageDto>(await memberClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(member.Id, firstPage.CurrentUserId);
        var userMessage = Assert.Single(firstPage.Messages, message => message.SenderType == ChatSenderTypes.User);
        Assert.Equal(owner.Id, userMessage.SenderId);
        Assert.Equal("Owner", userMessage.SenderName);
        Assert.Equal(broadcast.Body, userMessage.Body);
        Assert.Equal(sales.Id, Assert.Single(firstPage.Messages, message => message.SenderType == ChatSenderTypes.Agent).SenderId);
        Assert.DoesNotContain(firstPage.Agents, agent => agent.Id == otherAgent.Id);
        Assert.False(Assert.Single(firstPage.Agents, agent => agent.Id == paused.Id).CanReceive);
        Assert.Equal(finance.AvatarUrl, Assert.Single(firstPage.Agents, agent => agent.Id == finance.Id).AvatarUrl);

        using var namedResponse = await memberClient.PostAsJsonAsync(path,
            new SendSharedAgentChatMessageCommand("Finley, what should I bring?", finance.Id, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, namedResponse.StatusCode);
        await DispatchAsync();
        await DispatchAsync();

        var finalPage = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(4, finalPage.Messages.Count);
        Assert.Equal(finance.Id, Assert.Single(finalPage.Messages, message => message.SenderId == member.Id).AgentId);
        Assert.Equal(finance.Id, finalPage.Messages[^1].SenderId);
        Assert.Equal(4, factory.Gateway.Requests.Count);
        Assert.All(factory.Gateway.Requests, request =>
        {
            Assert.Equal(company.Id, request.CompanyId);
            Assert.Empty(request.AllowedTools);
            Assert.Empty(request.AllowedActionTypes);
            Assert.DoesNotContain(request.Sources, source => source.Snippet.Contains("Private chat content", StringComparison.Ordinal));
        });
        Assert.Contains(factory.Gateway.Requests[^1].Sources, source => source.Snippet == broadcast.Body);

        factory.Gateway.Fail = true;
        using var failedReply = await memberClient.PostAsJsonAsync(path,
            new SendSharedAgentChatMessageCommand("Can you take another look?", finance.Id, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, failedReply.StatusCode);
        await DispatchAsync();
        ownerClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("sv-SE");
        var afterFailure = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        var notice = Assert.Single(afterFailure.Messages, message => message.SenderType == ChatSenderTypes.System);
        Assert.Null(notice.SenderId);
        Assert.Null(notice.SenderName);
        Assert.Contains("Det gick inte att skapa ett svar från Finley", notice.Body);
    }

    [Fact]
    public async Task A_role_lookup_uses_the_current_company_roster_and_creates_one_grounded_reply()
    {
        var company = new Company(Guid.NewGuid(), "Roster Company");
        var otherCompany = new Company(Guid.NewGuid(), "Other Roster");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var marketing = MarketingManager(company.Id, "Robin", AgentStatus.Active);
        var sales = AgentFor(company.Id, "Alex", AgentStatus.Active);
        factory.Gateway.Plan = request =>
        {
            var roster = string.Join("\n", request.Sources.Where(source => source.Type == "company_agent_roster").Select(source => source.Snippet));
            Assert.Contains(marketing.Id.ToString("D"), roster);
            Assert.DoesNotContain("Former manager", roster);
            Assert.DoesNotContain("Foreign manager", roster);
            return CurrentQuestion(request) switch
            {
                "Vad heter marknadschefen?" => Route("directory", null, "Find the marketing manager", "sv", [marketing.Id]),
                "Who is the finance manager?" => Route("directory", null, "Find the finance manager"),
                _ => Route("directory", null, "Find the marketing manager", directory: [marketing.Id])
            };
        };

        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(company, otherCompany);
            db.Users.Add(owner);
            db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            db.Agents.AddRange(marketing, sales, MarketingManager(company.Id, "Former manager", AgentStatus.Archived),
                MarketingManager(otherCompany.Id, "Foreign manager", AgentStatus.Active));
            return Task.CompletedTask;
        });

        using var client = CreateClient(owner.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        var lookup = new SendSharedAgentChatMessageCommand("what is the marketing agent called?", null, Guid.NewGuid());

        using var first = await client.PostAsJsonAsync(path, lookup);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        using var retry = await client.PostAsJsonAsync(path, lookup);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        using var foreignCompany = await client.PostAsJsonAsync($"/api/companies/{otherCompany.Id:D}/agent-chat", lookup);
        Assert.Equal(HttpStatusCode.Forbidden, foreignCompany.StatusCode);
        await DispatchAsync();

        var page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Collection(page.Messages,
            item => Assert.Equal(lookup.Body, item.Body),
            item =>
            {
                Assert.Equal(ChatSenderTypes.System, item.SenderType);
                Assert.Null(item.SenderId);
                Assert.Equal("Robin is the Marketing Manager.", item.Body);
            });

        using var swedish = await client.PostAsJsonAsync(path,
            new SendSharedAgentChatMessageCommand("Vad heter marknadschefen?", sales.Id, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, swedish.StatusCode);
        using var missing = await client.PostAsJsonAsync(path,
            new SendSharedAgentChatMessageCommand("Who is the finance manager?", null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, missing.StatusCode);
        await DispatchAsync();

        page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(new[]
        {
            "Robin is the Marketing Manager.",
            "Robin har rollen Marketing Manager.",
            "No agent is listed for that role in the company roster."
        }.Order(), page.Messages.Where(item => item.SenderType == ChatSenderTypes.System).Select(item => item.Body).Order());
        Assert.DoesNotContain(page.Messages, item => item.SenderType == ChatSenderTypes.Agent);
        Assert.Equal(3, factory.Gateway.Requests.Count);
        Assert.All(factory.Gateway.Requests, request => Assert.Equal(SharedAgentChatTurn.RouteCapability, request.CapabilityId));
    }

    [Fact]
    public async Task Unprocessed_group_replies_offer_one_clarification_when_two_agents_hold_the_role()
    {
        var company = new Company(Guid.NewGuid(), "Shared Marketing Roster");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var first = MarketingManager(company.Id, "Erin", AgentStatus.Active);
        var second = MarketingManager(company.Id, "Robin", AgentStatus.Active);
        factory.Gateway.Plan = _ => Route("directory", null, "Find the marketing manager", directory: [first.Id, second.Id]);
        var conversation = new Conversation(CompanySharedAgentChatService.ConversationId(company.Id), company.Id,
            CompanySharedAgentChatService.Channel, null, owner.Id, null);
        var question = new Message(Guid.NewGuid(), company.Id, conversation.Id, ChatSenderTypes.User, owner.Id,
            ChatMessageTypes.Text, "Who is the Marketing Manager?");
        await factory.SeedAsync(db =>
        {
            db.Companies.Add(company);
            db.Users.Add(owner);
            db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            db.Agents.AddRange(first, second);
            db.Conversations.Add(conversation);
            db.Messages.Add(question);
            return Task.CompletedTask;
        });

        foreach (var target in new[] { first.Id, second.Id, first.Id })
        {
            await factory.ExecuteScopeAsync(async scope =>
            {
                var services = scope.ServiceProvider;
                using var tenant = services.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(company.Id);
                await services.GetRequiredService<ISharedAgentChatReplyDispatcher>()
                    .DispatchAsync(new SharedAgentChatReplyRequested(company.Id, question.Id, target, "en-GB"), default);
            });
        }

        using var client = CreateClient(owner.AuthSubject);
        var page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(
            $"/api/companies/{company.Id:D}/agent-chat"));
        var reply = Assert.Single(page.Messages, item => item.SenderType == ChatSenderTypes.System);
        Assert.Equal("Several agents match that role. Which one do you mean? Erin (Marketing Manager), Robin (Marketing Manager).",
            reply.Body);
        Assert.Equal(2, page.Messages.Count);
        Assert.Single(factory.Gateway.Requests);
    }

    [Fact]
    public async Task Chat_discovers_registered_tools_and_reviews_a_mutation_before_running_it()
    {
        var company = new Company(Guid.NewGuid(), "Tool Chat Company");
        var foreign = new Company(Guid.NewGuid(), "Other Tool Company");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var reviewer = new User(Guid.NewGuid(), "shared-chat-reviewer@example.com", "Reviewer", "dev-header", "shared-chat-reviewer");
        var member = new User(Guid.NewGuid(), "shared-chat-member@example.com", "Member", "dev-header", "shared-chat-member");
        var agent = new Agent(Guid.NewGuid(), company.Id, CoreAgentTemplateIds.Sales, "Alex", "Sales Manager", "Sales",
            null, AgentSeniority.Lead, AgentStatus.Active, AgentAutonomyLevel.Level2,
            tools: new Dictionary<string, JsonNode?>
            {
                ["allowed"] = new JsonArray(JsonValue.Create("tasks.get"), JsonValue.Create("tasks.update_status")),
                ["actions"] = new JsonArray(JsonValue.Create("read"), JsonValue.Create("execute"))
            },
            scopes: new Dictionary<string, JsonNode?>
            {
                ["read"] = new JsonArray(JsonValue.Create("tasks")),
                ["execute"] = new JsonArray(JsonValue.Create("tasks"))
            },
            escalationRules: new Dictionary<string, JsonNode?> { ["escalateTo"] = JsonValue.Create("owner") });
        var task = new WorkTask(Guid.NewGuid(), company.Id, "sales.review", "Review the sales handoff",
            null, WorkTaskPriority.Normal, agent.Id, null, "user", owner.Id);
        var foreignTask = new WorkTask(Guid.NewGuid(), foreign.Id, "operations.review", "Other company's private inventory",
            null, WorkTaskPriority.Normal, null, null, "user", owner.Id);
        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(company, foreign);
            db.Users.AddRange(owner, reviewer, member);
            db.CompanyMemberships.AddRange(
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, reviewer.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, member.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            db.Agents.Add(agent);
            db.WorkTasks.AddRange(task, foreignTask);
            return Task.CompletedTask;
        });
        factory.Gateway.Plan = request =>
        {
            var question = CurrentQuestion(request);
            return Route(question.StartsWith("Would", StringComparison.Ordinal) ? "reply" : SharedAgentChatTurn.ToolOperation,
                agent.Id, question);
        };
        factory.Gateway.PlanTool = request =>
        {
            var question = Assert.Single(request.Sources, item => item.Type == "resolved_chat_request").Snippet;
            var advice = question.StartsWith("Would", StringComparison.Ordinal);
            var registered = string.Concat(request.Sources.Where(item => item.Type == "registered_tool").Select(item => item.Snippet));
            Assert.Contains("tasks.get", registered);
            Assert.Contains("tasks.get", request.AllowedTools);
            if (advice)
            {
                Assert.DoesNotContain("tasks.update_status", registered);
                Assert.DoesNotContain("tasks.update_status", request.AllowedTools);
                Assert.DoesNotContain("execute", request.AllowedActionTypes);
            }
            else
            {
                Assert.Contains("tasks.update_status", registered);
                Assert.Contains("tasks.update_status", request.AllowedTools);
            }
            Assert.DoesNotContain("tasks.list", registered);
            Assert.DoesNotContain("get_cash_balance", registered);
            if (question.StartsWith("List", StringComparison.Ordinal))
                return new JsonObject { ["state"] = "ready", ["tool"] = "", ["arguments"] = new JsonObject(), ["clarification"] = "" };
            var args = new JsonObject
            {
                ["taskId"] = question.Contains(foreignTask.Id.ToString("D"), StringComparison.Ordinal)
                    ? foreignTask.Id.ToString("D") : task.Id.ToString("D")
            };
            if (advice || question.StartsWith("Start", StringComparison.Ordinal))
                args["status"] = WorkTaskStatusValues.InProgress;
            return new JsonObject
            {
                ["state"] = "ready",
                ["tool"] = advice || question.StartsWith("Start", StringComparison.Ordinal) ? "tasks.update_status" : "tasks.get",
                ["arguments"] = args,
                ["clarification"] = ""
            };
        };
        factory.Gateway.AnswerTool = request =>
        {
            Assert.Contains(request.Sources, item => item.Type == "authorized_tool_result" &&
                item.Snippet.Contains(task.Title, StringComparison.Ordinal));
            return new JsonObject { ["state"] = "ready", ["answer"] = task.Title };
        };

        using var ownerClient = CreateClient(owner.AuthSubject);
        using var reviewerClient = CreateClient(reviewer.AuthSubject);
        using var memberClient = CreateClient(member.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        async Task<SharedAgentChatPageDto> SendAndReadAsync(string body)
        {
            var message = new SendSharedAgentChatMessageCommand(body, agent.Id, Guid.NewGuid());
            using var accepted = await ownerClient.PostAsJsonAsync(path, message);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            using var retry = await ownerClient.PostAsJsonAsync(path, message);
            Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
            await DispatchAsync();
            return Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        }

        var read = await SendAndReadAsync($"Read task {task.Id:D}.");
        Assert.Equal(task.Title, Assert.Single(read.Messages, item => item.SenderId == agent.Id).Body);
        var otherUserPage = Assert.IsType<SharedAgentChatPageDto>(await memberClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Single(otherUserPage.Messages);
        Assert.DoesNotContain(otherUserPage.Messages, item => item.Body.Contains(task.Title, StringComparison.Ordinal));

        var advice = await SendAndReadAsync($"Would you advise starting task {task.Id:D}?");
        Assert.Null(advice.Messages[^1].ApprovalId);

        var rejected = await SendAndReadAsync("List all tasks.");
        Assert.Contains("available tool", rejected.Messages[^1].Body);
        var crossCompany = await SendAndReadAsync($"Read task {foreignTask.Id:D}.");
        Assert.Contains("could not complete", crossCompany.Messages[^1].Body);
        Assert.DoesNotContain(crossCompany.Messages, item => item.Body.Contains(foreignTask.Title, StringComparison.Ordinal));

        var pending = await SendAndReadAsync($"Start task {task.Id:D}.");
        var approvalId = Guid.Empty;
        var stepId = Guid.Empty;
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.Equal(WorkTaskStatus.New, await db.WorkTasks.IgnoreQueryFilters().Where(item => item.Id == task.Id)
                .Select(item => item.Status).SingleAsync());
            var attempts = await db.ToolExecutionAttempts.IgnoreQueryFilters().Where(item => item.CompanyId == company.Id).ToListAsync();
            Assert.Equal(3, attempts.Count);
            var execution = Assert.Single(attempts, item => item.ToolName == "tasks.update_status");
            Assert.True(execution.Status == ToolExecutionStatus.AwaitingApproval,
                $"{execution.Status}: {execution.DenialReason}; {execution.ResultPayload.GetValueOrDefault("errorMessage")}; {pending.Messages[^1].Body}");
            approvalId = Assert.IsType<Guid>(pending.Messages[^1].ApprovalId);
            var approval = await db.ApprovalRequests.IgnoreQueryFilters().Include(item => item.Steps).SingleAsync(item => item.Id == approvalId);
            Assert.Equal(owner.Id, approval.RequestedByUserId);
            stepId = Assert.Single(approval.Steps).Id;
        });

        using var approved = await reviewerClient.PostAsJsonAsync($"/api/companies/{company.Id:D}/approvals/{approvalId:D}/decisions",
            new { decision = "approve", stepId, comment = "Reviewed the requested change." });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        await DispatchAsync();
        await factory.ExecuteScopeAsync(async scope =>
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.Equal(WorkTaskStatus.InProgress, await db.WorkTasks.IgnoreQueryFilters().Where(item => item.Id == task.Id)
                .Select(item => item.Status).SingleAsync());
        });
        var finished = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(pending.Messages[^1].Id, finished.Messages[^1].Id);
        Assert.Null(finished.Messages[^1].ApprovalId);
        Assert.Contains("completed successfully", finished.Messages[^1].Body);
        Assert.DoesNotContain(factory.Gateway.Requests.Where(request => request.CapabilityId == SharedAgentChatTurn.RouteCapability),
            request => request.Sources.Any(source => source.Snippet.Contains(task.Title, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task All_agents_sales_follow_ups_read_the_dashboard_pipeline_and_weighted_forecast()
    {
        var company = new Company(Guid.NewGuid(), "Sales Chat");
        var other = new Company(Guid.NewGuid(), "Other Sales Chat");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var template = AgentTemplateSeedData.CreateRuntimeTemplates().Single(item => item.TemplateId == CoreAgentTemplateIds.Sales);
        var alex = template.CreateCompanyAgent(company.Id, "Alex", null, null, null, null, autonomyLevel: AgentAutonomyLevel.Guided);
        alex.Tools["allowed"]!.AsArray().Add(StaticCompanyToolRegistry.SalesPipelineSummary);
        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(company, other);
            db.Users.Add(owner);
            db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            db.Agents.Add(alex);
            db.Deals.AddRange(
                new Deal(Guid.NewGuid(), company.Id, "Proposal", SalesPipelineStage.ProposalStageId, 1000m, "SEK"),
                new Deal(Guid.NewGuid(), company.Id, "Qualified", SalesPipelineStage.QualifiedStageId, 200m, "SEK"),
                new Deal(Guid.NewGuid(), company.Id, "Won", SalesPipelineStage.WonStageId, 700m, "SEK", SalesStatuses.Won),
                new Deal(Guid.NewGuid(), other.Id, "Other company", SalesPipelineStage.ProposalStageId, 9000m, "SEK"));
            return Task.CompletedTask;
        });

        const string tool = StaticCompanyToolRegistry.SalesPipelineSummary;
        const string forecast = "and Sales weighted forecast?";
        const string pipeline = "and sales pipeline?";
        factory.Gateway.Plan = request =>
        {
            Assert.Contains(request.Sources, source => source.Type == "registered_agent_tools" &&
                source.Snippet.Contains(tool) && source.Snippet.Contains(alex.Id.ToString()));
            var question = CurrentQuestion(request);
            if (question == pipeline)
                Assert.Contains(request.Sources, source => source.Type == "same_user_history" && source.Snippet == forecast);
            return Route(SharedAgentChatTurn.ToolOperation, alex.Id, question);
        };
        factory.Gateway.PlanTool = request =>
        {
            Assert.Contains(tool, request.AllowedTools);
            return new JsonObject { ["state"] = "ready", ["tool"] = tool, ["arguments"] = new JsonObject(), ["clarification"] = "" };
        };
        factory.Gateway.AnswerTool = request =>
        {
            var data = JsonNode.Parse(Assert.Single(request.Sources, source => source.Type == "authorized_tool_result").Snippet)!["pipeline"]!;
            Assert.Equal(1200m, data["pipelineValue"]!.GetValue<decimal>());
            Assert.Equal(790m, data["weightedForecast"]!.GetValue<decimal>());
            Assert.Equal("SEK", data["currency"]!.GetValue<string>());
            var question = Assert.Single(request.Sources, source => source.Type == "resolved_chat_request").Snippet;
            var metric = question == forecast ? "weightedForecast" : "pipelineValue";
            return new JsonObject { ["state"] = "ready", ["answer"] = $"{data[metric]!.GetValue<decimal>():0} {data["currency"]}" };
        };

        using var client = CreateClient(owner.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        foreach (var (question, answer) in new[] { (forecast, "790 SEK"), (pipeline, "1200 SEK") })
        {
            using var accepted = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(question, null, Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            await DispatchAsync();
            var page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
            Assert.Contains(page.Messages, message => message.SenderId == alex.Id && message.Body == answer);
        }
    }

    [Fact]
    public async Task Cash_question_matches_finance_and_restricts_the_result_to_current_finance_members()
    {
        var company = new Company(Guid.NewGuid(), "Cash Chat Company");
        var foreign = new Company(Guid.NewGuid(), "Other Cash Company");
        var owner = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var employee = new User(Guid.NewGuid(), "shared-chat-member@example.com", "Member", "dev-header", "shared-chat-member");
        var finance = new Agent(Guid.NewGuid(), company.Id, CoreAgentTemplateIds.Finance, "Morgan", "Finance Manager", "Finance",
            null, AgentSeniority.Lead, AgentStatus.Active);
        var denied = new Agent(Guid.NewGuid(), company.Id, "legacy-finance", "Laura", "Finance Reviewer", "Finance",
            null, AgentSeniority.Lead, AgentStatus.Active, tools: new Dictionary<string, JsonNode?>
            {
                ["denied"] = new JsonArray(JsonValue.Create("get_cash_balance"))
            });
        var now = DateTime.UtcNow;
        var account = new FinanceAccount(Guid.NewGuid(), company.Id, "1930", "Operating cash", "asset", "SEK", 0m, now.AddDays(-2));
        var foreignAccount = new FinanceAccount(Guid.NewGuid(), foreign.Id, "1930", "Operating cash", "asset", "SEK", 0m, now.AddDays(-2));
        var supplier = new FinanceCounterparty(Guid.NewGuid(), company.Id, "Workspace Supplier", "supplier", "supplier@example.com");
        var otherSupplier = new FinanceCounterparty(Guid.NewGuid(), foreign.Id, "Other Supplier", "supplier", "other-supplier@example.com");
        company.SetFinanceSeedStatus(FinanceSeedingState.Seeded, now, now);
        foreign.SetFinanceSeedStatus(FinanceSeedingState.Seeded, now, now);
        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(company, foreign);
            db.Users.AddRange(owner, employee);
            db.CompanyMemberships.AddRange(
                new CompanyMembership(Guid.NewGuid(), company.Id, owner.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active),
                new CompanyMembership(Guid.NewGuid(), company.Id, employee.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            db.Agents.AddRange(finance, denied, AgentFor(company.Id, "Aiden", AgentStatus.Active));
            db.FinanceAccounts.AddRange(account, foreignAccount);
            db.FinanceBalances.AddRange(
                new FinanceBalance(Guid.NewGuid(), company.Id, account.Id, now.AddDays(-1), 12435.67m, "SEK"),
                new FinanceBalance(Guid.NewGuid(), foreign.Id, foreignAccount.Id, now.AddDays(-1), 91234.56m, "SEK"));
            db.FinanceCounterparties.AddRange(supplier, otherSupplier);
            db.FinanceBills.AddRange(
                new FinanceBill(Guid.NewGuid(), company.Id, supplier.Id, "OVERDUE-OWN", now.AddDays(-3), now.AddDays(-1), 120m, "SEK", "open"),
                new FinanceBill(Guid.NewGuid(), company.Id, supplier.Id, "UNBOOKED-OWN", now.AddDays(-3), now.AddDays(-1), 250m, "SEK", "open", postingStatus: "draft"),
                new FinanceBill(Guid.NewGuid(), company.Id, supplier.Id, "FUTURE-OWN", now.AddDays(-3), now.AddDays(1), 340m, "SEK", "open"),
                new FinanceBill(Guid.NewGuid(), foreign.Id, otherSupplier.Id, "OVERDUE-FOREIGN", now.AddDays(-3), now.AddDays(-1), 560m, "SEK", "open"));
            return Task.CompletedTask;
        });

        factory.Gateway.Plan = request =>
        {
            var question = CurrentQuestion(request);
            if (request.AgentId == denied.Id)
            {
                Assert.DoesNotContain(request.Sources, item => item.Type == "registered_agent_tools" &&
                    item.Snippet.Contains("get_cash_balance", StringComparison.Ordinal));
                return Route(SharedAgentChatTurn.ToolOperation, denied.Id, question);
            }
            Assert.Contains(request.Sources, item => item.Type == "registered_agent_tools" &&
                item.Snippet.Contains("get_cash_balance", StringComparison.Ordinal));
            if (question == "yes please")
            {
                Assert.Contains(request.Sources, item => item.Type == "same_user_history" && item.Snippet == "what is the available cash?");
                question = "Read the current available cash.";
            }
            // Replay the observed misclassification as conversational. The registry still gets a read-only chance.
            return Route("reply", finance.Id, question);
        };
        static string FinanceTool(AgentReasoningRequest request) =>
            Assert.Single(request.Sources, item => item.Type == "resolved_chat_request").Snippet.Contains("bills", StringComparison.Ordinal)
                ? "resolve_finance_agent_query" : "get_cash_balance";
        factory.Gateway.SelectTool = request =>
        {
            if (request.AgentId == denied.Id)
            {
                Assert.DoesNotContain("get_cash_balance", request.AllowedTools);
                return new JsonObject { ["state"] = "ready", ["tool"] = "" };
            }
            var tool = FinanceTool(request);
            Assert.Contains(tool, request.AllowedTools);
            Assert.DoesNotContain("execute", request.AllowedActionTypes);
            return new JsonObject { ["state"] = "ready", ["tool"] = tool };
        };
        factory.Gateway.PlanTool = request =>
        {
            if (request.AgentId == denied.Id)
            {
                Assert.DoesNotContain("get_cash_balance", request.AllowedTools);
                return new JsonObject { ["state"] = "ready", ["tool"] = "", ["arguments"] = new JsonObject(), ["clarification"] = "" };
            }
            var tool = FinanceTool(request);
            Assert.Contains(tool, request.AllowedTools);
            Assert.DoesNotContain("execute", request.AllowedActionTypes);
            var arguments = tool == "resolve_finance_agent_query"
                ? new JsonObject { ["queryText"] = "overdue_supplier_bills" } : new JsonObject();
            return new JsonObject { ["state"] = "ready", ["tool"] = tool, ["arguments"] = arguments, ["clarification"] = "" };
        };
        factory.Gateway.AnswerTool = request =>
        {
            var data = JsonNode.Parse(string.Concat(request.Sources.Where(item => item.Type == "authorized_tool_result")
                .Select(item => item.Snippet)))!.AsObject();
            if (FinanceTool(request) == "resolve_finance_agent_query")
            {
                var result = data["result"]!.AsObject();
                var metric = Assert.Single(result["metricComponents"]!.AsArray(), item =>
                    item?["componentKey"]?.GetValue<string>() == "overdue_payables_count");
                Assert.Equal(1m, metric!["currentValue"]!.GetValue<decimal>());
                var unbooked = Assert.Single(result["metricComponents"]!.AsArray(), item =>
                    item?["componentKey"]?.GetValue<string>() == "unbooked_past_due_supplier_bills_count");
                Assert.Equal(1m, unbooked!["currentValue"]!.GetValue<decimal>());
                Assert.Contains("OVERDUE-OWN", result.ToJsonString());
                Assert.DoesNotContain("UNBOOKED-OWN", result.ToJsonString());
                Assert.DoesNotContain("OVERDUE-FOREIGN", result.ToJsonString());
                Assert.DoesNotContain("FUTURE-OWN", result.ToJsonString());
                return new JsonObject { ["state"] = "ready", ["answer"] = "One booked supplier bill is overdue. One unbooked bill is past its due date." };
            }
            Assert.Equal(12435.67m, data["amount"]!.GetValue<decimal>());
            Assert.Equal("SEK", data["currency"]!.GetValue<string>());
            return new JsonObject { ["state"] = "ready", ["answer"] = "Available cash is SEK 12,435.67 as of the Finance read time (UTC)." };
        };
        using var ownerClient = CreateClient(owner.AuthSubject);
        ownerClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        using var employeeClient = CreateClient(employee.AuthSubject);
        employeeClient.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        var command = new SendSharedAgentChatMessageCommand("what is the available cash?", null, Guid.NewGuid());

        using var accepted = await ownerClient.PostAsJsonAsync(path, command);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        using var retry = await ownerClient.PostAsJsonAsync(path, command);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        await DispatchAsync();
        await DispatchAsync();

        var dashboard = await ownerClient.GetFromJsonAsync<TodayWorkspaceDto>($"/api/companies/{company.Id:D}/workspace/today?lens=company");
        Assert.Equal(12435.67m, dashboard?.Finance?.CashBalance);
        Assert.Equal("SEK", dashboard?.Finance?.Currency);
        var page = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        var response = Assert.Single(page.Messages, item => item.SenderType == ChatSenderTypes.Agent);
        Assert.Equal(finance.Id, response.SenderId);
        Assert.Contains("SEK 12,435.67", response.Body);
        Assert.Contains("UTC", response.Body);
        Assert.DoesNotContain("91,234.56", response.Body);
        Assert.Single(factory.Gateway.Requests, request => request.CapabilityId == SharedAgentChatTools.AnswerCapability);

        var employeePage = Assert.IsType<SharedAgentChatPageDto>(await employeeClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Single(employeePage.Messages);
        using var otherCompany = await ownerClient.GetAsync($"/api/companies/{foreign.Id:D}/agent-chat");
        Assert.Equal(HttpStatusCode.Forbidden, otherCompany.StatusCode);

        using var deniedAgent = await ownerClient.PostAsJsonAsync(path, command with { AgentId = denied.Id, ClientRequestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Accepted, deniedAgent.StatusCode);
        using var deniedMember = await employeeClient.PostAsJsonAsync(path, command with { ClientRequestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Accepted, deniedMember.StatusCode);
        await DispatchAsync();
        page = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Contains(page.Messages, item => item.SenderId == denied.Id && item.Body.Contains("available tool", StringComparison.Ordinal));
        employeePage = Assert.IsType<SharedAgentChatPageDto>(await employeeClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Contains(employeePage.Messages, item => item.Body.Contains("requires Finance access", StringComparison.Ordinal));
        Assert.Single(page.Messages, item => item.Body.Contains("12,435.67", StringComparison.Ordinal));
        Assert.DoesNotContain(factory.Gateway.Requests.Where(request => request.CapabilityId != SharedAgentChatTools.AnswerCapability),
            request => request.Sources.Any(source => source.Snippet.Contains("12435.67", StringComparison.Ordinal)));

        using var followUp = await ownerClient.PostAsJsonAsync(path, command with { Body = "yes please", ClientRequestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Accepted, followUp.StatusCode);
        await DispatchAsync();
        page = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(finance.Id, page.Messages[^1].SenderId);
        Assert.Contains("SEK 12,435.67", page.Messages[^1].Body);

        using var bills = await ownerClient.PostAsJsonAsync(path, command with { Body = "how many bills are overdue?", ClientRequestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Accepted, bills.StatusCode);
        await DispatchAsync();
        page = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal(finance.Id, page.Messages[^1].SenderId);
        Assert.Equal("One booked supplier bill is overdue. One unbooked bill is past its due date.", page.Messages[^1].Body);

        await factory.SeedAsync(async db =>
        {
            var membership = await db.CompanyMemberships.IgnoreQueryFilters().SingleAsync(item => item.CompanyId == company.Id && item.UserId == owner.Id);
            membership.UpdateRole(CompanyMembershipRole.Employee);
        });
        var downgraded = Assert.IsType<SharedAgentChatPageDto>(await ownerClient.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.DoesNotContain(downgraded.Messages, item => item.Body.Contains("12,435.67", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Catalogue_follow_ups_use_one_responder_and_reread_current_company_records()
    {
        var company = new Company(Guid.NewGuid(), "Game Studio");
        var foreign = new Company(Guid.NewGuid(), "Other Studio");
        var user = new User(Guid.NewGuid(), "shared-chat-owner@example.com", "Owner", "dev-header", "shared-chat-owner");
        var sales = new Agent(Guid.NewGuid(), company.Id, "Jamie", "Jamie", "Sales Manager", "Sales",
            null, AgentSeniority.Lead, AgentStatus.Active);
        var otherAgent = AgentFor(company.Id, "Avery", AgentStatus.Active);
        var source = CatalogueDocument(company.Id, "Game records");
        var unreleased = CatalogueDocument(company.Id, "Unindexed notes", indexed: false);
        var foreignSource = CatalogueDocument(foreign.Id, "Other records");
        var catalog = CatalogueDocument(company.Id, "Product catalog", "document-onboarding:product-catalog");
        var foreignCatalog = CatalogueDocument(foreign.Id, "Other product catalog", "document-onboarding:product-catalog");
        AddProduct(catalog, source, "Orbit Orchard", "Space farming game");
        AddProduct(catalog, source, "Layout Studio", "Business design software");
        AddProduct(catalog, unreleased, "Unindexed Game", "Game");
        AddProduct(catalog, source, "Stale Game", "Game", version: 2);
        AddProduct(foreignCatalog, foreignSource, "Foreign Game", "Game");

        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(company, foreign);
            db.Users.Add(user);
            db.CompanyMemberships.Add(new CompanyMembership(Guid.NewGuid(), company.Id, user.Id,
                CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
            db.Agents.AddRange(sales, otherAgent);
            db.CompanyKnowledgeDocuments.AddRange(source, unreleased, catalog, foreignSource, foreignCatalog);
            return Task.CompletedTask;
        });

        var routeCount = 0;
        factory.Gateway.Plan = request =>
        {
            var current = CurrentQuestion(request);
            if (routeCount++ != 0)
            {
                Assert.Contains(request.Sources, item => item.Type == "same_user_history" && item.Snippet == "what games are we selling?");
                Assert.Contains(request.Sources, item => item.Snippet.Contains("Prior resolved request from this same user: List all company games.",
                    StringComparison.Ordinal));
            }
            if (current == "no all games")
                Assert.Contains(request.Sources, item => item.Type == "same_user_history" && item.Snippet == "yes");
            return Route("catalogue", sales.Id, "List all company games.");
        };
        factory.Gateway.SelectCatalogue = request =>
        {
            Assert.Equal(sales.Id, request.AgentId);
            Assert.Contains(request.Sources, item => item.Type == "resolved_chat_request" && item.Snippet == "List all company games.");
            Assert.DoesNotContain(request.Sources, item => item.Title is "Foreign Game" or "Unindexed Game" or "Stale Game");
            Assert.Contains(request.Sources, item => item.Title == "Layout Studio");
            var matches = new JsonArray(request.Sources.Where(item => item.Type == "catalogue_record" &&
                item.Snippet.Contains("game", StringComparison.OrdinalIgnoreCase)).Select(item => (JsonNode)new JsonObject
                {
                    ["id"] = item.Id,
                    ["title"] = "Unverified model text",
                    ["availabilityExcerpt"] = item.Title == "Meadow Signal"
                        ? "Meadow Signal is currently sold as part of the adventure pack."
                        : "Orbit Orchard is on sale today for €4."
                }).ToArray());
            matches.Add(new JsonObject { ["id"] = "unknown", ["title"] = "Invented Game" });
            return new JsonObject { ["state"] = "ready", ["matches"] = matches };
        };

        using var client = CreateClient(user.AuthSubject);
        var path = $"/api/companies/{company.Id:D}/agent-chat";
        foreach (var utterance in new[] { "what games are we selling?", "yes", "no all games" })
        {
            using var accepted = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand(utterance, null, Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            await DispatchAsync();
            var page = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
            Assert.Equal(routeCount * 2, page.Messages.Count);
            var reply = page.Messages[^1];
            Assert.Equal(sales.Id, reply.SenderId);
            Assert.Contains("Orbit Orchard", reply.Body);
            Assert.DoesNotContain("Layout Studio", reply.Body);
            Assert.DoesNotContain("Invented Game", reply.Body);
            Assert.DoesNotContain("Unverified model text", reply.Body);
            Assert.DoesNotContain("on sale today", reply.Body);
            if (routeCount == 1)
                Assert.Contains("currently for sale", reply.Body);
            else
                Assert.Contains("“Meadow Signal is currently sold as part of the adventure pack.”", reply.Body);
            Assert.Equal(routeCount > 1, reply.Body.Contains("Meadow Signal", StringComparison.Ordinal));

            if (routeCount == 1)
            {
                await factory.SeedAsync(async db =>
                {
                    var current = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().SingleAsync(item => item.Id == catalog.Id);
                    AddProduct(current, source, "Meadow Signal", "Adventure game. Meadow Signal is currently sold as part of the adventure pack.");
                    db.Entry(current).Property(item => item.Metadata).IsModified = true;
                });
            }
        }

        await factory.SeedAsync(async db =>
        {
            var current = await db.CompanyKnowledgeDocuments.IgnoreQueryFilters().SingleAsync(item => item.Id == catalog.Id);
            db.CompanyKnowledgeDocuments.Remove(current);
        });
        using var noData = await client.PostAsJsonAsync(path, new SendSharedAgentChatMessageCommand("Can you check again?", null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Accepted, noData.StatusCode);
        await DispatchAsync();
        var finalPage = Assert.IsType<SharedAgentChatPageDto>(await client.GetFromJsonAsync<SharedAgentChatPageDto>(path));
        Assert.Equal("I couldn’t find any current catalogue records available to this company chat.", finalPage.Messages[^1].Body);
        Assert.Equal(3, factory.Gateway.Requests.Count(request => request.CapabilityId == SharedAgentChatTurn.CatalogueCapability));
    }

    private static CompanyKnowledgeDocument CatalogueDocument(Guid companyId, string title, string? sourceRef = null, bool indexed = true)
    {
        var id = Guid.NewGuid();
        var document = new CompanyKnowledgeDocument(id, companyId, title, CompanyKnowledgeDocumentType.Reference,
            $"test/{id:N}", null, "records.md", "text/markdown", ".md", 1,
            accessScope: new(companyId, "company"), sourceRef: sourceRef);
        if (indexed)
        {
            document.MarkScanClean();
            document.MarkProcessing();
            document.MarkIndexed(title, 1, 1, "test", "test", null, 2, "fingerprint");
            document.MarkProcessed();
        }
        return document;
    }

    private static void AddProduct(CompanyKnowledgeDocument catalogue, CompanyKnowledgeDocument source, string title, string description, int version = 1)
    {
        if (catalogue.Metadata.GetValueOrDefault("onboardingEntries") is not JsonObject items)
            catalogue.Metadata["onboardingEntries"] = items = new JsonObject();
        items[Guid.NewGuid().ToString("N")] = new JsonObject
        {
            ["name"] = title,
            ["sources"] = new JsonObject
            {
                [source.Id.ToString("N")] = new JsonObject { ["version"] = version, ["values"] = new JsonArray(JsonValue.Create(description)) }
            }
        };
    }

    private static string CurrentQuestion(AgentReasoningRequest request) =>
        Assert.Single(request.Sources, item => item.Type == "shared_chat_question").Snippet;

    private static JsonObject Route(string operation, Guid? agentId, string request, string language = "en", Guid[]? directory = null,
        string? recordSetId = null) =>
        new()
        {
            ["state"] = "ready",
            ["operation"] = operation,
            ["agentId"] = agentId?.ToString("D") ?? "",
            ["directoryIds"] = new JsonArray((directory ?? []).Select(id => (JsonNode?)JsonValue.Create(id.ToString("D"))).ToArray()),
            ["request"] = request,
            ["language"] = language,
            ["recordSetId"] = recordSetId ?? ""
        };

    private Task DispatchAsync(SharedChatFactory? host = null) => (host ?? factory).ExecuteScopeAsync(async scope =>
    {
        var processor = scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>();
        await processor.DispatchPendingAsync(default);
    });

    private HttpClient CreateClient(string subject, SharedChatFactory? host = null)
    {
        var client = (host ?? factory).CreateClient();
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.SubjectHeader, subject);
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.EmailHeader, $"{subject}@example.com");
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.DisplayNameHeader, subject == "shared-chat-owner" ? "Owner" : "Member");
        return client;
    }

    private static Agent AgentFor(Guid companyId, string name, AgentStatus status) =>
        new(Guid.NewGuid(), companyId, name, name, "Operations Lead", "Operations",
            "/avatars/agents/operations-manager.png", AgentSeniority.Lead, status);

    private static Agent MarketingManager(Guid companyId, string name, AgentStatus status) =>
        new(Guid.NewGuid(), companyId, name, name, "Marketing Manager", "Marketing", null, AgentSeniority.Lead, status);

    public void Dispose() => factory.Dispose();

    private sealed class SharedChatFactory(string? sqlServerConnection = null) : TestWebApplicationFactory(
        TimeProvider.System, sqlServerConnection is null ? null : new Dictionary<string, string?> { ["Testing:SqlRetries"] = "true" },
        sqlServerConnectionString: sqlServerConnection)
    {
        public RecordingGateway Gateway { get; } = new();
        public IAgentMailboxDeliveryTransport? AgentMailTransport { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAgentReasoningGateway>();
                services.AddSingleton<IAgentReasoningGateway>(Gateway);
                services.RemoveAll<IInternalCompanyToolContract>();
                if (AgentMailTransport is { } transport)
                {
                    services.AddScoped<IInternalCompanyToolContract, TaskDraftToolAdapter>();
                    services.RemoveAll<IAgentMailboxDeliveryTransport>();
                    services.AddSingleton(transport);
                }
                else
                {
                    services.AddScoped<IInternalCompanyToolContract, InternalCompanyToolContract>();
                }
            });
        }
    }

    private sealed class RecordingGateway : IAgentReasoningGateway
    {
        public bool IsConfigured => true;
        public bool Fail { get; set; }
        public Func<AgentReasoningRequest, JsonObject>? Plan { get; set; }
        public Func<AgentReasoningRequest, JsonObject>? SelectCatalogue { get; set; }
        public Func<AgentReasoningRequest, JsonObject>? PlanTool { get; set; }
        public Func<AgentReasoningRequest, JsonObject>? SelectTool { get; set; }
        public Func<AgentReasoningRequest, JsonObject>? AnswerTool { get; set; }
        public Func<AgentReasoningRequest, JsonObject>? DraftInvoices { get; set; }
        public Func<AgentReasoningRequest, CancellationToken, Task>? BeforeReasoning { get; set; }
        public Func<AgentReasoningRequest, string, Func<string, CancellationToken, Task>, CancellationToken, Task>? StreamAnswer { get; set; }
        public List<AgentReasoningRequest> Requests { get; } = [];

        public async Task<AgentReasoningResult> ReasonAsync(AgentReasoningRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (BeforeReasoning is { } before)
                await before(request, cancellationToken);
            if (Fail)
                return new AgentReasoningResult(Guid.NewGuid(), AgentAiRunStatuses.Failed, "1",
                    "Provider detail should never appear in chat.", [], 0m, [], [], [], [], "provider_unavailable");

            var output = request.CapabilityId switch
            {
                SharedAgentChatTurn.RouteCapability => Plan?.Invoke(request),
                SharedAgentChatTurn.CatalogueCapability => SelectCatalogue?.Invoke(request),
                SharedAgentChatTools.PlanCapability => PlanTool?.Invoke(request),
                SharedAgentChatTools.SelectCapability => SelectTool?.Invoke(request),
                SharedAgentChatTools.AnswerCapability => AnswerTool?.Invoke(request),
                SharedAgentChatTools.InvoiceDraftCapability => DraftInvoices?.Invoke(request),
                _ => null
            };
            return new AgentReasoningResult(Guid.NewGuid(), AgentAiRunStatuses.Completed, "1",
                $"Recorded agent reply {Requests.Count}.", [], 1m, [], [], [], [], StructuredResult: output);
        }

        public async Task<AgentReasoningResult> ReasonWithAnswerUpdatesAsync(
            AgentReasoningRequest request, string answerProperty, Func<string, CancellationToken, Task> update,
            CancellationToken cancellationToken)
        {
            if (StreamAnswer is { } stream)
                await stream(request, answerProperty, update, cancellationToken);
            return await ReasonAsync(request, cancellationToken);
        }

        public Task<AgentReasoningResult?> GetRunAsync(Guid companyId, Guid agentId, Guid runId,
            CancellationToken cancellationToken) => Task.FromResult<AgentReasoningResult?>(null);
    }
}
