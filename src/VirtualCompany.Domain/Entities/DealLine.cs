namespace VirtualCompany.Domain.Entities;

public sealed class DealLine : ICompanyOwnedEntity
{
    private DealLine() { }

    public DealLine(Deal deal, Guid offeringId, Guid revisionId, int revision, string name, string productName,
        string unit, int quantity, decimal unitPrice, decimal discount, string? taxBasis)
    {
        if (quantity <= 0 || unitPrice is < 0 or >= 100000000000000m || decimal.Round(unitPrice, 4) != unitPrice ||
            discount < 0 || discount > quantity * unitPrice || decimal.Round(discount, 2) != discount)
            throw new ArgumentOutOfRangeException(nameof(unitPrice));
        Id = Guid.NewGuid();
        CompanyId = deal.CompanyId;
        DealId = deal.Id;
        OfferingId = offeringId;
        RevisionId = revisionId;
        Revision = revision;
        Name = name;
        ProductName = productName;
        Unit = unit;
        Quantity = quantity;
        UnitPrice = unitPrice;
        Discount = discount;
        Currency = deal.Currency;
        Amount = decimal.Round(quantity * unitPrice - discount, 2, MidpointRounding.AwayFromZero);
        TaxBasis = taxBasis;
    }

    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid DealId { get; private set; }
    public Guid OfferingId { get; private set; }
    public Guid RevisionId { get; private set; }
    public int Revision { get; private set; }
    public string Name { get; private set; } = null!;
    public string ProductName { get; private set; } = null!;
    public string Unit { get; private set; } = null!;
    public int Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Discount { get; private set; }
    public string Currency { get; private set; } = null!;
    public decimal Amount { get; private set; }
    public string? TaxBasis { get; private set; }
}
