using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Contracts.Products;
using VirtualCompany.Web.Localization.Formatting;
using VirtualCompany.Web.Localization.Products;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Products;

public partial class ProductsCatalog : IDisposable
{
    [Inject] private ProductsApiClient Api { get; set; } = null!;
    [Inject] private OnboardingApiClient Onboarding { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IStringLocalizer<ProductsResources> Text { get; set; } = null!;
    [Inject] private IStringLocalizer<ProductPlanningResources> PlanningText { get; set; } = null!;
    [Inject] private ICompanyPresentationContext Presentation { get; set; } = null!;

    [SupplyParameterFromQuery] public Guid? CompanyId { get; set; }
    [SupplyParameterFromQuery] public Guid? RevisionId { get; set; }
    [SupplyParameterFromQuery] public Guid? ProductId { get; set; }
    [SupplyParameterFromQuery(Name = "view")] public string? View { get; set; }

    private CancellationTokenSource? session;
    private Guid? requestedCompany;
    private Guid Company;
    private CatalogDto? Catalog;
    private OfferingRevisionDto? Selected;
    private IReadOnlyList<CatalogImportDto>? Imports;
    private DraftEditor? Editor;
    private Guid? ConfirmRetire;
    private bool Loading;
    private bool Busy;
    private bool ShowImports;
    private bool DocumentImportLoading;
    private string? DocumentImportError;
    private bool LockProductCode;
    private bool EditingProductFields;
    private bool focusEditor;
    private ElementReference productNameInput;
    private string EditorTitle = "NewProduct";
    private string Search = "";
    private string? Notice;
    private string? Error;
    private static readonly string[] Channels = ["website", "email", "social", "sales"];
    private CatalogCampaignDto[] Campaigns => (Catalog?.LiveCampaigns ?? [])
        .Where(x => x.RevisionId == Selected?.RevisionId).ToArray();

    private OfferingRevisionDto? Product => Selected;
    private OfferingRevisionDto? Latest => History.FirstOrDefault();
    private string WorkspaceView => ShowImports || Editor is not null ? "catalog" : View switch
    {
        "plan" => "plan",
        "catalog" => "catalog",
        _ => RevisionId.HasValue ? "catalog" : "overview"
    };

    private string WorkspaceHref(string view) => Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
    {
        ["companyId"] = Company,
        ["revisionId"] = view == "catalog" ? Selected?.RevisionId : null,
        ["view"] = view == "overview" ? null : view
    });

    private IEnumerable<OfferingRevisionDto> Products => (Catalog?.Revisions ?? [])
        .GroupBy(x => x.ProductId)
        .Select(ProductTile)
        .Where(x => x.ProductName.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase)
            || x.ProductCode.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase))
        .OrderBy(x => x.ProductName, StringComparer.CurrentCultureIgnoreCase);

    private IEnumerable<OfferingRevisionDto> CurrentOffers => (Catalog?.Revisions ?? [])
        .Where(x => x.ProductId == Selected?.ProductId)
        .GroupBy(x => x.OfferingId)
        .Select(x => x.OrderByDescending(y => y.IsAvailable).ThenByDescending(y => y.Revision).First())
        .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);

    private IEnumerable<OfferingRevisionDto> History => (Catalog?.Revisions ?? [])
        .Where(x => x.OfferingId == Selected?.OfferingId)
        .OrderByDescending(x => x.Revision);

    protected override Task OnParametersSetAsync()
    {
        if (session is null || (requestedCompany != CompanyId && CompanyId != Company))
            return ReloadAsync();

        SelectRevision(RevisionId);
        return Task.CompletedTask;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!focusEditor || Editor is null) return;
        focusEditor = false;
        try { await productNameInput.FocusAsync(); }
        catch (JSDisconnectedException) { }
    }

    private async Task ReloadAsync()
    {
        session?.Cancel();
        session?.Dispose();
        session = new CancellationTokenSource();
        var ct = session.Token;
        requestedCompany = CompanyId;
        Company = Guid.Empty;
        Catalog = null;
        Selected = null;
        Editor = null;
        Imports = null;
        DocumentImportLoading = false;
        DocumentImportError = null;
        ConfirmRetire = null;
        Error = Notice = null;
        Search = "";
        ShowImports = Busy = false;
        Loading = true;
        try
        {
            var company = CompanyId;
            if (company is null)
            {
                var user = await Onboarding.GetCurrentUserContextAsync(null, ct);
                company = user?.ActiveCompany?.CompanyId
                    ?? user?.Memberships.FirstOrDefault(x => x.CompanyId != Guid.Empty)?.CompanyId;
            }
            if (ct.IsCancellationRequested) return;
            if (company is not Guid id || id == Guid.Empty)
            {
                Error = Text["ChooseCompany"];
                return;
            }

            Company = id;
            var catalog = await Api.GetCatalogAsync(id, ct);
            if (ct.IsCancellationRequested) return;
            Catalog = catalog;
            SelectRevision(RevisionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (Expected(ex))
        {
            if (!ct.IsCancellationRequested) Error = ErrorMessage(ex);
        }
        finally
        {
            if (!ct.IsCancellationRequested) Loading = false;
        }
    }

    private void SelectRevision(Guid? revision)
    {
        if (Catalog is null) return;
        Selected = Catalog.Revisions.FirstOrDefault(x => x.RevisionId == revision) ?? Products.FirstOrDefault();
        if (revision.HasValue && Selected?.RevisionId != revision) Error = Text["RevisionUnavailable"];
    }

    private void Select(OfferingRevisionDto revision)
    {
        Error = null;
        Selected = revision;
        ConfirmRetire = null;
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["companyId"] = Company,
            ["revisionId"] = revision.RevisionId
        }), replace: true);
    }

    private static OfferingRevisionDto ProductTile(IEnumerable<OfferingRevisionDto> revisions) =>
        revisions.OrderByDescending(x => x.IsAvailable).ThenByDescending(x => x.Status == "approved")
            .ThenByDescending(x => x.Revision).First();

    private void NewProduct() => OpenEditor(new DraftEditor(), "NewProduct", lockProduct: false);
    private void NewOffering(OfferingRevisionDto product) => OpenEditor(DraftEditor.From(product, newOffering: true), "NewOffer", lockProduct: true);
    private void Revise(OfferingRevisionDto revision) => OpenEditor(DraftEditor.From(revision, newOffering: false),
        revision.Status == "draft" ? "ReviseDraft" : "NewVersion", lockProduct: true);

    private void EditProductDetails()
    {
        if (Catalog?.CanManage != true || Busy || Latest is not { } latest || latest.Status == "review") return;
        OpenEditor(DraftEditor.From(latest, newOffering: false), "EditProductDetails", lockProduct: true,
            productFieldsOnly: true);
    }

    private void OpenEditor(DraftEditor editor, string title, bool lockProduct, bool productFieldsOnly = false)
    {
        Editor = editor;
        EditorTitle = title;
        LockProductCode = lockProduct;
        EditingProductFields = productFieldsOnly;
        focusEditor = true;
        ShowImports = false;
        Error = null;
    }

    private void CloseEditor() => Editor = null;
    private void CloseImports() => ShowImports = false;
    private void CloseCatalogPanels()
    {
        CloseEditor();
        CloseImports();
        CancelRetire();
    }
    private void CancelRetire() => ConfirmRetire = null;

    private async Task OpenImportsAsync()
    {
        if (Company == Guid.Empty || session is null || DocumentImportLoading) return;
        var ct = session.Token;
        ShowImports = true;
        Editor = null;
        Error = Notice = null;
        DocumentImportLoading = true;
        DocumentImportError = null;
        try
        {
            var imports = await Api.GetImportsAsync(Company, ct);
            if (!ct.IsCancellationRequested) Imports = imports;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (Expected(ex))
        {
            if (!ct.IsCancellationRequested) DocumentImportError = Text["ImportDocumentsUnavailable"];
        }
        finally
        {
            if (!ct.IsCancellationRequested) DocumentImportLoading = false;
        }
    }

    private async Task OnFileCommittedAsync(CatalogFileImportResult result)
    {
        if (Company == Guid.Empty || session is null) return;
        var ct = session.Token;
        ShowImports = false;
        Search = "";
        Notice = Text["ImportSaved", result.Created, result.Unchanged];
        try
        {
            var catalog = await Api.GetCatalogAsync(Company, ct);
            if (ct.IsCancellationRequested) return;
            Catalog = catalog;
            var firstDraftId = result.RevisionIds.FirstOrDefault(id =>
                catalog.Revisions.Any(row => row.RevisionId == id && row.Status == "draft"));
            if (catalog.Revisions.FirstOrDefault(row => row.RevisionId == firstDraftId) is { } draft)
                Select(draft);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (Expected(ex))
        {
            if (!ct.IsCancellationRequested) Error = Text["ImportRefreshFailed"];
        }
    }

    private void OpenImport(CatalogImportDto source) => OpenEditor(new DraftEditor
    {
        ProductCode = source.ProductCode,
        ProductName = source.Title,
        Description = source.Preview,
        SourceDocumentId = source.DocumentId
    }, "ReviewDraft", lockProduct: true);

    private Task SaveAsync()
    {
        if (Editor is null) return Task.CompletedTask;
        var request = Editor.ToRequest(Presentation.CurrencyCode);
        return CommandAsync(async (company, ct) =>
        {
            var saved = await Api.SaveDraftAsync(company, request, ct);
            if (ct.IsCancellationRequested) return;
            Editor = null;
            await RefreshAfterCommandAsync(company, saved.RevisionId, "DraftSaved", ct);
        });
    }

    private Task SubmitAsync(OfferingRevisionDto revision) => CommandAsync(async (company, ct) =>
    {
        await Api.SubmitAsync(company, revision.RevisionId, ct);
        await RefreshAfterCommandAsync(company, revision.RevisionId, "ReviewRequested", ct);
    });

    private Task RetireAsync(OfferingRevisionDto revision) => CommandAsync(async (company, ct) =>
    {
        await Api.RetireAsync(company, revision.RevisionId, ct);
        await RefreshAfterCommandAsync(company, revision.RevisionId, "Retired", ct);
    });

    private async Task RefreshAfterCommandAsync(Guid company, Guid revision, string message, CancellationToken ct)
    {
        var catalog = await Api.GetCatalogAsync(company, ct);
        if (ct.IsCancellationRequested) return;
        Catalog = catalog;
        Notice = Text[message];
        if (catalog.Revisions.FirstOrDefault(x => x.RevisionId == revision) is { } selected)
            Select(selected);
    }

    private async Task CommandAsync(Func<Guid, CancellationToken, Task> action)
    {
        if (Busy || Company == Guid.Empty || session is null) return;
        var ct = session.Token;
        Busy = true;
        Error = Notice = null;
        try { await action(Company, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (Expected(ex))
        {
            if (!ct.IsCancellationRequested) Error = ErrorMessage(ex);
        }
        finally
        {
            if (!ct.IsCancellationRequested) Busy = false;
        }
    }

    private static bool Expected(Exception exception) => exception is HttpRequestException or
        JsonException or IOException or InvalidOperationException or OperationCanceledException or OnboardingApiException;

    private string ErrorMessage(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } => Text["AccessDenied"],
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity } => Text["Invalid"],
        HttpRequestException { StatusCode: HttpStatusCode.Conflict } => Text["Conflict"],
        _ => Text["UnavailableError"]
    };

    private string Status(OfferingRevisionDto offer) => Text[offer.Status switch
    {
        "draft" => "Draft",
        "review" => "InReview",
        "approved" => "Approved",
        "retired" => "Retired",
        "superseded" => "Superseded",
        _ => "UnknownStatus"
    }];

    private string Price(OfferingRevisionDto offer) => offer.PriceType switch
    {
        "free" => Text["Free"],
        "quote" => Text["Quote"],
        _ when offer.Amount.HasValue && offer.Currency is not null => LocalMoney.Format(offer.Amount.Value, offer.Currency),
        _ => Text["NoPrice"]
    };

    private string OfferPrice(OfferingRevisionDto offer) => $"{Price(offer)} {TaxBasis(offer)}".TrimEnd();

    private string TaxBasis(OfferingRevisionDto offer) => offer.TaxBasis switch
    {
        "exclusive" => Text["Exclusive"],
        "inclusive" => Text["Inclusive"],
        _ => ""
    };

    private string ChannelName(string? channel) => channel switch
    {
        null or "" => Text["AllChannels"],
        "website" => Text["WebsiteChannel"],
        "email" => Text["EmailChannel"],
        "social" => Text["SocialChannel"],
        "sales" => Text["SalesChannel"],
        _ => channel
    };

    private static string? Artwork(OfferingRevisionDto offer) =>
        Uri.TryCreate(offer.ArtworkUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;

    public void Dispose()
    {
        session?.Cancel();
        session?.Dispose();
    }

    private sealed class DraftEditor
    {
        public string ProductCode { get; set; } = "";
        public string ProductName { get; set; } = "";
        public string ProductType { get; set; } = "product";
        public string Description { get; set; } = "";
        public string Capabilities { get; set; } = "";
        public string Limitations { get; set; } = "";
        public string? ArtworkUrl { get; set; }
        public string OfferingCode { get; set; } = "";
        public string Name { get; set; } = "";
        public string Summary { get; set; } = "";
        public string Conditions { get; set; } = "";
        public string Unit { get; set; } = "";
        public string PriceType { get; set; } = "free";
        public decimal? Amount { get; set; }
        public string? Currency { get; set; }
        public string TaxBasis { get; set; } = "exclusive";
        public string? Market { get; set; }
        public string? Channel { get; set; }
        public DateTime? ValidFrom { get; set; }
        public DateTime? ValidTo { get; set; }
        public Guid? PreviousRevisionId { get; set; }
        public Guid? SourceDocumentId { get; set; }

        public SaveCatalogDraftRequest ToRequest(string? companyCurrency)
        {
            var fixedPrice = PriceType == "fixed";
            return new(ProductCode, ProductName, ProductType, Description, Capabilities, Limitations, ArtworkUrl,
                OfferingCode, Name, Summary, Conditions, Unit, PriceType, fixedPrice ? Amount : null,
                fixedPrice ? Currency?.ToUpperInvariant() ?? companyCurrency : null, fixedPrice ? TaxBasis : null,
                Market, Channel, AsUtc(ValidFrom), AsUtc(ValidTo), PreviousRevisionId, SourceDocumentId);
        }

        public static DraftEditor From(OfferingRevisionDto x, bool newOffering) => new()
        {
            ProductCode = x.ProductCode,
            ProductName = x.ProductName,
            ProductType = x.ProductType,
            Description = x.Description,
            Capabilities = x.Capabilities,
            Limitations = x.Limitations,
            ArtworkUrl = x.ArtworkUrl,
            OfferingCode = newOffering ? "" : x.OfferingCode,
            Name = newOffering ? "" : x.Name,
            Unit = newOffering ? "" : x.Unit,
            PriceType = newOffering ? "free" : x.PriceType,
            Amount = newOffering ? null : x.Amount,
            Currency = x.Currency,
            TaxBasis = x.TaxBasis ?? "exclusive",
            Summary = newOffering ? "" : x.Summary,
            Conditions = newOffering ? "" : x.Conditions,
            Market = newOffering ? null : x.Market,
            Channel = newOffering ? null : x.Channel,
            ValidFrom = newOffering ? null : x.ValidFromUtc,
            ValidTo = newOffering ? null : x.ValidToUtc,
            PreviousRevisionId = newOffering ? null : x.RevisionId,
            SourceDocumentId = x.SourceDocumentId
        };

        private static DateTime? AsUtc(DateTime? value) => value.HasValue
            ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
            : null;
    }
}
