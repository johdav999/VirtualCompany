using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages;

public abstract class TestCompanyActivityScope : ComponentBase, IAsyncDisposable
{
    [Parameter] public Guid CompanyId { get; set; }
    [Parameter] public Guid UserId { get; set; }
    [Parameter] public EventCallback AccessLost { get; set; }
    [Inject] protected TestCompanyApiClient Api { get; set; } = null!;
    [Inject] protected IJSRuntime JS { get; set; } = null!;
    [Inject] protected IStringLocalizer<TestCompanyActivityResources> Text { get; set; } = null!;
    [Inject] protected ILogger<TestCompanyActivityScope> Logger { get; set; } = null!;
    protected bool Busy, Loading, Denied, Ready;
    protected string? Error, Notice;
    protected CancellationToken Token => lifetime.Token;
    private CancellationTokenSource lifetime = new();
    private (Guid, Guid)? loaded;
    private IJSObjectReference? module;
    private bool recovering;
    protected abstract Task LoadStateAsync(CancellationToken ct);
    protected abstract Task RestoreAsync(CancellationToken ct);
    protected abstract void ClearPrivate();
    protected override async Task OnParametersSetAsync()
    {
        if (loaded != (CompanyId, UserId)) { Busy = false; ClearPrivate(); await RefreshAsync(); }
    }
    protected async Task RefreshAsync()
    {
        if (Busy) return;
        lifetime.Cancel(); lifetime.Dispose(); lifetime = new(); var ct = Token;
        loaded = (CompanyId, UserId); Loading = true; Ready = Denied = recovering = false; Error = Notice = null;
        try { await LoadStateAsync(ct); ct.ThrowIfCancellationRequested(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) await HandleAsync(ex); }
        finally { if (!ct.IsCancellationRequested) Loading = false; }
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Loading || Denied || Ready || recovering || Error is not null) return;
        recovering = true; var ct = Token;
        try {
            if (module is null) {
                // The imported ES module belongs to the browser; only its fresh
                // per-component store handle is disposed by this component.
                var factory = await JS.InvokeAsync<IJSObjectReference>("import", "./js/test-company-activity.js");
                module = await factory.InvokeAsync<IJSObjectReference>("createStore");
            }
            await RestoreAsync(ct); ct.ThrowIfCancellationRequested(); Ready = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (JSException ex) { if (!ct.IsCancellationRequested) { Logger.LogWarning(ex, "Activity recovery storage could not be restored for company {CompanyId}", CompanyId); Error = Text["StorageUnavailable"]; } }
        finally { if (!ct.IsCancellationRequested) { recovering = false; StateHasChanged(); } }
    }
    protected async Task<T?> ReadAsync<T>(string kind, CancellationToken ct) where T : class
    { var result = await module!.InvokeAsync<T?>("read", UserId, CompanyId, kind); ct.ThrowIfCancellationRequested(); return result; }
    protected async Task SaveAsync<T>(string kind, T value, CancellationToken ct)
    { await module!.InvokeVoidAsync("save", UserId, CompanyId, kind, value); ct.ThrowIfCancellationRequested(); }
    protected async Task ClearAsync(string kind, CancellationToken ct)
    { await module!.InvokeVoidAsync("clear", UserId, CompanyId, kind); ct.ThrowIfCancellationRequested(); }
    protected async Task MutateAsync(Func<CancellationToken, Task> action)
    {
        if (Busy || Loading || Denied || !Ready) return;
        Busy = true; Error = Notice = null; var ct = Token;
        try { await action(ct); ct.ThrowIfCancellationRequested(); Notice = Text["Recorded"]; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) await HandleAsync(ex); }
        finally { if (!ct.IsCancellationRequested) Busy = false; }
    }
    private async Task HandleAsync(Exception ex)
    {
        Error = ex is TestCompanyApiException or FinanceApiException ? ex.Message : Text["LoadError"];
        if (ex is TestCompanyApiException { Status: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } or FinanceApiException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized })
        { Denied = true; Ready = false; ClearPrivate(); await AccessLost.InvokeAsync(); }
    }
    protected string Scoped(string path) => FinanceRoutes.WithCompanyContext(path, CompanyId);
    protected string State(string value) { var result = Text["State_" + value]; return result.ResourceNotFound ? value.Replace('_', ' ') : result; }
    public async ValueTask DisposeAsync()
    { lifetime.Cancel(); lifetime.Dispose(); if (module is not null) try { await module.DisposeAsync(); } catch (JSDisconnectedException) { } }
}
