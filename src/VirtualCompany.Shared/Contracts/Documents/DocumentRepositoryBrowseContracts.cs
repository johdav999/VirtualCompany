namespace VirtualCompany.Application.Documents;

public sealed record DocumentRepositoryBrowseItem(
    string ItemId,
    string Name,
    bool IsFolder,
    long? SizeBytes,
    DateTime? LastModifiedUtc,
    string? ScanStatus = null,
    string? IndexingStatus = null,
    DateTime? IndexedUtc = null);

public sealed record DocumentRepositoryBrowseResult(
    string ParentItemId,
    IReadOnlyList<DocumentRepositoryBrowseItem> Items,
    bool IsTruncated,
    string? FolderName = null,
    string? FolderWebUrl = null);
