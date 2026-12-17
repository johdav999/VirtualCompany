using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Infrastructure.Sales;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingWorkspaceSelectionAnalysisTests
{
    [Fact]
    public async Task Analysis_endpoint_distinguishes_invalid_selections_from_unavailable_records()
    {
        using var factory = new TestWebApplicationFactory(new WeeklyWorkspaceFixture.Clock());
        var tenant = await WeeklyWorkspaceFixture.Seed(factory);
        var maya = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Agents.Add(new Agent(maya, tenant.Company, "marketing", "Maya", "Marketing Manager", "Marketing",
                null, AgentSeniority.Lead, AgentStatus.Active, AgentAutonomyLevel.Level2));
            return Task.CompletedTask;
        });
        using var http = MarketingManagementFixture.Client(factory, tenant.Company);
        string route = $"/api/marketing/agents/{maya:D}/analysis";
        var input = new RoleAgentAnalysisRequest(MarketingAgentAnalysisTypes.ContentAdvice, null, WorkspaceScope: "brief");
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(route, input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(route, input with { SubjectId = Guid.Empty })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(route, input with { SubjectId = tenant.Campaign, WorkspaceScope = "all" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync(route, input with { SubjectId = Guid.NewGuid() })).StatusCode);
    }

    [Theory]
    [InlineData("campaign")]
    [InlineData("brief")]
    public async Task Advice_uses_only_selected_records_and_excludes_delivery_payloads_and_provider_references(string scope)
    {
        await using var fixture = new Fixture();
        var campaign = Campaign(fixture.Company, "Selected campaign");
        var other = Campaign(fixture.Company, "Separate campaign");
        campaign.ChangePlanningGoal("Current owner goal", "inquiry", 18, "count", DateTime.UtcNow.AddDays(20), 300, "EUR");
        var brief = Brief(fixture.Company, campaign.Id, "Selected brief");
        var sibling = Brief(fixture.Company, campaign.Id, "Sibling brief");
        var outside = Brief(fixture.Company, other.Id, "Separate brief");
        var mixedTenant = Brief(Guid.NewGuid(), campaign.Id, "Foreign brief");
        var delivery = new MarketingChannelAction(Guid.NewGuid(), fixture.Company, Guid.NewGuid(), campaign.Id, brief.Id,
            "recipient@private.example", "email", "{\"secret\":\"private-delivery-body\"}", null, "delivery", 1);
        var observation = new MarketingChannelObservation(Guid.NewGuid(), fixture.Company, "analytics", "views", 45,
            "visits", DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-1), campaign.Id, null,
            "https://provider.example/export?token=private-access-token", "selected-observation");
        await fixture.Seed(campaign, other, brief, sibling, outside, mixedTenant, delivery, observation);

        var subject = scope == "campaign" ? campaign.Id : brief.Id;
        var result = await fixture.Analyze(scope, subject);

        var request = Assert.Single(fixture.Requests);
        Assert.Equal(fixture.User, request.ActorUserId);
        Assert.Equal(fixture.Company, request.CompanyId);
        Assert.Equal(fixture.Agent, request.AgentId);
        Assert.Equal(["recommend"], request.AllowedActionTypes);
        Assert.Empty(request.AllowedTools);
        Assert.Equal(result.Sources, request.Sources);
        var ids = request.Sources.Select(x => x.Id).ToHashSet();
        Assert.Contains($"sales-campaign:{campaign.Id:N}", ids);
        Assert.Contains($"marketing-content:{brief.Id:N}", ids);
        Assert.Contains($"marketing-channel-action:{delivery.Id:N}", ids);
        Assert.Equal(scope == "campaign", ids.Contains($"marketing-content:{sibling.Id:N}"));
        Assert.Equal(scope == "campaign", ids.Contains($"marketing-observation:{observation.Id:N}"));
        Assert.Equal(scope == "campaign", ids.Contains($"marketing-acquisition:{campaign.Id:N}"));
        Assert.DoesNotContain($"sales-campaign:{other.Id:N}", ids);
        Assert.DoesNotContain($"marketing-content:{outside.Id:N}", ids);
        Assert.DoesNotContain($"marketing-content:{mixedTenant.Id:N}", ids);
        Assert.Contains("Current owner goal", Assert.Single(request.Sources, x => x.Type == "sales_campaign").Snippet);
        Assert.Contains("Original brief objective", request.Sources.Single(x => x.Id == $"marketing-content:{brief.Id:N}").Snippet);
        var evidence = string.Join("\n", request.Sources.Select(x => x.Snippet));
        Assert.DoesNotContain("recipient@private.example", evidence);
        Assert.DoesNotContain("private-delivery-body", evidence);
        Assert.DoesNotContain("private-access-token", evidence);
        Assert.All(request.Sources, x => Assert.InRange(x.Snippet.Length, 1, 5000));
    }

    [Theory]
    [InlineData("campaign")]
    [InlineData("brief")]
    public async Task Foreign_and_absent_selections_never_reach_reasoning(string scope)
    {
        await using var fixture = new Fixture();
        var foreign = Campaign(Guid.NewGuid(), "Foreign campaign");
        var brief = Brief(foreign.CompanyId, foreign.Id, "Foreign brief");
        await fixture.Seed(foreign, brief);
        var id = scope == "campaign" ? foreign.Id : brief.Id;
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Analyze(scope, id));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Analyze(scope, Guid.NewGuid()));
        Assert.Empty(fixture.Requests);
    }

    [Fact]
    public async Task Agent_access_is_checked_before_scoped_subject_resolution()
    {
        await using var fixture = new Fixture();
        var service = new MarketingAgentAnalysisService(fixture.Db, fixture, fixture, new MarketingAgentAccessGuard(fixture.Db));
        await Assert.ThrowsAsync<MarketingAgentAccessException>(() => service.AnalyzeAsync(fixture.Company, fixture.Agent,
            fixture.User, new(MarketingAgentAnalysisTypes.ContentAdvice, Guid.NewGuid(), WorkspaceScope: "brief"), default));
        Assert.Empty(fixture.Requests);
    }

    private static SalesCampaign Campaign(Guid company, string name) =>
        new(Guid.NewGuid(), company, Guid.NewGuid(), name, "marketing");

    private static MarketingContentBrief Brief(Guid company, Guid campaign, string title) =>
        new(Guid.NewGuid(), company, title, new string('p', 2000), new string('a', 1000), "email", "sv-SE",
            "professional", "Book a demo", campaign, null, null, null, null,
            measurableObjective: "Original brief objective", offer: new string('o', 2000));

    private sealed class Fixture : IAsyncDisposable, IMarketingAgentAccessGuard, IAgentReasoningGateway, ICompanyKnowledgeSearchService
    {
        public Guid Company { get; } = Guid.NewGuid();
        public Guid Agent { get; } = Guid.NewGuid();
        public Guid User { get; } = Guid.NewGuid();
        public VirtualCompanyDbContext Db { get; }
        public List<AgentReasoningRequest> Requests { get; } = [];
        private readonly DbContextOptions<VirtualCompanyDbContext> _options =
            new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

        public Fixture()
        {
            var context = new RequestCompanyContextAccessor();
            context.SetCompanyId(Company);
            Db = new(_options, context);
        }

        public async Task Seed(params object[] records)
        {
            await using var db = new VirtualCompanyDbContext(_options);
            db.AddRange(records);
            await db.SaveChangesAsync();
        }

        public Task<RoleAgentAnalysisResult> Analyze(string scope, Guid id) =>
            new MarketingAgentAnalysisService(Db, this, this, this).AnalyzeAsync(Company, Agent, User,
                new(MarketingAgentAnalysisTypes.ContentAdvice, id, WorkspaceScope: scope), default);

        public Task<MarketingAgentAccessContext> RequireActiveMarketingAgentAsync(Guid companyId, Guid agentId, CancellationToken ct)
        {
            Assert.Equal(Company, companyId);
            Assert.Equal(Agent, agentId);
            return Task.FromResult(new MarketingAgentAccessContext(Company, Agent, "Maya", "Marketing Manager", "Marketing", "active", "recommend"));
        }

        public Task<AgentReasoningResult> ReasonAsync(AgentReasoningRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new AgentReasoningResult(Guid.NewGuid(), AgentAiRunStatuses.Completed, "1.0.0",
                "Review the campaign.", [], .8m, [], [], [], request.Sources.Select(x => x.Id).ToArray()));
        }

        public Task<AgentReasoningResult?> GetRunAsync(Guid companyId, Guid agentId, Guid runId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CompanyKnowledgeSearchResultDto>> SearchAsync(CompanyKnowledgeSemanticSearchQuery query, CancellationToken ct) =>
            throw new InvalidOperationException("Selected workspace analysis must not query broad company knowledge.");

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }
}
