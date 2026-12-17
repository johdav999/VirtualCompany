using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.Win32;
using VirtualCompany.Recorder.Capture;
using VirtualCompany.Recorder.Tracks;

namespace VirtualCompany.Recorder;

public partial class MainWindow : Window
{
    private const int ToggleKey = 1, MarkerKey = 2, TestKey = 3;
    private readonly bool swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Virtual Company", "Recordings");
    private MediaTools? tools;
    private RecordingSession? session;
    private string? lastFolder;
    private bool ready;
    private bool busy;
    private bool hotkeys;
    private bool test;
    private bool closing;
    private long markerCount;
    private string? captureHint;
    private string? browserCode;
    private DateTimeOffset browserCodeExpires;
    private WebApplication? previewServer;
    private TimeSpan testEnds;
    private TimeSpan nextDiskCheck;

    public MainWindow(string? suggestedTitle)
    {
        InitializeComponent();
        Title = Heading.Text = Text("Virtual Company Recorder", "Virtual Company Inspelare");
        Intro.Text = Text("Capture a window, display, or game. Each source is saved to your computer.", "Spela in ett fönster, en skärm eller ett spel. Varje källa sparas på din dator.");
        SetupTitle.Text = Text("Capture setup", "Inspelningsinställningar");
        TakeLabel.Content = Text("Take name", "Namn på tagning");
        ModeLabel.Content = Text("Capture mode", "Inspelningsläge");
        PictureLabel.Content = Text("Picture source", "Bildkälla");
        ObsLabel.Content = Text("OBS password", "OBS-lösenord");
        AppAudioLabel.Content = Text("App audio", "Appljud");
        MicrophoneLabel.Content = Text("Microphone", "Mikrofon");
        WebcamLabel.Content = Text("Webcam", "Webbkamera");
        LocalTitle.Text = Text("Local recording", "Lokal inspelning");
        OpenLibraryButton.Content = Text("Open recordings", "Öppna inspelningar");
        ChangeFolderButton.Content = Text("Change folder", "Byt mapp");
        BrowserButton.Content = Text("Allow browser control", "Tillåt styrning från webben");
        RefreshButton.Content = Text("Refresh sources", "Uppdatera källor");
        TestButton.Content = Text("10-second test", "10 sekunders test");
        MarkButton.Content = Text("Add marker", "Lägg till markör");
        OpenTakeButton.Content = Text("Open take folder", "Öppna tagningens mapp");
        ReviewTestButton.Content = Text("Play test", "Spela upp test");
        FolderPath.Text = root;
        TakeTitle.Text = suggestedTitle ?? string.Empty;
        Mode.ItemsSource = new[] { new Choice("windows", Text("Window", "Fönster")), new Choice("monitor", Text("Display", "Skärm")),
            new Choice("obs", Text("OBS Game Capture", "OBS-spelinspelning")) };
        Mode.SelectedIndex = 0;
        timer.Tick += Tick;
        Closed += (_, _) => { if (previewServer is not null) _ = previewServer.DisposeAsync(); };
        ready = true;
        ApplyMode();
        UpdateControls();
    }

    private string Text(string en, string sv) => swedish ? sv : en;
    private string CaptureMode => (Mode.SelectedItem as Choice)?.Id ?? "windows";

    private async void OnLoaded(object sender, RoutedEventArgs e) => await RefreshAsync(recover: true);
    private async void Refresh(object sender, RoutedEventArgs e) => await RefreshAsync(recover: false);

    private async Task RefreshAsync(bool recover)
    {
        if (busy || session is not null) return;
        busy = true;
        UpdateControls();
        ShowStatus(Text("Checking capture sources…", "Kontrollerar inspelningskällor…"));
        try
        {
            ApplyMode();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            tools = await MediaTools.LocateAsync(timeout.Token);
            var devices = await IndependentTrackCapture.ListDevicesAsync(tools.Ffmpeg, timeout.Token);
            SetDevices(Microphone, devices, "microphone");
            SetDevices(Webcam, devices, "webcam");
            var recovered = recover ? await RecordingSession.RecoverAsync(tools, root, timeout.Token) : 0;
            ShowStatus(recovered > 0 ? Text($"Recovered {recovered} interrupted take(s). Open recordings to inspect them.",
                $"Återställde {recovered} avbrutna tagningar. Öppna inspelningarna för att granska dem.") : ModeStatus());
        }
        catch (Exception ex) when (IsCaptureError(ex)) { ShowStatus(Failure(ex)); }
        finally { busy = false; UpdateControls(); }
    }

    private void SetDevices(ComboBox selector, IReadOnlyList<CaptureDevice> devices, string kind)
    {
        var existingId = (selector.SelectedItem as Choice)?.Id;
        var list = new[] { new Choice(null, Text("Off", "Av")) }
            .Concat(devices.Where(x => x.Kind == kind).Select(x => new Choice(x.Id, x.Name))).ToArray();
        selector.ItemsSource = list;
        selector.SelectedItem = list.FirstOrDefault(x => x.Id == existingId) ?? list[0];
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        ApplyMode();
        ShowStatus(ModeStatus());
        UpdateControls();
    }

    private void PictureChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        UpdateControls();
        if (!busy && session is null) ShowStatus(ModeStatus());
    }

    private void ObsPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        UpdateControls();
        if (!busy && session is null) ShowStatus(ModeStatus());
    }

    private void ApplyMode()
    {
        var mode = CaptureMode;
        var windows = WindowsSources.Windows();
        var previousPicture = Picture.SelectedItem as WindowsSource;
        var pictures = mode == "monitor" ? WindowsSources.Monitors() : windows;
        Picture.ItemsSource = pictures;
        Picture.SelectedItem = previousPicture is null ? null : pictures.FirstOrDefault(x => x.Handle == previousPicture.Handle);
        var previousAudio = AppAudio.SelectedItem as WindowsSource;
        var audio = new List<WindowsSource> { new(0, null, Text("Off", "Av")) };
        if (mode == "windows") audio.Add(new WindowsSource(-1, null, Text("Selected window", "Valt fönster")));
        audio.AddRange(windows.GroupBy(x => x.ProcessId).Select(x => x.First()));
        AppAudio.ItemsSource = audio;
        AppAudio.SelectedItem = audio.FirstOrDefault(x => x.Handle == previousAudio?.Handle) ?? audio[0];
        Picture.Visibility = PictureLabel.Visibility = mode == "obs" ? Visibility.Collapsed : Visibility.Visible;
        ObsPassword.Visibility = ObsLabel.Visibility = mode == "obs" ? Visibility.Visible : Visibility.Collapsed;
        ModeHelp.Text = mode switch
        {
            "obs" => Text("Use an OBS scene containing only Game Capture. Enable the password-protected WebSocket server on port 4455. Select app audio and camera here for separate tracks.",
                "Använd en OBS-scen med enbart Spelinspelning. Aktivera den lösenordsskyddade WebSocket-servern på port 4455. Välj appljud och kamera här för separata spår."),
            "monitor" => Text("Use display capture when pop-up menus or dialogs appear in separate windows.",
                "Spela in skärmen när menyer eller dialogrutor visas i separata fönster."),
            _ => Text("Select the window to record. Windows capture uses a 1080p canvas and up to 60 frames per second.",
                "Välj fönstret att spela in. Fönsterinspelning använder 1080p och upp till 60 bilder per sekund.")
        };
    }

    private string ModeStatus()
    {
        if (tools is null) return Message("media_tools_missing");
        if (CaptureMode != "obs" && !tools.HasGraphicsCapture) return Message("graphics_filter_missing");
        if (CaptureMode == "obs" && !HasObsPassword()) return Text("Enter the OBS WebSocket password.", "Ange lösenordet för OBS WebSocket.");
        if (CaptureMode != "obs" && Picture.SelectedItem is null) return Text("Choose a picture source to get started.", "Välj en bildkälla för att komma igång.");
        return Text("Ready to record.", "Redo att spela in.");
    }

    private bool HasObsPassword()
    {
        using var password = ObsPassword.SecurePassword;
        return password.Length > 0;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(HotkeyMessage);
        const uint modifiers = 0x4000 | 0x0002 | 0x0004;
        var toggle = RegisterHotKey(handle, ToggleKey, modifiers, 0x78);
        var mark = RegisterHotKey(handle, MarkerKey, modifiers, 0x79);
        var check = RegisterHotKey(handle, TestKey, modifiers, 0x7A);
        hotkeys = toggle && mark && check;
        if (!hotkeys)
        {
            UnregisterHotKey(handle, ToggleKey);
            UnregisterHotKey(handle, MarkerKey);
            UnregisterHotKey(handle, TestKey);
        }
        HotkeyHelp.Text = hotkeys
            ? Text("Ctrl+Shift+F9 start/stop  ·  F10 marker  ·  F11 test (hold Ctrl+Shift)",
                "Ctrl+Skift+F9 start/stopp  ·  F10 markör  ·  F11 test (håll ned Ctrl+Skift)")
            : Text("A global shortcut is already in use. The recorder buttons are available.",
                "Ett globalt kortkommando används redan. Inspelarens knappar är tillgängliga.");
        Closed += (_, _) =>
        {
            UnregisterHotKey(handle, ToggleKey);
            UnregisterHotKey(handle, MarkerKey);
            UnregisterHotKey(handle, TestKey);
        };
    }

    private nint HotkeyMessage(nint handle, int message, nint id, nint key, ref bool handled)
    {
        if (message != 0x0312) return 0;
        handled = true;
        switch ((int)id)
        {
            case ToggleKey: _ = ToggleAsync(false); break;
            case MarkerKey: Mark(); break;
            case TestKey: if (session is null) _ = ToggleAsync(true); break;
        }
        return 0;
    }

    private async void ToggleCapture(object sender, RoutedEventArgs e) => await ToggleAsync(false);
    private async void RunTest(object sender, RoutedEventArgs e) => await ToggleAsync(true);
    private void AddMarker(object sender, RoutedEventArgs e) => Mark();

    private async Task ToggleAsync(bool shortTest)
    {
        if (busy || closing) return;
        if (session is not null) { await FinishAsync(); return; }
        if (tools is null) { ShowStatus(Message("media_tools_missing")); return; }
        var picture = CaptureMode == "obs" ? null : Picture.SelectedItem as WindowsSource;
        var audio = AppAudio.SelectedItem as WindowsSource;
        var audioSource = audio?.Handle == -1 ? picture : audio;
        var mic = Microphone.SelectedItem as Choice;
        var camera = Webcam.SelectedItem as Choice;
        if (CaptureMode == "obs" && string.IsNullOrEmpty(ObsPassword.Password)) { ShowStatus(Message("obs_auth_required")); return; }
        var title = string.IsNullOrWhiteSpace(TakeTitle.Text) ? Text("New take", "Ny tagning") : TakeTitle.Text.Trim();
        if (shortTest) title += Text(" · test", " · test");
        var options = new RecordingOptions(title, CaptureMode, picture, audioSource?.ProcessId, mic?.Id, camera?.Id,
            CaptureMode == "obs" ? ObsPassword.Password : string.Empty, root, Text("OBS Game Capture", "OBS-spelinspelning"),
            audioSource?.Name, mic?.Name, camera?.Name);
        busy = true;
        UpdateControls();
        ShowStatus(Text("Starting capture…", "Startar inspelning…"));
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            session = await RecordingSession.StartAsync(tools, options, timeout.Token);
            lastFolder = null;
            test = shortTest;
            testEnds = session.Elapsed + TimeSpan.FromSeconds(10);
            nextDiskCheck = TimeSpan.Zero;
            markerCount = 0;
            captureHint = null;
            ShowCaptureStatus();
            timer.Start();
        }
        catch (Exception ex) when (IsCaptureError(ex)) { ShowStatus(Failure(ex)); }
        finally { busy = false; UpdateControls(); }
    }

    private void Mark()
    {
        if (session is null || busy) return;
        try
        {
            var time = TimeSpan.FromMilliseconds(session.Mark());
            markerCount++;
            captureHint = Text($"Marker added at {Time(time)}.", $"Markör tillagd vid {Time(time)}.");
        }
        catch (Exception ex) when (IsCaptureError(ex)) { captureHint = Failure(ex); }
        ShowCaptureStatus();
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (session is null || busy) return;
        try
        {
            if (session.SourceEnded) await FinishAsync("graphics_interrupted");
            else if (test && session.Elapsed >= testEnds || session.Elapsed >= TimeSpan.FromHours(4)) await FinishAsync();
            else if (session.Elapsed >= nextDiskCheck)
            {
                nextDiskCheck = session.Elapsed + TimeSpan.FromSeconds(5);
                if (session.LowDisk) await FinishAsync("disk_low");
            }
            ShowCaptureStatus();
        }
        catch (Exception ex) when (IsCaptureError(ex)) { await FinishAsync("disk_low"); }
    }

    private async Task FinishAsync(string? reason = null)
    {
        if (session is null || busy) return;
        var current = session;
        timer.Stop();
        busy = true;
        UpdateControls();
        ShowStatus(Text("Saving original tracks…", "Sparar originalspår…"));
        try
        {
            var result = await current.StopAsync(reason);
            lastFolder = current.Folder;
            var warning = string.Join(" ", result.Errors.Distinct().Select(Message));
            ShowStatus(result.Manifest.State == "completed"
                ? Text("Take saved. Import its folder in Marketing → Record.", "Tagningen är sparad. Importera mappen i Marknadsföring → Spela in.")
                : Text("The take ended with missing or interrupted tracks. ", "Tagningen avslutades med saknade eller avbrutna spår. ") + warning);
        }
        catch (Exception ex) when (IsCaptureError(ex)) { lastFolder = current.Folder; ShowStatus(Failure(ex)); }
        finally
        {
            try { await current.DisposeAsync(); }
            catch (Exception ex) when (IsCaptureError(ex)) { ShowStatus(Failure(ex)); }
            session = null;
            busy = false;
            UpdateControls();
        }
    }

    private void UpdateControls()
    {
        SetupFields.IsEnabled = !busy && session is null;
        ChangeFolderButton.IsEnabled = SetupFields.IsEnabled;
        StartButton.Content = session is null ? Text("Start recording", "Starta inspelning") : Text("Stop recording", "Stoppa inspelning");
        var sourceReady = CaptureMode == "obs" ? HasObsPassword() :
            tools?.HasGraphicsCapture == true && Picture.SelectedItem is WindowsSource;
        StartButton.IsEnabled = !busy && (session is not null || tools is not null && sourceReady);
        TestButton.IsEnabled = StartButton.IsEnabled && session is null;
        MarkButton.IsEnabled = !busy && session is not null;
        MarkButton.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        OpenTakeButton.IsEnabled = lastFolder is not null;
        OpenTakeButton.Visibility = lastFolder is null ? Visibility.Collapsed : Visibility.Visible;
        ReviewTestButton.Visibility = test && lastFolder is not null && File.Exists(Path.Combine(lastFolder, "screen.mp4")) ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Time(TimeSpan value) => value.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);

    private void ShowCaptureStatus()
    {
        if (session is null) return;
        var elapsed = Time(session.Elapsed);
        var description = test ? Text("Test recording", "Testinspelning") : Text("Recording", "Spelar in");
        var markerTotal = Text($"{markerCount} markers", $"{markerCount} markörer");
        Status.Text = $"● {description}  {elapsed}  ·  {markerTotal}  {captureHint}";
    }

    private void ShowStatus(string message)
    {
        Status.Text = message;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OpenLibrary(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(root); OpenPath(root); }
        catch (Exception ex) when (IsCaptureError(ex)) { ShowStatus(Failure(ex)); }
    }

    private void OpenTake(object sender, RoutedEventArgs e) { if (lastFolder is not null) OpenPath(lastFolder); }
    private void ReviewTest(object sender, RoutedEventArgs e) { if (lastFolder is not null) OpenPath(Path.Combine(lastFolder, "screen.mp4")); }

    private void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) when (IsCaptureError(ex)) { ShowStatus(Failure(ex)); }
    }

    private async void ChangeFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Text("Choose a local recordings folder", "Välj en lokal inspelningsmapp") };
        if (dialog.ShowDialog(this) != true) return;
        root = dialog.FolderName;
        FolderPath.Text = root;
        await RefreshAsync(recover: true);
    }

    internal void ActivateFromBrowser(string? title)
    {
        if (!busy && session is null && title is not null) TakeTitle.Text = title;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private async void ChangeBrowserControl(object sender, RoutedEventArgs e)
    {
        if (browserCode is not null && DateTimeOffset.UtcNow < browserCodeExpires)
        {
            browserCode = null;
            BrowserButton.Content = Text("Allow browser control", "Tillåt styrning från webben");
            BrowserControlHelp.Visibility = Visibility.Collapsed;
            return;
        }

        var code = RandomNumberGenerator.GetHexString(32);
        try { Clipboard.SetText(code); }
        catch (ExternalException)
        {
            ShowStatus(Text("The clipboard is unavailable. Try again to copy a code.", "Urklipp är inte tillgängligt. Försök igen för att kopiera en kod."));
            return;
        }
        browserCode = code;
        browserCodeExpires = DateTimeOffset.UtcNow.AddHours(4);
        BrowserButton.Content = Text("Revoke browser control", "Återkalla styrning från webben");
        BrowserControlHelp.Text = Text("A temporary code was copied. Paste it in Marketing → Record for browser controls and live preview. The code expires in four hours.",
            "En tillfällig kod kopierades. Klistra in den i Marknadsföring → Spela in för att styra och förhandsvisa inspelningen. Koden upphör att gälla efter fyra timmar.");
        BrowserControlHelp.Visibility = Visibility.Visible;
        BrowserButton.IsEnabled = false;
        try { previewServer ??= await PreviewServer.StartAsync((key, ct) => Dispatcher.InvokeAsync(() => ReadBrowserPreviewAsync(key, ct), DispatcherPriority.Background, ct).Task.Unwrap()); }
        catch (Exception ex) when (IsCaptureError(ex))
        { ShowStatus(Text("The live preview port could not open. Browser controls are available.", "Porten för liveförhandsvisning gick inte att öppna. Styrning från webben är tillgänglig.")); }
        finally { BrowserButton.IsEnabled = true; }
    }

    private bool BrowserAuthorized(string code) => browserCode is not null && DateTimeOffset.UtcNow < browserCodeExpires &&
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(browserCode), System.Text.Encoding.ASCII.GetBytes(code.ToUpperInvariant()));

    private async Task<(bool Authorized, byte[]? Frame)> ReadBrowserPreviewAsync(string code, CancellationToken cancellationToken)
    {
        if (!BrowserAuthorized(code)) return (false, null);
        var active = session;
        if (active is null || busy || closing) return (true, null);
        var picture = await active.ReadPreviewAsync(cancellationToken);
        if (!BrowserAuthorized(code)) return (false, null);
        return (true, ReferenceEquals(active, session) && !busy && !closing ? picture : null);
    }

    internal void HandleBrowserCommand(string action, string code)
    {
        if (busy || closing || !BrowserAuthorized(code))
            return;

        switch (action)
        {
            case "start" when session is null: _ = ToggleAsync(false); break;
            case "stop" when session is not null: _ = FinishAsync(); break;
            case "test" when session is null: _ = ToggleAsync(true); break;
            case "mark": Mark(); break;
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (busy) { e.Cancel = true; return; }
        if (session is null || closing) return;
        e.Cancel = true;
        var choice = MessageBox.Show(this, Text("Stop recording and save this take?", "Stoppa inspelningen och spara tagningen?"), Title,
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (choice != MessageBoxResult.Yes) return;
        closing = true;
        await FinishAsync();
        Close();
    }

    private static bool IsCaptureError(Exception error) => error is RecorderException or IOException or UnauthorizedAccessException or
        InvalidOperationException or ArgumentException or Win32Exception or TimeoutException or OperationCanceledException;

    private string Failure(Exception error) => Message(error switch
    {
        RecorderException capture => capture.Code,
        TimeoutException or OperationCanceledException => "capture_timeout",
        IOException or UnauthorizedAccessException => "file_error",
        _ => "capture_failed"
    });

    private string Message(string code) => code switch
    {
        "media_tools_missing" => Text("Install FFmpeg and ffprobe, then refresh sources.", "Installera FFmpeg och ffprobe och uppdatera sedan källorna."),
        "graphics_filter_missing" => Text("Select an FFmpeg build with the Windows Graphics Capture filter, or use OBS mode.", "Välj en FFmpeg-version med filtret Windows Graphics Capture eller använd OBS-läget."),
        "source_missing" => Text("Select an open window or a connected display and try again.", "Välj ett öppet fönster eller en ansluten skärm och försök igen."),
        "app_audio_unsupported" => Text("Isolated app audio requires Windows build 20348 or later.", "Isolerat appljud kräver Windows-version 20348 eller senare."),
        "graphics_no_frames" => Text("No video frames were saved. Keep the source visible or try the display or OBS mode.", "Inga bildrutor sparades. Håll källan synlig eller prova skärm- eller OBS-läget."),
        "graphics_interrupted" => Text("Picture capture was interrupted.", "Bildinspelningen avbröts."),
        "capture_timeout" or "media_timeout" => Text("The capture tool timed out. Check the source and try a short test.", "Inspelningsverktyget svarade inte i tid. Kontrollera källan och gör ett kort test."),
        "disk_low" => Text("There is too little space in the recording location.", "Det finns för lite utrymme på inspelningsplatsen."),
        "obs_auth_required" => Text("Enable OBS WebSocket authentication and enter its password.", "Aktivera autentisering för OBS WebSocket och ange lösenordet."),
        "obs_connection_failed" => Text("Check that OBS is open, its WebSocket uses port 4455, and the password is correct.", "Kontrollera att OBS är öppet, att dess WebSocket använder port 4455 och att lösenordet stämmer."),
        "obs_already_recording" => Text("OBS is already recording. Save that take in OBS before starting another.", "OBS spelar redan in. Spara den tagningen i OBS innan du startar en ny."),
        "obs_file_missing" or "obs_remux_failed" => Text("The OBS video could not be imported. Check the original in the OBS output folder.", "OBS-videon gick inte att importera. Kontrollera originalet i OBS utdatamapp."),
        "obs_file_busy" => Text("OBS is still finalizing the original. Check the OBS output folder when it finishes.", "OBS slutför fortfarande originalet. Kontrollera OBS utdatamapp när det är klart."),
        "obs_short_picture" => Text("OBS saved less picture than the recording clock elapsed. Review picture and audio before editing.", "OBS sparade en kortare bildsekvens än inspelningstiden. Granska bild och ljud innan du redigerar."),
        "obs_request_failed" => Text("OBS rejected the recording command. Check its selected scene and output settings.", "OBS avvisade inspelningskommandot. Kontrollera vald scen och utdatainställningarna."),
        "appAudio_failed" => Text("App audio was unavailable.", "Appljudet var inte tillgängligt."),
        "microphone_failed" => Text("The microphone track was unavailable.", "Mikrofonspåret var inte tillgängligt."),
        "webcam_failed" => Text("The webcam track was unavailable.", "Webbkameraspåret var inte tillgängligt."),
        "tracks_interrupted" => Text("Audio or camera capture was interrupted.", "Ljud- eller kamerainspelningen avbröts."),
        "marker_limit" => Text("This take cannot accept another marker.", "Det går inte att lägga till fler markörer i tagningen."),
        "file_error" => Text("Could not access a recording file. Check the folder and available space.", "Det gick inte att komma åt en inspelningsfil. Kontrollera mappen och ledigt utrymme."),
        _ => Text("Capture could not finish. Check the source and try a short test.", "Inspelningen kunde inte slutföras. Kontrollera källan och gör ett kort test.")
    };

    private sealed record Choice(string? Id, string Name) { public override string ToString() => Name; }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint handle, int id);
}
