namespace VirtualCompany.Web.Services;

public sealed record DashboardPriorityItem(
    string Key, string Lens, string Title, string Evidence, string? Href = null,
    string? Status = null, string? NextAction = null, string? Detail = null,
    string? Owner = null, string? Agent = null, DateTime? DueUtc = null,
    DateTime? ObservedAtUtc = null, string? Freshness = null,
    Func<Task>? OnOpen = null, string? LinkLabel = null);
