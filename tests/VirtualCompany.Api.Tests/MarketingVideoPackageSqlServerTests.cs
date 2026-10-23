using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
namespace VirtualCompany.Api.Tests;
[Trait("Category", "SqlServer")]
public sealed class MarketingVideoPackageSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Package_schema_preserves_tenant_foreign_keys_and_durable_history()
    {
        using var factory = TestWebApplicationFactory.CreateSqlServer(TimeProvider.System);
        var company = Guid.NewGuid(); var foreign = Guid.NewGuid(); var brief = Guid.NewGuid(); var user = Guid.NewGuid();
        var roots = new[] {Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()}; var package = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Companies.AddRange(new Company(company, "Package SQL"), new Company(foreign, "Other"));
            db.Users.Add(new User(user, "package-sql@example.com", "Package SQL", "fixture", user.ToString()));
            db.MarketingContentBriefs.Add(new(brief, company, "Launch", "Fixture", "Authors", "social", "en", "Clear", "Read", null, null, null, user, null));
            foreach (var id in roots) db.Set<MarketingVideoProduction>().Add(new(id, company, user, brief, 1, null, "Launch", "en", "{}", id.ToString("N"), 6, "portrait", "template", false));
            return Task.CompletedTask;
        });
        await factory.ExecuteDbContextAsync(async db =>
        {
            Assert.False(db.Database.HasPendingModelChanges());
            db.Set<MarketingVideoPackage>().Add(new(package, company, brief, 1, user, "Launch", "{}", "Read", new string('a',64), roots[0],roots[1],roots[2]));
            await db.SaveChangesAsync();
            db.Set<MarketingVideoPackageExport>().Add(new(Guid.NewGuid(), company, package, user, "{}", new string('b',64), "fixture/local.zip", 12));
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            Assert.Single(await db.Set<MarketingVideoPackageExport>().IgnoreQueryFilters().Where(x => x.CompanyId == company).ToArrayAsync());
            db.Set<MarketingVideoPackage>().Add(new(Guid.NewGuid(), foreign, brief, 1, user, "Invalid tenant", "{}", "", new string('c',64), roots[0],roots[1],roots[2]));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
    }
}
