using System.Buffers.Binary;
using NAudio.Wave;

namespace FishingListener;

sealed class LoopbackSamples
{
    private static readonly Guid PcmSubtype = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    private delegate float DecodeSample(ReadOnlySpan<byte> bytes);
    private readonly int channels;
    private readonly int bytesPerSample;
    private readonly int frameBytes;
    private readonly DecodeSample decode;
    private readonly byte[] pending;
    private int pendingCount;

    public LoopbackSamples(WaveFormat format)
    {
        channels = format.Channels;
        frameBytes = format.BlockAlign;
        bytesPerSample = format.BitsPerSample / 8;
        if (channels < 1 || bytesPerSample < 1 || format.BitsPerSample % 8 != 0
            || frameBytes != channels * bytesPerSample)
            throw new NotSupportedException($"Invalid playback frame layout: {format}");

        var encoding = format.Encoding;
        if (format is WaveFormatExtensible extensible)
        {
            encoding = extensible.SubFormat == PcmSubtype ? WaveFormatEncoding.Pcm
                : extensible.SubFormat == FloatSubtype ? WaveFormatEncoding.IeeeFloat
                : WaveFormatEncoding.Extensible;
        }

        decode = (encoding, format.BitsPerSample) switch
        {
            (WaveFormatEncoding.Pcm, 8) => bytes => (bytes[0] - 128) / 128f,
            (WaveFormatEncoding.Pcm, 16) => bytes => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
            (WaveFormatEncoding.Pcm, 24) => DecodePcm24,
            (WaveFormatEncoding.Pcm, 32) => bytes => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648f,
            (WaveFormatEncoding.IeeeFloat, 32) => bytes => Sanitize(BinaryPrimitives.ReadSingleLittleEndian(bytes)),
            (WaveFormatEncoding.IeeeFloat, 64) => bytes => Sanitize(BinaryPrimitives.ReadDoubleLittleEndian(bytes)),
            _ => throw new NotSupportedException($"Unsupported playback format: {format}")
        };
        pending = new byte[frameBytes];
    }

    private float[] mixed = [];

    // Decodes whole frames to mono and hands them to the analyzer as one block,
    // so the resampler runs per buffer instead of per sample.
    public float Feed(byte[] buffer, int count, SpectrumAnalyzer analyzer)
    {
        int frames = (pendingCount + count) / frameBytes;
        if (mixed.Length < frames)
            mixed = new float[frames];
        int produced = 0;
        float peak = Decode(buffer.AsSpan(0, count), mixed, ref produced);
        if (produced > 0)
            analyzer.Add(mixed.AsSpan(0, produced));
        return peak;
    }

    internal float Decode(ReadOnlySpan<byte> bytes, Span<float> output, ref int produced)
    {
        float peak = 0;
        if (pendingCount != 0)
        {
            int take = Math.Min(frameBytes - pendingCount, bytes.Length);
            bytes[..take].CopyTo(pending.AsSpan(pendingCount));
            pendingCount += take;
            bytes = bytes[take..];
            if (pendingCount < frameBytes)
                return 0;
            output[produced++] = DecodeFrame(pending, ref peak);
            pendingCount = 0;
        }

        while (bytes.Length >= frameBytes)
        {
            output[produced++] = DecodeFrame(bytes[..frameBytes], ref peak);
            bytes = bytes[frameBytes..];
        }

        bytes.CopyTo(pending);
        pendingCount = bytes.Length;
        return peak;
    }

    private float DecodeFrame(ReadOnlySpan<byte> frame, ref float peak)
    {
        float sum = 0;
        for (int channel = 0; channel < channels; channel++)
        {
            float sample = decode(frame.Slice(channel * bytesPerSample, bytesPerSample));
            peak = Math.Max(peak, Math.Abs(sample));
            sum += sample;
        }
        return sum / channels;
    }

    private static float DecodePcm24(ReadOnlySpan<byte> bytes)
    {
        int signed = (bytes[0] << 8) | (bytes[1] << 16) | (bytes[2] << 24);
        return signed / 2147483648f;
    }

    private static float Sanitize(double sample) =>
        double.IsFinite(sample) ? (float)Math.Clamp(sample, -1, 1) : 0;
}
