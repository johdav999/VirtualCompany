using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Contracts.Companies;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages;

public partial class TestCompanyControls
{
    [Parameter, SupplyParameterFromQuery(Name = "companyId")] public Guid? CompanyId { get; set; }
    [Parameter, SupplyParameterFromQuery(Name = "runId")] public Guid? RunId { get; set; }
    private CurrentUserContextViewModel? user;
    private TestCompanyProfileDto? profile;
    private TestCompanyPolicyDto? policy;
    private IReadOnlyList<TestCompanyRunDto> runs = [];
    private IReadOnlyList<TestCompanyTemplateDto> templates = [];
    private string templateVersion = "fictional-services/1";
    private TestCompanyRunDto? selectedRun;
    private bool loading, busy, denied, storageReady, recovering;
    private string? error, notice, populationError, populationNotice, mutationKind;
    private string name = "", recipients = "", size = "small";
    private bool confirmed, send, draft, additional;
    private int seed = 73;
    private DateOnly start = new(DateTime.UtcNow.Year, 1, 1), end = DateOnly.FromDateTime(DateTime.UtcNow);
    private HashSet<Guid> selectedConnections = [];
    private CreateTestCompanyRequest? pendingCreation;
    private PopulateTestCompanyRequest? pendingPopulation;
    private IJSObjectReference? module;
    private CancellationTokenSource lifetime = new();
    private Guid? loadedCompany;
    private Guid? cleanupUser;
    private bool CreationRoute => new Uri(Navigation.Uri).AbsolutePath == "/test-companies/new";

    protected override async Task OnParametersSetAsync()
    {
        if (loadedCompany == CompanyId && user is not null && !CreationRoute)
        { selectedRun = runs.FirstOrDefault(x => x.Id == RunId) ?? selectedRun; return; }
        await RefreshAsync();
    }
    private async Task RefreshAsync()
    {
        lifetime.Cancel(); lifetime.Dispose(); lifetime = new(); var ct = lifetime.Token;
        busy = false; mutationKind = null;
        var id = CompanyId; loadedCompany = id; loading = true; error = notice = populationError = populationNotice = null; denied = false;
        additional = false;
        profile = null; policy = null; selectedRun = null; runs = []; templates = []; user = null; storageReady = false;
        pendingCreation = null; pendingPopulation = null;
        try
        {
            var context = await Onboarding.GetCurrentUserContextAsync(id, ct);
            if (ct.IsCancellationRequested) return;
            user = context ?? throw new TestCompanyApiException(CommonText["TestAccessDenied"], HttpStatusCode.Unauthorized);
            cleanupUser = user.User.Id;
            if (CreationRoute) return;
            if (id is null && context.ActiveCompany is { } active)
            { Navigation.NavigateTo($"/settings/test-company?companyId={active.CompanyId:D}", replace: true); return; }
            var member = context.Memberships.SingleOrDefault(x => x.CompanyId == id && x.Status == "active");
            if (id is null || member is null || member.MembershipRole != "owner" || !member.IsTestCompany)
            { denied = true; return; }
            var loadedProfile = await Api.ProfileAsync(id.Value, ct);
            var loadedPolicy = await Api.PolicyAsync(id.Value, ct);
            var loadedRuns = await Api.RunsAsync(id.Value, ct);
            var loadedTemplates = await Api.TemplatesAsync(id.Value, ct);
            if (ct.IsCancellationRequested) return;
            profile = loadedProfile; policy = loadedPolicy; runs = loadedRuns; templates = loadedTemplates;
            selectedRun = runs.FirstOrDefault(x => x.Id == RunId) ?? runs.FirstOrDefault();
            if (RunId.HasValue && selectedRun?.Id != RunId) selectedRun = await Api.RunAsync(id.Value, RunId.Value, ct);
            LoadPolicyFields();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Handle(ex); }
        finally { if (!ct.IsCancellationRequested) loading = false; }
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (loading || user is null || denied || storageReady || recovering) return;
        recovering = true; var ct = lifetime.Token; var company = CompanyId; var actor = user.User.Id;
        try
        {
            module ??= await JS.InvokeAsync<IJSObjectReference>("import", "./js/test-company-controls.js");
            var retainedCreation = await module.InvokeAsync<CreateTestCompanyRequest?>("read", actor, null, "creation");
            ct.ThrowIfCancellationRequested(); pendingCreation = retainedCreation;
            if (pendingCreation is not null) { name = pendingCreation.Name; confirmed = pendingCreation.ConfirmSyntheticDataOnly; }
            if (company is Guid id)
            {
                var retainedPopulation = await module.InvokeAsync<PopulateTestCompanyRequest?>("read", actor, id, "population");
                ct.ThrowIfCancellationRequested(); pendingPopulation = retainedPopulation;
                if (pendingPopulation is { } p) { seed = p.Seed; size = p.Size; start = p.StartDate; end = p.EndDate; additional = p.AdditionalPopulation; templateVersion = p.TemplateVersion; }
            }
            storageReady = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (JSException) { if (!ct.IsCancellationRequested) error = CommonText["TestStorageUnavailable"]; }
        finally { recovering = false; if (!ct.IsCancellationRequested) StateHasChanged(); }
    }
    private void LoadPolicyFields()
    {
        send = policy!.PermittedActions.Contains(TestCompanyEmailActions.Send); draft = policy.PermittedActions.Contains(TestCompanyEmailActions.Draft);
        recipients = string.Join(Environment.NewLine, policy.ApprovedRecipients);
        selectedConnections = policy.ApprovedConnections.Select(x => x.ConnectionId).ToHashSet();
    }
    private async Task CreateAsync()
    {
        if (!confirmed || string.IsNullOrWhiteSpace(name)) { error = CommonText["TestCreationValidation"]; return; }
        await MutateAsync(async ct =>
        {
            pendingCreation ??= new(Guid.NewGuid().ToString("N"), name.Trim(), true, ExplicitNewCompany: true);
            await module!.InvokeVoidAsync("save", user!.User.Id, null, "creation", pendingCreation);
            var created = await Api.CreateAsync(pendingCreation, ct);
            ct.ThrowIfCancellationRequested();
            await Onboarding.SelectCompanyAsync(created.CompanyId, ct);
            await module.InvokeVoidAsync("clear", user.User.Id, null, "creation");
            Navigation.NavigateTo($"/settings/test-company?companyId={created.CompanyId:D}", forceLoad: true);
        }, "creation");
    }
    private async Task SavePolicyAsync()
    {
        if (policy is null || CompanyId is not Guid id) return;
        await MutateAsync(async ct =>
        {
            List<string> actions = []; if (send) actions.Add(TestCompanyEmailActions.Send); if (draft) actions.Add(TestCompanyEmailActions.Draft);
            var saved = await Api.SavePolicyAsync(id, new(policy.Revision, actions,
                recipients.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), selectedConnections.ToArray()), ct);
            ct.ThrowIfCancellationRequested();
            policy = saved; LoadPolicyFields(); notice = CommonText["TestPolicySaved"];
        });
    }
    private async Task PopulateAsync()
    {
        if (CompanyId is not Guid id || profile is null) return;
        await MutateAsync(async ct =>
        {
            pendingPopulation ??= new(Guid.NewGuid().ToString("N"), seed, size, start, end, templateVersion, additional);
            await module!.InvokeVoidAsync("save", user!.User.Id, id, "population", pendingPopulation);
            var run = await Api.PopulateAsync(id, pendingPopulation, ct);
            ct.ThrowIfCancellationRequested();
            await module.InvokeVoidAsync("clear", user.User.Id, id, "population"); pendingPopulation = null;
            var refreshed = await Api.RunsAsync(id, ct); ct.ThrowIfCancellationRequested();
            runs = refreshed; selectedRun = run; populationNotice = CommonText["TestPopulationQueued"];
            SelectRun(run);
        }, "population");
    }
    private async Task MutateAsync(Func<CancellationToken, Task> action, string? kind = null)
    {
        if (busy || denied || loading || user is null) return;
        var ct = lifetime.Token; busy = true; mutationKind = kind; error = notice = populationError = populationNotice = null;
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            Handle(ex);
            if (kind is not null && ex is TestCompanyApiException { Status: HttpStatusCode.BadRequest or HttpStatusCode.Conflict })
            {
                await module!.InvokeVoidAsync("clear", user.User.Id, kind == "creation" ? null : CompanyId, kind);
                if (kind == "creation") pendingCreation = null;
                else { pendingPopulation = null; if (runs.Count == 0) additional = false; }
            }
            if (kind == "population" && !denied) { populationError = error; error = null; }
        }
        finally { if (!ct.IsCancellationRequested) { busy = false; mutationKind = null; } }
    }
    private void Handle(Exception ex)
    {
        error = ex is TestCompanyApiException or OnboardingApiException ? ex.Message : CommonText["TestLoadError"];
        if (ex is TestCompanyApiException { Status: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } or OnboardingApiException { StatusCode: 401 or 403 })
        { denied = true; profile = null; policy = null; selectedRun = null; runs = []; templates = []; pendingPopulation = null; pendingCreation = null; recipients = ""; selectedConnections.Clear(); }
    }
    private void ToggleConnection(Guid id, ChangeEventArgs e) { if (e.Value is true) selectedConnections.Add(id); else selectedConnections.Remove(id); }
    private void SelectRun(TestCompanyRunDto run) { selectedRun = run; Navigation.NavigateTo($"/settings/test-company?companyId={run.CompanyId:D}&runId={run.Id:D}", replace: true); }
    private string Scoped(string path) => FinanceRoutes.WithCompanyContext(path, CompanyId!.Value) +
        (path.StartsWith("/finance/", StringComparison.Ordinal) ? "&financeSource=operational" : "");
    private string StatusName(string status) => CommonText["TestStatus_" + status];
    private string StepName(string key) => CommonText["TestStep_" + key];
    private string WaitingName(string key) => CommonText["TestWait_" + key];
    private string RecordName(string key) => CommonText["TestRecord_" + key];
    private string ProviderName(string key) => key switch { "google" or "gmail" => "Google Workspace", "microsoft" or "microsoft365" or "microsoft_365" => "Microsoft 365", _ => CommonText["TestStandardMailbox"] };
    private string? RecordLink(TestCompanyRunRecordDto r) => !r.Available ? null : r.RecordType switch
    {
        "finance_invoice" => Scoped($"/finance/invoices/{r.RecordId:D}"), "finance_bill" => Scoped($"/finance/bills/{r.RecordId:D}"),
        "finance_transaction" => Scoped($"/finance/transactions/{r.RecordId:D}"), "finance_account" => Scoped("/finance/accounting/accounts"),
        "fiscal_period" => Scoped("/finance/accounting/periods"), "accounting_configuration" or "company_statutory_profile" => Scoped("/finance/accounting/setup"),
        "company_knowledge_document" => Scoped($"/company-documents/{r.RecordId:D}"), "customer_billing_profile" => Scoped("/finance/counterparties"),
        "finance_counterparty" => Scoped("/finance/counterparties") + $"&counterpartyId={r.RecordId:D}", "finance_balance" => Scoped(FinanceRoutes.Balances), _ => null
    };
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); lifetime.Dispose();
        if (module is not null) try { await module.DisposeAsync(); } catch (JSDisconnectedException) { }
    }
}
