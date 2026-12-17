using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Marketing;
using VirtualCompany.Shared.Contracts.Marketing;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingRecordingAdviceTests
{
    private sealed class ExportEvidence : IMarketingRenderEvidenceSource
    {
        private static readonly byte[] Jpeg = [0xff,0xd8,0xff,0xc0,0,11,8,0,16,0,32,1,1,0x11,0,0xff,0xd9];
        public MarketingRenderEvidence Packet {get;set;} = new(Guid.NewGuid(),new string('a',64),
            [new(825000,Convert.ToBase64String(Jpeg)),new(6025000,Convert.ToBase64String(Jpeg))]);
        public List<(Guid Company, Guid Job, Guid Actor)> Reads {get;} = [];
        public MarketingRenderCritiqueRequest Request => new(Packet.JobId, Packet.Sha256, "Introduce the game",
            "Wishlist the game", "en", true);

        public Task<MarketingRenderEvidence> ReadAsync(Guid companyId, Guid jobId, Guid actorId, CancellationToken ct)
        {
            Reads.Add((companyId,jobId,actorId));
            return Task.FromResult(Packet);
        }
    }

    [Fact]
    public async Task Critique_fetches_the_company_export_and_returns_checksum_bound_recommendations_for_sampled_frames()
    {
        var fixture = new Fixture("""{"findings":[{"sourceTimeUs":6025000,"observation":"Small CTA text","suggestion":"Enlarge the call to action"}]}""");
        var source = new ExportEvidence();
        var result = await fixture.Service.CritiqueRenderAsync(fixture.Company, fixture.Agent, fixture.User,
            source.Request, source, default);
        Assert.Equal((fixture.Company,source.Packet.JobId,fixture.User), Assert.Single(source.Reads));
        Assert.Equal(source.Packet.Sha256, result.Sha256);
        Assert.Equal(source.Packet.JobId, result.JobId);
        Assert.Equal(6025000, Assert.Single(result.Findings).SourceTimeUs);
        var invocation = Assert.Single(fixture.Requests);
        Assert.Equal(AgentCapabilityIds.MarketingContentAdvice,invocation.CapabilityId);
        Assert.Equal(2,invocation.PreviewImages!.Count);
        Assert.Contains(invocation.Sources, s=>s.Type=="requested_action" && s.Snippet=="Wishlist the game");
        Assert.Contains(invocation.Sources, s=>s.Type=="rendered_video_frame" && s.Snippet.Contains("6025000"));
        Assert.Contains("on-screen creative content is en",invocation.Instruction);
        Assert.False(invocation.RetainStructuredSummary);
        Assert.Empty(invocation.AllowedTools);
        Assert.Empty(invocation.AllowedActionTypes);
    }

    [Theory]
    [InlineData("actor","invalid_recording_advice_input")]
    [InlineData("consent","recording_export_consent_required")]
    [InlineData("hash","recording_export_changed")]
    [InlineData("invalid_jpeg","recording_export_unavailable")]
    [InlineData("invented_time","recording_advice_unusable")]
    public async Task Critique_rejects_missing_authority_changed_media_and_ungrounded_advice(string problem, string expected)
    {
        var fixture = new Fixture("""{"findings":[{"sourceTimeUs":42,"observation":"An unsupported claim","suggestion":"Edit the frame"}]}""");
        var source = new ExportEvidence();
        var request = source.Request with {AcceptsFrameTransfer=problem!="consent"};
        if (problem=="hash") source.Packet=source.Packet with {Sha256=new string('b',64)};
        if (problem=="invalid_jpeg") source.Packet=source.Packet with {Frames=[new(825000,"invalid")]};
        var error = await Assert.ThrowsAsync<MarketingRecordingAdviceException>(() => fixture.Service.CritiqueRenderAsync(
            fixture.Company, fixture.Agent, problem=="actor" ? Guid.Empty : fixture.User, request, source, default));
        Assert.Equal(expected, error.Code);
        Assert.Equal(problem=="invented_time" ? 1 : 0, fixture.Requests.Count);
        Assert.Equal(problem is "actor" or "consent" ? 0 : 1, source.Reads.Count);
    }
}
