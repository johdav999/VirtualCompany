using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Support;

public partial class SupportInbox
{
    private readonly CancellationTokenSource queueLifetime = new();
    private SupportCaseListResponse? previousQueueProbe;
    private int intakeRefreshVersion;

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
            _ = WatchQueueAsync(queueLifetime.Token);
    }

    private async Task WatchQueueAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await InvokeAsync(() => RefreshQueueAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task RefreshQueueAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || isBusy || reviewLoading || reviewSending ||
            cases is not { } current || ResolvedCompanyId is not Guid companyId)
            return;

        var version = readVersion;
        var location = Navigation.Uri;
        bool CanApply() => !cancellationToken.IsCancellationRequested && version == readVersion &&
            location == Navigation.Uri && ResolvedCompanyId == companyId && ReferenceEquals(cases, current) &&
            !isBusy && !reviewLoading && !reviewSending;

        try
        {
            // The newest case and counts are enough to detect changes without fetching the full queue each time.
            var probe = await SupportApiClient.ListCasesAsync(companyId, new(SortBy: "updated", Take: 1), cancellationToken);
            if (!CanApply()) return;
            // A mailbox failure can change without creating or updating a case.
            intakeRefreshVersion++;
            if (previousQueueProbe is { } previous &&
                previous.TotalCount == probe.TotalCount && previous.Summary == probe.Summary &&
                previous.Items.FirstOrDefault() == probe.Items.FirstOrDefault())
            {
                StateHasChanged();
                return;
            }

            var updated = await ReadQueueAsync(companyId, cancellationToken);
            if (!CanApply()) return;

            cases = updated;
            previousQueueProbe = probe;
            if (reviewCaseId is Guid caseId && !updated.Items.Any(item => item.Id == caseId))
                CloseReplyReview();
            StateHasChanged();
        }
        catch (SupportApiException)
        {
            // Retain the current queue and try again on the next tick.
        }
    }

    public void Dispose()
    {
        queueLifetime.Cancel();
        queueLifetime.Dispose();
        CloseReplyReview();
    }
}
