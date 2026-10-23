using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

// Upgrade fixtures must write the old schema, rather than use the current EF model
// (which now contains generation columns that deliberately do not exist before R2).
internal static class TestCompanyLegacySqlSeed
{
    internal static Task ProfileAsync(VirtualCompanyDbContext db, TestCompanyProfile p) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT test_company_profiles (CompanyId, OperationId, CreatedByUserId, IdempotencyKey, RequestFingerprint, OnboardingResultJson, ProfileVersion, CreatedUtc)
        VALUES ({p.CompanyId}, {p.OperationId}, {p.CreatedByUserId}, {p.IdempotencyKey}, {p.RequestFingerprint}, {p.OnboardingResultJson}, {p.ProfileVersion}, {p.CreatedUtc})
        """);
    internal static Task RunAsync(VirtualCompanyDbContext db, TestCompanyRun r) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT test_company_runs (Id, CompanyId, Kind, TemplateVersion, IdempotencyKey, RequestFingerprint, ParametersJson, Currency, ActorUserId, IsBaseline, CorrelationId, Status, CreatedUtc)
        VALUES ({r.Id}, {r.CompanyId}, {r.Kind}, {r.TemplateVersion}, {r.IdempotencyKey}, {r.RequestFingerprint}, {r.ParametersJson}, {r.Currency}, {r.ActorUserId}, {r.IsBaseline}, {r.CorrelationId}, {r.Status}, {r.CreatedUtc})
        """);
}
