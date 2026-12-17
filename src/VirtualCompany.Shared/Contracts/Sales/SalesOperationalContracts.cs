

namespace VirtualCompany.Application.Sales;

public sealed record SalesOfferingDeal(Guid DealId, string Title, bool Won, decimal Amount, decimal Weighted);
public sealed record SalesOfferingGroup(Guid? OfferingId, string? Name, string Currency, int DealCount,
    decimal OpenAmount, decimal WeightedAmount, decimal WonAmount, IReadOnlyList<SalesOfferingDeal> Deals, bool Overall);

public sealed record SalesForecastCurrencyWindow(int Days, string Currency, int DealCount, decimal GrossAmount, decimal ExpectedAmount);

public sealed record SalesOpportunityEvidence(Guid DealId, string Title, Guid StageId, string Stage, string Currency,
    decimal Amount, DateTime? ExpectedCloseUtc, DateTime UpdatedUtc, decimal StageProbability, decimal Risk,
    DateTime? RiskCalculatedUtc, decimal ExpectedAmount);
