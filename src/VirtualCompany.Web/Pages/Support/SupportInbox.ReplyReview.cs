using System.Net.Mail;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Support;

public partial class SupportInbox : IDisposable
{
    private Guid? reviewCaseId;
    private Guid? reviewDraftId;
    private SupportCaseDetailResponse? reviewCase;
    private CancellationTokenSource? reviewLifetime;
    private bool reviewLoading;
    private bool reviewSending;
    private string? reviewError;

    private SupportReplyDraftDto? ReviewedDraft => reviewCase?.ReplyDrafts.FirstOrDefault(draft => draft.Id == reviewDraftId);
    private bool ReplyToDiscord => string.Equals(reviewCase?.Source, "Discord", StringComparison.OrdinalIgnoreCase);
    private SupportMessageDto? LatestReviewInbound => reviewCase?.Messages
        .Where(message => message.Direction == "inbound")
        .MaxBy(message => message.OccurredUtc);
    private SupportMessageDto? LatestCustomerFollowUp =>
        LatestReviewInbound is { } inbound && reviewCase!.Messages.Any(message =>
            message.Direction == "outbound" && message.OccurredUtc < inbound.OccurredUtc)
            ? inbound : null;
    private string? ReplyToEmail => MailAddress.TryCreate(reviewCase?.ContactEmail, out var contact)
        ? contact.Address
        : MailAddress.TryCreate(LatestReviewInbound?.Sender, out var sender) ? sender.Address : null;

    private Task ToggleReplyReviewAsync(Guid caseId)
    {
        if (reviewSending) return Task.CompletedTask;
        if (reviewCaseId != caseId) return OpenReplyReviewAsync(caseId);
        CloseReplyReview();
        return Task.CompletedTask;
    }

    private Task ReloadReplyReviewAsync() => reviewCaseId is Guid caseId ? OpenReplyReviewAsync(caseId) : Task.CompletedTask;

    private async Task OpenReplyReviewAsync(Guid caseId)
    {
        if (reviewSending || ResolvedCompanyId is not Guid companyId) return;
        CloseReplyReview();
        reviewCaseId = caseId;
        reviewLoading = true;
        reviewLifetime = new CancellationTokenSource();
        var cancellation = reviewLifetime.Token;

        try
        {
            var detail = await SupportApiClient.GetCaseAsync(companyId, caseId, cancellation);
            if (cancellation.IsCancellationRequested) return;
            if (detail is null)
            {
                reviewError = SupportText["CaseNotFound"];
                return;
            }

            reviewDraftId = detail.ReplyDrafts
                .Where(draft => draft.Status != "superseded")
                .MaxBy(draft => draft.UpdatedUtc)?.Id;
            UpdateReviewedCase(detail);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (SupportApiException ex)
        {
            if (!cancellation.IsCancellationRequested) reviewError = ex.Message;
        }
        finally
        {
            if (!cancellation.IsCancellationRequested) reviewLoading = false;
        }

        await WatchReplyDeliveryAsync(companyId, caseId, cancellation);
    }

    private async Task SendReviewedReplyAsync()
    {
        if (reviewSending || reviewLoading || reviewError is not null || ReviewedDraft is not { } draft ||
            !CanQueueReply(draft) || reviewCase is not { } detail || reviewLifetime is null || ResolvedCompanyId is not Guid companyId)
            return;

        var cancellation = reviewLifetime.Token;
        var inbound = LatestReviewInbound;
        reviewSending = true;
        try
        {
            // The preview is read only and the command receives the exact revision the reviewer saw.
            var updated = await SupportApiClient.SendDraftAsync(companyId, draft.Id,
                toEmail: ReplyToDiscord ? null : ReplyToEmail,
                toDisplayName: detail.ContactName,
                subject: $"Re: {detail.Subject}",
                originalMessageId: inbound?.ProviderMessageId,
                providerThreadId: inbound?.ProviderThreadId,
                reviewedDraftUpdatedUtc: draft.Status == "approved" ? null : draft.UpdatedUtc);
            if (!cancellation.IsCancellationRequested) UpdateReviewedCase(updated);
        }
        catch (SupportApiException ex)
        {
            if (!cancellation.IsCancellationRequested) reviewError = ex.Message;
        }
        finally
        {
            reviewSending = false;
        }

        await WatchReplyDeliveryAsync(companyId, detail.Id, cancellation);
    }

    private async Task WatchReplyDeliveryAsync(Guid companyId, Guid caseId, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested || reviewError is not null || !ReplyDeliveryPending(ReviewedDraft))
            return;

        StateHasChanged();
        try
        {
            for (var attempt = 0; attempt < 12 && ReplyDeliveryPending(ReviewedDraft); attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellation);
                var detail = await SupportApiClient.GetCaseAsync(companyId, caseId, cancellation);
                if (cancellation.IsCancellationRequested) break;
                if (detail is null)
                {
                    reviewError = SupportText["CaseNotFound"];
                    break;
                }

                UpdateReviewedCase(detail);
                StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (SupportApiException ex)
        {
            if (!cancellation.IsCancellationRequested) reviewError = ex.Message;
        }
    }

    private void UpdateReviewedCase(SupportCaseDetailResponse detail)
    {
        reviewCase = detail;
        if (cases is null) return;

        cases = cases with
        {
            Items = cases.Items.Select(item => item.Id == detail.Id
                ? item with
                {
                    Status = detail.Status,
                    StatusLabel = detail.StatusLabel,
                    UpdatedUtc = detail.UpdatedUtc,
                    IsSlaRisk = detail.IsSlaRisk,
                    IsSlaBreached = detail.IsSlaBreached
                }
                : item).ToList()
        };
    }

    private void CloseReplyReview()
    {
        reviewLifetime?.Cancel();
        reviewLifetime?.Dispose();
        reviewLifetime = null;
        reviewCaseId = null;
        reviewDraftId = null;
        reviewCase = null;
        reviewLoading = false;
        reviewError = null;
    }

    private bool CanQueueReply(SupportReplyDraftDto draft) =>
        DraftAwaitsDelivery(draft) && (ReplyToDiscord || ReplyToEmail is not null);

    private static bool DraftAwaitsDelivery(SupportReplyDraftDto draft) =>
        draft.SentUtc is null && !draft.DeliveryRequested &&
        draft.DeliveryStatus is not ("failed" or "reconciliation_required") &&
        draft.Status is "draft" or "needs_review" or "approved";

    private static bool ReplyDeliveryPending(SupportReplyDraftDto? draft) =>
        draft is { SentUtc: null, DeliveryRequested: true, DeliveryStatus: not ("failed" or "reconciliation_required") };

    private static string? ReplyDeliveryKey(SupportReplyDraftDto draft) => draft.SentUtc.HasValue
        ? "CaseDeliveryConfirmed"
        : draft.DeliveryStatus switch
        {
            "reconciliation_required" => "CaseDeliveryUncertain",
            "failed" => "CaseDeliveryFailed",
            _ when draft.DeliveryRequested => "CaseDeliveryPending",
            _ => null
        };

    private static string ReplyStatusKey(SupportReplyDraftDto draft) => draft.SentUtc.HasValue ? "CaseDelivered"
        : ReplyDeliveryPending(draft) ? "QueueReplyQueued"
        : draft.Status switch
        {
            "needs_review" => "NeedsReview",
            "approved" => "StatusApproved",
            "rejected" => "StatusRejected",
            _ => "CaseDraft"
        };

    private static string ReplyStatusTone(SupportReplyDraftDto draft) => draft.SentUtc.HasValue ? "queue-pill--success"
        : draft.DeliveryStatus is "failed" or "reconciliation_required" ? "queue-pill--danger"
        : ReplyDeliveryPending(draft) ? "queue-pill--info" : "queue-pill--warning";
}
