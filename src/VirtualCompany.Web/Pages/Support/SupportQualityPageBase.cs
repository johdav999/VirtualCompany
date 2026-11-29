using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Localization.Support;
using Microsoft.JSInterop;
using VirtualCompany.Web.Services;
namespace VirtualCompany.Web.Pages.Support;

public abstract class SupportQualityPageBase:SupportPageBase,IDisposable
{
    [Inject]protected SupportQualityApiClient Quality{get;set;}=null!;
    [Inject]protected IJSRuntime JS{get;set;}=null!;
    [Inject] protected IStringLocalizer<SupportResources> QualityText { get; set; } = null!;
    [Inject] private INumberFormatter QualityNumber { get; set; } = null!;
    [SupplyParameterFromQuery]public int? Year{get;set;}
    [SupplyParameterFromQuery]public int? Month{get;set;}
    [SupplyParameterFromQuery]public string? Category{get;set;}
    protected SupportQualityReport? Report;
    protected bool Busy;
    protected string? Error;
    protected CancellationTokenSource Reads=new();
    private bool disposed;
    protected Guid Company=>ResolvedCompanyId??Guid.Empty;
    protected SupportQualityQuery Query()=>new(Year??DateTime.UtcNow.Year,Month??DateTime.UtcNow.Month,string.IsNullOrWhiteSpace(Category)?null:Category);
    protected string QualityPath(string kind)=>BuildPath($"/support/reports/{kind}?{SupportQualityApiClient.Parameters(Query())}");
    protected string ContextLink(string path)=>RecordPath(path);
    protected override async Task OnParametersSetAsync()=>await Reload();
    protected virtual async Task Read(CancellationToken ct){var value=await Quality.Report(Company,Query(),ct);if(!ct.IsCancellationRequested)Report=value;}
    protected virtual void Clear(){Report=null;}
    protected async Task Reload()
    {
        Reads.Cancel();Reads.Dispose();Reads=new();var token=Reads.Token;Clear();Busy=true;Error=null;
        try{if(await ResolveCompanyAsync(token)&&!token.IsCancellationRequested)await Read(token);}
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)when(ex is TodayWorkspaceAccessException or InvalidOperationException or InvalidDataException or ArgumentException or OnboardingApiException or HttpRequestException){if(!token.IsCancellationRequested){Clear();Error=ex is TodayWorkspaceAccessException?QualityText["QualityAccessRequired"].Value:ex.Message;}}
        finally{if(!token.IsCancellationRequested)Busy=false;}
    }
    protected async Task Run(Func<CancellationToken,Task> action)
    {
        if(Busy)return;Busy=true;Error=null;var token=Reads.Token;
        try{await action(token);}
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)when(ex is TodayWorkspaceAccessException or InvalidOperationException or InvalidDataException or ArgumentException or HttpRequestException or JSException){if(!token.IsCancellationRequested){if(ex is TodayWorkspaceAccessException)Clear();Error=ex is TodayWorkspaceAccessException?QualityText["QualityReloadAuthorized"].Value:ex is JSException?QualityText["QualityDownloadFailed"].Value:ex.Message;}}
        finally{if(!token.IsCancellationRequested)Busy=false;}
    }
    protected async Task Download(SupportQualityExport e,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var module=await JS.InvokeAsync<IJSObjectReference>("import",ct,"./js/reportDownload.js");
        ct.ThrowIfCancellationRequested();
        await module.InvokeVoidAsync("downloadReport",ct,e.FileName,e.Content);
    }
    protected string Number(decimal? value) => value.HasValue ? QualityNumber.Decimal(value.Value, 2) : QualityText["QualityUnavailable"];
    protected string Date(DateTime? value) => value.HasValue ? value.Value.ToString("yyyy-MM-dd HH:mm") + " UTC" : QualityText["QualityUnavailable"];
    public void Dispose(){if(disposed)return;disposed=true;Reads.Cancel();Reads.Dispose();GC.SuppressFinalize(this);}
}
