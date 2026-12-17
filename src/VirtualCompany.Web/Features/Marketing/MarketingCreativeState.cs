using VirtualCompany.Web.Localization.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Features.Marketing;

public sealed class MarketingCreativeState
{
    public IReadOnlyList<MarketingCreativeAssetViewModel> CreativeAssets { get; set; } = [];
    public IReadOnlyDictionary<Guid, MarketingCreativeAssetScanViewModel> CreativeScans { get; set; } = new Dictionary<Guid, MarketingCreativeAssetScanViewModel>();
    public CreativeFormModel CreativeForm { get; set; } = new();

    public MarketingCreativeAssetScanViewModel? LatestScan(Guid assetId) => CreativeScans.GetValueOrDefault(assetId);

    public sealed class CreativeFormModel
    {
        public Guid BriefId { get; set; }
        public string Name { get; set; } = MarketingResources.Get("CampaignCreative");
        public string Prompt { get; set; } = MarketingResources.Get("AClearConfidentEditorialImageWithGenerousNegativeSpace");
        public string AltText { get; set; } = MarketingResources.Get("MarketingCampaignIllustration");
        public string Dimensions { get; set; } = "1024x1024";
        public string Language { get; set; } = "English";
        public string BrandProfileVersion { get; set; } = "current";
        public string Quality { get; set; } = "medium";
    }
}
