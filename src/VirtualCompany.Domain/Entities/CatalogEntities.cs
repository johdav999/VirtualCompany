namespace VirtualCompany.Domain.Entities;

public sealed class CatalogProduct : ICompanyOwnedEntity
{
    public Guid Id { get; init; }
    public Guid CompanyId { get; init; }
    public string Code { get; init; } = null!;
    public Guid OwnerId { get; init; }
    public Guid? SourceDocumentId { get; init; }
}

public sealed class CatalogProductRevision : ICompanyOwnedEntity
{
    public Guid Id { get; init; }
    public Guid CompanyId { get; init; }
    public Guid ProductId { get; init; }
    public string ProductType { get; init; } = null!;
    public string Name { get; init; } = null!;
    public string Description { get; init; } = null!;
    public string Capabilities { get; init; } = null!;
    public string Limitations { get; init; } = null!;
    public string? ArtworkUrl { get; init; }
}

public sealed class CatalogOffering : ICompanyOwnedEntity
{
    public Guid Id { get; init; }
    public Guid CompanyId { get; init; }
    public Guid ProductId { get; init; }
    public string Code { get; init; } = null!;
}

public sealed class CatalogOfferingRevision : ICompanyOwnedEntity
{
    public Guid Id { get; init; }
    public Guid CompanyId { get; init; }
    public Guid ProductId { get; init; }
    public Guid ProductRevisionId { get; init; }
    public Guid OfferingId { get; init; }
    public int Revision { get; init; }
    public string Name { get; init; } = null!;
    public string Summary { get; init; } = null!;
    public string Conditions { get; init; } = null!;
    public string Unit { get; init; } = null!;
    public string PriceType { get; init; } = null!;
    public decimal? Amount { get; init; }
    public string? Currency { get; init; }
    public string? TaxBasis { get; init; }
    public string? Market { get; init; }
    public string? Channel { get; init; }
    public DateTime? ValidFromUtc { get; init; }
    public DateTime? ValidToUtc { get; init; }
    public string Status { get; private set; } = "draft";
    public Guid? ApprovalId { get; private set; }
    public Guid CreatedBy { get; init; }
    public DateTime CreatedUtc { get; init; }
    public string? ImportHash { get; init; }

    public void Submit(Guid approvalId)
    {
        if (Status != "draft" || approvalId == Guid.Empty) throw new InvalidOperationException("catalog_stale");
        Status = "review";
        ApprovalId = approvalId;
    }

    public void Decide(Guid approvalId, bool approved)
    {
        if (Status != "review" || ApprovalId != approvalId) throw new InvalidOperationException("catalog_stale");
        Status = approved ? "approved" : "draft";
        if (!approved) ApprovalId = null;
    }

    public void Close(bool retire)
    {
        if (Status != "approved" && !(Status == "draft" && !retire)) throw new InvalidOperationException("catalog_stale");
        Status = retire ? "retired" : Status == "draft" ? "discarded" : "superseded";
    }

    public bool Available(DateTime utc, string? market, string? channel) =>
        Status == "approved" && !(ValidFromUtc > utc) && !(ValidToUtc <= utc) &&
        Matches(Market, market) && Matches(Channel, channel);

    private static bool Matches(string? restriction, string? selection) =>
        restriction is null || selection is null || restriction.Equals(selection.Trim(), StringComparison.OrdinalIgnoreCase);
}
