using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class AgentEmailDeliveryDispatcherTests
{
    [Fact]
    public async Task Only_a_definitive_non_submission_is_retried_and_acceptance_is_not_replayed()
    {
        using var factory = new DeliveryFactory(MailboxSubmissionOutcome.RetryableFailure, MailboxSubmissionOutcome.Accepted);
        var request = await factory.SeedApprovedDraftAsync();

        var retry = await Assert.ThrowsAsync<MailboxProviderExecutionException>(() => factory.DispatchAsync(request));
        Assert.True(retry.IsRetryable);
        Assert.Equal(AgentEmailDraftStatus.Queued, (await factory.ReadAsync(request)).Status);

        await factory.DispatchAsync(request);
        await factory.DispatchAsync(request);

        var accepted = await factory.ReadAsync(request);
        Assert.Equal(AgentEmailDraftStatus.Accepted, accepted.Status);
        Assert.Equal(2, accepted.DeliveryAttempts);
        Assert.Equal("provider-message", accepted.ProviderMessageId);
        Assert.Equal(2, factory.Transport.Calls.Count);
        Assert.All(factory.Transport.Calls, call => Assert.Equal("sender@example.com", call.SenderAddress));
        Assert.Equal(factory.Transport.Calls[0].IdempotencyKey, factory.Transport.Calls[1].IdempotencyKey);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Uncertain_or_interrupted_provider_attempts_require_reconciliation_without_resend(bool interrupted, int expectedCalls)
    {
        using var factory = new DeliveryFactory(MailboxSubmissionOutcome.Ambiguous);
        var request = await factory.SeedApprovedDraftAsync(interrupted);

        await factory.DispatchAsync(request);
        await factory.DispatchAsync(request);

        var uncertain = await factory.ReadAsync(request);
        Assert.Equal(AgentEmailDraftStatus.ReconciliationRequired, uncertain.Status);
        Assert.Null(uncertain.AcceptedUtc);
        Assert.Equal(expectedCalls, factory.Transport.Calls.Count);
    }

    private sealed class DeliveryFactory(params MailboxSubmissionOutcome[] outcomes) : TestWebApplicationFactory
    {
        public RecordingTransport Transport { get; } = new(outcomes);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAgentMailboxDeliveryTransport>();
                services.AddSingleton<IAgentMailboxDeliveryTransport>(Transport);
            });
        }

        public async Task<AgentEmailDeliveryRequested> SeedApprovedDraftAsync(bool interrupted = false)
        {
            var now = DateTime.UtcNow.AddMinutes(interrupted ? -5 : 0);
            var company = new Company(Guid.NewGuid(), "Email delivery test");
            var user = new User(Guid.NewGuid(), "sender@example.com", "Owner", "dev-header", "mailbox-delivery-test");
            var agent = new Agent(Guid.NewGuid(), company.Id, "test-email-agent", "Test agent", "Operations",
                "Operations", null, AgentSeniority.Lead, AgentStatus.Active, AgentAutonomyLevel.Level2);
            var connection = new MailboxConnection(Guid.NewGuid(), company.Id, user.Id, MailboxProvider.Gmail, "sender@example.com");
            connection.SetCapabilities(MailboxCapability.SendMessages);
            connection.SetStatus(MailboxConnectionStatus.Active);
            var draft = new AgentEmailDraft(Guid.NewGuid(), company.Id, user.Id, Guid.NewGuid(), connection.Id,
                connection.EmailAddress, "recipient@example.com", "Test subject", "Test body", now);
            var attempt = new ToolExecutionAttempt(Guid.NewGuid(), company.Id, agent.Id, AgentMailboxEmailTools.SendDraft,
                ToolActionType.Execute, AgentMailboxEmailTools.Scope, new Dictionary<string, JsonNode?>
                {
                    ["draftId"] = JsonValue.Create(draft.Id.ToString("D")),
                    ["expectedVersion"] = JsonValue.Create(draft.Version)
                });
            var approval = new ApprovalRequest(Guid.NewGuid(), company.Id, agent.Id, attempt.Id, user.Id,
                AgentMailboxEmailTools.SendDraft, ToolActionType.Execute, "owner",
                new Dictionary<string, JsonNode?> { ["review"] = JsonValue.Create(true) });
            approval.ApproveCurrentStep(approval.CurrentActionableStep!.Id, user.Id, null);
            attempt.MarkAwaitingApproval(approval.Id, null);
            attempt.MarkExecuted(null, null);
            draft.Queue(approval.Id, now);
            if (interrupted)
                draft.StartDelivery(now);
            await SeedAsync(db =>
            {
                db.AddRange(company, user, agent, connection, draft, attempt, approval,
                    new CompanyMembership(Guid.NewGuid(), company.Id, user.Id, CompanyMembershipRole.Owner, CompanyMembershipStatus.Active));
                return Task.CompletedTask;
            });
            return new(company.Id, draft.Id, draft.Version, approval.Id);
        }

        public Task DispatchAsync(AgentEmailDeliveryRequested request) =>
            ExecuteScopeAsync(scope => scope.ServiceProvider.GetRequiredService<IAgentEmailDeliveryDispatcher>().DispatchAsync(request, default));

        public async Task<AgentEmailDraft> ReadAsync(AgentEmailDeliveryRequested request)
        {
            AgentEmailDraft? draft = null;
            await ExecuteScopeAsync(async scope =>
            {
                var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
                draft = await db.AgentEmailDrafts.IgnoreQueryFilters().AsNoTracking()
                    .SingleAsync(row => row.CompanyId == request.CompanyId && row.Id == request.DraftId);
            });
            return Assert.IsType<AgentEmailDraft>(draft);
        }
    }

    private sealed class RecordingTransport(IEnumerable<MailboxSubmissionOutcome> outcomes) : IAgentMailboxDeliveryTransport
    {
        private readonly Queue<MailboxSubmissionOutcome> remaining = new(outcomes);
        public List<AgentMailboxDeliveryRequest> Calls { get; } = [];

        public Task<MailboxSubmissionResult> SendAsync(AgentMailboxDeliveryRequest request, CancellationToken cancellationToken)
        {
            Calls.Add(request);
            var outcome = remaining.Dequeue();
            return Task.FromResult(new MailboxSubmissionResult(outcome, "message-id",
                outcome == MailboxSubmissionOutcome.Accepted ? "provider-message" : null, null, null));
        }
    }
}
