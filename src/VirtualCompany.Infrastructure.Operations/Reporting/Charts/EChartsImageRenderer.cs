using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using VirtualCompany.Application.Reporting;
using VirtualCompany.Shared.Charts;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

/// <summary>Runs the bundled, offline ECharts renderer in an owned, bounded process.</summary>
public sealed class EChartsImageRenderer(IConfiguration configuration) : IChartImageRenderer, IDisposable
{
    private readonly SemaphoreSlim concurrency = new(2, 2);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int MaximumOutputCharacters = 12 * 1024 * 1024;

    public async Task<ChartImage> RenderAsync(ChartDefinition chart, int width, int height, CancellationToken cancellationToken)
    {
        if (width is < 320 or > 2400 || height is < 200 or > 1600)
            throw new ReportingException("report_chart_dimensions_invalid", "Chart export dimensions are outside the supported range.");
        await concurrency.WaitAsync(cancellationToken);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var directory = Path.Combine(AppContext.BaseDirectory, "charting");
            var script = Path.Combine(directory, "renderer.mjs");
            if (!File.Exists(script))
                throw new ReportingException("report_chart_runtime_unavailable", "The bundled report chart renderer is missing. Publish the charting assets with the application.");
            var start = new ProcessStartInfo
            {
                FileName = configuration["Reporting:Charts:NodePath"] ?? "node",
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add("--max-old-space-size=256");
            start.ArgumentList.Add(script);
            using var process = new Process { StartInfo = start };
            try
            {
                if (!process.Start()) throw new InvalidOperationException("Renderer could not start.");
                using var cancelled = timeout.Token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                });
                var output = ReadBoundedAsync(process.StandardOutput, MaximumOutputCharacters, timeout.Token);
                var errors = ReadBoundedAsync(process.StandardError, 16 * 1024, timeout.Token);
                var input = JsonSerializer.Serialize(new { chart, width, height, fontPath = FindFont(configuration) }, Json);
                if (input.Length > 2 * 1024 * 1024) throw new InvalidOperationException("Chart input exceeds the renderer limit.");
                await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token));
                timeout.Token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new InvalidOperationException("Renderer failed.");
                var result = JsonSerializer.Deserialize<RenderOutput>(await output, Json) ?? throw new InvalidOperationException("Renderer returned no output.");
                var png = Convert.FromBase64String(result.PngBase64);
                if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) || result.Width != width || result.Height != height)
                    throw new InvalidOperationException("Renderer returned an invalid image.");
                return new ChartImage(png, width, height, result.RendererVersion);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is not ReportingException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // No renderer output or report values are exposed in errors or logs.
                throw new ReportingException("report_chart_render_failed", "The chart could not be rendered. Check the configured Node executable and bundled chart assets, then retry.");
            }
            finally
            {
                try { if (process.Id > 0 && !process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
        }
        finally { concurrency.Release(); }
    }

    internal static string? FindFont(IConfiguration configuration) => new[]
    {
        configuration["Reporting:PdfFontPath"],
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"),
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf"
    }.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (text.Length + count > limit) throw new InvalidOperationException("Renderer output exceeds the limit.");
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }

    public void Dispose() => concurrency.Dispose();
    private sealed record RenderOutput(string PngBase64, int Width, int Height, string RendererVersion);
}
