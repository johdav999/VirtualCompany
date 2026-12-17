using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VirtualCompany.Recorder.Capture;

internal sealed class ObsCapture(ClientWebSocket socket) : IAsyncDisposable
{
    private (int Width, int Height)? previewSize;

    public long OffsetMs { get; private set; }
    public bool IsRecording { get; private set; }

    public static async Task<ObsCapture> ConnectAsync(string password, CancellationToken cancellationToken, bool previewOnly = false)
    {
        var socket = new ClientWebSocket();
        try
        {
            using var timeout = Deadline(cancellationToken);
            await socket.ConnectAsync(new Uri("ws://127.0.0.1:4455"), timeout.Token);
            var hello = await ReadAsync(socket, timeout.Token);
            if (hello.GetProperty("op").GetInt32() != 0 || !hello.GetProperty("d").TryGetProperty("authentication", out var auth))
                throw new RecorderException("obs_auth_required");
            var secret = Hash(password + auth.GetProperty("salt").GetString());
            await SendAsync(socket, new { op = 1, d = new { rpcVersion = 1, authentication = Hash(secret + auth.GetProperty("challenge").GetString()), eventSubscriptions = 0 } }, timeout.Token);
            if ((await ReadAsync(socket, timeout.Token)).GetProperty("op").GetInt32() != 2)
                throw new RecorderException("obs_connection_failed");
            var connection = new ObsCapture(socket);
            if (!previewOnly)
            {
                var status = await connection.RequestAsync("GetRecordStatus", timeout.Token);
                if (status.GetProperty("outputActive").GetBoolean()) throw new RecorderException("obs_already_recording");
            }
            return connection;
        }
        catch (Exception ex) when (ex is WebSocketException or JsonException or KeyNotFoundException or TimeoutException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw new RecorderException("obs_connection_failed");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<byte[]?> ReadPictureAsync(CancellationToken cancellationToken)
    {
        var program = await RequestAsync("GetCurrentProgramScene", cancellationToken);
        var name = program.TryGetProperty("sceneName", out var scene) ? scene.GetString() :
            program.GetProperty("currentProgramSceneName").GetString();
        if (string.IsNullOrEmpty(name)) return null;
        var (width, height) = previewSize ??= await ReadPreviewSizeAsync(cancellationToken);
        var picture = await RequestAsync("GetSourceScreenshot", cancellationToken,
            new { sourceName = name, imageFormat = "jpg", imageWidth = width, imageHeight = height, imageCompressionQuality = 65 },
            maxMessageSize: 384 * 1024);
        var encoded = picture.GetProperty("imageData").GetString();
        var comma = encoded?.IndexOf(',') ?? -1;
        return comma >= 0 ? Convert.FromBase64String(encoded![(comma + 1)..]) : null;
    }

    private async Task<(int Width, int Height)> ReadPreviewSizeAsync(CancellationToken cancellationToken)
    {
        var settings = await RequestAsync("GetVideoSettings", cancellationToken);
        var width = settings.GetProperty("baseWidth").GetInt32();
        var height = settings.GetProperty("baseHeight").GetInt32();
        if (width <= 0 || height <= 0) throw new RecorderException("obs_request_failed");
        var scale = Math.Min(1, Math.Min(640d / width, 480d / height));
        return (Math.Max(8, (int)Math.Round(width * scale)), Math.Max(8, (int)Math.Round(height * scale)));
    }

    public async Task StartAsync(long epoch, CancellationToken cancellationToken)
    {
        var before = Stopwatch.GetElapsedTime(epoch).TotalMilliseconds;
        await RequestAsync("StartRecord", cancellationToken);
        OffsetMs = (long)((before + Stopwatch.GetElapsedTime(epoch).TotalMilliseconds) / 2);
        IsRecording = true;
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        var response = await RequestAsync("StopRecord", cancellationToken);
        IsRecording = false;
        var path = response.GetProperty("outputPath").GetString();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            Path.GetExtension(path).ToLowerInvariant() is not (".mkv" or ".mp4" or ".mov" or ".flv"))
            throw new RecorderException("obs_file_missing");
        return path;
    }

    public static async Task<FileStream> WaitForOutputAsync(string path, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        (long Length, DateTime WriteUtc)? previous = null;
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(12))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileStream? stream = null;
            try
            {
                // Deny concurrent writers while FFmpeg imports the closed OBS output.
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var current = (stream.Length, File.GetLastWriteTimeUtc(path));
                if (current.Length > 0 && current == previous)
                {
                    var ready = stream;
                    stream = null;
                    return ready;
                }
                previous = current;
            }
            catch (IOException) { previous = null; }
            finally { stream?.Dispose(); }
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
        throw new RecorderException("obs_file_busy");
    }

    private async Task<JsonElement> RequestAsync(string type, CancellationToken cancellationToken, object? requestData = null,
        int maxMessageSize = 32768)
    {
        using var timeout = Deadline(cancellationToken);
        var id = Guid.NewGuid().ToString("N");
        try
        {
            var message = requestData is null
                ? (object)new { op = 6, d = new { requestType = type, requestId = id } }
                : new { op = 6, d = new { requestType = type, requestId = id, requestData } };
            await SendAsync(socket, message, timeout.Token);
            while (true)
            {
                var response = await ReadAsync(socket, timeout.Token, maxMessageSize);
                if (response.GetProperty("op").GetInt32() != 7) continue;
                var body = response.GetProperty("d");
                if (body.GetProperty("requestId").GetString() != id) continue;
                if (!body.GetProperty("requestStatus").GetProperty("result").GetBoolean())
                    throw new RecorderException("obs_request_failed");
                return body.TryGetProperty("responseData", out var data) ? data : default;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or JsonException or KeyNotFoundException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new RecorderException("obs_connection_failed");
        }
    }

    private static CancellationTokenSource Deadline(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        return timeout;
    }

    private static string Hash(string value) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static Task SendAsync(ClientWebSocket socket, object value, CancellationToken cancellationToken) =>
        socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(value)), WebSocketMessageType.Text, true, cancellationToken);

    private static async Task<JsonElement> ReadAsync(ClientWebSocket socket, CancellationToken cancellationToken, int maxMessageSize = 32768)
    {
        var message = new byte[maxMessageSize];
        var length = 0;
        while (length < message.Length)
        {
            var read = await socket.ReceiveAsync(message.AsMemory(length), cancellationToken);
            if (read.MessageType != WebSocketMessageType.Text) break;
            length += read.Count;
            if (read.EndOfMessage)
            {
                using var document = JsonDocument.Parse(message.AsMemory(0, length));
                return document.RootElement.Clone();
            }
        }
        throw new RecorderException("obs_connection_failed");
    }

    public ValueTask DisposeAsync()
    {
        socket.Dispose();
        return ValueTask.CompletedTask;
    }
}
