using VirtualCompany.Application.Finance;
using Xunit;

namespace VirtualCompany.Finance.Tests;

public sealed class FinanceInvoiceReviewQueuePolicyTests
{
    [Theory]
    [InlineData("draft", null, false)]
    [InlineData("draft", "completed", false)]
    [InlineData("open", null, false)]
    [InlineData("paid", "completed", false)]
    [InlineData("approved", "awaiting_approval", false)]
    [InlineData("void", null, false)]
    [InlineData("pending_approval", null, true)]
    [InlineData("pending", "not_started", true)]
    [InlineData(" Awaiting-Approval ", "awaiting_approval", true)]
    [InlineData("pending_approval", "running", true)]
    [InlineData("pending_approval", "completed", false)]
    [InlineData("pending_approval", "cancelled", false)]
    [InlineData(null, "awaiting_approval", false)]
    public void Only_pending_invoice_work_belongs_in_the_queue(string? invoiceStatus, string? reviewStatus, bool expected) =>
        Assert.Equal(expected, FinanceInvoiceReviewQueuePolicy.Includes(invoiceStatus, reviewStatus));
}
