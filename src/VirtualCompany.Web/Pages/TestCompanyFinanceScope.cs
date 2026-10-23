using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages;

public abstract class TestCompanyFinanceScope : ComponentBase, IAsyncDisposable
{
    [Parameter] public Guid CompanyId { get; set; }
    [Parameter] public Guid UserId { get; set; }
    [Parameter] public EventCallback AccessLost { get; set; }
    [Inject] protected FinanceApiClient Api { get; set; } = null!;
    [Inject] protected IJSRuntime JS { get; set; } = null!;
    [Inject] protected IStringLocalizer<TestCompanyFinanceResources> Text { get; set; } = null!;
    protected bool Busy, Loading, Denied, Ready;
    protected string? Error, Notice;
    private Guid loadedCompany, loadedUser;
    private bool recovering;
    private CancellationTokenSource lifetime = new();
    private IJSObjectReference? module;
    protected CancellationToken Token => lifetime.Token;
    protected abstract Task LoadStateAsync(CancellationToken ct);
    protected abstract Task RestoreAsync(CancellationToken ct);
    protected abstract void ClearPrivate();
    protected override async Task OnParametersSetAsync()
    {
        if (loadedCompany != CompanyId || loadedUser != UserId) await RefreshAsync();
    }
    protected async Task RefreshAsync()
    {
        lifetime.Cancel(); lifetime.Dispose(); lifetime = new(); var ct = Token;
        var scopeChanged = loadedCompany != CompanyId || loadedUser != UserId;
        loadedCompany = CompanyId; loadedUser = UserId;
        if (scopeChanged) ClearPrivate(); Busy = recovering = Ready = Denied = false; Loading = true; Error = Notice = null;
        try { await LoadStateAsync(ct); ct.ThrowIfCancellationRequested(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Handle(ex); }
        finally { if (!ct.IsCancellationRequested) Loading = false; }
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Loading || Denied || Ready || recovering) return;
        var ct = Token; recovering = true;
        try {
            module ??= await JS.InvokeAsync<IJSObjectReference>("import", "./js/test-company-controls.js");
            await RestoreAsync(ct); ct.ThrowIfCancellationRequested(); Ready = true;
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (JSException) { if (!ct.IsCancellationRequested) Error = Text["StorageUnavailable"]; }
        finally { if (!ct.IsCancellationRequested) { recovering = false; StateHasChanged(); } }
    }
    protected async Task<T?> ReadAsync<T>(string kind, CancellationToken ct)
    {
        var result = await module!.InvokeAsync<T?>("read", UserId, CompanyId, kind);
        ct.ThrowIfCancellationRequested(); return result;
    }
    protected async Task SubmitAsync<T>(string kind, T request, Func<T, CancellationToken, Task> send, Action discardRejected, CancellationToken ct)
    {
        var company = CompanyId; var actor = UserId;
        await module!.InvokeVoidAsync("save", actor, company, kind, request); ct.ThrowIfCancellationRequested();
        try { await send(request, ct); ct.ThrowIfCancellationRequested(); }
        catch (FinanceApiException ex) when (!ct.IsCancellationRequested && ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            await module.InvokeVoidAsync("clear", actor, company, kind);
            ct.ThrowIfCancellationRequested();
            discardRejected();
            throw;
        }
        await module.InvokeVoidAsync("clear", actor, company, kind); ct.ThrowIfCancellationRequested();
    }
    protected async Task MutateAsync(Func<CancellationToken, Task> action)
    {
        if (Busy || Loading || Denied || !Ready) return;
        var ct = Token; Busy = true; Error = Notice = null;
        try { await action(ct); ct.ThrowIfCancellationRequested(); Notice = Text["Recorded"]; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Handle(ex); }
        finally { if (!ct.IsCancellationRequested) Busy = false; }
    }
    private void Handle(Exception ex)
    {
        Error = ex is FinanceApiException or TestCompanyApiException ? ex.Message : Text["LoadError"];
        if (ex is FinanceApiException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } or TestCompanyApiException { Status: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized })
        { Denied = true; Ready = false; ClearPrivate(); _ = AccessLost.InvokeAsync(); }
    }
    protected string Scoped(string path) => FinanceRoutes.WithCompanyContext(path, CompanyId) +
        (path.StartsWith("/finance/", StringComparison.Ordinal) ? "&financeSource=operational" : "");
    protected string State(string value) { var text = Text["State_" + value]; return text.ResourceNotFound ? value.Replace('_', ' ') : text; }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); lifetime.Dispose();
        if (module is not null) try { await module.DisposeAsync(); } catch (JSDisconnectedException) { }
    }
}
