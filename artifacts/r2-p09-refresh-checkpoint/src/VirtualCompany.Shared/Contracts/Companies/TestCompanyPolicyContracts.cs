namespace VirtualCompany.Shared.Contracts.Companies;

public static class TestCompanyEmailActions
{
    public const string Send = "email.send";
    public const string Draft = "email.draft";
}

public sealed record UpdateTestCompanyPolicyRequest(long ExpectedRevision,
    IReadOnlyList<string> PermittedActions, IReadOnlyList<string> ApprovedRecipients,
    IReadOnlyList<Guid> ApprovedConnectionIds);

public sealed record TestCompanyApprovedConnectionDto(Guid ConnectionId, string Provider,
    string SenderAddress, bool BindingCurrent);

public sealed record TestCompanyPolicyDto(Guid CompanyId, long Revision,
    IReadOnlyList<string> PermittedActions, IReadOnlyList<string> ApprovedRecipients,
    IReadOnlyList<TestCompanyApprovedConnectionDto> ApprovedConnections,
    bool EmailReady, string ReadinessCode, string Explanation,
    IReadOnlyList<string> UnsupportedActions, IReadOnlyList<TestCompanyApprovedConnectionDto>? AvailableConnections = null);

public static class TestCompanyPolicyReasonCodes
{
    public const string Conflict = "test_company_policy_conflict";
    public const string MissingContext = "test_company_missing_execution_context";
    public const string MissingProfile = "test_company_profile_missing";
    public const string Unsupported = "test_company_action_unsupported";
    public const string RecipientDenied = "test_company_recipient_not_approved";
    public const string ConnectionDenied = "test_company_connection_not_approved";
    public const string BindingChanged = "test_company_connection_binding_changed";
    public const string OwnerRemoved = "test_company_policy_owner_removed";
    public const string LegacyDemo = "demo_external_side_effect_blocked";
    public const string EmailReady = "test_company_email_ready";
}
