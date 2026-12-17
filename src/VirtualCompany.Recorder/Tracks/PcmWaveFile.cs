using System.IO;
using System.Text;

namespace VirtualCompany.Recorder.Tracks;

internal sealed class PcmWaveFile : IDisposable
{
    private static readonly byte[] Silence = new byte[16_384];
    private const int HeaderSize = 80;
    private readonly FileStream stream;
    private readonly BinaryWriter writer;
    private readonly int sampleRate;
    private readonly int channels;
    private readonly int bytesPerFrame;
    private long nextCheckpoint;

    public long FramesWritten { get; private set; }

    public PcmWaveFile(string path, int sampleRate, int channels)
    {
        this.sampleRate = sampleRate;
        this.channels = channels;
        bytesPerFrame = channels * sizeof(short);
        nextCheckpoint = sampleRate;
        stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65_536);
        writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        try { WriteHeader(); }
        catch
        {
            writer.Dispose();
            stream.Dispose();
            throw;
        }
    }

    public void WriteSamples(ReadOnlySpan<byte> samples)
    {
        stream.Write(samples);
        FramesWritten += samples.Length / bytesPerFrame;
        if (FramesWritten < nextCheckpoint)
            return;

        WriteHeader();
        nextCheckpoint = FramesWritten + sampleRate;
    }

    public void WriteSilence(long frames)
    {
        var bytes = frames * bytesPerFrame;
        while (bytes > 0)
        {
            var count = (int)Math.Min(Silence.Length, bytes);
            WriteSamples(Silence.AsSpan(0, count));
            bytes -= count;
        }
    }

    private void WriteHeader()
    {
        var dataBytes = FramesWritten * bytesPerFrame;
        var fileBytes = dataBytes + HeaderSize;
        var rf64 = fileBytes - 8 > uint.MaxValue;
        stream.Position = 0;
        writer.Write(rf64 ? "RF64"u8 : "RIFF"u8);
        writer.Write(rf64 ? uint.MaxValue : (uint)(fileBytes - 8));
        writer.Write("WAVE"u8);
        writer.Write(rf64 ? "ds64"u8 : "JUNK"u8);
        writer.Write(28);
        writer.Write(rf64 ? fileBytes - 8 : 0L);
        writer.Write(rf64 ? dataBytes : 0L);
        writer.Write(rf64 ? FramesWritten : 0L);
        writer.Write(0);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * bytesPerFrame);
        writer.Write((ushort)bytesPerFrame);
        writer.Write((ushort)(sizeof(short) * 8));
        writer.Write("data"u8);
        writer.Write(rf64 ? uint.MaxValue : (uint)dataBytes);
        writer.Flush();
        stream.Position = fileBytes;
    }

    public void Dispose()
    {
        try { WriteHeader(); }
        finally
        {
            writer.Dispose();
            stream.Dispose();
        }
    }
}
