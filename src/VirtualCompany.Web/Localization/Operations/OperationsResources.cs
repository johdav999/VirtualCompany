namespace VirtualCompany.Web.Localization.Operations;

public sealed class OperationsResources
{
    private static readonly System.Resources.ResourceManager Resources = new(typeof(OperationsResources));

    public static string Text(string key) => Resources.GetString(key) ?? throw new System.Resources.MissingManifestResourceException(key);

    public static string InquiryNameRequired => Resources.GetString(nameof(InquiryNameRequired))!;
    public static string InquiryEmailRequired => Resources.GetString(nameof(InquiryEmailRequired))!;
    public static string InquiryEmailInvalid => Resources.GetString(nameof(InquiryEmailInvalid))!;
    public static string InquiryCompanyRequired => Resources.GetString(nameof(InquiryCompanyRequired))!;
    public static string InquiryMessageRequired => Resources.GetString(nameof(InquiryMessageRequired))!;
}
