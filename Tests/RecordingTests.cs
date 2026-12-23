using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using Brutal.FmodApi;
using KSATelemetryOverlay.Recording;
using KSATelemetryOverlay.Telemetry;
using Xunit;

namespace KSATelemetryOverlay.Tests;

/// The encoder tests need FFmpeg and pass without checking anything where it is not installed.
public class RecordingTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly string? _ffmpeg = FfmpegEncoder.FindFfmpeg(null, null);

    [Fact]
    public unsafe void AudioKeepsGoingPastTwoBillionSamples()
    {
        GameAudioCapture audio = new();
        FieldInfo written = typeof(GameAudioCapture).GetField("_writePos", Private)!;
        FieldInfo read = typeof(GameAudioCapture).GetField("_readPos", Private)!;
        var callback = typeof(GameAudioCapture).GetMethod("DspRead", Private)!.CreateDelegate<DspReadCallback>(audio);
        long start = int.MaxValue - 3000L;
        typeof(GameAudioCapture).GetField("_isRecording", Private)!.SetValue(audio, true);
        written.SetValue(audio, start);
        read.SetValue(audio, start);

        float[] input = new float[2048], output = new float[2048];
        int channels = 2;

        for (int i = 0; i < 4; i++)
        {
            fixed (float* from = input, to = output)
            {
                Assert.Equal(Result.Ok, callback(null, from, to, 1024, 2, &channels));
            }
        }

        Assert.Equal(start + 4 * 2048, written.GetValue(audio));
    }

    [Theory]
    [InlineData(1000L, 1000u, 1036u)]
    [InlineData(5_000_000_000L, uint.MaxValue, uint.MaxValue)]
    public void WavHeaderHandlesLongRecordings(long bytes, uint data, uint chunk)
    {
        byte[] header = new byte[44];
        GameAudioCapture.WriteWavHeader(header, bytes, 48000, 2);
        Assert.Equal(chunk, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
        Assert.Equal(data, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(40)));
    }

    [Fact]
    public void LogEntriesShareEnginesUntilTheDiagramChanges()
    {
        TelemetrySnapshot live = new() { SurfaceSpeed = 12 };
        live.Engines.Add(new EngineSample { Status = EngineStatus.Nominal, SizeFactor = 1f });
        TelemetryLogEntry first = new(0, live, null, []);

        live.Engines[0] = live.Engines[0] with { ChamberPressure = 5f };
        TelemetryLogEntry second = new(1, live, first.Engines, []);
        Assert.Same(first.Engines, second.Engines);

        live.Engines[0] = live.Engines[0] with { Status = EngineStatus.Starved };
        TelemetryLogEntry third = new(2, live, second.Engines, []);
        Assert.NotSame(second.Engines, third.Engines);

        TelemetrySnapshot replay = new();
        first.CopyTo(replay);
        Assert.Equal(EngineStatus.Nominal, Assert.Single(replay.Engines).Status);
        Assert.Equal(12, replay.SurfaceSpeed);
    }

    [Fact]
    public void AskingForTheEncoderDoesNotWaitForDetection()
    {
        if (_ffmpeg is null) return;

        FfmpegEncoder.InvalidateCodecCache();
        FfmpegEncoder.WarmUpCodecDetection(_ffmpeg);
        Thread.Sleep(20);

        Stopwatch timer = Stopwatch.StartNew();
        FfmpegEncoder.TryGetCachedCodec(_ffmpeg, out _);
        Assert.True(timer.ElapsedMilliseconds < 50, $"waited {timer.ElapsedMilliseconds} ms");

        Assert.True(SpinWait.SpinUntil(() => FfmpegEncoder.TryGetCachedCodec(_ffmpeg, out _), 20_000));
    }

    [Fact]
    public void RecordedColoursSurviveBothPasses()
    {
        if (_ffmpeg is null) return;

        const int width = 1280, height = 720, frames = 5;
        string folder = Directory.CreateTempSubdirectory("overlay-test").FullName;

        try
        {
            string clean = Path.Combine(folder, "clean.mp4"), final = Path.Combine(folder, "final.mp4");
            byte[] scene = Solid(width * height, 224, 48, 32, 255);

            // Thirds: no overlay, half-transparent green and opaque green, premultiplied as rendered
            byte[] hud = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                byte[] pixel = (i % width * 3 / width) switch { 0 => [0, 0, 0, 0], 1 => [15, 100, 30, 128], _ => [30, 200, 60, 255] };
                pixel.CopyTo(hud, i * 4);
            }

            FfmpegEncoder.Unpremultiply(hud);

            FfmpegEncoder encoder = new();
            Assert.True(encoder.Start(_ffmpeg, clean, width, height, 30, "libx264"));
            Assert.True(encoder.WriteFrame(scene, frames));
            Assert.True(encoder.Stop(20_000).Success);

            Assert.True(encoder.StartCompositor(_ffmpeg, clean, final, width, height, 30, "libx264", frames / 30.0));
            Assert.True(encoder.WriteFrame(hud, frames));
            Assert.True(encoder.Stop(20_000).Success);

            // Decoded the way a player does it: BT.709 for HD
            byte[] shown = Run(_ffmpeg, "-v", "error", "-i", final, "-vf",
                "scale=in_color_matrix=bt709:in_range=tv,format=rgb24", "-frames:v", "1", "-f", "rawvideo", "-");
            int row = height / 2 * width * 3;
            Near([224, 48, 32], shown.AsSpan(row + 100 * 3, 3));
            Near([127, 124, 46], shown.AsSpan(row + width / 2 * 3, 3));
            Near([30, 200, 60], shown.AsSpan(row + (width - 100) * 3, 3));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static byte[] Solid(int pixels, byte r, byte g, byte b, byte a)
    {
        byte[] data = new byte[pixels * 4];
        for (int i = 0; i < data.Length; i += 4) { data[i] = r; data[i + 1] = g; data[i + 2] = b; data[i + 3] = a; }
        return data;
    }

    private static void Near(byte[] expected, ReadOnlySpan<byte> actual)
    {
        for (int i = 0; i < 3; i++) Assert.InRange(actual[i], expected[i] - 5, expected[i] + 5);
    }

    private static byte[] Run(string file, params string[] args)
    {
        using Process process = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true })!;
        using MemoryStream output = new();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        return output.ToArray();
    }
}
