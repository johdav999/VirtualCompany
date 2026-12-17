using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Sales;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingAcquisitionTests : IDisposable
{
    private readonly TestWebApplicationFactory factory = new();
    private readonly Guid company = Guid.NewGuid(), foreign = Guid.NewGuid(), campaign = Guid.NewGuid(),
        variant = Guid.NewGuid(), sequence = Guid.NewGuid(), userId = Guid.NewGuid();
    private string Acquisition => $"api/marketing/campaigns/{campaign}/acquisition";
    public void Dispose() => factory.Dispose();

    private async Task Seed(bool active)
    {
        await factory.SeedAsync(db =>
        {
            var user = new User(userId, "acq@example.com", "Marketing owner", "dev-header", "acq");
            var member = new CompanyMembership(Guid.NewGuid(), company, user.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active);
            db.Users.Add(user);
            db.Companies.AddRange(new Company(company, "Acquisition"), new Company(foreign, "Other"));
            db.CompanyMemberships.Add(member);
            db.CompanyResponsibilityAssignments.Add(new CompanyResponsibilityAssignment(Guid.NewGuid(), company, ResponsibilityArea.Marketing,
                ResponsibilityAssignmentKind.Primary, member.Id, null, AgentAutonomyLevel.Level1, null, null));
            db.CompanyResponsibilityAssignments.Add(new CompanyResponsibilityAssignment(Guid.NewGuid(), company, ResponsibilityArea.Sales,
                ResponsibilityAssignmentKind.Primary, member.Id, null, AgentAutonomyLevel.Level1, null, null));
            var seq = new SalesSequence(sequence, company, "Welcome", active ? SalesStatuses.Active : SalesStatuses.Draft);
            seq.Steps.Add(new SalesSequenceStep(Guid.NewGuid(), company, sequence, 1, 0, "Thank you for asking.", templateSubject: "Welcome"));
            db.SalesSequences.Add(seq);
            var entry = new SalesCampaign(campaign, company, sequence, "Book demos", "website_leads", communicationLanguage:"sv");
            if (active) { entry.SetPolicy(true,20,false); entry.RequestLaunch(); }
            db.SalesCampaigns.Add(entry);
            var brief = new MarketingContentBrief(Guid.NewGuid(), company, "Landing page", "Demo", "Clients", "website", "sv",
                "professional", "Request a demo", campaign, null, null, user.Id, null);
            brief.Submit(); brief.Review(true); db.MarketingContentBriefs.Add(brief);
            db.MarketingContentVariants.Add(new MarketingContentVariant(variant, company, brief.Id, "Approved copy",
                "Meet the team.", "reviewed-company-offer", false, "landing_page"));
            var policy = new SalesAutomationPolicy(Guid.NewGuid(), company, "manual");
            policy.UpdateOutboundSettings(true, 20, true, true, true, true, 1440, null);
            db.SalesAutomationPolicies.Add(policy);
            return Task.CompletedTask;
        });
    }

    private HttpClient Owner(Guid? tenant = null)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Company-Id", (tenant ?? company).ToString());
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", "acq");
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Email", "acq@example.com");
        return client;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_offer_preserves_consent_deduplication_tenant_boundary_and_real_sales_evidence(bool catalog)
    {
        await Seed(true);
        var revisionId = Guid.NewGuid();
        if (catalog) await factory.SeedAsync(db =>
        {
            var product = Guid.NewGuid();
            var facts = Guid.NewGuid();
            var offering = Guid.NewGuid();
            var approval = Guid.NewGuid();
            var revision = new CatalogOfferingRevision
            {
                Id = revisionId, CompanyId = company, ProductId = product, ProductRevisionId = facts, OfferingId = offering,
                Revision = 2, Name = "Free demo", Summary = "Try the product", Conditions = "30 minutes",
                Unit = "demo", PriceType = "free", Channel = "website", CreatedBy = userId, CreatedUtc = DateTime.UtcNow
            };
            revision.Submit(approval);
            revision.Decide(approval, true);
            db.AddRange(new CatalogProduct { Id = product, CompanyId = company, Code = "TEST", OwnerId = userId },
                new CatalogProductRevision { Id = facts, CompanyId = company, ProductId = product, Name = "Product",
                    ProductType = "service", Description = "Example", Capabilities = "Demo", Limitations = "Limited" },
                new CatalogOffering { Id = offering, CompanyId = company, ProductId = product, Code = "DEMO" },
                revision, new SalesCampaignOffer(Guid.NewGuid(), company, campaign, revision.Name,
                    "catalog", revisionId.ToString("D"), offeringRevisionId: revisionId));
            return Task.CompletedTask;
        });
        using var owner = Owner(); using var publicClient = factory.CreateClient(); using var other = Owner(foreign);
        Assert.False((await other.PostAsJsonAsync($"{Acquisition}/offers/{variant}/versions/3/link", new {})).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"{Acquisition}/offers/{variant}/versions/2/link",new {})).StatusCode);
        using var grant = await owner.PostAsJsonAsync($"{Acquisition}/offers/{variant}/versions/3/link",new {});
        grant.EnsureSuccessStatusCode();
        var pending = (await grant.Content.ReadFromJsonAsync<CampaignOfferLink>())!;
        Assert.Null(pending.Token); Assert.Equal("pending",pending.Status);
        var approvalRoute = $"api/companies/{company}/approvals/{pending.ApprovalId}";
        var review = (await owner.GetFromJsonAsync<ApprovalRequestDto>(approvalRoute))!;
        (await owner.PostAsJsonAsync($"{approvalRoute}/decisions",new ApprovalDecisionCommand(review.Id,"approve",
            ClientRequestId:Guid.NewGuid(),ReviewToken:review.Review!.Token))).EnsureSuccessStatusCode();
        using var published = await owner.PostAsJsonAsync($"{Acquisition}/offers/{variant}/versions/3/link",new {});
        published.EnsureSuccessStatusCode();
        var token = (await published.Content.ReadFromJsonAsync<CampaignOfferLink>())!.Token;
        Assert.False(string.IsNullOrEmpty(token));
        var route = $"api/public/campaign-offers/{token}";
        Assert.Equal(HttpStatusCode.NotFound, (await publicClient.GetAsync("api/public/campaign-offers/invalid")).StatusCode);
        Assert.Equal("Meet the team.",(await publicClient.GetFromJsonAsync<PublicCampaignOffer>(route))!.Body);
        var first = new CampaignInquiry(Guid.NewGuid(), "buyer@example.com", "Buyer", null, "Demo please", false, null);
        Assert.Equal(HttpStatusCode.Accepted, (await publicClient.PostAsJsonAsync(route,first)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await publicClient.PostAsJsonAsync(route,first)).StatusCode);
        var report = (await owner.GetFromJsonAsync<CampaignAcquisitionReport>(Acquisition))!;
        Assert.Equal(1,report.Inquiries); Assert.Equal(0,report.Enrollments);
        Assert.Equal(1, report.WithoutConsent);
        Assert.Equal(0,report.QualifiedLeads); Assert.Equal(0,report.AcceptedHandoffs); Assert.Equal(0, report.ScheduledMeetings);
        var second = first with { SubmissionId = Guid.NewGuid(), Email = "second@example.com", FollowUpConsent = true };
        Assert.Equal(HttpStatusCode.Accepted, (await publicClient.PostAsJsonAsync(route,second)).StatusCode);
        var state = await factory.ExecuteDbContextAsync(async db => new {
            Leads = await db.Leads.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company),
            Handoffs = await db.MarketingSalesHandoffs.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company && x.SalesCampaignId == campaign),
            Step = await db.SalesSequenceExecutionSteps.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company)});
        Assert.Equal(2,state.Leads); Assert.Equal(2,state.Handoffs); Assert.Null(state.Step.SentUtc);
        using var scope = factory.Services.CreateScope();
        var policy = scope.ServiceProvider.GetRequiredService<IOutboundAutomationEnforcementService>();
        var decision = await policy.EvaluateSequenceStepAsync(company, state.Step.Id, default);
        Assert.Equal(OutboundPolicyOutcomes.RequiresApproval, decision.Outcome);
        var reviews = scope.ServiceProvider.GetRequiredService<IOutboundReviewQueueService>();
        await reviews.ApproveAsync(company,userId,decision.ReviewId!.Value,new("Approved the exact welcome email."),default);
        Assert.Equal(OutboundPolicyOutcomes.Allowed,(await policy.EvaluateSequenceStepAsync(company,state.Step.Id,default)).Outcome);
        await factory.SeedAsync(db =>
        {
            db.SalesSuppressions.Add(new SalesSuppression(Guid.NewGuid(),company,"email","second@example.com","Opted out","manual", userId,null));
            return Task.CompletedTask;
        });
        Assert.Equal(OutboundPolicyOutcomes.Blocked, (await policy.EvaluateSequenceStepAsync(company,state.Step.Id,default)).Outcome);

        var meetingId = Guid.NewGuid();
        await factory.SeedAsync(async db =>
        {
            var lead = await db.Leads.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.WebsiteSubmissionEmail == first.Email);
            lead.Qualify(qualifiedByUserId:userId);
            var handoff = await db.MarketingSalesHandoffs.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company && x.LinkedLeadId == lead.Id);
            handoff.Decide(true,"Sales accepted the inquiry.",null,null);
            var calendarId = Guid.NewGuid();
            var provider = ExternalAccountProvider.Microsoft365;
            db.ExternalAccountConnections.Add(new ExternalAccountConnection(calendarId, company, userId, provider,
                "owner@example.com", "Owner", "acquisition-test", "external:acquisition-test"));
            db.CalendarConnections.Add(new CalendarConnection(calendarId, company, userId, calendarId, provider, "owner@example.com", "Owner"));
            var start = DateTime.UtcNow.AddDays(1);
            var meeting = new SalesMeetingInvitation(meetingId,company,lead.Id,null,lead.PrimaryContactId,calendarId,provider,
                "owner@example.com",first.Email,first.Name,"Call","Discuss the offer", start, start.AddHours(1),"UTC",null,false,userId);
            meeting.SubmitForApproval(Guid.NewGuid()); meeting.MarkApproved(userId,DateTime.UtcNow); meeting.BeginScheduling();
            meeting.MarkScheduled("test-booked", null,null,null,DateTime.UtcNow); db.SalesMeetingInvitations.Add(meeting);
        });
        var booked = (await owner.GetFromJsonAsync<CampaignAcquisitionReport>(Acquisition))!;
        Assert.Equal(1,booked.QualifiedLeads); Assert.Equal(1,booked.AcceptedHandoffs);
        Assert.Equal(1,booked.ScheduledMeetings); Assert.Equal(0,booked.AcceptedDemos);
        for (var i = 0; i < 2; i++) (await owner.PostAsJsonAsync($"{Acquisition}/meetings/{meetingId}/confirm-demo",new {})).EnsureSuccessStatusCode();
        var confirmed = (await owner.GetFromJsonAsync<CampaignAcquisitionReport>(Acquisition))!;
        Assert.Equal(1,confirmed.AcceptedDemos);
        await factory.SeedAsync(async db => (await db.SalesMeetingInvitations.IgnoreQueryFilters().SingleAsync(x => x.Id == meetingId)).MarkCancelled(DateTime.UtcNow));
        Assert.Equal(0,(await owner.GetFromJsonAsync<CampaignAcquisitionReport>(Acquisition))!.AcceptedDemos);
        if (catalog)
        {
            Assert.Equal(revisionId, report.CatalogOffer?.RevisionId);
            var reportPath = $"api/marketing/operational/report?fromUtc={DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}&toUtc={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}&offeringId=";
            var results = await owner.GetFromJsonAsync<VirtualCompany.Application.Marketing.MarketingOperationalReport>(
                reportPath + report.CatalogOffer!.OfferingId);
            var row = Assert.Single(results!.Campaigns);
            Assert.Equal(revisionId, row.RevisionId);
            Assert.Equal(2, row.Inquiries);
            Assert.Equal(1, row.Qualified);
            Assert.Equal(1, row.Accepted);
            Assert.Empty((await owner.GetFromJsonAsync<VirtualCompany.Application.Marketing.MarketingOperationalReport>(
                reportPath + Guid.Empty))!.Campaigns);
            var paidRevision = Guid.NewGuid();
            Guid leadId = default, inquiryId = default;
            await factory.SeedAsync(async db =>
            {
                var inquiry = await db.WebsiteLeadSubmissions.IgnoreQueryFilters()
                    .SingleAsync(x => x.CompanyId == company && x.NormalizedEmail == first.Email);
                Assert.Equal(revisionId, inquiry.OfferingRevisionId);
                Assert.Equal(variant, inquiry.MarketingVariantId);
                Assert.Equal(pending.ApprovalId, inquiry.OfferApprovalId);
                Assert.Equal(3, inquiry.BriefVersion);
                Assert.Equal("no_consent", inquiry.SequenceEnrollmentStatus);
                Assert.True(await db.MarketingSalesHandoffs.IgnoreQueryFilters()
                    .AnyAsync(x => x.CompanyId == company && x.SourceInquiryId == inquiry.Id));
                leadId = inquiry.LeadId!.Value;
                inquiryId = inquiry.Id;
                var demo = await db.Set<CatalogOfferingRevision>().IgnoreQueryFilters().SingleAsync(x => x.Id == revisionId);
                demo.Close(true);
                var license = new CatalogOffering { CompanyId = company, Id = Guid.NewGuid(), ProductId = demo.ProductId, Code = "LICENSE" };
                var terms = new CatalogOfferingRevision
                {
                    Id = paidRevision, CompanyId = company, ProductId = demo.ProductId, ProductRevisionId = demo.ProductRevisionId,
                    OfferingId = license.Id, Revision = 1, Name = "PC license", Summary = "Full license", Conditions = "One device",
                    Unit = "license", PriceType = "fixed", Amount = 199m, Currency = "SEK", TaxBasis = "exclusive",
                    Channel = "sales", CreatedBy = userId, CreatedUtc = DateTime.UtcNow
                };
                var approval = Guid.NewGuid();
                terms.Submit(approval);
                terms.Decide(approval, true);
                db.AddRange(license, terms);
            });
            Assert.Equal(HttpStatusCode.NotFound, (await publicClient.GetAsync(route)).StatusCode);
            Assert.False((await publicClient.PostAsJsonAsync(route, first with { SubmissionId = Guid.NewGuid() })).IsSuccessStatusCode);
            Assert.True((await owner.GetFromJsonAsync<CampaignAcquisitionReport>(Acquisition))!.CatalogUnavailable);

            var convert = new ConvertLeadRequest(0, "SEK", null, null) { InquiryId = inquiryId, Lines = [new(paidRevision, 5, 199m)] };
            using var conversion = await owner.PostAsJsonAsync($"api/sales/leads/{leadId:D}/convert", convert);
            conversion.EnsureSuccessStatusCode();
            var deal = (await conversion.Content.ReadFromJsonAsync<SalesDealDetailResponse>())!;
            var dealPath = $"api/sales/deals/{deal.Id:D}";
            using var close = await owner.PostAsJsonAsync($"{dealPath}/won", new SalesActionRequest("Accepted license terms."));
            close.EnsureSuccessStatusCode();
            await factory.SeedAsync(async db =>
                (await db.Set<CatalogOfferingRevision>().IgnoreQueryFilters().SingleAsync(x => x.Id == paidRevision)).Close(true));
            var won = (await owner.GetFromJsonAsync<SalesDealDetailResponse>(dealPath))!;
            Assert.Equal(revisionId, won.SourceInquiry?.RevisionId);
            Assert.Equal(paidRevision, Assert.Single(won.Lines).RevisionId);
            Assert.Equal(995m, won.Amount);
            Assert.Equal("Won", won.Status);
        }
    }

    [Fact]
    public async Task Draft_welcome_changes_are_scoped_version_checked_and_never_schedule_an_email()
    {
        await Seed(false);
        using var owner = Owner();
        var initial = (await owner.GetFromJsonAsync<CampaignAcquisitionReport>(Acquisition))!;
        Assert.True(initial.CanEditWelcome);
        var change = new SaveWelcomeEmails(initial.WelcomeRevision,[new(0,"Välkommen","Tack för din förfrågan."),new(2,"Nästa steg","Vilken tid passar?")]);
        (await owner.PostAsJsonAsync($"{Acquisition}/welcome",change)).EnsureSuccessStatusCode();
        var stale = change with { Steps = [new(0, "Stale", "Overwrites the saved sequence")] };
        Assert.Equal(HttpStatusCode.Conflict,(await owner.PostAsJsonAsync($"{Acquisition}/welcome",stale)).StatusCode);
        Assert.False((await owner.PostAsJsonAsync($"{Acquisition}/offers/{variant}/versions/3/link",new {})).IsSuccessStatusCode);
        var saved = (await owner.GetFromJsonAsync<CampaignAcquisitionReport>(Acquisition))!;
        Assert.Equal(2,saved.WelcomeSteps.Count); Assert.Equal("Välkommen",saved.WelcomeSteps[0].Subject); Assert.Equal(0,saved.Enrollments);
    }
}
