using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Notifications;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;

namespace VirtualCompany.Api.Tests;

public sealed class RecipientNotificationLanguageTests
{
    [Fact]
    public async Task Inbox_renders_existing_deliveries_in_the_readers_language_and_preserves_authored_content()
    {
        var company = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var session = new ReaderSession();
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        await using var db = new VirtualCompanyDbContext(options, session);
        var delivery = Guid.NewGuid();
        var legacy = Guid.NewGuid();
        var note = Guid.NewGuid();
        var preference = new UserPreference(owner, "sv-SE");
        db.UserPreferences.Add(preference);
        db.CompanyNotifications.AddRange(
            new CompanyNotification(delivery, company, owner, CompanyNotificationType.BriefingAvailable,
                CompanyNotificationPriority.Normal, "Your scheduled briefing", "Open your briefing to review current authorized work and source freshness.",
                "briefing_cadence_delivery", delivery, "/briefings", null, $"cadence-delivery:{delivery:N}:{owner:N}"),
            new CompanyNotification(legacy, company, owner, CompanyNotificationType.BriefingAvailable,
                CompanyNotificationPriority.Normal, "Daily briefing for ACME", "Daily briefing for ACME\nPeriod: Monday to Tuesday\n\nApprovals\n- No notable items.\n\nKPI highlights\n- Client-authored item",
                "company_briefing", legacy, "/dashboard", null, $"briefing-available:{legacy:N}:{owner:N}"),
            new CompanyNotification(note, company, owner, CompanyNotificationType.ProactiveMessage,
                CompanyNotificationPriority.Normal, "My English title", "Keep my exact words.", "work_task", note, "/work", null, $"manual-notification:{note:N}"));
        await db.SaveChangesAsync();

        session.SetReader(company, owner);
        var service = new CompanyNotificationService(db, session, null!, null!, NullLogger<CompanyNotificationService>.Instance);
        var swedish = await service.ListAsync(company, new ListNotificationInboxQuery(), default);
        var scheduled = Assert.Single(swedish, x => x.Id == delivery);
        Assert.Equal("Din schemalagda lägesrapport", scheduled.Title);
        Assert.StartsWith("Öppna lägesrapporten", scheduled.Body);
        var report = Assert.Single(swedish, x => x.Id == legacy);
        Assert.Equal("Daglig lägesrapport för ACME", report.Title);
        Assert.Contains("Godkännanden", report.Body);
        Assert.Contains("Inga särskilda händelser.", report.Body);
        Assert.Contains("Client-authored item", report.Body);
        Assert.Equal("Keep my exact words.", Assert.Single(swedish, x => x.Id == note).Body);

        session.SetReader(company, Guid.NewGuid());
        Assert.Empty(await service.ListAsync(company, new ListNotificationInboxQuery(), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListAsync(Guid.NewGuid(), new ListNotificationInboxQuery(), default));
        session.SetReader(company, owner);
        preference.Update("en-GB", null);
        await db.SaveChangesAsync();
        var english = await service.ListAsync(company, new ListNotificationInboxQuery(), default);
        Assert.Equal("Your scheduled briefing", Assert.Single(english, x => x.Id == delivery).Title);
        Assert.Equal("Your scheduled briefing", (await db.CompanyNotifications.SingleAsync(x => x.Id == delivery)).Title);
    }

    private sealed class ReaderSession : ICompanyContextAccessor, ICompanyMembershipContextResolver
    {
        public ResolvedCompanyMembershipContext? Membership { get; private set; }
        public Guid? CompanyId => Membership?.CompanyId;
        public Guid? UserId => Membership?.UserId;
        public bool IsResolved => Membership != null;

        public void SetReader(Guid company, Guid user) =>
            SetCompanyContext(new(Guid.NewGuid(), company, user, "Test company", CompanyMembershipRole.Manager, CompanyMembershipStatus.Active));

        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(CancellationToken ct) => Task.FromResult(Membership);
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(Guid companyId, CancellationToken ct) =>
            Task.FromResult(CompanyId == companyId ? Membership : null);

        public void SetCompanyContext(ResolvedCompanyMembershipContext? context) => Membership = context;
        public void SetCompanyId(Guid? id)
        {
            if (id != CompanyId) SetCompanyContext(null);
        }
    }
}
