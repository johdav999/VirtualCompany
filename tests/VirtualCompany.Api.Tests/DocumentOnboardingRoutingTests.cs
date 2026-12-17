using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Sales;
using VirtualCompany.Infrastructure.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Documents;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Documents;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Tenancy;
using VirtualCompany.Shared.Contracts.Documents;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class DocumentOnboardingRoutingTests
{
    [Fact]
    public async Task Indexed_support_guide_routes_answers_and_product_once()
    {
        const string text = """
            # Example support
            What is Example Game?
            Example Game is a browser puzzle.

            Where is my save?
            Progress stays in the same browser profile.

            What should I report?
            Include the level and the last action you took.
            """;
        var company = Guid.NewGuid();
        var user = Guid.NewGuid();
        var membership = new Member(new(Guid.NewGuid(), company, user, "Test", CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new VirtualCompanyDbContext(options, membership);
        db.Companies.Add(new(company, "Example Games"));
        db.CompanyMemberships.Add(new(membership.Membership.MembershipId, company, user, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var doc = CompanyKnowledgeDocument.CreateRepositoryDocument(Guid.NewGuid(), company, "Example support",
            CompanyKnowledgeDocumentType.Reference, "game-support.md", null, "game-support.md", "text/markdown", ".md",
            text.Length, new(company, "company"), "https://example.test/support");
        doc.MarkScanClean();
        doc.MarkProcessing();
        doc.MarkIndexed(text, 1, 1, "test", "test", null, 2, "fingerprint");
        doc.MarkProcessed();
        db.CompanyKnowledgeDocuments.Add(doc);
        db.CompanyKnowledgeChunks.Add(new(Guid.NewGuid(), company, doc.Id, 1, 0, text, "[1,0]", "test", "test", null, 2));
        await db.SaveChangesAsync();

        var storage = new Storage();
        var remote = new Remote { Allowed = true };
        var gateway = new Gateway();
        var queue = new Queue(db);
        await using var services = new ServiceCollection()
            .AddScoped(_ => new VirtualCompanyDbContext(options, membership))
            .AddSingleton<ICompanyExecutionScopeFactory>(new CompanyExecutionScopeFactory(membership))
            .AddSingleton<IKnowledgeAccessPolicyEvaluator, KnowledgeAccessPolicyEvaluator>()
            .AddSingleton<IRemoteKnowledgeSourceAvailabilityGate>(remote)
            .AddSingleton<ICompanyDocumentStorage>(storage).AddSingleton<IDocumentIngestionOrchestrator>(storage)
            .AddSingleton<IAuditEventWriter>(storage)
            .AddScoped<ISalesPresentationPresetService>(s => new SalesPresentationPresetService(s.GetRequiredService<VirtualCompanyDbContext>(),
                storage, Options.Create(new SalesPresentationOptions()), TimeProvider.System))
            .AddScoped<ISalesCampaignDraftService, SalesCampaignDraftService>()
            .AddScoped<DocumentOnboardingWriter>().BuildServiceProvider();
        var service = new DocumentOnboardingService(db, membership, new KnowledgeAccessPolicyEvaluator(), remote, queue, gateway,
            services.GetRequiredService<IServiceScopeFactory>());

        await service.QueueAsync(company, default);
        var job = Assert.Single(queue.Messages);
        Assert.True(job.IncludesDepartmentKnowledge);
        await service.ProcessAsync(job, default);
        await service.ProcessAsync(job, default);

        Assert.Equal(0, gateway.Calls);
        Assert.Equal(2, storage.Scans);
        var support = Assert.Single((await service.ReadAsync(company, "support", default)).Records!);
        var sales = Assert.Single((await service.ReadAsync(company, "sales", default)).Records!);
        Assert.Equal(doc.Id, support.SourceId);
        Assert.Equal(doc.Id, sales.SourceId);
        Assert.Contains(storage.Written.Values.Select(System.Text.Encoding.UTF8.GetString),
            body => body.Contains("Where is my save?") && body.Contains("What should I report?"));
    }

    [Fact]
    public async Task Indexed_marketing_markdown_populates_drafts_from_explicit_fields_across_chunks()
    {
        const string strategy = """
            # Browser game plan
            ## Market Strategy
            **Strategy title** · Browser play
            **Executive summary** · Turn visitors into players.
            **Business context** · An indie browser game.
            **Valid from** · 2027-01-04
            **Valid to** · 2027-03-31
            - **Strategic objectives** · Earn 300 starts.
            - **Positioning** · Try the puzzle in a browser.
            - **Missing evidence** · Establish the baseline.
            """;
        const string segments = """
            ## Segments
            ### Puzzle players
            **Segment name** · Puzzle players
            **Description** · People who start after seeing a puzzle.
            **Needs and jobs** · Learn the controls quickly.
            - **Qualification criteria** · Tagged visit and a game start.
            - **Behaviors** · Replay for a collectible.
            - **Channel presence** · Indie creators.
            - **Price sensitivity** · Try before buying.
            - **Estimated size low and high** · Open. **Size method** · Count starts. **Confidence** · 0.45 as a working hypothesis.
            - **Economics** · Observe conversion.
            ## Marketing Objective and Plan
            **Objective name** · First browser sessions
            **Metric and target** · 300 unique first browser sessions by 2027-03-31.
            **Plan name** · Browser discovery
            **Plan outcome** · Learn which creative leads to first sessions.
            **Starts on / ends on** · 2027-01-04 / 2027-03-31
            **Planned budget / currency** · 0 / EUR
            **Primary audience** · Puzzle players
            ## Campaign and Content Brief
            **Campaign name** · Magnet Challenge
            **Goal description** · Earn first browser plays.
            **Success metric / target count** · Inquiry / 10 genuine submissions.
            **Audience** · Puzzle players
            **Offer** · Four free levels
            **Call to action** · Play for free
            **Channel / budget / currency** · Website / 0 / EUR
            **Language / time zone** · en-GB / Europe/Stockholm
            **Launch on / through** · 2027-01-18 / 2027-03-31
            **Content brief title** · One magnetic rescue
            **Key message** · Pull your way through the first four levels.
            **Audience** · Puzzle players
            **Purpose** · Show one complete interaction.
            **Channel / language / funnel stage** · Website / en-GB / Awareness
            **Offer / call to action** · First four levels free / Play for free
            **Measurable objective** · Drive 60 tagged first sessions.
            """;
        var company = Guid.NewGuid();
        var user = Guid.NewGuid();
        var membership = new Member(new(Guid.NewGuid(), company, user, "Test", CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new VirtualCompanyDbContext(options, membership);
        db.Companies.Add(new(company, "Example Games"));
        db.CompanyMemberships.Add(new(membership.Membership.MembershipId, company, user, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var doc = CompanyKnowledgeDocument.CreateRepositoryDocument(Guid.NewGuid(), company, "Game marketing",
            CompanyKnowledgeDocumentType.Reference, "game-marketing.md", null, "game-marketing.md", "text/markdown", ".md",
            strategy.Length + segments.Length, new(company, "company"), "https://example.test/marketing");
        doc.MarkScanClean();
        doc.MarkProcessing();
        doc.MarkIndexed(strategy + "\n\n" + segments, 1, 2, "test", "test", null, 2, "fingerprint");
        doc.MarkProcessed();
        db.CompanyKnowledgeDocuments.Add(doc);
        db.CompanyKnowledgeChunks.Add(new(Guid.NewGuid(), company, doc.Id, 1, 0, strategy, "[1,0]", "test", "test", null, 2));
        db.CompanyKnowledgeChunks.Add(new(Guid.NewGuid(), company, doc.Id, 1, 1, segments, "[1,0]", "test", "test", null, 2));
        await db.SaveChangesAsync();

        var storage = new Storage();
        var remote = new Remote { Allowed = true };
        var gateway = new Gateway();
        var queue = new Queue(db);
        await using var services = new ServiceCollection()
            .AddScoped(_ => new VirtualCompanyDbContext(options, membership))
            .AddSingleton<ICompanyExecutionScopeFactory>(new CompanyExecutionScopeFactory(membership))
            .AddSingleton<IKnowledgeAccessPolicyEvaluator, KnowledgeAccessPolicyEvaluator>()
            .AddSingleton<IRemoteKnowledgeSourceAvailabilityGate>(remote)
            .AddSingleton<ICompanyDocumentStorage>(storage).AddSingleton<IDocumentIngestionOrchestrator>(storage)
            .AddSingleton<IAuditEventWriter>(storage)
            .AddScoped<ISalesPresentationPresetService>(s => new SalesPresentationPresetService(s.GetRequiredService<VirtualCompanyDbContext>(),
                storage, Options.Create(new SalesPresentationOptions()), TimeProvider.System))
            .AddScoped<ISalesCampaignDraftService, SalesCampaignDraftService>()
            .AddScoped<DocumentOnboardingWriter>().BuildServiceProvider();
        var service = new DocumentOnboardingService(db, membership, new KnowledgeAccessPolicyEvaluator(), remote, queue, gateway,
            services.GetRequiredService<IServiceScopeFactory>());

        await service.QueueAsync(company, default);
        var job = Assert.Single(queue.Messages);
        Assert.True(job.IncludesMarketingMarkdown);
        remote.Allowed = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ProcessAsync(job, default));
        Assert.Empty(await db.MarketingStrategies.ToListAsync());
        remote.Allowed = true;
        await service.ProcessAsync(job, default);
        await service.ProcessAsync(job, default);
        Assert.Equal(0, gateway.Calls);
        Assert.Single(storage.Audits);

        var savedStrategy = await db.MarketingStrategies.SingleAsync();
        Assert.Equal(MarketingStrategicStatuses.Draft, savedStrategy.Status);
        Assert.Equal(new DateTime(2027, 1, 4), savedStrategy.ValidFromUtc);
        Assert.Equal("Try the puzzle in a browser.", JsonNode.Parse(savedStrategy.SectionsJson)!["positioning"]!.GetValue<string>());
        var savedSegment = await db.MarketingCustomerSegmentVersions.SingleAsync();
        Assert.Equal("observe_only", savedSegment.TargetState);
        Assert.Equal(0.45m, savedSegment.Confidence);
        Assert.Contains("Replay for a collectible.", savedSegment.BehaviorsJson);
        var objective = await db.MarketingObjectives.SingleAsync();
        Assert.Equal(300, objective.TargetValue);
        Assert.Equal(MarketingStatuses.Draft, objective.Status);
        Assert.Equal(objective.Id, (await db.MarketingPlanObjectives.SingleAsync()).MarketingObjectiveId);
        Assert.Equal(CampaignLifecycleStatuses.Planning, (await db.SalesCampaigns.SingleAsync()).LifecycleStatus);
        Assert.Equal("Play for free", (await db.MarketingContentBriefs.SingleAsync(x => x.Title == "One magnetic rescue")).CallToAction);
        var records = (await service.ReadAsync(company, "marketing", default)).Records!;
        Assert.Equal(6, records.Count);
        Assert.All(records, record => Assert.Equal(doc.Id, record.SourceId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(Guid.NewGuid(), "marketing", default));
    }

    [Theory]
    [InlineData(null, "queued", true)]
    [InlineData("notice_first", "awaiting_confirmation", false)]
    [InlineData("disabled", null, false)]
    public async Task Indexed_versions_create_one_notice_and_require_confirmation_only_when_requested(
        string? configuredMode, string? threadStatus, bool startsAutomatically)
    {
        var companyId = Guid.NewGuid();
        var user = Guid.NewGuid();
        var member = new Member(new(Guid.NewGuid(), companyId, user, "Test", CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new VirtualCompanyDbContext(options, member);
        db.Users.Add(new(user, "owner@example.test", "Owner", "fixture", "owner"));
        db.Companies.Add(new(companyId, "Documentation company"));
        db.CompanyMemberships.Add(new(member.Membership.MembershipId, companyId, user, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var doc = SeedDocument(db, companyId);
        await db.SaveChangesAsync();
        await using var services = new ServiceCollection().BuildServiceProvider();
        var queue = new Queue(db);
        var gateway = new Gateway();
        var service = new DocumentOnboardingService(db, member, new KnowledgeAccessPolicyEvaluator(), new Remote { Allowed = true }, queue,
            gateway, services.GetRequiredService<IServiceScopeFactory>());
        if (configuredMode is not null) await service.SetRefreshModeAsync(companyId, configuredMode, default);

        var source = new DocumentationSourceIndexed(companyId, doc.Id, doc.CurrentChunkSetVersion);
        await service.SourceIndexedAsync(source, default);
        await service.SourceIndexedAsync(source, default);
        var state = await service.GetRefreshStateAsync(companyId, default);
        Assert.Equal(configuredMode ?? DocumentationRefreshModes.Enabled, state.Mode);
        Assert.Equal(startsAutomatically, queue.Messages.Any());
        Assert.Equal(0, gateway.Calls);
        if (threadStatus is null)
        {
            Assert.Empty(state.Threads);
            Assert.Empty(await db.CompanyNotifications.ToListAsync());
            await service.QueueAsync(companyId, default);
            Assert.False(Assert.Single(queue.Messages).Automatic);
            return;
        }

        var thread = Assert.Single(state.Threads);
        Assert.Equal(threadStatus, thread.Status);
        var notification = Assert.Single(await db.CompanyNotifications.ToListAsync());
        Assert.Contains(thread.Id.ToString("D"), notification.ActionUrl!);
        if (startsAutomatically)
        {
            var job = Assert.Single(queue.Messages);
            Assert.True(job.Automatic);
            await service.SetRefreshModeAsync(companyId, DocumentationRefreshModes.NoticeFirst, default);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ProcessAsync(job, default));
        }
        else
        {
            await service.RefreshThreadAsync(companyId, thread.Id, default);
            Assert.False(Assert.Single(queue.Messages).Automatic);
        }
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task Manual_refresh_reports_its_own_batches_as_they_settle()
    {
        var companyId = Guid.NewGuid();
        var user = Guid.NewGuid();
        var member = new Member(new(Guid.NewGuid(), companyId, user, "Test", CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new VirtualCompanyDbContext(options, member);
        db.Users.Add(new(user, "owner@example.test", "Owner", "fixture", "owner"));
        db.Companies.Add(new(companyId, "Documentation company"));
        db.CompanyMemberships.Add(new(member.Membership.MembershipId, companyId, user, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var first = SeedDocument(db, companyId);
        var second = SeedDocument(db, companyId);
        await db.SaveChangesAsync();
        await using var services = new ServiceCollection().BuildServiceProvider();
        var queue = new Queue(db);
        var gateway = new Gateway();
        var service = new DocumentOnboardingService(db, member, new KnowledgeAccessPolicyEvaluator(), new Remote { Allowed = true }, queue,
            gateway, services.GetRequiredService<IServiceScopeFactory>());
        var oldRun = Guid.NewGuid();
        await service.QueueAsync(companyId, default, oldRun);
        var oldJobs = await db.CompanyOutboxMessages.ToListAsync();
        oldJobs.Single(job => job.CausationId!.Contains(first.Id.ToString("N"))).MarkProcessed();
        oldJobs.Single(job => job.CausationId!.Contains(second.Id.ToString("N"))).MarkDiscarded("Fixture failure");
        await db.SaveChangesAsync();

        var run = Guid.NewGuid();
        await service.QueueAsync(companyId, default, run);
        var initial = await service.GetRefreshStateAsync(companyId, default, run);
        Assert.Empty(initial.Threads);
        Assert.Equal(new DocumentationRefreshProgress(run, 1, 0, 0, 0), initial.Progress);
        Assert.Equal(new DocumentationRefreshProgress(null, 1, 0, 1, 0),
            await service.GetRefreshProgressAsync(companyId, null, default));
        var current = await db.CompanyOutboxMessages.SingleAsync(job => job.CorrelationId!.EndsWith(run.ToString("N")));
        Assert.True(current.TryClaim("worker", DateTime.UtcNow, TimeSpan.FromMinutes(1)));
        await db.SaveChangesAsync();
        Assert.Equal(new DocumentationRefreshProgress(run, 0, 1, 0, 0),
            await service.GetRefreshProgressAsync(companyId, run, default));

        current.MarkProcessed();
        await db.SaveChangesAsync();
        Assert.Equal(new DocumentationRefreshProgress(run, 0, 0, 1, 0),
            await service.GetRefreshProgressAsync(companyId, run, default));
        Assert.Equal(new DocumentationRefreshProgress(oldRun, 0, 0, 1, 1),
            await service.GetRefreshProgressAsync(companyId, oldRun, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetRefreshProgressAsync(Guid.NewGuid(), run, default));
        Assert.Equal(0, gateway.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Classification_is_scoped_to_company_source_and_version(bool legacyFirst)
    {
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        var user = Guid.NewGuid();
        var membership = new Member(new(Guid.NewGuid(), tenant, user, "Test", CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new VirtualCompanyDbContext(options, membership);
        var otherMembership = new Member(membership.Membership with { CompanyId = other, MembershipId = Guid.NewGuid() });
        await using (var otherDb = new VirtualCompanyDbContext(options, otherMembership))
        {
            SeedDocument(otherDb, other);
            await otherDb.SaveChangesAsync();
        }
        db.Companies.Add(new(tenant, "Example Tea"));
        db.CompanyMemberships.Add(new(membership.Membership.MembershipId, tenant, user, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
        var storage = new Storage();
        var doc = SeedDocument(db, tenant, storage.Deck.Length);
        var originalCatalog = new CompanyKnowledgeDocument(Guid.NewGuid(), tenant, "Existing product catalog",
            CompanyKnowledgeDocumentType.Reference, "original-catalog", null, "product-catalog.md", "text/markdown", ".md", 50,
            accessScope: new(tenant, "company"), sourceRef: $"guided-onboarding:{Guid.NewGuid():N}:product-catalog");
        originalCatalog.SetExtractedText("# Existing product catalog\n\nHand-written entry");
        db.CompanyKnowledgeDocuments.Add(originalCatalog);
        await db.SaveChangesAsync();
        var gateway = new Gateway();
        var remote = new Remote();
        var queue = new Queue(db);
        var services = new ServiceCollection()
            .AddScoped(_ => new VirtualCompanyDbContext(options, membership))
            .AddSingleton<ICompanyExecutionScopeFactory>(new CompanyExecutionScopeFactory(membership))
            .AddSingleton<IKnowledgeAccessPolicyEvaluator, KnowledgeAccessPolicyEvaluator>()
            .AddSingleton<IRemoteKnowledgeSourceAvailabilityGate>(remote)
            .AddSingleton<ICompanyDocumentStorage>(storage).AddSingleton<IDocumentIngestionOrchestrator>(storage)
            .AddSingleton<IAuditEventWriter>(storage)
            .AddScoped<ISalesPresentationPresetService>(s => new SalesPresentationPresetService(s.GetRequiredService<VirtualCompanyDbContext>(),
                storage, Options.Create(new SalesPresentationOptions()), TimeProvider.System))
            .AddScoped<DocumentOnboardingWriter>();
        await using var container = services.BuildServiceProvider();
        var service = new DocumentOnboardingService(db, membership, new KnowledgeAccessPolicyEvaluator(), remote, queue, gateway,
            container.GetRequiredService<IServiceScopeFactory>());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.QueueAsync(other, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(other, null, default));

        remote.Allowed = false;
        await service.QueueAsync(tenant, default);
        Assert.Empty(queue.Messages);
        remote.Allowed = true;
        await service.QueueAsync(tenant, default);
        await service.QueueAsync(tenant, default);
        var job = Assert.Single(queue.Messages);
        Assert.Equal(doc.Id, job.DocumentId);
        Assert.True(remote.CheckedAgent);

        remote.Allowed = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ProcessAsync(job, default));
        Assert.Equal(0, gateway.Calls);
        await service.ProcessAsync(job with { ApplyRecords = false }, default);
        Assert.Equal(0, gateway.Calls);
        remote.Allowed = true;
        if (legacyFirst)
        {
            await service.ProcessAsync(job with { IncludesMarketingStrategy = false }, default);
            Assert.Empty(await db.MarketingStrategies.ToListAsync());
            Assert.Empty(await db.MarketingCustomerSegments.ToListAsync());
            var original = await service.ReadAsync(tenant, "marketing", default);
            Assert.Equal("marketing_brief", Assert.Single(original.Records!).Kind);
        }

        await service.ProcessAsync(job, default);
        db.ChangeTracker.Clear();
        await service.ProcessAsync(job, default);
        var classificationCalls = legacyFirst ? 2 : 1;
        Assert.Equal(classificationCalls, gateway.Calls);

        var result = await service.ReadAsync(tenant, null, default);
        Assert.Equal(9, result.Records!.Count);
        Assert.All(result.Records!, x => Assert.Equal(doc.Id, x.SourceId));
        var profile = await db.Companies.SingleAsync(x => x.Id == tenant);
        Assert.Equal("Beverages", profile.Industry);
        Assert.Equal("Beverages", profile.Settings.Onboarding.Industry);
        var party = Assert.Single(await db.FinanceCounterparties.ToListAsync());
        Assert.Equal("Café Nord", party.Name);
        Assert.Equal("Net15", party.PaymentTerms);
        Assert.Single(await db.SalesPresentationPresets.ToListAsync());
        var deck = await db.SalesPresentationPresetAssets.SingleAsync();
        Assert.Equal(storage.Deck, storage.Written[deck.StorageKey]);
        Assert.Equal(classificationCalls, storage.Audits.Count);
        Assert.Equal("Introduce the tea range.", (await db.SalesPresentationPresetVersions.SingleAsync()).Goal);
        Assert.Equal("Organic tea for cafés.", (await db.MarketingContentBriefs.SingleAsync()).KeyMessage);
        var strategy = await db.MarketingStrategies.SingleAsync();
        Assert.Equal("Café growth strategy", strategy.Title);
        Assert.Equal("Focus on repeat wholesale orders.", strategy.Summary);
        Assert.Equal(MarketingStrategicStatuses.Draft, strategy.Status);
        Assert.Contains(doc.Id.ToString("D"), strategy.EvidenceReferencesJson);
        var segment = await db.MarketingCustomerSegments.SingleAsync();
        Assert.Equal("Independent cafés", segment.Name);
        var version = await db.MarketingCustomerSegmentVersions.SingleAsync();
        Assert.Equal(segment.Id, version.MarketingCustomerSegmentId);
        Assert.Equal(MarketingStrategicStatuses.Draft, version.Status);
        Assert.Equal("observe_only", version.TargetState);
        var segmentEvidence = JsonNode.Parse(version.EvidenceJson)!.AsObject();
        Assert.Equal("Cafés with one to three locations.", segmentEvidence["documentDefinition"]!.GetValue<string>());
        Assert.Equal(doc.Id, Assert.Single(segmentEvidence["sources"]!.AsArray())!["documentId"]!.GetValue<Guid>());
        var marketing = (await service.ReadAsync(tenant, "marketing", default)).Records!;
        Assert.Equal(strategy.Id, Assert.Single(marketing, x => x.Kind == "marketing_strategy").RecordId);
        Assert.Equal(version.Id, Assert.Single(marketing, x => x.Kind == "marketing_segment").RecordId);
        var catalog = await db.CompanyKnowledgeDocuments.SingleAsync(x => x.OriginalFileName == "product-catalog.md");
        Assert.Equal(originalCatalog.Id, catalog.Id);
        Assert.Contains("Hand-written entry", catalog.Metadata["extracted_text"]!.GetValue<string>());
        Assert.Contains("## Earl Grey", catalog.Metadata["extracted_text"]!.GetValue<string>());
        Assert.Contains("Return unopened tea.", (await db.CompanyKnowledgeDocuments.SingleAsync(x => x.OriginalFileName == "support-faq.md"))
            .Metadata["extracted_text"]!.GetValue<string>());
        Assert.Equal(2, storage.Scans);
        Assert.Equal(party.Id, Assert.Single((await service.ReadAsync(tenant, "finance", default)).Records!).RecordId);
        remote.Allowed = false;
        Assert.Empty((await service.ReadAsync(tenant, null, default)).Records!);
        remote.Allowed = true;
        var replacement = await db.CompanyKnowledgeDocuments.SingleAsync(x => x.Id == doc.Id);
        replacement.MarkIndexed("New version", 2, 1, "test", "test", null, 2, "new-fingerprint");
        await db.SaveChangesAsync();
        Assert.Empty((await service.ReadAsync(tenant, null, default)).Records!);
        await service.ProcessAsync(job, default);
        Assert.Equal(classificationCalls, gateway.Calls);

        const string revised = "Earl Grey Tea without bergamot.";
        var oldChunk = await db.CompanyKnowledgeChunks.SingleAsync(x => x.DocumentId == doc.Id && x.ChunkSetVersion == 1);
        oldChunk.Deactivate();
        db.CompanyKnowledgeChunks.Add(new(Guid.NewGuid(), tenant, doc.Id, 2, 0, revised, "[1,0]", "test", "test", null, 2));
        await db.SaveChangesAsync();
        gateway.Response = (request, _) => new JsonArray(Candidate(request.Sources[0].Id, "Earl Grey", "Tea without bergamot.", revised, "product"));
        await service.QueueAsync(tenant, default);
        var next = queue.Messages.Last();
        Assert.Equal(2, next.Version);
        await service.ProcessAsync(next, default);
        db.ChangeTracker.Clear();

        var updatedCatalog = await db.CompanyKnowledgeDocuments.SingleAsync(x => x.Id == originalCatalog.Id);
        var updatedMarkdown = updatedCatalog.Metadata["extracted_text"]!.GetValue<string>();
        Assert.Contains("Hand-written entry", updatedMarkdown);
        Assert.Contains("Tea without bergamot.", updatedMarkdown);
        Assert.DoesNotContain("Tea with bergamot.", updatedMarkdown);
        var updatedFaq = await db.CompanyKnowledgeDocuments.SingleAsync(x => x.OriginalFileName == "support-faq.md");
        Assert.DoesNotContain("Return unopened tea.", updatedFaq.Metadata["extracted_text"]!.GetValue<string>());
    }

    [Fact]
    public void Imported_profile_fields_fill_blanks_and_preserve_manually_configured_values()
    {
        var company = new Company(Guid.NewGuid(), "Example");
        company.UpdateWorkspaceProfile(company.Name, null, null, null, "SEK", null, null);
        company.Settings.Onboarding.BusinessType = "Wholesale";
        Assert.False(company.FillMissingOnboardingField("currency", "EUR"));
        Assert.False(company.FillMissingOnboardingField("business_type", "Retail"));
        Assert.True(company.FillMissingOnboardingField("industry", "Food"));
        Assert.Equal("SEK", company.Currency);
        Assert.Equal("Wholesale", company.Settings.Onboarding.BusinessType);
        Assert.Equal("Food", company.Settings.Onboarding.Industry);
    }

    [Fact]
    public void Role_restricted_knowledge_cannot_be_copied_to_shared_records()
    {
        var company = Guid.NewGuid();
        var doc = CompanyKnowledgeDocument.CreateRepositoryDocument(Guid.NewGuid(), company, "Internal",
            CompanyKnowledgeDocumentType.Policy, "path", null, "policy.md", null, ".md", 9,
            new(company, "company", new() { ["roles"] = new JsonArray("owner") }), "https://example.test/policy");
        Assert.False(DocumentOnboardingWriter.CanCopyToWorkspace(new KnowledgeAccessPolicyEvaluator(), doc));
    }

    [Fact]
    public async Task Ungrounded_output_leaves_the_batch_available_for_retry()
    {
        var chunk = new CompanyKnowledgeChunk(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 0,
            "The original text.", "[1,0]", "test", "test", null, 2);
        var gateway = new Gateway();
        await Assert.ThrowsAsync<InvalidOperationException>(() => DocumentOnboardingClassifier.ClassifyAsync(gateway,
            new(chunk.CompanyId, Guid.NewGuid(), Guid.NewGuid(), "Test"), [chunk], default));
        Assert.Equal(2, gateway.Calls);
        Assert.False(chunk.Metadata.ContainsKey(DocumentOnboardingClassifier.Annotation));
    }

    [Fact]
    public async Task Corrective_extraction_recovers_facts_and_keeps_only_verified_source_spans()
    {
        const string quote = "Returns\r\n  Return unopened tea.";
        var chunk = new CompanyKnowledgeChunk(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 0,
            "Policy:\n" + quote + "\nQuestions Contact our team.", "[1,0]", "test", "test", null, 2);
        var gateway = new Gateway((request, attempt) =>
        {
            var source = request.Sources[0].Id;
            var records = new JsonArray(
                Candidate(source, "Returns", "Return unopened tea.", "Returns Return unopened tea."),
                Candidate(source, "Returns", "All returns are free.", "Returns Return unopened tea."));
            if (attempt == 2)
            {
                records.Add(Candidate(source, "Questions", "Contact our team.", "Questions Contact our team."));
                records.Add(Candidate("missing", "Questions", "Contact our team.", "Questions Contact our team."));
            }
            return records;
        });

        var fields = await DocumentOnboardingClassifier.ClassifyAsync(gateway,
            new(chunk.CompanyId, Guid.NewGuid(), Guid.NewGuid(), "Test"), [chunk], default);

        Assert.Equal(2, gateway.Calls);
        Assert.Equal(["Returns", "Questions"], fields.Select(x => x.Name));
        Assert.Equal(quote, chunk.Content.Substring(fields[0].Start, fields[0].Length));
        Assert.All(fields, field => Assert.Equal(chunk.Id, field.ChunkId));
    }

    private static JsonObject Candidate(string source, string name, string value, string quote, string kind = "support_answer") => new()
    {
        ["source"] = source, ["kind"] = kind, ["name"] = name,
        ["value"] = value, ["detail"] = "", ["quote"] = quote
    };

    private static readonly (string Kind, string Name, string Value, string Detail)[] Facts =
    [
        ("industry", "", "Beverages", ""), ("business_type", "", "Retail", ""),
        ("product", "Earl Grey", "Tea with bergamot.", ""),
        ("customer", "Café Nord", "Net15", ""), ("presentation", "Summer deck", "Introduce the tea range.", "Cafés"),
        ("marketing_brief", "Spring launch", "Organic tea for cafés.", "Retailers"),
        ("marketing_strategy", "Café growth strategy", "Focus on repeat wholesale orders.", "The company serves regional retailers."),
        ("marketing_segment", "Independent cafés", "Cafés with one to three locations.", "Need dependable weekly deliveries."),
        ("support_answer", "Returns", "Return unopened tea.", "")
    ];

    private static string Quote((string Kind, string Name, string Value, string Detail) fact) =>
        string.Join(" ", new[] { fact.Name, fact.Value, fact.Detail }.Where(x => x.Length > 0));

    private static CompanyKnowledgeDocument SeedDocument(VirtualCompanyDbContext db, Guid companyId, int deckLength = 0)
    {
        var text = string.Join(" ", Facts.Select(Quote));
        var doc = CompanyKnowledgeDocument.CreateRepositoryDocument(Guid.NewGuid(), companyId, "Handbook", CompanyKnowledgeDocumentType.Reference,
            "path", null, deckLength == 0 ? "handbook.docx" : "handbook.pptx", null, deckLength == 0 ? ".docx" : ".pptx", deckLength == 0 ? 150 : deckLength, new(companyId, "company"), "https://example.test/handbook");
        doc.MarkScanClean();
        doc.MarkProcessing();
        doc.MarkIndexed(text, 1, 1, "test", "test", null, 2, "fingerprint");
        doc.MarkProcessed();
        db.CompanyKnowledgeDocuments.Add(doc);
        db.CompanyKnowledgeChunks.Add(new(Guid.NewGuid(), companyId, doc.Id, 1, 0, text, "[1,0]", "test", "test", null, 2));
        return doc;
    }

    private sealed class Member(ResolvedCompanyMembershipContext member) : ICompanyMembershipContextResolver, ICompanyContextAccessor
    {
        public ResolvedCompanyMembershipContext Membership => member;
        public Guid? CompanyId => member.CompanyId;
        public Guid? UserId => member.UserId;
        public bool IsResolved => true;
        public void SetCompanyId(Guid? id) { if (id.HasValue) Assert.Equal(member.CompanyId, id); }
        public void SetCompanyContext(ResolvedCompanyMembershipContext? context) { }
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(CancellationToken ct) => ResolveAsync(member.CompanyId, ct);
        public Task<ResolvedCompanyMembershipContext?> ResolveAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<ResolvedCompanyMembershipContext?>(id == member.CompanyId ? member : null);
    }

    private sealed class Remote : IRemoteKnowledgeSourceAvailabilityGate
    {
        public bool Allowed { get; set; }
        public bool CheckedAgent { get; private set; }
        public Task<RemoteKnowledgeSourceAvailability> CheckAsync(Guid companyId, Guid documentId, CompanyKnowledgeAccessContext context, CancellationToken ct)
        {
            CheckedAgent |= context.AgentId.HasValue;
            return Task.FromResult(new RemoteKnowledgeSourceAvailability(Allowed, Allowed ? "available" : "denied"));
        }
    }

    private sealed class Gateway(Func<AgentReasoningRequest, int, JsonArray>? overrideRecords = null) : IAgentReasoningGateway
    {
        public bool IsConfigured => true;
        public int Calls { get; private set; }
        public Func<AgentReasoningRequest, int, JsonArray>? Response { get; set; } = overrideRecords;
        public Task<AgentReasoningResult> ReasonAsync(AgentReasoningRequest request, CancellationToken ct)
        {
            Calls++;
            var records = Response?.Invoke(request, Calls) ?? new JsonArray(Facts.Select(fact =>
                (JsonNode)new JsonObject { ["kind"] = fact.Kind, ["name"] = fact.Name, ["value"] = fact.Value,
                    ["detail"] = fact.Detail, ["source"] = request.Sources[0].Id, ["quote"] = Quote(fact) }).ToArray());
            return Task.FromResult(new AgentReasoningResult(Guid.NewGuid(), "completed", "1", "", [], 1, [], [], [], [],
                StructuredResult: new JsonObject { ["state"] = "ready", ["records"] = records }));
        }
        public Task<AgentReasoningResult?> GetRunAsync(Guid companyId, Guid agentId, Guid runId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Storage : ICompanyDocumentStorage, IDocumentIngestionOrchestrator, IAuditEventWriter
    {
        public byte[] Deck { get; }
        public List<AuditEventWriteRequest> Audits { get; } = [];
        public Dictionary<string, byte[]> Written { get; } = [];
        public Storage()
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                zip.CreateEntry("[Content_Types].xml");
                zip.CreateEntry("ppt/presentation.xml");
            }
            Deck = stream.ToArray();
        }
        public Task WriteAsync(AuditEventWriteRequest request, CancellationToken ct) { Audits.Add(request); return Task.CompletedTask; }
        public int Scans { get; private set; }
        public Task ProcessUploadedAsync(Guid companyId, Guid documentId, CancellationToken ct) { Scans++; return Task.CompletedTask; }
        public async Task<DocumentStorageWriteResult> WriteAsync(DocumentStorageWriteRequest request, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            await request.Content.CopyToAsync(buffer, ct);
            Written[request.StorageKey] = buffer.ToArray();
            return new(request.StorageKey, null);
        }
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct) =>
            Task.FromResult<Stream>(new MemoryStream(key == "path" ? Deck : Written[key], false));
        public Task DeleteAsync(string key, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Queue(VirtualCompanyDbContext db) : ICompanyOutboxEnqueuer
    {
        public List<ClassifyOnboardingDocument> Messages { get; } = [];
        public void Enqueue(Guid companyId, string topic, object payload, string? correlationId = null, DateTime? availableAtUtc = null,
            string? idempotencyKey = null, string? messageType = null, string? causationId = null, IReadOnlyDictionary<string, string?>? headers = null)
        {
            Messages.Add(Assert.IsType<ClassifyOnboardingDocument>(payload));
            db.CompanyOutboxMessages.Add(new(Guid.NewGuid(), companyId, topic, "{}", correlationId: correlationId,
                idempotencyKey: idempotencyKey, causationId: causationId));
        }
    }
}

