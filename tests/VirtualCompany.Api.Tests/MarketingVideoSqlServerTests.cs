using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class MarketingVideoSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Revision_migration_preserves_existing_outputs_and_assigns_distinct_version_one_families()
    {
        using var factory = TestWebApplicationFactory.CreateSqlServer(TimeProvider.System);
        var company = Guid.NewGuid(); var brief = Guid.NewGuid(); var user = Guid.NewGuid();
        var one = Guid.NewGuid(); var two = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Companies.Add(new Company(company, "Video review upgrade"));
            db.Users.Add(new User(user, "video-review-sql@example.com", "Review SQL", "fixture", user.ToString()));
            db.MarketingContentBriefs.Add(new(brief, company, "Launch", "Video fixture", "Authors", "social", "en", "Clear", "Read", null, null, null, user, null));
            foreach (var id in new[] { one, two })
            {
                var row = new MarketingVideoProduction(id, company, user, brief, 1, null, "Launch", "en", "{}", id.ToString("N"), 12, "portrait", "template", false);
                row.Ready(id, new string('a', 64)); db.Set<MarketingVideoProduction>().Add(row);
                db.MarketingCreativeAssets.Add(new(id, company, brief, null, "Video", "video/mp4", "720x1280", "en", "Fixture", "v1", "job", "brand", "pending", "Video", $"fixture/{id}.mp4", new string('a', 64), user, id.ToString("N")));
            }
            return Task.CompletedTask;
        });
        await factory.ExecuteDbContextAsync(async db =>
        {
            var migrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
            var index = Array.FindIndex(migrations, x => x.EndsWith("AddMarketingVideoRevisionReview")); Assert.True(index > 0);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            await db.GetService<IMigrator>().MigrateAsync(); db.ChangeTracker.Clear();
            var rows = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().Where(x => x.CompanyId == company).ToArrayAsync();
            Assert.Equal(2, rows.Length);
            Assert.All(rows, x => { Assert.Equal(x.Id, x.FamilyId); Assert.Equal(1, x.VersionNumber); Assert.Equal(new string('a', 64), x.OutputSha256); Assert.Equal("unreviewed", x.ApprovalState); });
            Assert.False(db.Database.HasPendingModelChanges());
        });
    }
    [ApiSqlServerFact]
    public async Task Migration_unique_identity_and_atomic_worker_claim_work_on_sql_server()
    {
        using var factory = TestWebApplicationFactory.CreateSqlServer(TimeProvider.System);
        var company = Guid.NewGuid(); var brief = Guid.NewGuid(); var user = Guid.NewGuid(); var id = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Companies.Add(new Company(company, "Video SQL acceptance"));
            db.Users.Add(new User(user, "video-sql@example.com", "Video SQL", "fixture", user.ToString()));
            db.MarketingContentBriefs.Add(new(brief, company, "SQL launch", "Video fixture", "Authors", "social", "en", "Clear", "Read more", null, null, null, user, null));
            db.Set<MarketingVideoProduction>().Add(new(id, company, user, brief, 1, null, "SQL launch", "en", "{}", new string('a', 64), 12, "portrait", "template", false));
            return Task.CompletedTask;
        });
        await factory.ExecuteDbContextAsync(async db =>
        {
            Assert.False(db.Database.HasPendingModelChanges());
            db.Set<MarketingVideoProduction>().Add(new(Guid.NewGuid(), company, user, brief, 1, null, "Duplicate", "en", "{}", new string('a', 64), 12, "portrait", "template", false));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
        var results = await Task.WhenAll(Claim(), Claim());
        Assert.Equal(1, results.Sum());
        await factory.ExecuteDbContextAsync(async db =>
        {
            var migrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
            var index = Array.FindIndex(migrations, x => x.EndsWith("AddMarketingVideoProduction"));
            Assert.True(index > 0);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.True(await db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == company));
            Assert.Empty(await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().ToArrayAsync());
        });
        Task<int> Claim() => factory.ExecuteDbContextAsync(db =>
            db.Set<MarketingVideoProduction>().IgnoreQueryFilters().Where(x => x.CompanyId == company && x.Id == id && x.LeaseToken == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseToken, Guid.NewGuid()).SetProperty(x => x.LeaseExpiresUtc, DateTime.UtcNow.AddMinutes(3))));
    }
}
