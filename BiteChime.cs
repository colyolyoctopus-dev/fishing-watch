using System.Media;
using System.Text;

namespace FishingListener;

sealed class BiteChime : IDisposable
{
    private readonly MemoryStream audio = new(CreateWave(), writable: false);
    private SoundPlayer? player;

    public void Play()
    {
        player ??= new SoundPlayer(audio);
        player.Play();
    }

    public void Dispose()
    {
        player?.Stop();
        player?.Dispose();
        audio.Dispose();
    }

    internal static byte[] CreateWave()
    {
        const int rate = 24000;
        const int frames = rate / 5;
        const int bytes = frames * sizeof(short);
        using var output = new MemoryStream(44 + bytes);
        using var writer = new BinaryWriter(output);
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);

        for (int i = 0; i < frames; i++)
        {
            double seconds = (double)i / rate;
            double fade = Math.Min(1, i / 160.0) * Math.Exp(-18 * seconds);
            double tone = Math.Sin(2 * Math.PI * 1046.5 * seconds)
                + 0.25 * Math.Sin(2 * Math.PI * 1568 * seconds);
            writer.Write((short)(tone * fade * 7000));
        }
        return output.ToArray();
    }
}
