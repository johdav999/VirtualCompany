using System.Globalization;
using Microsoft.AspNetCore.Components;
using VirtualCompany.Shared.Contracts.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Components.Marketing;

public partial class MarketingCalendarWorkspace
{
    [Parameter] public MarketingDashboardViewModel? Dashboard { get; set; }
    [Parameter] public Guid? CompanyId { get; set; }
    [Parameter] public Guid? CampaignId { get; set; }
    [Parameter, EditorRequired] public Func<string, string> WithCompany { get; set; } = null!;

    private enum EditorMode { None, New, Move }
    private PublishingCalendarWeek? week;
    private Guid? selectedId, destinationId, variantId;
    private Guid company;
    private Guid? loadedCampaign;
    private DateOnly? requestedWeek;
    private TimeZoneInfo zone = TimeZoneInfo.Utc;
    private DateTime localTime;
    private int? offsetMinutes;
    private string? notice, error, imageUrl;
    private string channel = "";
    private bool loading, busy;
    private EditorMode mode;
    private CancellationTokenSource lifetime = new();
    private PublishingCalendarPost? Selected => week?.Posts.FirstOrDefault(x => x.Id == selectedId);
    private PublishingDestination? Destination => week?.Destinations.FirstOrDefault(x => x.Id == destinationId);
    private PublishingCopy? Copy => week?.AvailableCopy.FirstOrDefault(x => x.VariantId == variantId);
    private bool CopyTooLong => Destination?.CharacterLimit is int limit && Copy?.Content.Length > limit;
    private IEnumerable<PublishingCalendarPost> VisiblePosts => week!.Posts.Where(x => channel.Length == 0 || x.Channel == channel);
    private IEnumerable<string> Channels => week!.Posts.Select(x => x.Channel).Concat(week.Destinations.Select(x => x.Channel)).Distinct().Order();
    private bool Working => busy || loading;
    private DateOnly LocalToday => LocalDay(DateTime.UtcNow);
    private string ContentPath => WithCompany(CampaignId.HasValue ? $"/marketing?section=Content&campaignId={CampaignId:D}" : "/marketing?section=Content");
    private string Status(string value) => L["Status_" + value].ResourceNotFound ? L["Status_unknown"].Value : L["Status_" + value].Value;

    protected override async Task OnParametersSetAsync()
    {
        var id = CompanyId ?? Dashboard?.CompanyId ?? Guid.Empty;
        if (company == id && loadedCampaign == CampaignId) return;
        lifetime.Cancel();
        lifetime.Dispose();
        lifetime = new();
        company = id;
        loadedCampaign = CampaignId;
        requestedWeek = null;
        channel = "";
        week = null;
        notice = error = null;
        busy = false;
        Close();
        if (company != Guid.Empty) await Load(lifetime.Token);
    }

    private async Task Load(CancellationToken token)
    {
        loading = true;
        error = null;
        try
        {
            var result = await Api.PublishingWeekAsync(company, requestedWeek, CampaignId, token);
            if (token.IsCancellationRequested) return;
            week = result;
            zone = TimeZoneInfo.FindSystemTimeZoneById(result.TimeZone);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is MarketingApiException or HttpRequestException or TimeZoneNotFoundException or TaskCanceledException)
        {
            if (!token.IsCancellationRequested) { week = null; error = L["LoadFailed"]; }
        }
        finally { if (!token.IsCancellationRequested) loading = false; }
    }
    private Task Retry() => Load(lifetime.Token);
    private Task Navigate(int days) { requestedWeek = week!.Monday.AddDays(days); Close(); notice = null; return Retry(); }
    private Task Today() { requestedWeek = null; Close(); notice = null; return Retry(); }
    private static string IsoDate(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
    private DateOnly LocalDay(DateTime utc) => DateOnly.FromDateTime(Local(utc));
    private string DisplayTime(DateTime utc) => Local(utc).ToString("t");
    private void Select(PublishingCalendarPost post) { Close(); notice = error = null; selectedId = post.Id; }
    private void Close() { selectedId = variantId = destinationId = null; imageUrl = null; offsetMinutes = null; mode = EditorMode.None; }
    private void NewSlot(DateOnly day)
    {
        Close();
        notice = error = null;
        mode = EditorMode.New;
        var now = Local(DateTime.UtcNow);
        localTime = day == DateOnly.FromDateTime(now) ? now.Date.AddHours(now.Hour + 1) : day.ToDateTime(new TimeOnly(9, 0));
    }
    private void BeginMove(PublishingCalendarPost post)
    {
        Select(post);
        mode = EditorMode.Move;
        localTime = post.ScheduledUtc.HasValue ? Local(post.ScheduledUtc.Value) : Local(DateTime.UtcNow).AddHours(1);
        localTime = DateTime.SpecifyKind(localTime, DateTimeKind.Unspecified);
    }

    internal static DateTimeOffset? ResolveTime(DateTime local, TimeZoneInfo timeZone, int? offset)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (timeZone.IsInvalidTime(local)) return null;
        if (!timeZone.IsAmbiguousTime(local)) return new(local, timeZone.GetUtcOffset(local));
        if (!offset.HasValue || !timeZone.GetAmbiguousTimeOffsets(local).Contains(TimeSpan.FromMinutes(offset.Value))) return null;
        return new(local, TimeSpan.FromMinutes(offset.Value));
    }

    private Task Save()
    {
        var scheduled = ResolveTime(localTime, zone, offsetMinutes);
        if (scheduled == null) { error = L["InvalidTime"]; return Task.CompletedTask; }
        if (scheduled <= DateTimeOffset.UtcNow) { error = L["FutureRequired"]; return Task.CompletedTask; }
        if (mode == EditorMode.New && Copy is { } copy && Destination is { } destination)
            return Change(async token => (await Api.PreparePublishingPostAsync(company, new(destination.Id, copy.VariantId,
                copy.BriefVersion, scheduled.Value, CampaignId, imageUrl), token)).ActionId, "Prepared", DateOnly.FromDateTime(localTime));
        if (mode == EditorMode.Move && Selected is { } post)
            return Change(async token => (await Api.MovePublishingPostAsync(company, post.Id, new(post.Version, scheduled.Value), token)).ActionId,
                "Moved", DateOnly.FromDateTime(localTime));
        return Task.CompletedTask;
    }
    private Task Submit() => Selected is { } post
        ? Change(async token => (await Api.SubmitChannelActionAsync(company, post.Id, token)).Id, "Requested") : Task.CompletedTask;
    private Task CheckApproval() => Selected is { } post
        ? Change(async token => (await Api.SynchronizeChannelActionAsync(company, post.Id, token)).Id, "Checked") : Task.CompletedTask;

    private async Task Change(Func<CancellationToken, Task<Guid>> work, string success, DateOnly? date = null)
    {
        if (Working) return;
        var token = lifetime.Token;
        busy = true;
        notice = error = null;
        try
        {
            var id = await work(token);
            if (token.IsCancellationRequested) return;
            Close();
            if (date.HasValue) requestedWeek = date;
            selectedId = id;
            channel = "";
            notice = L[success];
            await Load(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is MarketingApiException or HttpRequestException or TaskCanceledException)
        {
            if (!token.IsCancellationRequested)
                error = L[ex.Message].ResourceNotFound ? L["ChangeFailed"].Value : L[ex.Message].Value;
        }
        finally { if (!token.IsCancellationRequested) busy = false; }
    }
    public void Dispose() { lifetime.Cancel(); lifetime.Dispose(); }
}
