using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Contracts.Products;

namespace VirtualCompany.Web.Pages.Products;

public partial class CatalogFileImportPanel
{
    [Parameter, EditorRequired] public Guid CompanyId { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter] public EventCallback<CatalogFileImportResult> OnCommitted { get; set; }

    private static readonly string[] MappingFields =
    [
        "productCode", "offeringCode", "name", "productType", "description", "unit",
        "priceType", "amount", "currency", "taxBasis", "artworkUrl"
    ];

    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, int> overrides = new(StringComparer.Ordinal);
    private ElementReference heading;
    private IBrowserFile? file;
    private IReadOnlyList<string> sheets = [];
    private IReadOnlyList<CatalogFileImportColumn> columns = [];
    private IReadOnlyDictionary<string, int> suggestedMapping = new Dictionary<string, int>();
    private CatalogFileImportPreview? preview;
    private CatalogFileImportOptions? previewOptions;
    private string preset = "generic";
    private string numberCulture = "";
    private string? sheet;
    private string currency = "";
    private string taxBasis = "";
    private string? error;
    private bool needsPreview;
    private bool Busy;
    private bool committing;

    private int ChangedCount => preview?.Rows.Count(row => row.Action is "new" or "update") ?? 0;
    private int UnchangedCount => preview?.Rows.Count(row => row.Action == "unchanged") ?? 0;
    private int BlockedCount => preview?.Rows.Count(row => row.Action == "blocked") ?? 0;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        try { await heading.FocusAsync(); }
        catch (JSDisconnectedException) { }
    }

    private void ChangeFile(InputFileChangeEventArgs args)
    {
        InvalidatePreview();
        sheets = [];
        sheet = null;
        ClearMapping();
        file = null;
        needsPreview = false;
        if (args.FileCount != 1)
        {
            error = Text["ImportIssueInvalidFile"];
            return;
        }

        var selectedFile = args.File;
        var extension = Path.GetExtension(selectedFile.Name);
        if (!extension.Equals(".csv", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            error = Text["ImportIssueInvalidFile"];
        else if (selectedFile.Size > CatalogFileImportLimits.FileBytes)
            error = Text["ImportIssueFileTooLarge"];
        else if (selectedFile.Size == 0)
            error = Text["ImportIssueEmptyFile"];
        else
            file = selectedFile;
    }

    private void ChangePreset()
    {
        ClearMapping();
        InvalidatePreview();
    }

    private void ChangeSheet()
    {
        ClearMapping();
        InvalidatePreview();
    }

    private void ClearMapping()
    {
        columns = [];
        suggestedMapping = new Dictionary<string, int>();
        overrides.Clear();
    }

    private int MappingValue(string field) =>
        overrides.GetValueOrDefault(field, suggestedMapping.GetValueOrDefault(field, -1));

    private void ChangeMapping(string field, int column)
    {
        overrides[field] = column;
        InvalidatePreview();
    }

    private void InvalidatePreview()
    {
        needsPreview = needsPreview || preview is not null;
        preview = null;
        previewOptions = null;
        error = null;
    }

    private async Task PreviewAsync()
    {
        if (file is not { } selected || Busy) return;
        InvalidatePreview();
        var currencyCode = currency.Trim().ToUpperInvariant();
        if (currencyCode.Length != 0 && (currencyCode.Length != 3 || !currencyCode.All(char.IsAsciiLetter)))
        {
            error = Text["ImportCurrencyInvalid"];
            return;
        }

        var options = new CatalogFileImportOptions(preset, sheet, numberCulture.Length == 0 ? null : numberCulture,
            currencyCode.Length == 0 ? null : currencyCode, taxBasis.Length == 0 ? null : taxBasis,
            overrides.Count == 0 ? null : new Dictionary<string, int>(overrides));

        await RunAsync(async ct =>
        {
            await using var stream = selected.OpenReadStream(CatalogFileImportLimits.FileBytes, ct);
            var result = await Api.PreviewFileImportAsync(CompanyId, stream, selected.Name, options, ct);
            if (ct.IsCancellationRequested) return;
            preview = result;
            previewOptions = options;
            needsPreview = false;
            sheets = result.Sheets;
            sheet = result.Sheet;
            columns = result.Columns;
            suggestedMapping = result.Mapping;
        });
    }

    private async Task CommitAsync()
    {
        if (file is not { } selected || preview is not { PreviewToken: { } token } ||
            previewOptions is not { } options || ChangedCount == 0 || Busy) return;

        committing = true;
        await RunAsync(async ct =>
        {
            await using var stream = selected.OpenReadStream(CatalogFileImportLimits.FileBytes, ct);
            var result = await Api.CommitFileImportAsync(CompanyId, stream, selected.Name, options, token, ct);
            if (ct.IsCancellationRequested) return;
            InvalidatePreview();
            await OnCommitted.InvokeAsync(result);
        });
        committing = false;
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        var ct = lifetime.Token;
        Busy = true;
        error = null;
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or
                                      InvalidOperationException or OperationCanceledException or JSException)
        {
            if (ct.IsCancellationRequested) return;
            if (committing) InvalidatePreview();
            error = ex switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => Text["AccessDenied"],
                HttpRequestException { StatusCode: HttpStatusCode.Conflict } => Text["ImportConflict"],
                HttpRequestException { StatusCode: HttpStatusCode.RequestEntityTooLarge } => Text["ImportIssueFileTooLarge"],
                HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity } => Text["ImportIssueInvalidFile"],
                _ => Text[committing ? "ImportSaveFailed" : "ImportReadFailed"]
            };
        }
        finally { Busy = false; }
    }

    private string FieldLabel(string? field) => Text[field switch
    {
        "productCode" => "ProductCode",
        "offeringCode" => "OfferingCode",
        "name" => "ProductName",
        "productType" => "Type",
        "description" => "Description",
        "unit" => "Unit",
        "priceType" => "PriceType",
        "amount" => "Price",
        "currency" => "ImportCurrencyColumn",
        "taxBasis" => "ImportTaxColumn",
        "artworkUrl" => "ArtworkUrl",
        _ => "ImportColumnValue"
    }];

    private string IssueText(CatalogFileImportIssue issue) => Text[issue.Code switch
    {
        "invalid_file" => "ImportIssueInvalidFile",
        "empty_file" => "ImportIssueEmptyFile",
        "file_too_large" => "ImportIssueFileTooLarge",
        "too_many_rows" => "ImportIssueTooManyRows",
        "too_many_columns" => "ImportIssueTooManyColumns",
        "invalid_sheet" => "ImportIssueSheet",
        "invalid_mapping" => "ImportIssueMapping",
        "invalid_options" => "ImportIssueSettings",
        "missing_columns" => "ImportIssueColumns",
        "required" => "ImportIssueRequired",
        "invalid_value" => "ImportIssueValue",
        "invalid_price" => "ImportIssuePrice",
        "ambiguous_number_format" => "ImportIssueNumberFormatAmbiguous",
        "mixed_number_format" => "ImportIssueNumberFormatMixed",
        "invalid_artwork" => "ImportIssueArtwork",
        "missing_price_settings" => "ImportIssuePriceSettings",
        "duplicate_code" => "ImportIssueDuplicate",
        "unsupported_type" => "ImportIssueType",
        "ambiguous_source" => "ImportIssueSource",
        "catalog_conflict" => "ImportIssueCatalogConflict",
        "pending_review" => "ImportIssuePending",
        "existing_draft" => "ImportIssueDraft",
        "retired_offering" => "ImportIssueRetired",
        "replaces_draft" => "ImportNoticeDraftReplacement",
        _ => "ImportIssueUnknown"
    }, FieldLabel(issue.Field)];

    private string ActionLabel(string action) => Text[action switch
    {
        "new" => "ImportNewDraft",
        "update" => "ImportUpdateDraft",
        "unchanged" => "ImportUnchanged",
        _ => "ImportBlocked"
    }];

    private string Price(CatalogFileImportRow row) => row.PriceType switch
    {
        "free" => Text["Free"],
        "quote" => Text["Quote"],
        _ when row.Amount is { } amount && row.Currency is { } code => LocalMoney.Format(amount, code),
        _ => "—"
    };

    private string TaxBasis(string? basis) => basis switch
    {
        "exclusive" => Text["Exclusive"],
        "inclusive" => Text["Inclusive"],
        _ => ""
    };

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
