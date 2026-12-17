using VirtualCompany.Web.Localization.Marketing;
using VirtualCompany.Web.Services;
using System.ComponentModel.DataAnnotations;

namespace VirtualCompany.Web.Features.Marketing;

public sealed class MarketingContentState
{
    public string? SaveError { get; set; }
    public string? ActionError { get; set; }
    public Guid? SelectedBriefId { get; set; }
    public Guid? EditingBriefId { get; set; }
    public int EditingVersion { get; set; }
    public bool EditorOpen { get; set; }
    public string? SaveNotice { get; set; }
    public MarketingContentPreflightViewModel? ContentPreflight { get; set; }
    public GenerateMarketingContentVariantsResultViewModel? ContentGenerationResult { get; set; }
    public ContentFormModel ContentForm { get; set; } = new();
    public ContentGenerationFormModel ContentGenerationForm { get; set; } = new();


    public sealed class ContentFormModel
    {
        [Required, StringLength(200)] public string Title { get; set; } = "";
        [Required, StringLength(2000, ErrorMessageResourceName = nameof(MarketingValidationMessages.PurposeLengthError), ErrorMessageResourceType = typeof(MarketingValidationMessages))]
        public string Purpose { get; set; } = "";
        [Required, StringLength(1000)] public string Audience { get; set; } = "";
        [Required, StringLength(40)] public string Channel { get; set; } = "email";
        [Required, StringLength(20)] public string Language { get; set; } = "English";
        [Required, StringLength(1000)] public string MeasurableObjective { get; set; } = MarketingResources.Get("IncreaseQualifiedEngagement");
        public string FunnelStage { get; set; } = "awareness";
        [StringLength(2000)] public string KeyMessage { get; set; } = "";
        [StringLength(2000)] public string Offer { get; set; } = MarketingResources.Get("NotSpecified");
        [Required, StringLength(500)] public string CallToAction { get; set; } = "";
    }
    public sealed class ContentGenerationFormModel
    {
        public Guid BriefId { get; set; }
        public string ContentFormat { get; set; } = "social_post";
        public int VariantCount { get; set; } = 3;
        public string Instructions { get; set; } = MarketingResources.Get("CreateDistinctAnglesWhilePreservingTheBriefSLanguage");
    }
}
