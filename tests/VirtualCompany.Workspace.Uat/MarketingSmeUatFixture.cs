using System.Text.Json;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

internal static class MarketingSmeUatFixture
{
    internal static void Add(VirtualCompanyDbContext db, Guid tenant, Guid user, Guid campaign)
    {
        var brief = new MarketingContentBrief(Guid.NewGuid(), tenant, "Renewal demo invitation", "Invite customers to a renewal demo",
            "Renewal customers", "linkedin", "en", "Professional", "Book your demo", campaign, null, null, user, null);
        brief.Submit();
        brief.Review(true);
        db.MarketingContentBriefs.Add(brief);
        var variant = new MarketingContentVariant(Guid.NewGuid(), tenant, brief.Id, "Customer invitation",
            "See the renewal options in a 20-minute demo with your account team. Book your demo this week.",
            "fixture-approved-renewal-offer", false, "social_post");
        variant.Review(true);
        db.MarketingContentVariants.Add(variant);
        const string capabilities = "{\"actions\":[\"publish_post\"]}";
        var connection = new MarketingChannelConnection(Guid.NewGuid(), tenant, "linkedin", "fixture-org",
            "Demo Studio", capabilities, $"companies/{tenant:N}/marketing/linkedin/fixture", user);
        connection.RecordHealth(true, null);
        db.MarketingChannelConnections.Add(connection);
        db.MarketingChannelDestinations.Add(new MarketingChannelDestination(Guid.NewGuid(), tenant, connection.Id, "fixture-org",
            "Demo Studio", "organization", capabilities, null));
        var start = DateTime.UtcNow.Date.AddHours(12);
        db.MarketingChannelActions.Add(new MarketingChannelAction(Guid.NewGuid(), tenant, connection.Id, campaign,
            brief.Id, "fixture-org", "publish_post", JsonSerializer.Serialize(new { text = variant.Body, calendarVariantId = variant.Id, briefId = brief.Id }),
            start, "uat-marketing-sme-post", brief.Version));
    }
}
