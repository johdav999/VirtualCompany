using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Companies;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Mailbox;

public sealed class AgentMailboxDeliveryTransport(
    VirtualCompanyDbContext db,
    IMailboxProviderRegistry providers,
    IMailboxOAuthAccessTokenLeaseService leases,
    ITestCompanyExternalActionGuard guard) : IAgentMailboxDeliveryTransport
{
    public async Task<MailboxSubmissionResult> SendAsync(AgentMailboxDeliveryRequest request, CancellationToken cancellationToken)
    {
        var messageId = BuildMessageId(request);
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ConnectionId == Guid.Empty ||
            !IsSingleAddress(request.Recipient) || string.IsNullOrWhiteSpace(request.Subject) || request.Subject.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(request.Body) || string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
            request.IdempotencyKey.Any(char.IsControl))
        {
            return Failure(MailboxSubmissionOutcome.PermanentFailure, messageId, "mailbox_invalid_envelope",
                "Review the recipient, subject and message before sending.", "Granska mottagaren, ämnet och meddelandet före utskick.");
        }

        var sender = await GetSenderAsync(request, cancellationToken);
        if (sender is null)
            return MailboxUnavailable(messageId);
        if (request.SenderAddress is { } reviewedSender && !SameAddress(reviewedSender, sender.EmailAddress))
            return SenderChanged(messageId);

        var provider = providers.Resolve(sender.Provider);
        MailboxOAuthAccessTokenLease lease;
        try
        {
            lease = await leases.AcquireAsync(request.CompanyId, request.ConnectionId,
                provider.SendRequiredScopes, cancellationToken);
        }
        catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException or CryptographicException)
        {
            return AuthenticationRequired(messageId);
        }
        catch (Exception exception) when (IsConnectivityFailure(exception, cancellationToken) || exception is JsonException)
        {
            // Credential refresh happens before submission and cannot have sent the message.
            return Retryable(messageId);
        }

        if (lease.CompanyId != request.CompanyId || lease.ConnectionId != request.ConnectionId || lease.Provider != sender.Provider ||
            !SameAddress(lease.EmailAddress, sender.EmailAddress))
            return SenderChanged(messageId);

        try
        {
            var context = sender.Provider == MailboxProvider.StandardEmail ? StandardMailboxSessionCodec.Decode(lease.AccessToken) : null;
            if (context is not null && (context.CompanyId != request.CompanyId || context.ConnectionId != request.ConnectionId ||
                !SameAddress(context.EmailAddress, sender.EmailAddress)))
                return SenderChanged(messageId);

            await TestCompanyExecutionProtection.EnsureEmailAllowedAsync(guard,
                new(request.CompanyId, request.ConnectionId, sender.Provider.ToStorageValue(), [request.Recipient], false,
                    sender.EmailAddress, context is null ? null : TestCompanyMailboxBinding.TransportFingerprint(context)),
                context?.Credential.Secret ?? lease.AccessToken, cancellationToken);
        }
        catch (TestCompanyException)
        {
            return PolicyDenied(messageId);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or JsonException or CryptographicException)
        {
            return AuthenticationRequired(messageId);
        }
        catch (Exception exception) when (IsConnectivityFailure(exception, cancellationToken))
        {
            return Retryable(messageId);
        }

        var currentSender = await GetSenderAsync(request, cancellationToken);
        if (currentSender is null)
            return MailboxUnavailable(messageId);
        if (currentSender.Provider != sender.Provider || currentSender.ExternalAccountId != sender.ExternalAccountId ||
            !SameAddress(currentSender.EmailAddress, sender.EmailAddress))
            return SenderChanged(messageId);

        var submission = new MailboxReplyExecutionRequest(request.CompanyId, request.ConnectionId, sender.Provider.ToStorageValue(),
            string.Empty, null, null, request.Recipient, null, request.Subject, request.Body, request.IdempotencyKey)
        {
            SenderEmailAddress = sender.EmailAddress,
            SubmissionMessageId = messageId
        };

        try
        {
            var result = await provider.SendReplyAsync(lease.AccessToken, submission, cancellationToken);
            if (result.Status != "sent" || string.IsNullOrWhiteSpace(result.ProviderMessageId))
                return Ambiguous(messageId);

            return new MailboxSubmissionResult(MailboxSubmissionOutcome.Accepted, messageId, result.ProviderMessageId, null, null);
        }
        catch (MailboxProviderExecutionException exception)
        {
            return ClassifyProviderFailure(exception, messageId);
        }
        catch (Exception exception) when (IsConnectivityFailure(exception, cancellationToken) ||
            exception is JsonException or KeyNotFoundException or MailKit.Net.Smtp.SmtpProtocolException)
        {
            // Once the provider call starts, a lost response cannot establish that the message was not accepted.
            return Ambiguous(messageId);
        }
    }

    private Task<Sender?> GetSenderAsync(AgentMailboxDeliveryRequest request, CancellationToken ct) =>
        db.MailboxConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(mailbox => mailbox.CompanyId == request.CompanyId && mailbox.Id == request.ConnectionId &&
                mailbox.UserId == request.UserId && mailbox.Status == MailboxConnectionStatus.Active &&
                mailbox.CapabilityFlags.HasFlag(MailboxCapability.SendMessages) &&
                (mailbox.ExternalAccountConnectionId == null || mailbox.ExternalAccountConnection != null &&
                    mailbox.ExternalAccountConnection.CompanyId == request.CompanyId &&
                    mailbox.ExternalAccountConnection.UserId == request.UserId &&
                    mailbox.ExternalAccountConnection.Status == ExternalConnectionStatus.Active) &&
                db.CompanyMemberships.IgnoreQueryFilters().Any(membership => membership.CompanyId == request.CompanyId &&
                    membership.UserId == request.UserId && membership.Status == CompanyMembershipStatus.Active))
            .Select(mailbox => new Sender(mailbox.Provider, mailbox.EmailAddress, mailbox.ExternalAccountConnectionId))
            .SingleOrDefaultAsync(ct);

    private static MailboxSubmissionResult ClassifyProviderFailure(MailboxProviderExecutionException exception, string messageId)
    {
        if (exception.HttpStatusCode is HttpStatusCode.TooManyRequests || exception.Code == "mail_server_unavailable" && exception.IsRetryable)
            return Retryable(messageId);
        if (exception.HttpStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || exception.Code == "authentication_required")
            return AuthenticationRequired(messageId);
        if (exception.HttpStatusCode is HttpStatusCode.RequestTimeout || (int?)exception.HttpStatusCode >= 500 ||
            exception.Code is "smtp_delivery_ambiguous" or "mail_provider_unconfirmed" or "test_company_execution_unresolved" or
                "test_company_submission_already_confirmed" || exception.IsRetryable)
            return Ambiguous(messageId);
        if (exception.Code.StartsWith("test_company_", StringComparison.Ordinal))
            return PolicyDenied(messageId);

        return Failure(MailboxSubmissionOutcome.PermanentFailure, messageId, "mail_provider_rejected",
            "The email provider rejected the message. Review the recipient and mailbox permissions before sending again.",
            "E-postleverantören avvisade meddelandet. Kontrollera mottagaren och postlådans behörigheter innan du försöker igen.");
    }

    private static bool IsSingleAddress(string? address) => address is not null && !address.Any(char.IsControl) &&
        MailAddress.TryCreate(address, out var parsed) && SameAddress(address, parsed.Address);

    private static bool IsConnectivityFailure(Exception exception, CancellationToken ct) =>
        exception is HttpRequestException or IOException or SocketException or TimeoutException ||
        exception is OperationCanceledException && !ct.IsCancellationRequested;

    private static bool SameAddress(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static string BuildMessageId(AgentMailboxDeliveryRequest request)
    {
        var key = $"{request.CompanyId:D}/{request.ConnectionId:D}/{request.IdempotencyKey}";
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return $"<{digest}@virtualcompany.invalid>";
    }

    private static MailboxSubmissionResult MailboxUnavailable(string id) =>
        Failure(MailboxSubmissionOutcome.PermanentFailure, id, "mailbox_sender_unavailable",
            "The selected sending mailbox is no longer available to the requester.", "Den valda avsändarpostlådan är inte längre tillgänglig för den som begärde utskicket.");

    private static MailboxSubmissionResult SenderChanged(string id) =>
        Failure(MailboxSubmissionOutcome.PermanentFailure, id, "mailbox_sender_changed",
            "The connected sender changed. Review the draft and approve the current sender before sending.",
            "Den anslutna avsändaren har ändrats. Granska utkastet och godkänn den aktuella avsändaren före utskick.");

    private static MailboxSubmissionResult AuthenticationRequired(string id) =>
        Failure(MailboxSubmissionOutcome.AuthenticationRequired, id, "authentication_required",
            "Reconnect this mailbox and confirm its sending permissions.", "Anslut postlådan på nytt och kontrollera dess sändningsbehörighet.");

    private static MailboxSubmissionResult PolicyDenied(string id) =>
        Failure(MailboxSubmissionOutcome.PermanentFailure, id, "mailbox_sending_policy_denied",
            "The company’s mailbox policy blocked this sender or recipient. Review the company’s sending settings.",
            "Företagets e-postpolicy blockerade avsändaren eller mottagaren. Granska företagets inställningar för utskick.");

    private static MailboxSubmissionResult Retryable(string id) =>
        Failure(MailboxSubmissionOutcome.RetryableFailure, id, "mail_provider_temporarily_unavailable",
            "The email provider is temporarily unavailable. Delivery can be retried.", "E-postleverantören är tillfälligt otillgänglig. Ett nytt leveransförsök kan göras.");

    private static MailboxSubmissionResult Ambiguous(string id) =>
        Failure(MailboxSubmissionOutcome.Ambiguous, id, "mail_submission_unconfirmed",
            "The email provider could not confirm submission. Check the connected mailbox’s Sent folder before sending again.",
            "E-postleverantören kunde inte bekräfta utskicket. Kontrollera Skickat i den anslutna postlådan före ett nytt utskick.");

    private static MailboxSubmissionResult Failure(MailboxSubmissionOutcome outcome, string id, string code, string english, string swedish) =>
        new(outcome, id, null, code, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? swedish : english);

    private sealed record Sender(MailboxProvider Provider, string EmailAddress, Guid? ExternalAccountId);
}
