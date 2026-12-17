using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using VirtualCompany.Shared.Contracts.Marketing;
using static VirtualCompany.Recorder.Tracks.WasapiInterop;

namespace VirtualCompany.Recorder.Tracks;

internal static class WasapiApplicationCapture
{
    private const int SampleRate = 48_000;
    private const int ChannelCount = 2;
    private const int BytesPerFrame = ChannelCount * sizeof(short);
    private const string Kind = IndependentTrackCapture.AppAudio;
    private const string FileName = "app-audio.wav";

    public static TrackOutcome Record(TrackCaptureOptions options, uint processId, CancellationToken stop)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            return TrackOutcome.Failed(Kind, "process_loopback_unsupported");
        if (processId == 0)
            return TrackOutcome.Failed(Kind, "process_unavailable");

        var framesWritten = 0L;
        var startTicks = -1L;
        var interrupted = false;
        var outputReady = false;
        try
        {
            Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0));
            try
            {
                using var ready = new AutoResetEvent(false);
                var client = Activate(processId, stop);
                try
                {
                    var format = new WaveFormat
                    {
                        FormatTag = 1,
                        Channels = ChannelCount,
                        SamplesPerSecond = SampleRate,
                        BytesPerSecond = SampleRate * BytesPerFrame,
                        BlockAlign = BytesPerFrame,
                        BitsPerSample = sizeof(short) * 8,
                    };
                    Marshal.ThrowExceptionForHR(client.Initialize(0, Loopback | EventCallback | AutoConvertPcm, 0, 0, in format, 0));
                    var captureId = typeof(IAudioCaptureClient).GUID;
                    Marshal.ThrowExceptionForHR(client.GetService(in captureId, out var captureObject));
                    try
                    {
                        var capture = (IAudioCaptureClient)captureObject;
                        Marshal.ThrowExceptionForHR(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
                        using (var wave = new PcmWaveFile(Path.Combine(options.Directory, FileName), SampleRate, ChannelCount))
                        {
                            Marshal.ThrowExceptionForHR(client.Start());
                            try
                            {
                                var handles = new[] { stop.WaitHandle, ready };
                                while (WaitHandle.WaitAny(handles) == 1)
                                    Drain(capture, wave, options, ref startTicks);

                                Drain(capture, wave, options, ref startTicks);
                            }
                            catch (Exception ex) when (IndependentTrackCapture.IsCaptureFailure(ex))
                            {
                                ReportFailure(ex);
                                interrupted = true;
                            }
                            finally
                            {
                                interrupted |= client.Stop() < 0;
                                framesWritten = wave.FramesWritten;
                            }
                        }

                        outputReady = true;
                    }
                    finally { Marshal.ReleaseComObject(captureObject); }
                }
                finally { Marshal.ReleaseComObject(client); }
            }
            finally { CoUninitialize(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return TrackOutcome.Failed(Kind, "no_samples");
        }
        catch (Exception ex) when (IndependentTrackCapture.IsCaptureFailure(ex))
        {
            ReportFailure(ex);
            return TrackOutcome.Failed(Kind, "process_audio_unavailable");
        }

        if (!outputReady || framesWritten == 0 || startTicks < 0)
            return TrackOutcome.Failed(Kind, "no_samples");

        var offset = OffsetMilliseconds(options, startTicks);
        var duration = Math.Max(1, framesWritten * 1000 / SampleRate);
        var track = new MarketingRecordingTrack(Kind, Kind, options.ApplicationName ?? Kind, FileName, "audio/wav", offset, duration);
        return new TrackOutcome(track, interrupted ? new TrackCaptureFailure(Kind, "interrupted") : null);
    }

    private static IAudioClient Activate(uint processId, CancellationToken stop)
    {
        const int activationTypeProcessLoopback = 1;
        const int includeTargetProcessTree = 0;
        const ushort variantTypeBlob = 65;
        stop.ThrowIfCancellationRequested();

        var parameters = new ProcessActivation
        {
            ActivationType = activationTypeProcessLoopback,
            ProcessId = processId,
            ProcessMode = includeTargetProcessTree,
        };
        var callback = new WasapiActivationCompletion();
        var activationLength = Marshal.SizeOf<ProcessActivation>();
        var variantLength = Marshal.SizeOf<ActivationBlob>();
        var blobPointer = Marshal.AllocCoTaskMem(variantLength + activationLength);
        nint operation = 0;
        var handedOff = false;
        try
        {
            var dataPointer = nint.Add(blobPointer, variantLength);
            Marshal.StructureToPtr(parameters, dataPointer, fDeleteOld: false);
            var blob = new ActivationBlob { Type = variantTypeBlob, Length = activationLength, Pointer = dataPointer };
            Marshal.StructureToPtr(blob, blobPointer, fDeleteOld: false);
            var id = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(ProcessLoopbackDevice, in id, blobPointer, callback, out operation));
            try { return callback.Result.Task.WaitAsync(TimeSpan.FromSeconds(8), stop).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // Native activation has no cancellation method. Keep the arguments and async operation alive until completion.
                _ = callback.Result.Task.ContinueWith(late =>
                {
                    try
                    {
                        if (late.IsCompletedSuccessfully)
                            Marshal.ReleaseComObject(late.Result);
                        else
                            _ = late.Exception;
                    }
                    finally { ReleaseActivation(operation, blobPointer); }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                handedOff = true;
                throw;
            }
        }
        finally
        {
            if (!handedOff)
                ReleaseActivation(operation, blobPointer);
            GC.KeepAlive(callback);
        }
    }

    private static void ReleaseActivation(nint operation, nint blobPointer)
    {
        if (operation != 0)
            Marshal.Release(operation);
        Marshal.FreeCoTaskMem(blobPointer);
    }

    private static unsafe void Drain(IAudioCaptureClient capture, PcmWaveFile wave, TrackCaptureOptions options, ref long firstPacketTicks)
    {
        while (true)
        {
            Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out var remaining));
            if (remaining == 0)
                return;

            Marshal.ThrowExceptionForHR(capture.GetBuffer(out var data, out var frames, out var flags, out _, out var packetClock));
            if (frames == 0)
                return;

            var isFirstPacket = firstPacketTicks < 0;
            try
            {
                var now = CounterAsTimeSpanTicks(Stopwatch.GetTimestamp());
                var validClock = (flags & TimestampError) == 0 && packetClock <= long.MaxValue
                    && Math.Abs((long)packetClock - now) < TimeSpan.TicksPerSecond * 10;
                var packetTicks = validClock ? (long)packetClock : now - frames * TimeSpan.TicksPerSecond / SampleRate;
                if (isFirstPacket)
                    firstPacketTicks = packetTicks;

                var skip = 0;
                if (validClock)
                {
                    // Bound drift and preserve real gaps between packets against the same QPC used by the video capture.
                    var expectedFrame = (packetTicks - firstPacketTicks) * SampleRate / TimeSpan.TicksPerSecond;
                    var difference = expectedFrame - wave.FramesWritten;
                    var tolerance = (flags & Discontinuity) != 0 ? SampleRate / 100 : SampleRate / 25;
                    if (Math.Abs(difference) > SampleRate * 5)
                        throw new IOException("capture_clock_interrupted");
                    if (difference > tolerance)
                        wave.WriteSilence(difference);
                    else if (difference < -tolerance)
                        skip = (int)Math.Min(-difference, frames);
                }

                var remainingFrames = (int)frames - skip;
                if ((flags & Silent) != 0)
                    wave.WriteSilence(remainingFrames);
                else if (remainingFrames > 0)
                    wave.WriteSamples(new ReadOnlySpan<byte>((byte*)data + skip * BytesPerFrame, remainingFrames * BytesPerFrame));
            }
            finally { Marshal.ThrowExceptionForHR(capture.ReleaseBuffer(frames)); }

            if (isFirstPacket)
                IndependentTrackCapture.NotifyStarted(options, Kind, OffsetMilliseconds(options, firstPacketTicks));
        }
    }

    private static long OffsetMilliseconds(TrackCaptureOptions options, long firstPacketTicks)
        => Math.Max(0, (firstPacketTicks - CounterAsTimeSpanTicks(options.SessionStartTimestamp)) / TimeSpan.TicksPerMillisecond);

    private static long CounterAsTimeSpanTicks(long counter)
        => (long)(counter * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));

    private static void ReportFailure(Exception ex)
        => Trace.TraceWarning("WASAPI application loopback failed ({0}, 0x{1:X8}).", ex.GetType().Name, ex.HResult);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class WasapiActivationCompletion : IWasapiActivationCallback, IWasapiAgileObject
{
    internal TaskCompletionSource<IAudioClient> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int ActivateCompleted(IWasapiActivationOperation operation)
    {
        try
        {
            Marshal.ThrowExceptionForHR(operation.GetActivateResult(out var result, out var audioClient));
            Marshal.ThrowExceptionForHR(result);
            Result.TrySetResult((IAudioClient)audioClient!);
        }
        catch (Exception ex)
        {
            Result.TrySetException(ex);
        }

        return 0;
    }
}
