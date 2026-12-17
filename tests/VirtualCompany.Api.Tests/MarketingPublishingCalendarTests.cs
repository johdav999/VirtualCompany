using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingPublishingCalendarTests
{
    [Fact]
    public async Task Calendar_preserves_approved_copy_and_requires_fresh_approval_after_a_move()
    {
        using var factory = new TestWebApplicationFactory();
        var company = Guid.NewGuid();
        var other = Guid.NewGuid();
        var briefId = Guid.NewGuid();
        var copyId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var at = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(10).AddHours(12));
        var version = 0;
        await factory.SeedAsync(db =>
        {
            var user = new User(Guid.NewGuid(), "publishing-owner@example.com", "Publisher", "dev-header", "publishing-owner");
            var member = new User(Guid.NewGuid(), "publishing-reader@example.com", "Reader", "dev-header", "publishing-reader");
            var tenant = new Company(company, "Publishing Studio");
            tenant.UpdateWorkspaceProfile("Publishing Studio", null, null, "Europe/Stockholm", "SEK", "sv-SE", "SE");
            db.Companies.AddRange(tenant, new Company(other, "Other tenant"));
            db.Users.AddRange(user, member);
            var membership = new CompanyMembership(Guid.NewGuid(), company, user.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active);
            db.CompanyMemberships.AddRange(membership, new CompanyMembership(Guid.NewGuid(), company, member.Id, CompanyMembershipRole.Employee, CompanyMembershipStatus.Active));
            db.CompanyResponsibilityAssignments.Add(new CompanyResponsibilityAssignment(Guid.NewGuid(), company, ResponsibilityArea.Marketing,
                ResponsibilityAssignmentKind.Primary, membership.Id, null, AgentAutonomyLevel.Level1, null, null));
            const string capabilities = "{\"actions\":[\"publish_post\"]}";
            var connection = new MarketingChannelConnection(connectionId, company, "linkedin", "org-1", "Organization", capabilities, "fixture", user.Id);
            connection.RecordHealth(true, null);
            db.MarketingChannelConnections.Add(connection);
            db.MarketingChannelDestinations.Add(new MarketingChannelDestination(destinationId, company, connectionId, "org-1",
                "Studio profile", "organization", capabilities, null));
            var brief = new MarketingContentBrief(briefId, company, "Demo invitation", "Book a demo", "Buyers", "linkedin",
                "sv-SE", "Clear", "Book", null, null, at.UtcDateTime, user.Id, null);
            brief.Submit(); brief.Review(true); version = brief.Version;
            var variant = new MarketingContentVariant(copyId, company, briefId, "Demo", "Boka en demo.", "approved-offer", false, "social_post");
            variant.Review(true);
            db.MarketingContentBriefs.Add(brief);
            db.MarketingContentVariants.Add(variant);
            db.MarketingContentBriefs.Add(new MarketingContentBrief(Guid.NewGuid(), other, "Private offer", "Private", "Private", "email",
                "en", "Plain", "Read", null, null, at.UtcDateTime, null, null));
            return Task.CompletedTask;
        });

        HttpClient Client(string subject)
        {
            var client = factory.CreateClient(new() { AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
            client.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", subject);
            client.DefaultRequestHeaders.Add("X-Dev-Auth-Email", subject + "@example.com");
            return client;
        }
        using var owner = Client("publishing-owner");
        using var reader = Client("publishing-reader");
        const string route = "api/marketing/publishing-calendar";
        var weekRoute = $"{route}?week={at:yyyy-MM-dd}";
        var week = (await owner.GetFromJsonAsync<PublishingCalendarWeek>(weekRoute))!;
        Assert.Equal("Europe/Stockholm", week.TimeZone);
        Assert.True(week.CanManage);
        Assert.Equal("Studio profile", Assert.Single(week.Destinations).Name);
        Assert.Equal(copyId, Assert.Single(week.AvailableCopy).VariantId);
        Assert.DoesNotContain(week.Milestones, x => x.Name == "Private offer");

        var prepare = new ScheduleApprovedPost(destinationId, copyId, version, at);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(route, prepare)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(route, prepare with { BriefVersion = version - 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(route, prepare with { DestinationId = Guid.NewGuid() })).StatusCode);
        var create = await owner.PostAsJsonAsync(route, prepare);
        create.EnsureSuccessStatusCode();
        var id = (await create.Content.ReadFromJsonAsync<PublishingPostReceipt>())!.ActionId;
        var repeated = await owner.PostAsJsonAsync(route, prepare);
        Assert.Equal(id, (await repeated.Content.ReadFromJsonAsync<PublishingPostReceipt>())!.ActionId);
        var submitted = await owner.PostAsync($"api/marketing/channel-actions/{id}/submit", null);
        submitted.EnsureSuccessStatusCode();
        var pending = (await submitted.Content.ReadFromJsonAsync<MarketingChannelActionDto>())!;
        Assert.NotNull(pending.ApprovalRequestId);
        var move = new MovePublishingPost(pending.Version, at.AddMinutes(30));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"{route}/{id}/move", move with { ExpectedVersion = 1 })).StatusCode);
        var moved = await owner.PostAsJsonAsync($"{route}/{id}/move", move);
        moved.EnsureSuccessStatusCode();
        var newId = (await moved.Content.ReadFromJsonAsync<PublishingPostReceipt>())!.ActionId;
        var replay = await owner.PostAsJsonAsync($"{route}/{id}/move", move);
        Assert.Equal(newId, (await replay.Content.ReadFromJsonAsync<PublishingPostReceipt>())!.ActionId);
        var updated = (await owner.GetFromJsonAsync<PublishingCalendarWeek>(weekRoute))!;
        Assert.Equal("cancelled", updated.Posts.Single(x => x.Id == id).Status);
        var replacement = updated.Posts.Single(x => x.Id == newId);
        Assert.Equal("proposed", replacement.Status);
        Assert.Null(replacement.ApprovalId);
        Assert.Equal("Boka en demo.", replacement.Content);
        Assert.Equal(at.AddMinutes(30).UtcDateTime, replacement.ScheduledUtc);
        await factory.ExecuteDbContextAsync(async db =>
        {
            var row = await db.MarketingChannelActions.IgnoreQueryFilters().SingleAsync(x => x.Id == newId);
            row.Submit(Guid.NewGuid()); row.Queue(); row.ClaimForDispatch(); row.RecordAmbiguous("timeout");
            await db.SaveChangesAsync();
            return true;
        });
        var uncertain = (await owner.GetFromJsonAsync<PublishingCalendarWeek>(weekRoute))!.Posts.Single(x => x.Id == newId);
        Assert.False(uncertain.CanMove);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"{route}/{newId}/move", move with { ExpectedVersion = uncertain.Version })).StatusCode);
    }
}
