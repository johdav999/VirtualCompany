using System.Data;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Support;

namespace VirtualCompany.Infrastructure.Support;

public sealed class SupportSignatureSettingsService(VirtualCompanyDbContext db, IServiceScopeFactory scopes) : ISupportSignatureSettings
{
    private const string Key = "supportReplySignature";

    internal static string? ReadSignature(CompanySettings? settings) =>
        settings?.Extensions.TryGetValue(Key, out var node) == true &&
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public async Task<SupportSignatureSettings> ReadAsync(Guid companyId, CancellationToken ct)
    {
        var settings = await db.Companies.AsNoTracking().Where(x => x.Id == companyId).Select(x => x.Settings).SingleAsync(ct);
        return new(ReadSignature(settings));
    }

    public async Task<SupportSignatureSettings> SaveAsync(Guid companyId, Guid actor, UpdateSupportSignature update, CancellationToken ct)
    {
        var signature = string.IsNullOrWhiteSpace(update.Signature) ? null : update.Signature.ReplaceLineEndings("\n").Trim();
        if (signature?.Length > 300 || signature?.Any(c => char.IsControl(c) && c != '\n') == true)
            throw new ArgumentException("support.signature.invalid");
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async cancellationToken =>
        {
            await using var attempt = scopes.CreateAsyncScope();
            using var tenant = attempt.ServiceProvider.GetRequiredService<ICompanyExecutionScopeFactory>().BeginScope(companyId);
            var attemptDb = attempt.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
            await using var tx = await attemptDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var company = await attemptDb.Companies.SingleAsync(x => x.Id == companyId, cancellationToken);
            var previous = ReadSignature(company.Settings);
            if (previous != signature)
            {
                if (previous != update.PreviousSignature) throw new InvalidOperationException("support.signature.changed");
                if (signature is null) company.Settings.Extensions.Remove(Key);
                else company.Settings.Extensions[Key] = JsonValue.Create(signature);
                company.UpdateBrandingAndSettings(company.Branding, company.Settings);
                attemptDb.Entry(company).Property(x => x.Settings).IsModified = true;
                var audit = attempt.ServiceProvider.GetRequiredService<IAuditEventWriter>();
                await audit.WriteAsync(new(companyId, AuditActorTypes.Human, actor, "support.signature.changed",
                    "company", companyId.ToString("D"), AuditEventOutcomes.Succeeded, "Support reply signature updated.", ["support"]), cancellationToken);
                await attemptDb.SaveChangesAsync(cancellationToken);
            }
            await tx.CommitAsync(cancellationToken);
            return new SupportSignatureSettings(signature);
        }, ct);
    }
}
