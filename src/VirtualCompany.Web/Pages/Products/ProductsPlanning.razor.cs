using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VirtualCompany.Shared.Contracts.Products;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Pages.Products;

public partial class ProductsPlanning : IDisposable
{
    [Inject] private ProductsApiClient Api { get; set; } = null!;

    [Parameter, EditorRequired] public Guid CompanyId { get; set; }
    [Parameter, EditorRequired] public CatalogDto Catalog { get; set; } = null!;
    [Parameter, EditorRequired] public Func<OfferingRevisionDto, string> FormatPrice { get; set; } = null!;
    [Parameter] public bool ShowRoadmap { get; set; }
    [Parameter] public Guid? InitialProductId { get; set; }

    private readonly CancellationTokenSource lifetime = new();
    private Guid SelectedProduct;
    private Guid? AppliedInitialProductId;
    private IReadOnlyList<OfferingRevisionDto> Products = [];
    private IReadOnlyList<OfferingRevisionDto> Offers = [];
    private ProductPlanningDto? Planning;
    private ActionEditor? Editor;
    private string? Error;
    private string? Notice;
    private bool Loading = true;
    private bool Busy;
    private bool NeedsReload;
    private bool AddingFeedback;
    private string FeedbackSummary = "";
    private Guid? ConfirmRemove;
    private ElementReference actionTitleInput;
    private ElementReference feedbackSummaryInput;
    private bool focusEditor;
    private bool focusFeedback;

    private IReadOnlyList<FeedbackRow> Feedback => (Planning?.Feedback ?? [])
        .Where(x => x.ProductId == SelectedProduct).Select(x => new FeedbackRow(x.Id, x.Summary, x.CreatedAtUtc, null))
        .Concat((Planning?.LinkedFeedback ?? []).Where(x => x.ProductId == SelectedProduct)
            .Select(x => new FeedbackRow(x.Id, x.Summary, x.OccurredAtUtc, x)))
        .OrderByDescending(x => x.OccurredAtUtc).ThenBy(x => x.Id).ToArray();

    private string? SourceHref(LinkedProductFeedbackDto source) => source.Kind switch
    {
        ProductFeedbackSourceKind.SupportCase => $"/support/cases/{source.Id:D}?companyId={CompanyId:D}",
        ProductFeedbackSourceKind.SalesNote when source.DealId is Guid deal =>
            $"/app/sales/deals/{deal:D}?companyId={CompanyId:D}&tab=activity#feedback-source-{source.Id:D}",
        ProductFeedbackSourceKind.SalesNote when source.LeadId is Guid lead =>
            $"/app/sales/leads/{lead:D}?companyId={CompanyId:D}&feedbackId={source.Id:D}#feedback-source-{source.Id:D}",
        _ => null
    };

    private ProductRoadmapItemDto? NextAction => Planning?.Items
        .Where(x => x.ProductId == SelectedProduct && !x.IsCompleted)
        .OrderBy(x => x.Horizon).ThenByDescending(x => x.UpdatedAtUtc).ThenBy(x => x.Id).FirstOrDefault();

    protected override void OnParametersSet()
    {
        Products = Catalog.Revisions.GroupBy(x => x.ProductId)
            .Select(group => group.OrderByDescending(x => x.IsAvailable).ThenByDescending(x => x.Revision).First())
            .OrderBy(x => x.ProductName, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (AppliedInitialProductId != InitialProductId)
        {
            AppliedInitialProductId = InitialProductId;
            if (InitialProductId is Guid id && Products.Any(x => x.ProductId == id)) SelectedProduct = id;
        }
        if (!Products.Any(x => x.ProductId == SelectedProduct))
            SelectedProduct = Products.FirstOrDefault()?.ProductId ?? Guid.Empty;
        RefreshOffers();
    }

    protected override Task OnInitializedAsync() => ReloadAsync();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var input = focusEditor && Editor is not null ? actionTitleInput
            : focusFeedback && AddingFeedback && !ShowRoadmap ? feedbackSummaryInput : (ElementReference?)null;
        focusEditor = focusFeedback = false;
        if (input is not { } target) return;
        try { await target.FocusAsync(); }
        catch (JSDisconnectedException) { }
    }

    private async Task ReloadAsync()
    {
        if (Busy) return;
        var ct = lifetime.Token;
        Busy = Loading = true;
        try
        {
            Planning = await Api.GetPlanningAsync(CompanyId, ct);
            if (NeedsReload)
            {
                Editor = null;
                CloseFeedback();
                ConfirmRemove = null;
            }
            Error = null;
            NeedsReload = false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (IsTransportError(ex))
        {
            if (!ct.IsCancellationRequested && Planning is not null) Error = Text["LoadFailed"];
        }
        finally
        {
            Busy = Loading = false;
        }
    }

    private void ChangeProduct(ChangeEventArgs args)
    {
        if (!Guid.TryParse(args.Value?.ToString(), out var id) || !Products.Any(x => x.ProductId == id)) return;
        SelectedProduct = id;
        CloseFeedback();
        CloseEditor();
        ConfirmRemove = null;
        Notice = null;
        RefreshOffers();
    }

    private void RefreshOffers() => Offers = Catalog.Revisions
        .Where(x => x.ProductId == SelectedProduct && x.IsAvailable)
        .GroupBy(x => x.OfferingId).Select(group => group.OrderByDescending(x => x.Revision).First())
        .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private void OpenFeedback()
    {
        CloseEditor();
        Notice = null;
        AddingFeedback = true;
        focusFeedback = true;
    }

    private void CloseFeedback()
    {
        FeedbackSummary = "";
        AddingFeedback = false;
    }

    private Task SaveFeedbackAsync()
    {
        var request = new AddProductFeedbackRequest(SelectedProduct, FeedbackSummary);
        return MutateAsync(async (planning, ct) =>
        {
            var added = await Api.AddFeedbackAsync(CompanyId, request, ct);
            CloseFeedback();
            return planning with { Feedback = [added, .. planning.Feedback] };
        }, "FeedbackSaved");
    }

    private Task RemoveFeedbackAsync(Guid id) => MutateAsync(async (planning, ct) =>
    {
        await Api.RemoveFeedbackAsync(CompanyId, id, ct);
        ConfirmRemove = null;
        return planning with { Feedback = planning.Feedback.Where(x => x.Id != id).ToArray() };
    }, "FeedbackRemoved");

    private void OpenAction(Guid? productId)
    {
        CloseFeedback();
        Notice = null;
        Editor = new ActionEditor { ProductId = productId ?? (Products.Count == 1 ? Products[0].ProductId : null) };
        focusEditor = true;
        var activeOwners = Planning?.Owners.Where(owner => owner.IsActive).Take(2).ToArray();
        if (activeOwners is { Length: 1 }) Editor.OwnerId = activeOwners[0].Id;
    }

    private void EditAction(ProductRoadmapItemDto item)
    {
        CloseFeedback();
        Notice = null;
        focusEditor = true;
        Editor = new ActionEditor
        {
            Id = item.Id, ProductId = item.ProductId, OwnerId = item.OwnerId, OriginalOwnerId = item.OwnerId,
            Title = item.Title, NextAction = item.NextAction, Horizon = item.Horizon, IsCompleted = item.IsCompleted,
            TrackerUrl = item.TrackerUrl, ExpectedUpdatedAtUtc = item.UpdatedAtUtc
        };
    }

    private void CloseEditor() => Editor = null;

    private Task SaveActionAsync()
    {
        if (Editor is not { ProductId: Guid productId, OwnerId: Guid ownerId } editor)
        {
            Error = Text["InvalidDetails"];
            return Task.CompletedTask;
        }
        var request = new SaveProductRoadmapItemRequest(productId, editor.Title, editor.NextAction, ownerId,
            editor.Horizon, editor.IsCompleted, editor.TrackerUrl, editor.Id, editor.ExpectedUpdatedAtUtc);
        return MutateAsync(async (planning, ct) =>
        {
            var item = await Api.SaveRoadmapItemAsync(CompanyId, request, ct);
            CloseEditor();
            return planning with { Items = [item, .. planning.Items.Where(x => x.Id != item.Id)] };
        }, "SavedAction");
    }

    private async Task MutateAsync(Func<ProductPlanningDto, CancellationToken, Task<ProductPlanningDto>> action, string noticeKey)
    {
        if (Busy || NeedsReload || Planning is not { CanManage: true } planning) return;
        var ct = lifetime.Token;
        Busy = true;
        Error = Notice = null;
        try
        {
            Planning = await action(planning, ct);
            Notice = Text[noticeKey];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (IsTransportError(ex))
        {
            if (ct.IsCancellationRequested) return;
            var status = (ex as HttpRequestException)?.StatusCode;
            NeedsReload = status is HttpStatusCode.Conflict or HttpStatusCode.NotFound;
            Error = Text[status switch
            {
                HttpStatusCode.BadRequest => "InvalidDetails",
                HttpStatusCode.Conflict or HttpStatusCode.NotFound => "PlanningConflict",
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "PlanningForbidden",
                _ => "SaveFailed"
            }];
        }
        finally { Busy = false; }
    }

    private static bool IsTransportError(Exception ex) => ex is HttpRequestException or JsonException or IOException
        or InvalidOperationException or OperationCanceledException;

    internal static string? TrackerHref(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private sealed record FeedbackRow(Guid Id, string Summary, DateTime OccurredAtUtc, LinkedProductFeedbackDto? Source);

    private sealed class ActionEditor
    {
        public Guid? Id { get; init; }
        public Guid? ProductId { get; set; }
        public Guid? OwnerId { get; set; }
        public Guid? OriginalOwnerId { get; init; }
        public string Title { get; set; } = "";
        public string NextAction { get; set; } = "";
        public ProductRoadmapHorizon Horizon { get; set; } = ProductRoadmapHorizon.Now;
        public bool IsCompleted { get; set; }
        public string? TrackerUrl { get; set; }
        public DateTime? ExpectedUpdatedAtUtc { get; init; }
    }
}
