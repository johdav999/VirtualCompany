using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Support;
using VirtualCompany.Shared.Contracts.Support;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed partial class SupportAgentServiceTests
{
    [Fact]
    public void Older_policy_requests_inherit_the_first_response_interval()
    {
        const string payload = """{"name":"Standard","category":"billing","priority":"normal","firstResponseMinutes":120,"resolutionMinutes":1440}""";
        var old = System.Text.Json.JsonSerializer.Deserialize<UpsertSupportSlaPolicyRequest>(payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.NotNull(old);
        Assert.Null(old.NextResponseMinutes);
        Assert.Equal(120, old.FirstResponseMinutes);
    }

    [Theory]
    [InlineData("Brådskande", "Hej, jag har betalat fakturan två gånger.", "sv-SE")]
    [InlineData("Urgent", "Bonjour, ma facture comporte deux paiements.", "fr-FR")]
    [InlineData("Urgente", "Hola, mi factura incluye un pago duplicado.", "es-ES")]
    [InlineData("Urgent", "Hello, my invoice includes a duplicate payment.", "en")]
    public void Triage_recognizes_billing_and_language(string subject, string body, string language)
    {
        var signals = SupportTriageSignals.Classify(subject, body);
        Assert.Equal(SupportCaseCategories.Billing, signals.Category);
        Assert.True(signals.HighPriority);
        Assert.Equal(language, signals.Language);
        Assert.False(string.IsNullOrWhiteSpace(SupportLifecycleText.Get("Triage", language)));
        if (language != "en") Assert.NotEqual(SupportLifecycleText.Get("NextReply", "en"), SupportLifecycleText.Get("NextReply", language));
    }

    [Fact]
    public async Task Replied_customer_case_uses_tier_clock_reopens_once_and_preserves_escalation()
    {
        var ct = CancellationToken.None;
        await using var connection = await OpenConnectionAsync();
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        await using var db = CreateContext(connection, company, actor);
        await db.Database.EnsureCreatedAsync(ct);
        db.Companies.Add(new Company(company, "Support"));
        var customer = new CustomerCompany(Guid.NewGuid(), company, "Pilot");
        customer.SetSupportTier("Premium");
        db.CustomerCompanies.Add(customer);
        var now = new DateTime(2026, 12, 4, 16, 55, 0, DateTimeKind.Utc);
        var item = new SupportCase(Guid.NewGuid(), company, "SUP-20261204-0001", "Brådskande faktura", null,
            "Email", customerCompanyId: customer.Id, createdUtc: now.AddHours(-2));
        db.SupportCases.Add(item);
        await db.SaveChangesAsync(ct);
        var audit = new CaptureAuditEventWriter();
        var policy = new SupportSlaPolicyService(db, audit);
        await policy.SaveCalendarAsync(company, actor, new("UTC", new(8, 0), new(17, 0),
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], []), ct);
        await policy.UpsertAsync(company, actor, new(null, "Pilot billing", "billing", "high", 10, 120, "Premium",
            TimeBasis: "business", RiskThresholdMinutes: 5, NextResponseMinutes: 20), ct);
        var outbox = new FollowupOutbox();
        var service = new SupportTriageService(db, audit, policy, outbox);

        async Task Inbound(string body, DateTime time)
        {
            db.SupportMessages.Add(new(Guid.NewGuid(), company, item.Id, SupportMessageDirections.Inbound, "email",
                "customer@example.test", null, body, time));
            item.MarkCustomerMessage(time);
            await db.SaveChangesAsync(ct);
            await service.TriageAsync(company, Guid.Empty, item.Id, ct);
        }
        await Inbound("Hej, jag har betalat fakturan.", now.AddHours(-2));
        Assert.Equal("sv-SE", item.ConversationLanguage);
        Assert.Equal(now.AddHours(-2).AddMinutes(10), item.FirstResponseDueUtc);
        item.MarkFirstResponseSent(now.AddMinutes(-20));
        item.SetStatus(SupportCaseStatuses.Resolved);
        // Model the previously committed resolution instant independently from the host clock.
        db.Entry(item).Property(x => x.ResolvedUtc).CurrentValue = now.AddMinutes(-18);
        await db.SaveChangesAsync(ct);
        await Inbound("Problemet kvarstår", now);
        Assert.Equal(SupportCaseStatuses.Reopened, item.Status);
        Assert.Equal(new DateTime(2026, 12, 7, 8, 15, 0, DateTimeKind.Utc), item.NextResponseDueUtc);
        await service.TriageAsync(company, Guid.Empty, item.Id, ct);
        Assert.Single(outbox.Messages);
        Assert.Single(item.Events, x => x.EventType == SupportCaseEventTypes.Reopened);
        item.SetStatus(SupportCaseStatuses.Escalated);
        item.SetPriority(SupportPriorities.Low);
        db.SupportCaseEvents.Add(new SupportCaseEvent(Guid.NewGuid(), company, item.Id, SupportCaseEventTypes.PriorityChanged,
            "Operator confirmed low priority.", AuditActorTypes.Human, actor, now));
        await Inbound("Mer information", now.AddMinutes(2));
        Assert.Equal(SupportCaseStatuses.Escalated, item.Status);
        Assert.Equal(SupportPriorities.Low, item.Priority);
        Assert.Equal(now, item.PendingResponseSinceUtc);
        item.MarkFirstResponseSent(now.AddMinutes(3));
        Assert.Null(item.NextResponseDueUtc);
        Assert.Null(await policy.SetCustomerTierAsync(Guid.NewGuid(), actor, customer.Id, new("Other"), ct));
    }

    private sealed class FollowupOutbox : ICompanyOutboxEnqueuer
    {
        public List<object> Messages { get; } = [];
        public void Enqueue(Guid companyId, string topic, object payload, string? correlationId = null, DateTime? availableAtUtc = null,
            string? idempotencyKey = null, string? messageType = null, string? causationId = null, IReadOnlyDictionary<string,string?>? headers = null) =>
            Messages.Add(payload);
    }
}
