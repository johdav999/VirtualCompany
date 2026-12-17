namespace VirtualCompany.Shared.Contracts.Documents;

public static class DocumentOnboardingSections
{
    public static IReadOnlyList<string> All { get; } = ["company", "finance", "sales", "marketing", "support"];
}

public sealed record OnboardingPassage(string Section, Guid DocumentId, string DocumentTitle, string SourceReference, string Text);
public sealed record OnboardingDestination(string Section, string Kind, Guid RecordId, string Name, Guid SourceId, string SourceTitle);
public sealed record DocumentOnboardingReport(int ReadyDocuments, int PendingBatches, int FailedBatches,
    int UnqueuedDocuments, bool AiConfigured, IReadOnlyList<OnboardingPassage> Passages, IReadOnlyList<OnboardingDestination>? Records = null);

public static class DocumentationRefreshModes
{
    public const string Enabled = "enabled";
    public const string NoticeFirst = "notice_first";
    public const string Disabled = "disabled";

    public static bool IsValid(string? value) => value is Enabled or NoticeFirst or Disabled;
}

public sealed record SetDocumentationRefreshMode(string Mode);
public sealed record DocumentationRefreshState(string Mode, bool CanChangeMode, IReadOnlyList<DocumentationThread> Threads,
    DocumentationRefreshProgress? Progress = null);
public sealed record DocumentationRefreshProgress(Guid? RunId, int Queued, int Processing, int Completed, int Failed);
public sealed record DocumentationThread(Guid Id, string Title, int SourceVersion, string Status, string Message,
    DateTime CreatedUtc, bool CanRefresh);
