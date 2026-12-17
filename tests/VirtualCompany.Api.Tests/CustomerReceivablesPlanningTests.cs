using VirtualCompany.Application.Finance;
using VirtualCompany.Infrastructure.Companies;

namespace VirtualCompany.Api.Tests;

public sealed class CustomerReceivablesPlanningTests
{
    [Theory]
    [InlineData("customer invoice schedule", FinancePlanningReferenceTypes.CustomerInvoiceSchedule)]
    [InlineData("invoice reminder", FinancePlanningReferenceTypes.CustomerReminderDraft)]
    [InlineData("customer invoice correction", FinancePlanningReferenceTypes.CustomerInvoiceCorrection)]
    [InlineData("payment allocation", FinancePlanningReferenceTypes.CustomerPaymentAllocation)]
    [InlineData("customer collection case", FinancePlanningReferenceTypes.CustomerCollectionCase)]
    [InlineData("faktureringsschema", FinancePlanningReferenceTypes.CustomerInvoiceSchedule)]
    [InlineData("betalningspåminnelse", FinancePlanningReferenceTypes.CustomerReminderDraft)]
    public void Typed_references_only_match_the_exact_receivables_record(string label, string type)
    {
        var id = Guid.NewGuid().ToString("D");
        var match = Assert.Single(FinancePlanningReferenceParser.Extract($"Open {label} {id}.", null));
        Assert.Equal(new FinancePlanningReference(type, id), match);
    }

    [Fact]
    public void Bare_guids_do_not_choose_a_receivables_record_type()
    {
        Assert.Empty(FinancePlanningReferenceParser.Extract($"Open {Guid.NewGuid():D}.", null));
    }
}
