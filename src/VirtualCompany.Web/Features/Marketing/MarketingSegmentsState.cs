using VirtualCompany.Web.Localization.Marketing;
using VirtualCompany.Web.Services;

namespace VirtualCompany.Web.Features.Marketing;

public sealed class MarketingSegmentsState
{
    public IReadOnlyList<MarketingSegmentViewModel> Segments { get; set; } = [];
    public GuidedWorkSessionViewModel? SegmentWorkshopDraft { get; set; }
    public MarketingSegmentImpactViewModel? SegmentImpact { get; set; }
    public MarketingSegmentDecisionDataViewModel? SegmentDecisionData { get; set; }
    public MarketingSegmentProposalViewModel? SegmentProposal { get; set; }
    public SegmentProposalFormModel SegmentProposalForm { get; set; } = new();


    public sealed class SegmentProposalFormModel
    {
        public string Name { get; set; } = MarketingResources.Get("EvidenceGroundedTargetSegment");
        public string Objective { get; set; } = MarketingResources.Get("ProposeALawfulStrategicSegmentUsingCustomerNeedsBehaviours");
    }
}
