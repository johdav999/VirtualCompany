using System.Data;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Infrastructure.Companies;
public sealed class CompanyLogoService(VirtualCompanyDbContext db, IAuditEventWriter audit) : ICompanyLogoService
{
    public async Task<CompanyLogoDto> GetAsync(Guid companyId, CancellationToken ct)
    {
        var company=await db.Companies.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==companyId,ct) ?? throw new KeyNotFoundException();
        var url=company.Branding.LogoUrl;
        string? embedded;
        try { embedded=CompanyLogoImage.Embedded(url); } catch(ArgumentException) { embedded=null; }
        return new(embedded,CompanyLogoImage.Checksum(url));
    }
    public async Task<CompanyLogoDto> SaveAsync(Guid companyId, Guid userId, SaveCompanyLogoRequest request, CancellationToken ct)
    {
        var url=request.DataUrl is null ? null : CompanyLogoImage.Validate(request.DataUrl);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            var company=await db.Companies.SingleOrDefaultAsync(x=>x.Id==companyId,ct) ?? throw new KeyNotFoundException();
            if (CompanyLogoImage.Checksum(company.Branding.LogoUrl)!=request.ExpectedChecksum)
                throw new InvalidOperationException("The company logo changed. Reload before saving.");
            var branding=company.Branding;
            company.UpdateBrandingAndSettings(new CompanyBranding { LogoUrl=url, PrimaryColor=branding.PrimaryColor,
                SecondaryColor=branding.SecondaryColor,Theme=branding.Theme,Extensions=branding.Extensions.ToDictionary(x=>x.Key,x=>x.Value?.DeepClone()) },company.Settings);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new(companyId,"user",userId,"company.logo.changed","company",companyId.ToString(),url is null ? "removed":"updated",
                "Company logo updated for future branded outputs."),ct);
            await tx.CommitAsync(ct);
            return new CompanyLogoDto(url,CompanyLogoImage.Checksum(url));
        });
    }
}
