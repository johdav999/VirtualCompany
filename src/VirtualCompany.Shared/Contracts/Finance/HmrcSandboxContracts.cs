namespace VirtualCompany.Shared.Contracts.Finance;

public sealed record HmrcSandboxStatus(bool IsConfigured, bool IsConnected, string Environment,
    string? VatRegistrationNumber, DateTime? TokenExpiresUtc, string Explanation);
public sealed record HmrcSandboxAuthorization(string AuthorizationUrl);
public sealed record HmrcSandboxConnectRequest(string VatRegistrationNumber);
public sealed record HmrcSandboxCallbackRequest(string State, string Code);
public sealed record HmrcSandboxObligation(string PeriodKey, DateOnly Start, DateOnly End, DateOnly Due, string Status);
public sealed record HmrcSandboxObligationsRequest(DateOnly From, DateOnly To, HmrcBrowserEvidence Browser);
public sealed record HmrcSandboxReviewRequest(Guid VatReturnId, string PeriodKey, HmrcBrowserEvidence Browser);
public sealed record HmrcSandboxQueueRequest(Guid VatReturnId, string PeriodKey, string ExpectedReviewHash,
    bool DeclarationAccepted, HmrcBrowserEvidence Browser);
public sealed record HmrcSandboxReview(Guid VatReturnId, string PeriodKey, DateOnly Start, DateOnly End,
    IReadOnlyDictionary<string, decimal> Boxes, string ReviewHash, string Declaration);
public sealed record HmrcSandboxSubmissionDto(Guid Id, Guid VatReturnId, string PeriodKey, string Status,
    DateTime CreatedUtc, DateTime UpdatedUtc, string? ReceiptId, string? FormBundleNumber, string? FailureCode);
public sealed record HmrcSandboxReconcileRequest(HmrcBrowserEvidence Browser);

// Collected from the originating browser. Vendor credentials and user identity never come from this payload.
public sealed class HmrcBrowserEvidence
{
    public string DeviceId { get; set; } = "";
    public string UserAgent { get; set; } = "";
    public string Timezone { get; set; } = "";
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }
    public decimal ScalingFactor { get; set; }
    public int ColourDepth { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public string? PublicIp { get; set; }
    public int? PublicPort { get; set; }
    public DateTime CapturedUtc { get; set; }
}
