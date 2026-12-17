using System.Net.WebSockets;
using System.Text.Json;

namespace VirtualCompany.CaptureTransport;

public sealed record CaptureCall(string Operation, Guid? Target = null, Guid? Mutation = null, Guid? Actor = null,
    string? DisplayName = null, string? Range = null)
{
    public const long MaxImportBytes = 256L * 1024 * 1024;
    public const int MaxJsonBytes = 8 * 1024 * 1024;
    public bool Writes => Operation is "create" or "start" or "stop" or "cancel" or "import" or "render" or "music" or "retry" || Operation == "review" && Mutation.HasValue;
    public bool HasInput => Operation is "create" or "import" or "render" or "music" || Operation == "review" && Writes;
    public long InputLimit => Operation == "import" ? MaxImportBytes : MaxJsonBytes;
    public long OutputLimit => Operation switch
    {
        "video" => 8L * 1024 * 1024 * 1024,
        "job-preview" => 600000,
        _ => MaxJsonBytes
    };
    public string? Route()
    {
        if (Writes != Mutation.HasValue || Mutation == Guid.Empty || Target == Guid.Empty) return null;
        return (Operation, Target.HasValue) switch
        {
            ("capabilities", false) => "v1/recording-capabilities",
            ("sessions" or "create", false) => "v1/recording-sessions",
            ("sessions", true) => $"v1/recording-sessions?after={Target:D}",
            ("session", true) => $"v1/recording-sessions/{Target:D}",
            ("start" or "stop" or "cancel" or "manifest", true) => $"v1/recording-sessions/{Target:D}/{Operation}",
            ("library" or "import", false) => "v1/media-assets",
            ("library", true) => $"v1/media-assets?after={Target:D}",
            ("preview", true) => $"v1/media-assets/{Target:D}/preview",
            ("music", false) => "v1/media-assets/music",
            ("render", false) => "v1/video-jobs",
            ("job", true) => $"v1/video-jobs/{Target:D}",
            ("job-preview", true) => $"v1/video-jobs/{Target:D}/review-frames",
            ("retry", true) => $"v1/video-jobs/{Target:D}/retry",
            ("review", true) => $"v1/video-jobs/{Target:D}/creative-review",
            ("video", true) => $"v1/video-jobs/{Target:D}/video",
            _ => null
        };
    }
}

public sealed record CaptureReply(int Status, string? MediaType, long? Bytes = null, string? ContentRange = null);

public static class CaptureProtocol
{
    public const string Subprotocol = "vc.capture.v1";

    public static Task SendHeaderAsync<T>(WebSocket socket, T header, CancellationToken ct) =>
        socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(header)), WebSocketMessageType.Text, true, ct);

    public static async Task<T> ReadHeaderAsync<T>(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[2048];
        var used = 0;
        while (used < buffer.Length)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(used), ct);
            if (part.MessageType != WebSocketMessageType.Text) throw new IOException("Bridge header interrupted.");
            used += part.Count;
            if (part.EndOfMessage)
                return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, used)) ?? throw new InvalidDataException();
        }
        throw new InvalidDataException("Bridge header exceeds its size limit.");
    }

    // One binary message per body. The last, possibly empty, fragment terminates it.
    public static async Task SendBodyAsync(WebSocket socket, Stream body, long limit, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await body.ReadAsync(buffer, ct)) != 0)
        {
            if ((limit -= count) < 0) throw new InvalidDataException("Bridge input exceeds its size limit.");
            await socket.SendAsync(buffer.AsMemory(0, count), WebSocketMessageType.Binary, false, ct);
        }
        await socket.SendAsync(ReadOnlyMemory<byte>.Empty, WebSocketMessageType.Binary, true, ct);
    }

    public static async Task<long> ReceiveBodyAsync(WebSocket socket, Stream output, long limit, CancellationToken ct)
    {
        var maximum = limit;
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (part.MessageType != WebSocketMessageType.Binary || (limit -= part.Count) < 0)
                throw new InvalidDataException("Invalid bridge body.");
            await output.WriteAsync(buffer.AsMemory(0, part.Count), ct);
            if (part.EndOfMessage) return maximum - limit;
        }
    }
}
