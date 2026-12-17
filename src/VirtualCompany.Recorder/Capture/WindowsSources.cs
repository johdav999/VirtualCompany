using System.Runtime.InteropServices;
using System.Text;

namespace VirtualCompany.Recorder.Capture;

internal sealed record WindowsSource(nint Handle, uint? ProcessId, string Name)
{
    public override string ToString() => Name;
}

internal static class WindowsSources
{
    private delegate bool WindowCallback(nint handle, nint data);
    private delegate bool MonitorCallback(nint handle, nint device, nint rect, nint data);

    public static IReadOnlyList<WindowsSource> Windows()
    {
        var result = new List<WindowsSource>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || GetWindow(handle, 4) != 0 ||
                DwmGetWindowAttribute(handle, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            GetWindowThreadProcessId(handle, out var process);
            if (process == Environment.ProcessId || process == 0)
                return true;

            var title = new StringBuilder(512);
            if (GetWindowText(handle, title, title.Capacity) > 0)
                result.Add(new WindowsSource(handle, process, title.ToString()));
            return true;
        }, 0);
        return result.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static IReadOnlyList<WindowsSource> Monitors()
    {
        var result = new List<WindowsSource>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(handle, ref info))
            {
                var name = info.DeviceName.Replace("\\\\.\\", "", StringComparison.Ordinal);
                result.Add(new WindowsSource(handle, null,
                    $"{name} · {info.Right - info.Left} × {info.Bottom - info.Top}"));
            }
            return true;
        }, 0);
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint device, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
}
