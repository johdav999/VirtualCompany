using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Infrastructure.Mailbox;

internal static class TestCompanyMailboxProtection
{
    public static async Task EnsureReplyAllowedAsync(ITestCompanyExternalActionGuard? guard, MailboxReplyExecutionRequest request,
        MailboxProvider provider, string accessToken, bool draft, CancellationToken ct)
    {
        if (guard is null) return; // Compatibility for isolated provider tests; production DI supplies the scoped guard.
        var decision = await guard.EvaluateEmailAsync(new(request.CompanyId, request.MailboxConnectionId,
            provider.ToStorageValue(), [request.ToEmail], draft), accessToken, ct);
        ThrowIfDenied(decision);
    }

    public static async Task EnsureTransportAllowedAsync(ITestCompanyExternalActionGuard? guard, MailboxTransportContext context,
        MailboxOutboundMessage message, bool draft, CancellationToken ct)
    {
        if (guard is null) return;
        var preflight = await guard.EvaluateDispatchAsync(context.CompanyId, TestCompanyActionKind.EmailDispatch, ct);
        ThrowIfDenied(preflight);
        if (preflight.ReasonCode == "ordinary_company") return;
        if (context.Settings is null || context.Credential is null || message is null)
            throw new MailboxProviderExecutionException(TestCompanyPolicyReasonCodes.MissingContext, "The resolved transport and email envelope are required.", false);
        var decision = await guard.EvaluateEmailAsync(new(context.CompanyId, context.ConnectionId,
            MailboxProvider.StandardEmail.ToStorageValue(), message.To.Concat(message.Cc).Concat(message.Bcc).ToArray(), draft,
            message.FromAddress, TestCompanyMailboxBinding.TransportFingerprint(context)), context.Credential.Secret, ct);
        ThrowIfDenied(decision);
    }

    private static void ThrowIfDenied(TestCompanyActionDecision decision)
    {
        if (!decision.Allowed) throw new MailboxProviderExecutionException(decision.ReasonCode, decision.Explanation, false);
    }
}
