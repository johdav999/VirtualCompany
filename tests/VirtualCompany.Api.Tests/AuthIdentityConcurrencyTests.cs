using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

public sealed class AuthIdentityConcurrencyTests
{
    [Fact]
    public async Task Concurrent_first_sign_in_recovers_the_committed_identity()
    {
        var race = new InsertWinner();
        using var factory = new TestWebApplicationFactory(TimeProvider.System, null, false, [race]);
        await VerifyAsync(factory, race);
    }

    [ApiSqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task Sql_server_concurrent_first_sign_in_recovers_the_committed_identity()
    {
        var race = new InsertWinner();
        using var factory = TestWebApplicationFactory.CreateSqlServer(TimeProvider.System, [race]);
        await VerifyAsync(factory, race);
    }

    private static async Task VerifyAsync(TestWebApplicationFactory factory, InsertWinner race)
    {
        race.Commit = () => factory.SeedAsync(db =>
        {
            db.Users.Add(new User(race.Winner, "race@example.invalid", "Winning request", "dev-header", "p12-sign-in-race"));
            return Task.CompletedTask;
        });
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", "p12-sign-in-race");
        client.DefaultRequestHeaders.Add("X-Dev-Auth-Email", "race@example.invalid");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var response = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(race.Winner, result.GetProperty("user").GetProperty("id").GetGuid());
            Assert.Equal(0, result.GetProperty("memberships").GetArrayLength());
        }
        Assert.Equal(1, race.Insertions);
        Assert.Equal(1, await factory.ExecuteDbContextAsync(db => db.Users.CountAsync(x => x.AuthProvider == "dev-header" && x.AuthSubject == "p12-sign-in-race")));
    }

    [Fact]
    public async Task Identity_race_does_not_hide_other_pending_writes()
    {
        var race = new InsertWinner();
        using var factory = new TestWebApplicationFactory(TimeProvider.System, null, false, [race]);
        race.Commit = () => factory.SeedAsync(db =>
        {
            db.Users.Add(new User(race.Winner, "race@example.invalid", "Winner", "dev-header", "p12-sign-in-race"));
            return Task.CompletedTask;
        });
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        var other = new User(Guid.NewGuid(), "other@example.invalid", "Unrelated", "dev-header", "other-pending-user");
        db.Users.Add(other);
        await Assert.ThrowsAsync<DbUpdateException>(() => new ExternalUserIdentityResolver(db).ResolveAsync(
            new ExternalUserIdentity(new ExternalIdentityKey("dev-header", "p12-sign-in-race"), "race@example.invalid", "Loser"), default));
        Assert.Equal(EntityState.Added, db.Entry(other).State);
        Assert.False(await factory.ExecuteDbContextAsync(context => context.Users.AnyAsync(x => x.Id == other.Id)));
    }

    private sealed class InsertWinner : SaveChangesInterceptor
    {
        public Guid Winner { get; } = Guid.NewGuid();
        public Func<Task>? Commit { get; set; }
        public int Insertions;
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (data.Context!.ChangeTracker.Entries<User>().Any(x => x.State == EntityState.Added &&
                x.Entity.AuthSubject == "p12-sign-in-race" && x.Entity.Id != Winner) && Interlocked.Exchange(ref Insertions, 1) == 0)
                await Commit!();
            return result;
        }
    }
}
