using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using Xunit;

namespace VirtualCompany.Finance.Tests;

public sealed class TestCompanyHistoricalInvoicePolicyTests
{
    [Theory]
    [InlineData(100, null, true)]
    [InlineData(0, null, false)]
    [InlineData(50, null, false)]
    [InlineData(100, "external provider", false)]
    public void Only_unchanged_fully_paid_samples_are_resettable(decimal paid, string? provider, bool expected)
    {
        var invoice = new FinanceInvoice(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "FIX-I-1", DateTime.UtcNow.AddDays(-60),
            DateTime.UtcNow.AddDays(-30), 100m, "SEK", "paid", paidAmount: paid, providerStatus: provider);
        Assert.Equal(expected, TestCompanyHistoricalInvoicePolicy.IsUnchangedCompletedSample(invoice));
    }
}
