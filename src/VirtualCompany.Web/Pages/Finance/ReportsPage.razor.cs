using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Reporting;
using VirtualCompany.Web.Localization.Finance;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Finance;

public partial class ReportsPage : IDisposable
{
    [Inject] private ReportingApiClient Reports { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [SupplyParameterFromQuery(Name = "runId")] public Guid? RequestedRunId { get; set; }
    [SupplyParameterFromQuery(Name = "scheduleId")] public Guid? RequestedScheduleId { get; set; }
    private CancellationTokenSource reads = new();
    private CancellationTokenSource? polling;
    private Guid company;
    private bool busy;
    private string tab = "Catalog";
    private string? failure;
    private string? message;
    private string? selectedKey;
    private string requestIdentity = Guid.NewGuid().ToString("N");
    private IReadOnlyList<ReportCatalogEntry> catalog = [];
    private IReadOnlyList<ReportRunSummary> history = [];
    private IReadOnlyList<ReportScheduleSummary> schedules = [];
    private IReadOnlyList<ReportMonitorGrantOption> monitorGrants = [];
    private readonly Dictionary<string, string> parameters = [];
    private ReportResult? preview;
    private ReportRunDetail? run;
    private int historySkip;
    private bool editingSchedule;
    private Guid? scheduleId;
    private int? scheduleVersion;
    private string scheduleName = string.Empty;
    private string timeZone = "Europe/Stockholm";
    private string periodPolicy = "previous_month";
    private string frequency = "monthly";
    private int scheduleDay = 5;
    private int scheduleHour = 9;
    private int scheduleMinute;
    private bool businessDays = true;
    private bool scheduleEnabled = true;
    private string holidaysText = "";
    private bool monitorEnabled;
    private string monitorCurrency = "";
    private decimal monitorThreshold;
    private string monitorGrant = "";
    private readonly HashSet<string> scheduleKeys = [];
    private readonly Dictionary<string, string> scheduleParameters = [];
    private ReportCatalogEntry? Selected => catalog.FirstOrDefault(x => x.Key == selectedKey);
    private IReadOnlyList<ReportParameterDefinition> ScheduleDefinitions => catalog.Where(x => scheduleKeys.Contains(x.Key))
        .SelectMany(x => x.Parameters).DistinctBy(x => x.Key)
        .Where(x => periodPolicy != "previous_month" || !AutomaticParameter(x.Key))
        .Where(x => periodPolicy != "current_day" || x.Key != "asOfDate").ToArray();

    protected override async Task OnParametersSetAsync()
    {
        reads.Cancel(); reads.Dispose(); reads = new(); StopPolling();
        var token = reads.Token;
        catalog = []; history = []; schedules = []; monitorGrants = []; run = null; preview = null;
        company = Guid.Empty; selectedKey = null; parameters.Clear(); historySkip = 0;
        failure = null; message = null; busy = false; editingSchedule = false;
        await base.OnParametersSetAsync();
        if (token.IsCancellationRequested || !AccessState.IsAllowed || AccessState.CompanyId is not Guid active) return;
        company = active;
        await RefreshAsync();
        if (token.IsCancellationRequested) return;
        if (RequestedRunId is Guid id)
            await OpenRunAsync(id);
        else if (RequestedScheduleId is Guid requestedSchedule)
        {
            tab = "Schedules";
            if (schedules.SingleOrDefault(item => item.Id == requestedSchedule) is { } schedule)
                await EditSchedule(schedule);
            else if (failure is null)
                failure = FinanceText["ReportingScheduleUnavailable"];
        }
    }

    private Task RefreshAsync() => ActAsync(async token =>
    {
        var catalogTask = Reports.CatalogAsync(company, token);
        var historyTask = Reports.HistoryAsync(company, historySkip, token);
        var schedulesTask = Reports.SchedulesAsync(company, token);
        await Task.WhenAll(catalogTask, historyTask, schedulesTask);
        token.ThrowIfCancellationRequested();
        catalog = await catalogTask; history = await historyTask; schedules = await schedulesTask;
        if (Selected is null) SelectReport(catalog.FirstOrDefault()?.Key);
    });
    private void ChangeTab(string value) { tab = value; failure = null; message = null; }
    private void SelectReport(string? key)
    {
        selectedKey = key; parameters.Clear(); preview = null; message = null; failure = null;
        foreach (var field in Selected?.Parameters ?? []) if (field.DefaultValue is not null) parameters[field.Key] = field.DefaultValue;
        requestIdentity = Guid.NewGuid().ToString("N");
    }
    private void ParametersChanged() { preview = null; requestIdentity = Guid.NewGuid().ToString("N"); }
    private ReportParameters Parameters() => new(parameters.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToDictionary(x => x.Key, x => x.Value.Trim()));
    private Task PreviewAsync() => ActAsync(async token =>
    {
        if (Selected is not { } selected) return;
        ValidateRequired(selected.Parameters, parameters);
        var result = await Reports.PreviewAsync(company, selected.Key, Parameters(), token);
        token.ThrowIfCancellationRequested(); preview = result;
    });
    private Task GenerateAsync() => ActAsync(async token =>
    {
        if (Selected is not { } selected) return;
        ValidateRequired(selected.Parameters, parameters);
        var result = await Reports.GenerateAsync(company, new(selected.Key, Parameters(), requestIdentity), token);
        token.ThrowIfCancellationRequested(); run = result; tab = "History";
        requestIdentity = Guid.NewGuid().ToString("N");
        historySkip = 0;
        var updated = await Reports.HistoryAsync(company, 0, token);
        token.ThrowIfCancellationRequested(); history = updated; StartPolling();
    });
    private Task OpenRunAsync(Guid id) => ActAsync(async token =>
    {
        StopPolling();
        var result = await Reports.RunAsync(company, id, token);
        token.ThrowIfCancellationRequested(); run = result; tab = "History"; StartPolling();
    });
    private Task PageHistoryAsync(int delta) => ActAsync(async token =>
    {
        var next = Math.Max(0, historySkip + delta);
        var result = await Reports.HistoryAsync(company, next, token);
        token.ThrowIfCancellationRequested(); history = result; historySkip = next;
    });
    private Task DownloadAsync(string format) => ActAsync(async token =>
    {
        if (run is null) return;
        var artifact = await Reports.DownloadAsync(company, run.Summary.Id, format, token);
        token.ThrowIfCancellationRequested();
        await using var module = await JS.InvokeAsync<IJSObjectReference>("import", token, "./js/reportArtifacts.js");
        using var stream = new DotNetStreamReference(new MemoryStream(artifact.Content));
        await module.InvokeVoidAsync("downloadArtifact", token, artifact.FileName, artifact.ContentType, stream);
    });
    private void StartPolling()
    {
        StopPolling();
        if (run is null || !Pending(run)) return;
        polling = CancellationTokenSource.CreateLinkedTokenSource(reads.Token);
        _ = PollAsync(company, run.Summary.Id, polling.Token);
    }
    private async Task PollAsync(Guid expectedCompany, Guid id, CancellationToken token)
    {
        try
        {
            for (var attempt = 0; attempt < 60; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                var result = await Reports.RunAsync(expectedCompany, id, token);
                token.ThrowIfCancellationRequested();
                if (company != expectedCompany || run?.Summary.Id != id) return;
                await InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || company != expectedCompany || run?.Summary.Id != id) return;
                    run = result;
                    StateHasChanged();
                });
                if (!Pending(result))
                {
                    var updated = await Reports.HistoryAsync(expectedCompany, historySkip, token);
                    token.ThrowIfCancellationRequested();
                    await InvokeAsync(() =>
                    {
                        if (token.IsCancellationRequested || company != expectedCompany || run?.Summary.Id != id) return;
                        history = updated;
                        StateHasChanged();
                    });
                    return;
                }
            }
            await InvokeAsync(() => { message = FinanceText["ReportingStillProcessing"]; StateHasChanged(); });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException or OperationCanceledException)
        { if (!token.IsCancellationRequested) await InvokeAsync(() => { failure = FinanceText["ReportingProgressFailed"]; StateHasChanged(); }); }
    }
    private void StopPolling() { polling?.Cancel(); polling?.Dispose(); polling = null; }
    private void NewSchedule()
    {
        scheduleId = null; scheduleVersion = null; editingSchedule = true; scheduleName = FinanceText["ReportingDefaultScheduleName"];
        scheduleKeys.Clear(); scheduleParameters.Clear(); holidaysText = ""; periodPolicy = "previous_month";
        frequency = "monthly";
        scheduleEnabled = true; scheduleDay = 5; scheduleHour = 9; scheduleMinute = 0; businessDays = true;
        monitorEnabled = false; monitorCurrency = ""; monitorThreshold = 0; monitorGrant = "";
        if (Selected is { CanSchedule: true, Available: true } selected) ToggleScheduleReport(selected.Key, new ChangeEventArgs { Value = true });
    }
    private async Task EditSchedule(ReportScheduleSummary value)
    {
        scheduleId = value.Id; scheduleVersion = value.Version; scheduleName = value.Name; timeZone = value.TimeZoneId;
        scheduleDay = value.DayOfMonth; scheduleHour = value.Hour; scheduleMinute = value.Minute;
        businessDays = value.BusinessDays; scheduleEnabled = value.Enabled; periodPolicy = value.PeriodPolicy;
        frequency = value.Frequency;
        holidaysText = string.Join(Environment.NewLine, value.Holidays.Select(x => x.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        scheduleKeys.Clear(); scheduleKeys.UnionWith(value.ReportKeys);
        scheduleParameters.Clear(); foreach (var field in value.Parameters.Values) scheduleParameters[field.Key] = field.Value;
        monitorEnabled = value.Monitor is not null; monitorCurrency = value.Monitor?.Currency ?? "";
        monitorThreshold = value.Monitor?.Threshold ?? 0; monitorGrant = value.Monitor?.AutonomyGrantId.ToString() ?? "";
        editingSchedule = true;
        if (monitorEnabled) await LoadMonitorGrantsAsync();
    }
    private void ToggleScheduleReport(string key, ChangeEventArgs args)
    {
        if (args.Value is true)
        {
            scheduleKeys.Add(key);
            foreach (var field in catalog.First(x => x.Key == key).Parameters) if (field.DefaultValue is not null) scheduleParameters.TryAdd(field.Key, field.DefaultValue);
        }
        else scheduleKeys.Remove(key);
    }
    private async Task MonitorChanged()
    {
        if (!monitorEnabled) return;
        frequency = "daily"; periodPolicy = "current_day"; businessDays = false;
        scheduleKeys.Clear();
        if (catalog.Any(x => x.Key == "finance.liquidity_forecast" && x.Available && x.CanMonitor))
            ToggleScheduleReport("finance.liquidity_forecast", new ChangeEventArgs { Value = true });
        await LoadMonitorGrantsAsync();
    }
    private Task LoadMonitorGrantsAsync() => ActAsync(async token =>
    {
        var options = await Reports.MonitorGrantsAsync(company, token);
        token.ThrowIfCancellationRequested(); monitorGrants = options;
    });
    private Task SaveScheduleAsync() => ActAsync(async token =>
    {
        var holidays = new List<DateOnly>();
        foreach (var line in holidaysText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!DateOnly.TryParseExact(line, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var holiday)) throw new InvalidOperationException(FinanceText["ReportingHolidayValidation"].Value);
            holidays.Add(holiday);
        }
        ReportMonitorRule? monitor = null;
        if (monitorEnabled)
        {
            if (!Guid.TryParse(monitorGrant, out var grantId)) throw new InvalidOperationException(FinanceText["ReportingGrantValidation"].Value);
            monitor = new("projected_cash", monitorCurrency.Trim().ToUpperInvariant(), monitorThreshold, grantId);
        }
        var allowed = ScheduleDefinitions.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        ValidateRequired(ScheduleDefinitions, scheduleParameters);
        var values = scheduleParameters.Where(x => allowed.Contains(x.Key) && !string.IsNullOrWhiteSpace(x.Value)).ToDictionary(x => x.Key, x => x.Value.Trim());
        var request = new ReportScheduleRequest(scheduleName.Trim(), scheduleKeys.Order().ToArray(), new(values), timeZone.Trim(), scheduleDay, scheduleHour, scheduleMinute, businessDays, holidays.Distinct().ToArray(), periodPolicy, scheduleEnabled, scheduleVersion, monitor, frequency);
        await Reports.SaveScheduleAsync(company, scheduleId, request, token);
        var updated = await Reports.SchedulesAsync(company, token);
        token.ThrowIfCancellationRequested(); schedules = updated; editingSchedule = false; message = FinanceText["ReportingScheduleSaved"];
    });
    private async Task ActAsync(Func<CancellationToken, Task> operation)
    {
        if (busy || company == Guid.Empty) return;
        var token = reads.Token;
        busy = true; failure = null; message = null;
        try { await operation(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (OperationCanceledException) { failure = FinanceText["ReportingTimedOut"]; }
        catch (ReportingApiException ex) { if (!token.IsCancellationRequested) failure = Presentation.Error(ex.Code, ex.Message); }
        catch (Exception ex) when (ex is InvalidDataException or HttpRequestException or ArgumentException or JSException)
        { if (!token.IsCancellationRequested) failure = FinanceText["ReportingOperationFailed"]; }
        catch (InvalidOperationException ex) { if (!token.IsCancellationRequested) failure = ex.Message; }
        finally { if (!token.IsCancellationRequested) busy = false; }
    }
    private static bool AutomaticParameter(string key) => key is "fiscalPeriodId" or "comparisonFiscalPeriodId" or "asOfDate" or "year" or "month";
    private void ValidateRequired(IEnumerable<ReportParameterDefinition> definitions, IReadOnlyDictionary<string, string> values)
    {
        var missing = definitions.FirstOrDefault(x => x.Required && string.IsNullOrWhiteSpace(values.GetValueOrDefault(x.Key)));
        if (missing is not null) throw new InvalidOperationException(FinanceText["ReportingParameterRequired", Presentation.Parameter(missing.Key, missing.Label)].Value);
    }
    private static bool Pending(ReportRunDetail value) => value.Summary.Status is "queued" or "running" or "retry_scheduled";
    private static string Date(DateTime? value) => value?.ToString("dd MMM yyyy HH:mm", CultureInfo.CurrentCulture) ?? "—";
    private FinanceReportPresentation Presentation => new(FinanceText);
    private string Status(string value) => Presentation.Status(value);
    public void Dispose() { StopPolling(); reads.Cancel(); reads.Dispose(); }
}
