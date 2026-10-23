using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using VirtualCompany.Application.Companies;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared.Contracts.Companies;

namespace VirtualCompany.Api.Tests;

[Trait("Category", "SqlServer")]
public sealed class TestCompanyScheduleSqlServerTests
{
    [ApiSqlServerFact]
    public async Task Upgrade_retains_data_concurrent_workers_claim_once_restart_recovers_and_pause_serializes()
    {
        var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ApiSqlServerFactAttribute.ConnectionVariable)!)
        { InitialCatalog = $"virtualcompany_r2_schedules_{Guid.NewGuid():N}", MultipleActiveResultSets = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<VirtualCompanyDbContext>().UseSqlServer(sql,
            o => o.MigrationsAssembly(typeof(VirtualCompany.Persistence.Migrations.Persistence.MigrationAssemblyMarker).Assembly.GetName().Name)).Options;
        await using var db = new VirtualCompanyDbContext(options);
        try
        {
            var previous = db.Database.GetMigrations().Single(x => x.EndsWith("AddTestCompanyExecutionGenerationR2P01"));
            await db.GetService<IMigrator>().MigrateAsync(previous);
            var retained = new Company(Guid.NewGuid(), "Retained ordinary company before schedules"); db.Companies.Add(retained); await db.SaveChangesAsync();
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal(retained.Name, (await db.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == retained.Id)).Name);
            var clock = new ScheduleClock(); using var factory = new SupplierBillFactory(sql, clock);
            var (client, company, input) = await TestCompanyCustomerInvoiceTests.SetupAsync(factory); using var owner = client;
            var s = await TestCompanyScheduleTests.StartAsync(client, await TestCompanyScheduleTests.CreateAsync(client, company, new TestCompanyCustomerScheduleInput(input), clock));
            clock.Advance(TimeSpan.FromMinutes(2));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => TestCompanyScheduleTests.TickAsync(factory, company)));
            s = (await client.GetFromJsonAsync<TestCompanyScheduleDto>(TestCompanyScheduleTests.Root(company) + $"/{s.Id}"))!;
            var occurrence = Assert.Single(s.Occurrences); Assert.Equal("dispatched", occurrence.State); Assert.Equal(1, occurrence.Attempts);
            await using (var restarted = new VirtualCompanyDbContext(options))
            {
                Assert.Single(await restarted.TestCompanyRuns.IgnoreQueryFilters().Where(x => x.CompanyId == company && x.Kind == "customer_invoice").ToListAsync());
                var o = await restarted.TestCompanyScheduleOccurrences.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
                // Simulate a worker dying after its original run committed, before acknowledging the occurrence.
                o.Claim(Guid.NewGuid(), clock.GetUtcNow().UtcDateTime.AddMinutes(-12)); await restarted.SaveChangesAsync();
            }
            await TestCompanyScheduleTests.TickAsync(factory, company);
            await using (var restarted = new VirtualCompanyDbContext(options))
            {
                var o = await restarted.TestCompanyScheduleOccurrences.IgnoreQueryFilters().SingleAsync(x => x.CompanyId == company);
                Assert.Equal(occurrence.RunId, o.RunId); Assert.Equal("dispatched", o.State);
                restarted.TestCompanyScheduleOccurrences.Add(new(company, s.Id, s.Generation, occurrence.DueUtc, occurrence.LocalDate, input.Count, null, clock.GetUtcNow().UtcDateTime));
                await Assert.ThrowsAsync<DbUpdateException>(() => restarted.SaveChangesAsync());
            }
            clock.Advance(TimeSpan.FromDays(1));
            var pause = client.PostAsJsonAsync(TestCompanyScheduleTests.Root(company) + $"/{s.Id}/pause", new PauseTestCompanyScheduleRequest(s.Version, true));
            await Task.WhenAll(pause, TestCompanyScheduleTests.TickAsync(factory, company));
            Assert.Contains(pause.Result.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            s = (await client.GetFromJsonAsync<TestCompanyScheduleDto>(TestCompanyScheduleTests.Root(company) + $"/{s.Id}"))!;
            if (s.State != "paused") s = await TestCompanyScheduleTests.ReadAsync(await client.PostAsJsonAsync(TestCompanyScheduleTests.Root(company) + $"/{s.Id}/pause", new PauseTestCompanyScheduleRequest(s.Version, true)));
            var count = s.Occurrences.Count;
            clock.Advance(TimeSpan.FromDays(2)); await Task.WhenAll(TestCompanyScheduleTests.TickAsync(factory, company), TestCompanyScheduleTests.TickAsync(factory, company));
            s = (await client.GetFromJsonAsync<TestCompanyScheduleDto>(TestCompanyScheduleTests.Root(company) + $"/{s.Id}"))!;
            Assert.Equal(count, s.Occurrences.Count); Assert.Equal("paused", s.State);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
