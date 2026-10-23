using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Sales;
namespace VirtualCompany.Api.Tests;
public sealed partial class MarketingVideoProductionTests
{
    private Task Repair(bool healthy) => factory.ExecuteDbContextAsync(async db =>
    { var channel = await db.MarketingChannelConnections.IgnoreQueryFilters().SingleAsync(x => x.Id == connection); channel.RecordHealth(healthy, healthy ? null : "Fixture expired credential"); await db.SaveChangesAsync(); });
    private Task<HttpResponseMessage> Resume(HttpClient c, Guid id) => c.PostAsJsonAsync($"api/marketing/video-publications/{id}/resume", new {});
    [Fact]
    public async Task Expired_connection_can_resume_only_after_repair_with_attempts_and_approval_retained()
    {
        await Seed(); using var c=Client(); var row=await PublicationVideo(c); var action=await Publish(c,row); await ApprovePublication(c,action);
        await Repair(false); await Dispatch(); Assert.Equal(0,factory.Publisher.Calls); Assert.Equal("connection_unavailable",(await ActionRow(action.Id)).FailureCode);
        Assert.Equal(HttpStatusCode.Conflict,(await Resume(c,action.Id)).StatusCode);
        using var foreign=Client(other); Assert.Equal(HttpStatusCode.NotFound,(await Resume(foreign,action.Id)).StatusCode);
        await Repair(true); Assert.True((await Resume(c,action.Id)).IsSuccessStatusCode); Assert.True((await Resume(c,action.Id)).IsSuccessStatusCode);
        var resumed=await ActionRow(action.Id); Assert.Equal(1,resumed.AttemptCount); Assert.Equal(action.ApprovalRequestId,resumed.ApprovalRequestId);
        await Dispatch(); Assert.Equal(1,factory.Publisher.Calls); Assert.Equal(2,(await ActionRow(action.Id)).AttemptCount);
    }
    [Fact]
    public async Task Resume_rechecks_changed_video_instead_of_reusing_stale_creative_approval()
    {
        await Seed();using var c=Client();var row=await PublicationVideo(c);var action=await Publish(c,row);await ApprovePublication(c,action);
        await Repair(false);await Dispatch();await Repair(true);await Mutate(row.Id,"media");
        Assert.Equal(HttpStatusCode.Conflict,(await Resume(c,action.Id)).StatusCode); Assert.Equal(0,factory.Publisher.Calls);
    }
    [Fact]
    public async Task Expired_verification_credential_preserves_provider_id_and_never_reuploads()
    {
        await Seed();using var c=Client();var row=await PublicationVideo(c);var action=await Publish(c,row);await ApprovePublication(c,action);
        await Dispatch();factory.Publisher.Reauthorization=true;factory.Publisher.Verification="failed";factory.Publisher.Reason="reauthorization_required";
        await Dispatch();var pending=await ActionRow(action.Id);Assert.Equal("dispatched",pending.Status);Assert.Equal("123456789",pending.ProviderReference);Assert.Equal("reauthorization_required",pending.FailureCode);
        Assert.Equal(HttpStatusCode.Conflict,(await Resume(c,action.Id)).StatusCode);
        await Repair(true);factory.Publisher.Reauthorization=false;factory.Publisher.Verification="succeeded";await Dispatch();
        Assert.Equal("delivered",(await ActionRow(action.Id)).Status);Assert.Equal(1,factory.Publisher.Calls);
    }
    [Theory]
    [InlineData("timeout")][InlineData("outage")]
    public async Task Lost_upload_response_is_ambiguous_and_cannot_resume_or_cancel(string failure)
    {
        await Seed();using var c=Client();var row=await PublicationVideo(c);var action=await Publish(c,row);await ApprovePublication(c,action);
        factory.Publisher.UploadError=failure=="timeout"?new TaskCanceledException("Fixture response lost"):new HttpRequestException("Fixture connection lost after acceptance");
        await Dispatch();await Dispatch(DateTime.UtcNow.AddDays(1));Assert.Equal("ambiguous",(await ActionRow(action.Id)).Status);Assert.Equal(1,factory.Publisher.Calls);
        Assert.Equal(HttpStatusCode.Conflict,(await Resume(c,action.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,(await c.PostAsJsonAsync($"api/marketing/channel-actions/{action.Id}/cancel",new{})).StatusCode);
    }
    [Fact]
    public async Task Exhausted_rate_limits_stop_at_configured_bound_without_automatic_replay()
    {
        await Seed();using var c=Client();var row=await PublicationVideo(c);var action=await Publish(c,row);await ApprovePublication(c,action);factory.Publisher.Outcome="retryable";
        var now=DateTime.UtcNow; for(var i=0;i<5;i++) await Dispatch(now.AddHours(i)); await Dispatch(now.AddDays(1));
        var stopped=await ActionRow(action.Id);Assert.Equal("failed",stopped.Status);Assert.Equal("retry_limit_reached",stopped.FailureCode);Assert.Equal(5,factory.Publisher.Calls);
        Assert.Equal(HttpStatusCode.Conflict,(await Resume(c,action.Id)).StatusCode);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Cancellation_before_upload_persists_and_survives_fresh_worker_scopes(bool queued)
    {
        await Seed();using var c=Client();var row=await PublicationVideo(c);var action=await Publish(c,row,DateTime.UtcNow.AddHours(1));if(queued)await ApprovePublication(c,action);
        Assert.True((await c.PostAsJsonAsync($"api/marketing/channel-actions/{action.Id}/cancel",new{})).IsSuccessStatusCode);
        await Dispatch(DateTime.UtcNow.AddDays(1));await Dispatch(DateTime.UtcNow.AddDays(2));Assert.Equal("cancelled",(await ActionRow(action.Id)).Status);Assert.Equal(0,factory.Publisher.Calls);
    }
    [Fact]
    public async Task Fresh_worker_recovers_an_abandoned_persisted_claim_only_after_the_recovery_window()
    {
        await Seed();using var c=Client();var row=await PublicationVideo(c);var action=await Publish(c,row);await ApprovePublication(c,action);
        await factory.ExecuteDbContextAsync(async db=>{var a=await db.MarketingChannelActions.IgnoreQueryFilters().SingleAsync(x=>x.Id==action.Id);a.ClaimForDispatch();await db.SaveChangesAsync();});
        await Dispatch();Assert.Equal("dispatching",(await ActionRow(action.Id)).Status);
        await Dispatch(DateTime.UtcNow.AddMinutes(16));Assert.Equal("ambiguous",(await ActionRow(action.Id)).Status);
        await Dispatch(DateTime.UtcNow.AddDays(1));Assert.Equal(0,factory.Publisher.Calls);Assert.Equal("worker_interrupted_verify_provider",(await ActionRow(action.Id)).FailureCode);
    }
    [Fact]
    public async Task Backing_off_request_does_not_starve_a_due_request_in_a_one_item_batch()
    {
        await Seed();using var c=Client();var row=await PublicationVideo(c);var first=await Publish(c,row);await ApprovePublication(c,first);factory.Publisher.Outcome="retryable";await Dispatch();
        var response=await c.PostAsJsonAsync($"api/marketing/videos/{row.Id}/publications",PublishRequest(row) with {Caption="Second approved business action"});
        Assert.True(response.IsSuccessStatusCode);var second=(await response.Content.ReadFromJsonAsync<MarketingChannelActionDto>())!;await ApprovePublication(c,second);factory.Publisher.Outcome="succeeded";
        await factory.ExecuteScopeAsync(s=>s.ServiceProvider.GetRequiredService<IMarketingChannelDispatchService>().DispatchDueAsync(DateTime.UtcNow,1,CancellationToken.None));
        Assert.Equal("dispatched",(await ActionRow(second.Id)).Status);Assert.Equal("retry_scheduled",(await ActionRow(first.Id)).Status);
    }
}
