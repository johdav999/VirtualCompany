using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json;
using VirtualCompany.CaptureTransport;

var endpointText = Environment.GetEnvironmentVariable("VC_CAPTURE_BRIDGE_URL");
if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var cloud) ||
    !(cloud.Scheme == "wss" || cloud.Scheme == "ws" && cloud.IsLoopback) ||
    cloud.Query.Length != 0 || cloud.Fragment.Length != 0 || cloud.UserInfo.Length != 0 ||
    !Guid.TryParseExact(cloud.Segments.LastOrDefault(), "D", out var company) || company == Guid.Empty ||
    Environment.GetEnvironmentVariable("VC_CAPTURE_BRIDGE_TOKEN") is not { Length: >= 32 } bridgeToken ||
    Environment.GetEnvironmentVariable("VIDEO_CAPTURE_TOKEN") is not { Length: >= 32 } localToken)
{
    Console.Error.WriteLine("Configure VC_CAPTURE_BRIDGE_URL, VC_CAPTURE_BRIDGE_TOKEN and VIDEO_CAPTURE_TOKEN. / Ange VC_CAPTURE_BRIDGE_URL, VC_CAPTURE_BRIDGE_TOKEN och VIDEO_CAPTURE_TOKEN.");
    return 2;
}

var serviceText = Environment.GetEnvironmentVariable("VIDEO_CAPTURE_SERVICE_URL") ?? "http://127.0.0.1:4310";
if (!Uri.TryCreate(serviceText, UriKind.Absolute, out var service) || service.Scheme != "http" ||
    !IPAddress.TryParse(service.Host, out var ip) || !IPAddress.IsLoopback(ip) || service.PathAndQuery != "/" ||
    service.UserInfo.Length != 0 || service.Fragment.Length != 0)
{
    Console.Error.WriteLine("VIDEO_CAPTURE_SERVICE_URL requires a loopback HTTP address. / VIDEO_CAPTURE_SERVICE_URL kräver en lokal HTTP-adress.");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var local = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
{
    BaseAddress = service, Timeout = TimeSpan.FromMinutes(5)
};
local.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", localToken);
local.DefaultRequestHeaders.Add("X-Video-Capture-Only", "1");
local.DefaultRequestHeaders.Add("X-Video-Capture-Company", company.ToString("D"));
while (!stop.IsCancellationRequested)
{
    using var socket = new ClientWebSocket();
    socket.Options.AddSubProtocol(CaptureProtocol.Subprotocol);
    socket.Options.SetRequestHeader("Authorization", $"Bearer {bridgeToken}");
    socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
    socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
    try
    {
        await socket.ConnectAsync(cloud, stop.Token);
        Console.WriteLine("Connected / Ansluten");
        while (socket.State == WebSocketState.Open)
        {
            var request = await CaptureProtocol.ReadHeaderAsync<CaptureCall>(socket, stop.Token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(6));
            await ForwardAsync(request, socket, local, timeout.Token);
        }
    }
    catch (Exception e) when (e is IOException or InvalidDataException or WebSocketException or HttpRequestException or OperationCanceledException or JsonException)
    {
        if (stop.IsCancellationRequested) break;
        Console.Error.WriteLine("Connection interrupted. Reconnecting. / Anslutningen bröts. Återansluter.");
    }
    try { await Task.Delay(TimeSpan.FromSeconds(3), stop.Token); }
    catch (OperationCanceledException) { break; }
}
return 0;

static async Task ForwardAsync(CaptureCall call, WebSocket socket, HttpClient http, CancellationToken ct)
{
    var route = call.Route() ?? throw new InvalidDataException("Unknown operation.");
    await using Stream input = call.Operation == "import"
        ? new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose)
        : new MemoryStream();
    await CaptureProtocol.ReceiveBodyAsync(socket, input, call.HasInput ? call.InputLimit : 0, ct);
    input.Position = 0;
    using var message = new HttpRequestMessage(call.Writes ? HttpMethod.Post : HttpMethod.Get, route);
    if (call.Range is { } requestedRange)
    {
        if (call.Operation != "video" || !RangeHeaderValue.TryParse(requestedRange, out var range) ||
            range.Unit != "bytes" || range.Ranges.Count != 1)
            throw new InvalidDataException("Invalid video range.");
        message.Headers.Range = range;
    }
    if (call.HasInput)
    {
        if (call.Operation == "render")
        {
            var valid = false;
            try
            {
                using var doc = await JsonDocument.ParseAsync(input, cancellationToken: ct);
                var root = doc.RootElement;
                valid = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("schemaVersion", out var version) &&
                    version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var v) && v == 2 &&
                    root.TryGetProperty("template", out var template) && template.ValueKind == JsonValueKind.String &&
                    template.GetString() == "media-timeline";
            }
            catch (JsonException) { }
            if (!valid)
            {
                await CaptureProtocol.SendHeaderAsync(socket, new CaptureReply(400, null), ct);
                await CaptureProtocol.SendBodyAsync(socket, Stream.Null, 0, ct);
                return;
            }
            input.Position = 0;
        }
        message.Content = new StreamContent(input);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue(call.Operation == "import" ? "application/octet-stream" : "application/json");
    }
    if (call.Mutation is Guid mutation) message.Headers.Add("Idempotency-Key", mutation.ToString("D"));
    if (call.Actor is Guid actor) message.Headers.Add("X-Video-Capture-Actor", actor.ToString("D"));
    if (call.Operation == "import" && call.DisplayName is {Length: > 0 and <= 200} name)
        message.Headers.Add("X-Video-Capture-Name", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(name))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_'));
    using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
    var type = response.Content.Headers.ContentType?.MediaType;
    if (response.IsSuccessStatusCode && type != (call.Operation == "video" ? "video/mp4" : "application/json"))
        throw new InvalidDataException("Unexpected media type.");
    await CaptureProtocol.SendHeaderAsync(socket, new CaptureReply((int)response.StatusCode, type,
        response.Content.Headers.ContentLength, response.Content.Headers.ContentRange?.ToString()), ct);
    await using var output = await response.Content.ReadAsStreamAsync(ct);
    await CaptureProtocol.SendBodyAsync(socket, output, call.OutputLimit, ct);
}
