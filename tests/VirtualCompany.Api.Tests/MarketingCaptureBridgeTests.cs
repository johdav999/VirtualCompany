using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using VirtualCompany.Api.Controllers;
using VirtualCompany.CaptureTransport;

namespace VirtualCompany.Api.Tests;

public sealed class MarketingCaptureBridgeTests
{
    [Fact]
    public async Task Outbound_socket_only_services_its_company_and_streams_fragmented_bodies()
    {
        var tenant = Guid.NewGuid();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"MarketingCapture:Workstations:{tenant:D}:TokenSha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
        }).Build();
        var relay = new CaptureBridgeRelay(configuration);
        Assert.True(relay.CanConnect(tenant, "Bearer " + key));
        Assert.False(relay.CanConnect(tenant, "Bearer " + new string('a', 64)));
        Assert.False(relay.CanConnect(Guid.NewGuid(), "Bearer " + key));
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = lifetime.Token;

        // RFC 6455 over an in-process duplex stream, with the same message
        // framing and backpressure as the Windows bridge.
        var (serverStream, clientStream) = System.Net.Sockets.Socket.OSSupportsIPv4
            ? await ConnectedStreamsAsync(ct) : throw new InvalidOperationException("Loopback required.");
        await using var serverWire = serverStream;
        await using var clientWire = clientStream;
        using var server = WebSocket.CreateFromStream(serverWire, true, CaptureProtocol.Subprotocol, TimeSpan.FromSeconds(30));
        using var client = WebSocket.CreateFromStream(clientWire, false, CaptureProtocol.Subprotocol, TimeSpan.FromSeconds(30));
        var connection = relay.ConnectAsync(tenant, server, ct);
        var body = RandomNumberGenerator.GetBytes(180_001);
        var write = new CaptureCall("import", Mutation: Guid.NewGuid());
        var wrong = new DefaultHttpContext();
        await relay.ForwardAsync(Guid.NewGuid(), write, wrong, ct);
        Assert.Equal(503, wrong.Response.StatusCode);

        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(body);
        context.Response.Body = new MemoryStream();
        var pending = relay.ForwardAsync(tenant, write, context, ct);
        Assert.Equal(write, await CaptureProtocol.ReadHeaderAsync<CaptureCall>(client, ct));
        using var received = new MemoryStream();
        await CaptureProtocol.ReceiveBodyAsync(client, received, body.Length, ct);
        Assert.Equal(body, received.ToArray());
        await CaptureProtocol.SendHeaderAsync(client, new CaptureReply(201, "application/json"), ct);
        await CaptureProtocol.SendBodyAsync(client, new MemoryStream("{}"u8.ToArray()), 2, ct);
        await pending;
        Assert.Equal(201, context.Response.StatusCode);
        Assert.Equal("{}", Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()));
        var exportId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var preview = relay.ReadAsync(tenant, exportId, actorId, ct);
        Assert.Equal(new CaptureCall("job-preview", exportId, Actor:actorId), await CaptureProtocol.ReadHeaderAsync<CaptureCall>(client, ct));
        await CaptureProtocol.ReceiveBodyAsync(client, Stream.Null, 0, ct);
        var packet = JsonSerializer.SerializeToUtf8Bytes(new {jobId=exportId,sha256=new string('a',64),frames=new[]{new {sourceTimeUs=2345,jpegBase64="AQID"}}});
        await CaptureProtocol.SendHeaderAsync(client, new CaptureReply(200,"application/json"), ct);
        await CaptureProtocol.SendBodyAsync(client, new MemoryStream(packet), packet.Length, ct);
        var evidence = await preview;
        Assert.Equal(exportId,evidence.JobId);
        Assert.Equal(2345,Assert.Single(evidence.Frames).SourceTimeUs);
        var range = new CaptureCall("video", Guid.NewGuid(), Range: "bytes=-3");
        async Task<DefaultHttpContext> ReadRangeAsync(CaptureReply reply)
        {
            var read = new DefaultHttpContext();
            read.Response.Body = new MemoryStream();
            var download = relay.ForwardAsync(tenant, range, read, ct);
            Assert.Equal(range, await CaptureProtocol.ReadHeaderAsync<CaptureCall>(client, ct));
            await CaptureProtocol.ReceiveBodyAsync(client, Stream.Null, 0, ct);
            await CaptureProtocol.SendHeaderAsync(client, reply, ct);
            if (reply.Bytes == 3)
                await CaptureProtocol.SendBodyAsync(client, new MemoryStream("end"u8.ToArray()), 3, ct);
            await download;
            return read;
        }
        var partial = await ReadRangeAsync(new(206, "video/mp4", 3, "bytes 7-9/10"));
        Assert.Equal(206, partial.Response.StatusCode);
        Assert.Equal("bytes", partial.Response.Headers.AcceptRanges);
        Assert.Equal(3, partial.Response.ContentLength);
        Assert.Equal("bytes 7-9/10", partial.Response.Headers.ContentRange);
        var invalid = await ReadRangeAsync(new(206, "video/mp4", 2, "bytes 7-9/10"));
        Assert.Equal(502, invalid.Response.StatusCode);
        await lifetime.CancelAsync();
        await connection;
    }

    internal static async Task<(Stream, Stream)> ConnectedStreamsAsync(CancellationToken ct)
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var receiving = listener.AcceptSocketAsync(ct);
        var outgoing = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        await outgoing.ConnectAsync(listener.LocalEndpoint, ct);
        return (new System.Net.Sockets.NetworkStream(await receiving, true), new System.Net.Sockets.NetworkStream(outgoing, true));
    }

    [Theory]
    [InlineData("../workspaces")]
    [InlineData("video-plans")]
    [InlineData("https://example.test/")]
    public void Bridge_cannot_relay_arbitrary_workstation_routes(string operation) =>
        Assert.Null(new CaptureCall(operation).Route());

    [Fact]
    public void Read_operations_cannot_trigger_mutations()
    {
        Assert.Null(new CaptureCall("start", Guid.NewGuid()).Route());
        Assert.Null(new CaptureCall("job", Guid.NewGuid(), Guid.NewGuid()).Route());
        Assert.NotNull(new CaptureCall("render", Mutation: Guid.NewGuid()).Route());
    }
}
