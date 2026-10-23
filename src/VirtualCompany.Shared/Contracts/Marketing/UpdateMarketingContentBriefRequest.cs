using System.ComponentModel.DataAnnotations;

namespace VirtualCompany.Shared.Contracts.Marketing;

public sealed record UpdateMarketingContentBriefRequest(
    [Range(1, int.MaxValue)] int ExpectedVersion,
    [Required, StringLength(200)] string Title,
    [Required, StringLength(2000)] string Purpose,
    [Required, StringLength(1000)] string Audience,
    [Required, StringLength(40)] string Channel,
    [Required, StringLength(20)] string Language,
    [Required, StringLength(500)] string CallToAction,
    [Required, StringLength(1000)] string MeasurableObjective,
    [Required, StringLength(40)] string FunnelStage,
    [StringLength(2000)] string KeyMessage,
    [StringLength(2000)] string Offer);

