namespace VirtualCompany.Web.Localization.Support;

public sealed class SupportCustomerResources
{
    public static string PresentEvent(string summary, Microsoft.Extensions.Localization.IStringLocalizer<SupportCustomerResources> text) =>
        summary == "Customer replied through the case link." ? text["CustomerLinkReply"].Value : summary;
}
