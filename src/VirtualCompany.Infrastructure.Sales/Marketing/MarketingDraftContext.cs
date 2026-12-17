using VirtualCompany.Application.Marketing;

namespace VirtualCompany.Infrastructure.Sales;

internal static class MarketingDraftContext
{
    internal static MarketingDraftContextException Missing(string detail) => new($"draft_{detail}", detail switch
    {
        "set_currency" => "Set the company budget currency before drafting the plan.",
        "set_language_zone" => "Set the communication language and time zone in company settings.",
        "choose_objective" => "Choose an active marketing objective with a target and deadline.",
        "choose_plan" => "Choose the marketing plan for this campaign.",
        "align_dates" => "Align the objective, plan and assignment dates before drafting.",
        "choose_campaign" => "Choose the campaign that this brief will support.",
        "approve_email" => "Approve an email variant in this campaign before populating the sequence.",
        "approve_audience" => "Approve a target segment linked to this campaign.",
        "review_brief" => "Enter the offer, customer-facing call to action and channel, or review a brief for this campaign.",
        _ => throw new ArgumentOutOfRangeException(nameof(detail))
    });

}
