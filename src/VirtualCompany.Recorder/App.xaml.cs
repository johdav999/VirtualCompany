using System.IO;
using System.IO.Pipes;
using System.Windows;

namespace VirtualCompany.Recorder;

public partial class App : System.Windows.Application
{
    private const string ActivationName = "VirtualCompany.Recorder.Activation.v1";
    private Mutex? instance;
    private CancellationTokenSource? activation;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var uri = e.Args.FirstOrDefault();
        var title = LaunchTitle(uri);
        instance = new Mutex(true, "Local\\" + ActivationName, out var first);
        if (!first)
        {
            using var client = new NamedPipeClientStream(".", ActivationName, PipeDirection.Out);
            try
            {
                client.Connect(1500);
                using var writer = new StreamWriter(client);
                writer.Write(uri is { Length: <= 2400 } ? uri : string.Empty);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { }
            instance.Dispose();
            instance = null;
            Shutdown();
            return;
        }

        var window = new MainWindow(title);
        MainWindow = window;
        window.Show();
        activation = new CancellationTokenSource();
        _ = ListenAsync(window, activation.Token);
    }

    private static async Task ListenAsync(MainWindow window, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var server = new NamedPipeServerStream(ActivationName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token);
                try
                {
                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    requestTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                    using var reader = new StreamReader(server);
                    var buffer = new char[2401];
                    var count = await reader.ReadBlockAsync(buffer.AsMemory(), requestTimeout.Token);
                    if (count > 2400) continue;
                    var request = new string(buffer, 0, count);
                    if (TryReadCommand(request, out var action, out var code)) window.HandleBrowserCommand(action, code);
                    else if (count == 0 || request.Equals("virtualcompany-recorder:record", StringComparison.OrdinalIgnoreCase) || LaunchTitle(request) is not null)
                        window.ActivateFromBrowser(LaunchTitle(request));
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activation?.Cancel();
        activation?.Dispose();
        instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }

    internal static string? LaunchTitle(string? argument)
    {
        const string prefix = "virtualcompany-recorder:record?title=";
        if (argument is null || argument.Length > 2400 || !argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return CleanTitle(Uri.UnescapeDataString(argument[prefix.Length..]));
    }

    private static bool TryReadCommand(string request, out string action, out string code)
    {
        const string prefix = "virtualcompany-recorder:request?action=";
        action = code = string.Empty;
        if (!request.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var separator = request.IndexOf("&code=", prefix.Length, StringComparison.Ordinal);
        if (separator < 0) return false;
        action = request[prefix.Length..separator];
        code = request[(separator + 6)..];
        return action is "start" or "stop" or "test" or "mark" && code.Length == 32 && code.All(Uri.IsHexDigit);
    }

    private static string? CleanTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var result = new string(value.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(120).ToArray()).Trim();
        return result.Length == 0 ? null : result;
    }
}
