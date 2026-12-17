using System.Runtime.InteropServices;

namespace VirtualCompany.Recorder.Tracks;

internal static class WasapiInterop
{
    public const string ProcessLoopbackDevice = @"VAD\Process_Loopback";
    public const uint Loopback = 0x00020000;
    public const uint EventCallback = 0x00040000;
    public const uint AutoConvertPcm = 0x80000000;
    public const uint Discontinuity = 0x1;
    public const uint Silent = 0x2;
    public const uint TimestampError = 0x4;

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern void CoUninitialize();

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int ActivateAudioInterfaceAsync(
        string interfacePath, in Guid interfaceId, nint activationParameters,
        [MarshalAs(UnmanagedType.Interface)] IWasapiActivationCallback completionHandler,
        out nint activation);

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessActivation
    {
        public int ActivationType;
        public uint ProcessId;
        public int ProcessMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ActivationBlob
    {
        public ushort Type;
        private ushort reserved1;
        private ushort reserved2;
        private ushort reserved3;
        public int Length;
        public nint Pointer;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSecond;
        public uint BytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long period, in WaveFormat format, nint sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, nint format, out nint closestMatch);
        [PreserveSig] int GetMixFormat(out nint format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(nint eventHandle);
        [PreserveSig] int GetService(in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWasapiActivationOperation
{
    [PreserveSig] int GetActivateResult(out int activationResult, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
}

[ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWasapiActivationCallback
{
    [PreserveSig] int ActivateCompleted(IWasapiActivationOperation operation);
}

[ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWasapiAgileObject { }
