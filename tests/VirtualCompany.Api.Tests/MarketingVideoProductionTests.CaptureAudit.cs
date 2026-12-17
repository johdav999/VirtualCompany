using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Controllers;
using VirtualCompany.CaptureTransport;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Api.Tests;

public sealed partial class MarketingVideoProductionTests
{
    [Fact]
    public async Task CaptureAudit_requires_company_agent_and_manager_before_dispatch_and_records_ambiguous_music_without_payload()
    {
        await Seed();
        Guid agentId = Guid.NewGuid(), employeeId = Guid.NewGuid();
        await factory.SeedAsync(db =>
        {
            db.Agents.Add(new Agent(agentId, company, "marketing", "Maya", "Marketing Manager", "Marketing",
                null, AgentSeniority.Lead, AgentStatus.Active, AgentAutonomyLevel.Level2));
            db.Users.Add(new User(employeeId, "capture-employee@example.com", "Employee", "dev-header", "capture-employee"));
            var membership = new CompanyMembership(Guid.NewGuid(), company, employeeId,
                CompanyMembershipRole.Employee, CompanyMembershipStatus.Active);
            db.CompanyMemberships.Add(membership);
            db.CompanyResponsibilityAssignments.Add(new CompanyResponsibilityAssignment(Guid.NewGuid(), company,
                ResponsibilityArea.Marketing, ResponsibilityAssignmentKind.ExecutiveOversight, membership.Id,
                null, AgentAutonomyLevel.Level1, null, null));
            return Task.CompletedTask;
        });

        var target = Guid.NewGuid();
        using var owner = Client();
        using var foreign = Client(other);
        using var employee = factory.CreateClient();
        employee.DefaultRequestHeaders.Add("X-Company-Id", company.ToString());
        employee.DefaultRequestHeaders.Add("X-Dev-Auth-Subject", "capture-employee");
        employee.DefaultRequestHeaders.Add("X-Dev-Auth-Email", "capture-employee@example.com");
        string Route(string suffix) => $"api/marketing/capture/agents/{agentId}/{suffix}";
        string denied = Route($"start/{Guid.NewGuid()}/{target}");
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.PostAsync(denied, null)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await employee.GetAsync(Route("library"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.PostAsync(denied, null)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await owner.GetAsync(Route("library"))).StatusCode);
        using var invalidRange = new HttpRequestMessage(HttpMethod.Get, Route($"video/{target}"));
        invalidRange.Headers.TryAddWithoutValidation("Range", "bytes=0-9,15-24");
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await owner.SendAsync(invalidRange)).StatusCode);
        await factory.ExecuteDbContextAsync(async db => Assert.Empty(await db.AuditEvents.IgnoreQueryFilters()
            .Where(x => x.Action == "marketing_capture").ToArrayAsync()));

        var offlineKey = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await owner.PostAsync(Route($"start/{offlineKey}/{target}"), null)).StatusCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var (serverStream, clientStream) = await MarketingCaptureBridgeTests.ConnectedStreamsAsync(ct);
        await using var serverWire = serverStream;
        await using var clientWire = clientStream;
        using var server = WebSocket.CreateFromStream(serverWire, true, CaptureProtocol.Subprotocol, TimeSpan.FromSeconds(30));
        using var client = WebSocket.CreateFromStream(clientWire, false, CaptureProtocol.Subprotocol, TimeSpan.FromSeconds(30));
        var relay = factory.Services.GetRequiredService<CaptureBridgeRelay>();
        var connected = relay.ConnectAsync(company, server, ct);
        var acceptedKey = Guid.NewGuid();
        var pending = owner.PostAsync(Route($"start/{acceptedKey}/{target}"), null, ct);
        var start = await CaptureProtocol.ReadHeaderAsync<CaptureCall>(client, ct);
        Assert.Equal(acceptedKey, start.Mutation);
        await CaptureProtocol.ReceiveBodyAsync(client, Stream.Null, 0, ct);
        await CaptureProtocol.SendHeaderAsync(client, new CaptureReply(202, "application/json"), ct);
        await CaptureProtocol.SendBodyAsync(client, new MemoryStream("{}"u8.ToArray()), 2, ct);
        Assert.Equal(HttpStatusCode.Accepted, (await pending).StatusCode);

        var rejectedKey = Guid.NewGuid();
        pending = owner.PostAsync(Route($"start/{rejectedKey}/{target}"), null, ct);
        Assert.Equal(rejectedKey, (await CaptureProtocol.ReadHeaderAsync<CaptureCall>(client, ct)).Mutation);
        await CaptureProtocol.ReceiveBodyAsync(client, Stream.Null, 0, ct);
        await CaptureProtocol.SendHeaderAsync(client, new CaptureReply(409, "application/json"), ct);
        await CaptureProtocol.SendBodyAsync(client, Stream.Null, 0, ct);
        Assert.Equal(HttpStatusCode.Conflict, (await pending).StatusCode);

        const string privatePrompt = "Do not retain this confidential creative direction";
        var unknownKey = Guid.NewGuid();
        pending = owner.PostAsync(Route($"music/{unknownKey}"), JsonContent.Create(new { prompt = privatePrompt, approved = true, durationMs = 9000 }), ct);
        var music = await CaptureProtocol.ReadHeaderAsync<CaptureCall>(client, ct);
        Assert.Equal(unknownKey, music.Mutation);
        using var received = new MemoryStream();
        await CaptureProtocol.ReceiveBodyAsync(client, received, 16384, ct);
        Assert.Contains(privatePrompt, Encoding.UTF8.GetString(received.ToArray()));
        await client.CloseOutputAsync(WebSocketCloseStatus.InternalServerError, null, ct);
        Assert.Equal(HttpStatusCode.BadGateway, (await pending).StatusCode);
        await connected;
        await factory.ExecuteDbContextAsync(async db =>
        {
            var receipts = await db.AuditEvents.IgnoreQueryFilters().Where(x => x.Action == "marketing_capture").ToListAsync();
            Assert.Equal(8, receipts.Count);
            Assert.Equal((await db.Users.SingleAsync(u => u.Email == "video-owner@example.com")).Id, start.Actor);
            Assert.All(receipts, row =>
            {
                Assert.Equal(company, row.CompanyId);
                Assert.Equal(start.Actor, row.ActorId);
                Assert.Equal(agentId.ToString("D"), row.Metadata["agentId"]);
                Assert.DoesNotContain(privatePrompt, string.Join(" ", row.Metadata.Values));
                Assert.Null(row.RationaleSummary);
            });
            foreach (var group in receipts.GroupBy(row => row.Metadata["idempotencyKey"]))
            {
                Assert.Equal(2, group.Count());
                Assert.Single(group.Select(row => row.CorrelationId).Distinct());
                Assert.Single(group, row => row.Outcome == "requested");
            }
            Assert.Equal("503", Assert.Single(receipts, row => row.Outcome == "not_dispatched").Metadata["httpStatus"]);
            Assert.Equal("409", Assert.Single(receipts, row => row.Outcome == "rejected").Metadata["httpStatus"]);
            Assert.Equal(target.ToString("D"), Assert.Single(receipts, row => row.Outcome == "accepted").TargetId);
            Assert.Equal("502", Assert.Single(receipts, row => row.Outcome == "outcome_unknown").Metadata["httpStatus"]);
        });
    }
}
