using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;
public sealed partial class MarketingVideoProductionTests
{
    [Fact]
    public async Task Delete_is_scoped_idempotent_and_never_restarts_a_render()
    {
        await Seed(); using var client = Client(); var job = await Create(client);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"api/marketing/videos/{job.Id}")).StatusCode);
        factory.Production.Completed = true; await Work(job.Id);
        using var outsider = Client(other);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.DeleteAsync($"api/marketing/videos/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"api/marketing/videos/{job.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"api/marketing/videos/{job.Id}")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<MarketingVideoDto[]>($"api/marketing/content/{brief}/videos"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"api/marketing/videos/{job.Id}/content")).StatusCode);
        var calls = factory.Production.SubmitCalls;
        await Work(job.Id);
        Assert.Equal(calls, factory.Production.SubmitCalls);
        await factory.ExecuteDbContextAsync(async db => Assert.Equal("deleted", (await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync()).State));
    }

    [Fact]
    public async Task Delete_protects_approval_records()
    {
        await Seed(); using var client = Client(); var job = await Create(client);
        factory.Production.Completed = true; await Work(job.Id);
        await factory.ExecuteDbContextAsync(async db => {
            var row = await db.Set<MarketingVideoProduction>().IgnoreQueryFilters().SingleAsync();
            row.BindApproval(Guid.NewGuid()); await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"api/marketing/videos/{job.Id}")).StatusCode);
    }
}
