using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Application.Sales;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Companies;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class TestCompanyProvisioningTests
{
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private static readonly IReadOnlyDictionary<string, string?> Enabled = new Dictionary<string, string?>
    {
        ["TestCompanies:CreationEnabled"] = "true"
    };

    private static CreateTestCompanyRequest Request(string key = "create-1", bool explicitNew = false) =>
        new(key, "Example Test Company", true, explicitNew);

    internal static HttpClient Client(TestWebApplicationFactory factory, string subject = "test-company-owner")
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.SubjectHeader, subject);
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.EmailHeader, $"{subject}@example.invalid");
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.DisplayNameHeader, subject);
        return client;
    }

    [Fact]
    public async Task Creates_normal_company_with_owner_agents_and_protected_identity_and_survives_new_request_scope()
    {
        using var factory = new DiagnosticFactory();
        using var client = Client(factory);
        var response = await client.PostAsJsonAsync("/api/test-companies", Request());
        Assert.True(response.StatusCode == HttpStatusCode.OK, string.Join("\n", factory.Errors));
        var result = (await response.Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        Assert.True(result.IsTestCompany);
        Assert.True(result.ExternalActionsBlocked);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var company = await db.Companies.SingleAsync(x => x.Id == result.CompanyId);
            Assert.True(company.IsTestCompany);
            Assert.False(company.IsDemoTenant);
            Assert.Null(company.DemoScenarioKey);
            Assert.Equal(CompanyOnboardingStatus.Completed, company.OnboardingStatus);
            Assert.Equal("SEK", company.Currency);
            var membership = await db.CompanyMemberships.SingleAsync(x => x.CompanyId == company.Id);
            Assert.Equal(CompanyMembershipRole.Owner, membership.Role);
            Assert.Equal(CompanyMembershipStatus.Active, membership.Status);
            Assert.NotEmpty(await db.Agents.IgnoreQueryFilters().Where(x => x.CompanyId == company.Id).ToListAsync());
            Assert.Single(await db.TestCompanyProfiles.IgnoreQueryFilters().Where(x => x.CompanyId == company.Id).ToListAsync());
            Assert.Contains(await db.AuditEvents.IgnoreQueryFilters().Where(x => x.CompanyId == company.Id).ToListAsync(),
                x => x.Action == "company.test_created");
        }
        // Separate client/request scopes rehydrate from the database rather than retained objects.
        using var fresh = Client(factory);
        var memberships = (await fresh.GetFromJsonAsync<List<CompanyMembershipDto>>("/api/auth/memberships", WireJson))!;
        Assert.True(memberships.Single(x => x.CompanyId == result.CompanyId).IsTestCompany);
        var selected = await fresh.PostAsJsonAsync("/api/auth/select-company", new { result.CompanyId });
        Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
        Assert.True((await selected.Content.ReadFromJsonAsync<CompanySelectionDto>(WireJson))!.ActiveCompany.IsTestCompany);
        fresh.DefaultRequestHeaders.Add("X-Company-Id", result.CompanyId.ToString());
        var profile = (await fresh.GetFromJsonAsync<TestCompanyProfileDto>($"/api/test-companies/{result.CompanyId}/profile"))!;
        Assert.Equal(result.OperationId, profile.OperationId);
        Assert.Equal(TestCompanyReasonCodes.ExternalActionsDisabled, profile.ReadinessCode);
        Assert.True((await fresh.GetFromJsonAsync<CompanyAccessDto>($"/api/companies/{result.CompanyId}/access", WireJson))!.IsTestCompany);
    }

    [Fact]
    public async Task Retry_after_lost_response_returns_same_persisted_result_and_conflicting_reuse_is_rejected()
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var client = Client(factory);
        var first = await client.PostAsJsonAsync("/api/test-companies", Request());
        var originalJson = await first.Content.ReadAsStringAsync();
        using var fresh = Client(factory);
        var repeated = await fresh.PostAsJsonAsync("/api/test-companies", Request());
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(originalJson, await repeated.Content.ReadAsStringAsync());
        var conflict = await fresh.PostAsJsonAsync("/api/test-companies", Request() with { Name = "Another name" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains(TestCompanyReasonCodes.IdempotencyConflict, await conflict.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>().TestCompanyProfiles.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Existing_membership_requires_explicit_creation_and_does_not_convert_existing_company()
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var client = Client(factory);
        var normal = await client.PostAsJsonAsync("/api/onboarding/company", new CreateCompanyCommand(
            "Ordinary Company", "Services", "Consulting", null, null, "Europe/Stockholm", "SEK", "en", "SE", null));
        Assert.Equal(HttpStatusCode.OK, normal.StatusCode);
        var ordinary = (await normal.Content.ReadFromJsonAsync<CreateCompanyResultDto>())!;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/test-companies", Request())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/test-companies", Request(explicitNew: true))).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.False((await db.Companies.FindAsync(ordinary.CompanyId))!.IsTestCompany);
    }

    [Theory]
    [InlineData("Example Test Company")]
    [InlineData("  example test company  ")]
    public async Task New_request_key_cannot_duplicate_an_accessible_test_company_name(string name)
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var client = Client(factory);
        var first = await client.PostAsJsonAsync("/api/test-companies", Request());
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var original = (await first.Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        var duplicate = await client.PostAsJsonAsync("/api/test-companies", Request("create-2", true) with { Name = name });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Contains(TestCompanyReasonCodes.NameConflict, await duplicate.Content.ReadAsStringAsync());
        var replay = await client.PostAsJsonAsync("/api/test-companies", Request());
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(original.CompanyId, (await replay.Content.ReadFromJsonAsync<CreateTestCompanyResult>())!.CompanyId);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Single(await db.Companies.ToListAsync());
        Assert.Single(await db.TestCompanyProfiles.IgnoreQueryFilters().ToListAsync());
        Assert.Single(await db.AuditEvents.IgnoreQueryFilters().Where(x => x.Action == "company.test_created").ToListAsync());
    }

    [Fact]
    public async Task Duplicate_name_check_is_membership_scoped_and_distinct_names_remain_available()
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var owner = Client(factory);
        var original = await owner.PostAsJsonAsync("/api/test-companies", Request());
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        using var other = Client(factory, "another-owner");
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync("/api/test-companies", Request())).StatusCode);
        var different = await owner.PostAsJsonAsync("/api/test-companies", Request("different", true) with { Name = "Another Test Company" });
        Assert.Equal(HttpStatusCode.OK, different.StatusCode);
    }

    [Theory]
    [InlineData(CompanyMembershipRole.Admin, CompanyMembershipStatus.Active)]
    [InlineData(CompanyMembershipRole.Manager, CompanyMembershipStatus.Active)]
    [InlineData(CompanyMembershipRole.Owner, CompanyMembershipStatus.Revoked)]
    public async Task Private_profile_and_creation_replay_require_current_active_owner(CompanyMembershipRole role, CompanyMembershipStatus status)
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var owner = Client(factory);
        var created = (await (await owner.PostAsJsonAsync("/api/test-companies", Request())).Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            var membership = await db.CompanyMemberships.SingleAsync(x => x.CompanyId == created.CompanyId);
            membership.UpdateRole(role);
            membership.UpdateStatus(status);
            await db.SaveChangesAsync();
        }
        owner.DefaultRequestHeaders.Add("X-Company-Id", created.CompanyId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync($"/api/test-companies/{created.CompanyId}/profile")).StatusCode);
        owner.DefaultRequestHeaders.Remove("X-Company-Id");
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/test-companies", Request())).StatusCode);
    }

    [Fact]
    public async Task Foreign_profile_is_denied_and_request_keys_are_scoped_to_actor()
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var owner = Client(factory);
        using var foreign = Client(factory, "other-owner");
        var own = (await (await owner.PostAsJsonAsync("/api/test-companies", Request())).Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        foreign.DefaultRequestHeaders.Add("X-Company-Id", own.CompanyId.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await foreign.GetAsync($"/api/test-companies/{own.CompanyId}/profile")).StatusCode);
        foreign.DefaultRequestHeaders.Remove("X-Company-Id");
        var other = (await (await foreign.PostAsJsonAsync("/api/test-companies", Request())).Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        Assert.NotEqual(own.CompanyId, other.CompanyId);
    }

    [Fact]
    public async Task Anonymous_creation_and_profile_reads_are_challenged_and_invalid_input_creates_no_company()
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/test-companies", Request())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/test-companies/{Guid.NewGuid()}/profile")).StatusCode);
        using var authenticated = Client(factory);
        Assert.Equal(HttpStatusCode.BadRequest, (await authenticated.PostAsJsonAsync("/api/test-companies", Request() with { Name = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await authenticated.PostAsJsonAsync("/api/test-companies", Request() with { IdempotencyKey = new string('x', 129) })).StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>().Companies.ToListAsync());
    }

    [Fact]
    public async Task Creation_is_disabled_by_default_and_confirmation_is_required()
    {
        using var factory = new TestWebApplicationFactory();
        using var client = Client(factory);
        var response = await client.PostAsJsonAsync("/api/test-companies", Request());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(TestCompanyReasonCodes.Disabled, await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/test-companies", Request() with { ConfirmSyntheticDataOnly = false })).StatusCode);
    }

    [Fact]
    public async Task Failure_after_onboarding_rolls_back_company_membership_agents_profile_audit_and_selection_then_retry_succeeds()
    {
        var failure = new FailProfileSaveOnce();
        using var factory = new TestWebApplicationFactory(TimeProvider.System, Enabled, dbInterceptors: [failure]);
        using var client = Client(factory);
        var response = await client.PostAsJsonAsync("/api/test-companies", Request());
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            Assert.Empty(await db.Companies.Where(x => x.IsTestCompany).ToListAsync());
            Assert.Empty(await db.TestCompanyProfiles.IgnoreQueryFilters().ToListAsync());
            Assert.Empty(await db.CompanyMemberships.ToListAsync());
            Assert.Empty(await db.Agents.IgnoreQueryFilters().ToListAsync());
            Assert.Empty(await db.AuditEvents.IgnoreQueryFilters().Where(x => x.Action == "company.test_created" || x.Action == "company.created").ToListAsync());
            Assert.DoesNotContain(await db.UserPreferences.ToListAsync(), x => x.PreferredCompanyId.HasValue);
        }
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/test-companies", Request())).StatusCode);
    }

    [Fact]
    public async Task External_email_and_outbox_are_blocked_before_provider_access()
    {
        using var factory = new TestWebApplicationFactory(Enabled);
        using var client = Client(factory);
        var result = (await (await client.PostAsJsonAsync("/api/test-companies", Request())).Content.ReadFromJsonAsync<CreateTestCompanyResult>())!;
        using var scope = factory.Services.CreateScope();
        var policy = scope.ServiceProvider.GetRequiredService<IDemoTenantExternalSideEffectPolicy>();
        var decision = await policy.EvaluateAsync(result.CompanyId, "email.send", default);
        Assert.False(decision.Allowed);
        Assert.Equal(TestCompanyReasonCodes.ExternalActionsDisabled, decision.ReasonCode);
        var registry = scope.ServiceProvider.GetRequiredService<IMailboxProviderRegistry>();
        foreach (var provider in new[] { MailboxProvider.Gmail, MailboxProvider.Microsoft365 })
        {
            var send = new MailboxReplyExecutionRequest(result.CompanyId, Guid.NewGuid(), "test", "message", null, null,
                "recipient@example.invalid", null, "Subject", "Body", "send-1");
            var ex = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => registry.Resolve(provider).SendReplyAsync("no-token", send, default));
            Assert.Equal(TestCompanyReasonCodes.ExternalActionsDisabled, ex.Code);
        }
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var transport = scope.ServiceProvider.GetRequiredService<IMailboxTransportRegistry>().Resolve("mailkit");
        var context = new MailboxTransportContext(result.CompanyId, Guid.NewGuid(), "test@example.invalid", null!, null!);
        var smtpFailure = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => transport.SendAsync(context, null!, default));
        Assert.Equal(TestCompanyReasonCodes.ExternalActionsDisabled, smtpFailure.Code);
        var message = new CompanyOutboxMessage(Guid.NewGuid(), result.CompanyId, "email.send", "{}", idempotencyKey: "blocked-send");
        db.CompanyOutboxMessages.Add(message);
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<ICompanyOutboxProcessor>().DispatchPendingAsync(default);
        db.ChangeTracker.Clear();
        var retained = await db.CompanyOutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.Id == message.Id);
        Assert.Equal(CompanyOutboxMessageStatus.Failed, retained.Status);
        Assert.Contains(TestCompanyPolicyReasonCodes.Unsupported, retained.LastError);
        Assert.Contains(await db.AuditEvents.IgnoreQueryFilters().Where(x => x.CompanyId == result.CompanyId).ToListAsync(),
            x => x.Action == "company.test_external_action_blocked");
    }

    private sealed class FailProfileSaveOnce : SaveChangesInterceptor
    {
        private bool _failed;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_failed && eventData.Context!.ChangeTracker.Entries<TestCompanyProfile>().Any(x => x.State == EntityState.Added))
            {
                _failed = true;
                throw new InvalidOperationException("Injected failure before profile persistence.");
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class DiagnosticFactory : TestWebApplicationFactory
    {
        public List<string> Errors { get; } = [];
        public DiagnosticFactory() : base(Enabled) { }
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureLogging(logging => logging.AddProvider(new ErrorProvider(Errors)));
        }
    }

    private sealed class ErrorProvider(List<string> errors) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ErrorLogger(errors);
        public void Dispose() { }
    }

    private sealed class ErrorLogger(List<string> errors) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) errors.Add(exception?.ToString() ?? formatter(state, exception));
        }
    }
}
