using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
namespace VirtualCompany.Infrastructure.Finance;

// Native draft submission remains the only creation path. Generic review shows the actual
// saved proposal and rechecks its binding before persisting a reviewer decision.
public sealed class CustomerInvoiceDraftApprovalTargetHandler(VirtualCompanyDbContext db) : IApprovalTargetHandler
{
    public Task<bool> ExistsAsync(Guid companyId, Guid targetEntityId, CancellationToken ct) => db.CustomerInvoiceDrafts.IgnoreQueryFilters().AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.Id == targetEntityId, ct);
    public Task ValidateCreationAsync(Guid companyId, CreateApprovalRequestCommand command, Guid actorUserId, CancellationToken ct) => throw new InvalidOperationException("Request approval through the native invoice draft submission action.");
    private Task<CustomerInvoiceDraft?> LoadAsync(ApprovalRequest a, CancellationToken ct) => db.CustomerInvoiceDrafts.IgnoreQueryFilters().AsNoTracking().Include(x => x.Lines).SingleOrDefaultAsync(x => x.CompanyId == a.CompanyId && x.Id == a.TargetEntityId, ct);
    public async Task<object?> GetReviewMaterialAsync(ApprovalRequest a, CancellationToken ct) {
        var d = await LoadAsync(a,ct); if(d is null) return null;
        return new {d.Id,d.Version,d.ResultHash,d.CustomerId,d.IssueDate,d.DueDate,d.Currency,d.NetTotal,d.TaxTotal,d.GrossTotal,Lines=d.Lines.OrderBy(x=>x.Sequence).Select(x=>new{x.Sequence,x.Description,x.Quantity,x.UnitPrice,x.NetAmount,x.TaxAmount,x.GrossAmount,x.TaxRuleKey,x.TaxClassification})};
    }
    public async Task<ApprovalTargetReviewDetails> GetReviewDetailsAsync(ApprovalRequest a, CancellationToken ct) {
        var d = await LoadAsync(a,ct); if(d is null)return new([],[],"unavailable");
        var rows=new List<ApprovalComparisonDto>{new("Draft version",a.ThresholdContext.GetValueOrDefault("sourceVersion")?.ToString(),d.Version.ToString(CultureInfo.InvariantCulture)),new("Calculation hash",a.ThresholdContext.GetValueOrDefault("resultHash")?.ToString(),d.ResultHash),new("Net",null,$"{d.NetTotal:0.00} {d.Currency}"),new("Tax",null,$"{d.TaxTotal:0.00} {d.Currency}"),new("Total",null,$"{d.GrossTotal:0.00} {d.Currency}"),new("Issue / due dates",null,$"{d.IssueDate:yyyy-MM-dd} / {d.DueDate:yyyy-MM-dd}")};
        rows.AddRange(d.Lines.OrderBy(x=>x.Sequence).Select(x=>new ApprovalComparisonDto($"Line {x.Sequence}",null,$"{x.Description}: {x.Quantity:0.##} × {x.UnitPrice:0.00}; {x.TaxRuleKey}; total {x.GrossAmount:0.00} {d.Currency}")));
        return new(rows,[new("Open the saved invoice draft",$"/finance/invoices/drafts/{d.Id:D}?companyId={a.CompanyId:D}&financeSource=operational")],d.Status);
    }
    public async Task<ApprovalTargetStateTransition?> ApplyDecisionAsync(ApprovalRequest a,CancellationToken ct) {
        var d = await LoadAsync(a,ct);
        if(d is null||d.ApprovalRequestId!=a.Id||d.ApprovalDraftVersion!=d.Version||d.ApprovalResultHash!=d.ResultHash||a.ThresholdContext.GetValueOrDefault("sourceVersion")?.ToString()!=d.Version.ToString(CultureInfo.InvariantCulture)||a.ThresholdContext.GetValueOrDefault("resultHash")?.ToString()!=d.ResultHash)throw new InvalidOperationException("The invoice draft changed. Submit and review its current saved version before deciding.");
        return null;
    }
}
