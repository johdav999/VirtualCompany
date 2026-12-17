using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Web.Features.Marketing;

public sealed class MarketingPerformanceState
{
    public IReadOnlyList<MarketingAttributionDto> Attribution { get; set; } = [];


}
