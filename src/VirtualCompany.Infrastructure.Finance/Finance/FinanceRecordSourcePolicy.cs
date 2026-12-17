using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using System.Globalization;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Finance;

internal sealed class FinanceRecordSourcePolicy(VirtualCompanyDbContext dbContext)
{
    public IQueryable<PaymentAllocation> ApplyPaymentAllocationFilter(
        IQueryable<PaymentAllocation> source,
        Guid companyId,
        string? sourceFilter)
    {
        var normalized = FinanceDataSources.NormalizeOperationalRead(sourceFilter);
        var fortnoxPaymentIds = dbContext.FinanceExternalReferences
            .IgnoreQueryFilters()
            .Where(reference =>
                reference.CompanyId == companyId &&
                reference.ProviderKey == FinanceIntegrationProviderKeys.Fortnox &&
                reference.EntityType == "payment")
            .Select(reference => reference.InternalRecordId);

        return normalized switch
        {
            FinanceDataSources.Operational => source.Where(allocation =>
                allocation.Payment.SourceSimulationEventRecordId == null ||
                fortnoxPaymentIds.Contains(allocation.PaymentId)),
            FinanceDataSources.Fortnox => source.Where(allocation =>
                fortnoxPaymentIds.Contains(allocation.PaymentId)),
            FinanceDataSources.Spiris => source.Where(allocation =>
                EF.Property<string>(allocation.Payment, "SourceType") == FinanceRecordSourceTypes.Integration &&
                EF.Property<string?>(allocation.Payment, "ProviderKey") == normalized),
            FinanceDataSources.Simulation => source.Where(allocation =>
                allocation.Payment.SourceSimulationEventRecordId != null &&
                !fortnoxPaymentIds.Contains(allocation.PaymentId)),
            _ => throw new ArgumentOutOfRangeException(
                nameof(sourceFilter),
                sourceFilter,
                "Unknown payment allocation source filter.")
        };
    }

    public IQueryable<TEntity> ApplyFilter<TEntity>(
        IQueryable<TEntity> source,
        Guid companyId,
        string? sourceFilter,
        params string[] externalEntityTypes)
        where TEntity : class
    {
        var normalized = FinanceDataSources.NormalizeOperationalRead(sourceFilter);

        var fortnoxReferenceIds = dbContext.FinanceExternalReferences
            .IgnoreQueryFilters()
            .Where(reference =>
                reference.CompanyId == companyId &&
                reference.ProviderKey == FinanceIntegrationProviderKeys.Fortnox &&
                externalEntityTypes.Contains(reference.EntityType))
            .Select(reference => reference.InternalRecordId);

        return normalized switch
        {
            FinanceDataSources.Operational => source.Where(x =>
                EF.Property<string>(x, "SourceType") != FinanceRecordSourceTypes.Simulation ||
                fortnoxReferenceIds.Contains(EF.Property<Guid>(x, "Id"))),
            FinanceDataSources.Fortnox => source.Where(x =>
                EF.Property<string>(x, "SourceType") == FinanceRecordSourceTypes.Fortnox ||
                EF.Property<string?>(x, "ProviderKey") == FinanceIntegrationProviderKeys.Fortnox ||
                (EF.Property<string>(x, "SourceType") != FinanceRecordSourceTypes.Integration &&
                 fortnoxReferenceIds.Contains(EF.Property<Guid>(x, "Id")))),
            FinanceDataSources.Spiris => source.Where(x =>
                EF.Property<string>(x, "SourceType") == FinanceRecordSourceTypes.Integration &&
                EF.Property<string?>(x, "ProviderKey") == normalized),
            FinanceDataSources.Simulation => source.Where(x =>
                EF.Property<string>(x, "SourceType") == FinanceRecordSourceTypes.Simulation &&
                !fortnoxReferenceIds.Contains(EF.Property<Guid>(x, "Id"))),
            _ => throw new ArgumentOutOfRangeException(
                nameof(sourceFilter),
                sourceFilter,
                "Unknown finance source filter.")
        };
    }

    public async Task<HashSet<Guid>> LoadFortnoxReferenceIdsAsync(
        Guid companyId,
        IReadOnlyCollection<string> entityTypes,
        IEnumerable<Guid> internalRecordIds,
        CancellationToken cancellationToken)
    {
        var ids = internalRecordIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0 || entityTypes.Count == 0)
        {
            return [];
        }

        var referenceIds = await dbContext.FinanceExternalReferences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(reference =>
                reference.CompanyId == companyId &&
                reference.ProviderKey == FinanceIntegrationProviderKeys.Fortnox &&
                entityTypes.Contains(reference.EntityType) &&
                ids.Contains(reference.InternalRecordId))
            .Select(reference => reference.InternalRecordId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return referenceIds.ToHashSet();
    }

    public Task<bool> HasFortnoxReferenceAsync(
        Guid companyId,
        IReadOnlyCollection<string> entityTypes,
        Guid internalRecordId,
        CancellationToken cancellationToken)
    {
        if (internalRecordId == Guid.Empty || entityTypes.Count == 0)
        {
            return Task.FromResult(false);
        }

        return dbContext.FinanceExternalReferences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(reference =>
                reference.CompanyId == companyId &&
                reference.ProviderKey == FinanceIntegrationProviderKeys.Fortnox &&
                entityTypes.Contains(reference.EntityType) &&
                reference.InternalRecordId == internalRecordId,
                cancellationToken);
    }

    public static string ResolveSource(string sourceType, string? providerKey, bool hasFortnoxReference)
    {
        if (sourceType == FinanceRecordSourceTypes.Integration && !string.IsNullOrWhiteSpace(providerKey))
        {
            return providerKey;
        }

        return hasFortnoxReference ||
            string.Equals(providerKey, FinanceIntegrationProviderKeys.Fortnox, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(sourceType, FinanceRecordSourceTypes.Fortnox, StringComparison.OrdinalIgnoreCase)
            ? FinanceDataSources.Fortnox
            : string.Equals(sourceType, FinanceRecordSourceTypes.Simulation, StringComparison.OrdinalIgnoreCase)
                ? FinanceDataSources.Simulation
                : FinanceDataSources.Manual;
    }

    public static void EnsureProviderCanAct(EntityEntry document, string destinationProvider)
    {
        var sourceType = (string?)document.Property("SourceType").CurrentValue;
        var providerKey = (string?)document.Property("ProviderKey").CurrentValue;
        if (sourceType == FinanceRecordSourceTypes.Integration &&
            !string.Equals(providerKey, destinationProvider, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv"
                ? "Åtgärden kräver samma ekonomisystem som dokumentet importerades från."
                : "This action requires the accounting provider that supplied the document.");
        }
    }
}
