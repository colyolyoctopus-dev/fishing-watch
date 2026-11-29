using NAudio.Dsp;
using NAudio.Wave;
using NVorbis;

namespace FishingListener;

sealed class Fingerprint
{
    public const int Bands = 12;
    public float[][] Envelope { get; }
    public float[][] Shape { get; }
    public int Length => Envelope.Length;

    private Fingerprint(float[][] frames)
    {
        Envelope = Normalize(frames, removeFrameMean: false);
        Shape = Normalize(frames, removeFrameMean: true);
        if (Envelope.Length == 0)
            throw new InvalidDataException("The sample has too little variation.");
    }

    private static float[][] Normalize(float[][] frames, bool removeFrameMean)
    {
        var centered = frames.Select(frame =>
        {
            float mean = removeFrameMean ? frame.Average() : 0;
            return frame.Select(value => value - mean).ToArray();
        }).ToArray();
        for (int band = 0; band < Bands; band++)
        {
            float mean = centered.Average(frame => frame[band]);
            foreach (var frame in centered)
                frame[band] -= mean;
        }

        float norm = MathF.Sqrt(centered.Sum(frame => frame.Sum(value => value * value)));
        if (norm < 1)
            return [];
        foreach (var frame in centered)
            for (int band = 0; band < Bands; band++)
                frame[band] /= norm;
        return centered;
    }
    public static bool TryFindSplash(IReadOnlyList<float> levels, out int from, out int to, out string error)
    {
        from = 0;
        to = 0;
        int peak = -1;
        for (int i = Math.Max(0, levels.Count - 150); i < levels.Count; i++)
            if (peak < 0 || levels[i] > levels[peak])
                peak = i;
        if (peak < 0 || levels[peak] < 0.000001f)
        {
            error = "No clear audio yet. Try again right after a bite.";
            return false;
        }
        from = Math.Max(0, peak - 30);
        to = Math.Min(levels.Count - 1, peak + 45);
        float limit = levels[peak] * 0.08f;
        while (from < peak && levels[from] < limit) from++;
        while (to > peak && levels[to] < limit) to--;
        if (to - from < 5)
        {
            error = "The sound was too short. Try another bite.";
            return false;
        }
        error = "";
        return true;
    }

    public static Fingerprint FromRecentSplash((float[] Spectrum, float Level)[] frames)
    {
        if (!TryFindSplash(frames.Select(frame => frame.Level).ToArray(), out int from, out int to, out string error))
            throw new InvalidDataException(error);
        return new Fingerprint(frames[from..(to + 1)].Select(frame => (float[])frame.Spectrum.Clone()).ToArray());
    }

    public static Fingerprint Load(string path)
    {
        var frames = new List<(float[] Spectrum, float Level)>();
        void Read(int rate, int channels, Func<float[], int, int, int> read)
        {
            var analyzer = new SpectrumAnalyzer(rate, (spectrum, level) => frames.Add((spectrum, level)));
            var samples = new float[2048 * channels];
            int count;
            int total = 0;
            while ((count = read(samples, 0, samples.Length)) > 0)
            {
                total += count / channels;
                if (total > rate * 5)
                    throw new InvalidDataException("Choose an isolated sound clip under five seconds.");
                for (int offset = 0; offset + channels <= count; offset += channels)
                {
                    float mixed = 0;
                    for (int channel = 0; channel < channels; channel++)
                        mixed += samples[offset + channel];
                    analyzer.Add(mixed / channels);
                }
            }
            for (int index = 0; index < rate / 40; index++)
                analyzer.Add(0);
        }

        if (Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new VorbisReader(path);
            Read(reader.SampleRate, reader.Channels, reader.ReadSamples);
        }
        else
        {
            using var reader = new MediaFoundationReader(path);
            var samples = reader.ToSampleProvider();
            Read(samples.WaveFormat.SampleRate, samples.WaveFormat.Channels,
                (buffer, offset, count) => samples.Read(buffer.AsSpan(offset, count)));
        }

        float peak = frames.Count == 0 ? 0 : frames.Max(frame => frame.Level);
        if (peak < 0.000001f)
            throw new InvalidDataException("The sample contains no usable audio.");
        int first = frames.FindIndex(frame => frame.Level >= peak * 0.04f);
        int last = frames.FindLastIndex(frame => frame.Level >= peak * 0.04f);
        int length = Math.Min(last - first + 1, 85);
        if (length < 6)
            throw new InvalidDataException("The sample is too short.");
        return new Fingerprint(frames.Skip(first).Take(length).Select(frame => frame.Spectrum).ToArray());
    }
}

sealed class SpectrumAnalyzer
{
    public const int SampleRate = 12000;
    public const int Hop = 120;
    private const int Size = 256;
    public float[]? LastHop { get; private set; }
    private static readonly float[] Window = Enumerable.Range(0, Size)
        .Select(i => 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (Size - 1))).ToArray();
    private static readonly int[] Edges = [2, 4, 6, 8, 11, 15, 20, 27, 36, 48, 64, 85, 112];
    private readonly Action<float[], float> onFrame;
    private readonly WdlResampler? resampler;
    private readonly float[] samples = new float[Size];
    private readonly Complex[] spectrum = new Complex[Size];
    private readonly float[] resampleOut = new float[4096];
    private int position, untilFrame = Size;

    public SpectrumAnalyzer(int inputRate, Action<float[], float> onFrame)
    {
        this.onFrame = onFrame;
        if (inputRate != SampleRate && inputRate > 0)
        {
            resampler = new WdlResampler();
            // Same mode as NAudio's WdlResamplingSampleProvider: interpolated IIR, not the boxcar decimator.
            resampler.SetMode(true, 2, false);
            resampler.SetFilterParms(0.97f, 0.7071f);
            resampler.SetFeedMode(true);
            resampler.SetRates(inputRate, SampleRate);
        }
    }

    public void Add(float sample) => Add([sample]);

    public void Add(ReadOnlySpan<float> block)
    {
        if (block.IsEmpty)
            return;
        if (resampler is null)
        {
            for (int i = 0; i < block.Length; i++)
                Push(block[i]);
            return;
        }

        int offset = 0;
        while (offset < block.Length)
        {
            int remaining = block.Length - offset;
            int needed = resampler.ResamplePrepare(remaining, 1, out Span<float> input);
            if (needed <= 0)
                break;
            int take = Math.Min(needed, remaining);
            block.Slice(offset, take).CopyTo(input);
            offset += take;
            int produced = resampler.ResampleOut(resampleOut, take, resampleOut.Length, 1);
            for (int i = 0; i < produced; i++)
                Push(resampleOut[i]);
        }
    }

    private void Push(float sample)
    {
        samples[position] = sample;
        position = (position + 1) % Size;
        if (--untilFrame != 0)
            return;
        untilFrame = Hop;
        var hop = new float[Hop];
        for (int i = 0; i < Hop; i++)
            hop[i] = samples[(position - Hop + i + Size) % Size];
        LastHop = hop;

        for (int i = 0; i < Size; i++)
        {
            spectrum[i].X = samples[(position + i) % Size] * Window[i];
            spectrum[i].Y = 0;
        }
        FastFourierTransform.FFT(true, 8, spectrum);
        var bands = new float[Fingerprint.Bands];
        float total = 0;
        for (int band = 0; band < bands.Length; band++)
        {
            float power = 0;
            for (int bin = Edges[band]; bin < Edges[band + 1]; bin++)
                power += spectrum[bin].X * spectrum[bin].X + spectrum[bin].Y * spectrum[bin].Y;
            total += power;
            bands[band] = MathF.Log(power / (Edges[band + 1] - Edges[band]) + 1e-10f);
        }
        onFrame(bands, total);
    }
}

sealed class Matcher
{
    private readonly List<(Fingerprint Fingerprint, string Source)> templates = [];
    private readonly object sync = new();
    private float[][] history;
    private int position, count;

    public Matcher(IEnumerable<(Fingerprint Fingerprint, string Source)> initial)
    {
        templates.AddRange(initial);
        if (templates.Count == 0)
            throw new ArgumentException("At least one template is required.", nameof(initial));
        history = new float[templates.Max(template => template.Fingerprint.Length)][];
    }

    // Learned clips arrive on the UI thread while the capture thread scores, so both paths share one lock.
    public void AddTemplate(Fingerprint template, string source)
    {
        lock (sync)
            AddTemplateCore(template, source);
    }

    private void AddTemplateCore(Fingerprint template, string source)
    {
        if (template.Length > history.Length)
        {
            var bigger = new float[template.Length][];
            for (int i = 0; i < count; i++)
                bigger[i] = history[(position - count + i + history.Length) % history.Length];
            history = bigger;
            position = count;
        }
        templates.Add((template, source));
    }

    // Official, learned, and user-added clips are scored together; the highest score wins.
    public float Add(float[] spectrum, float level, out string? source)
    {
        lock (sync)
            return AddCore(spectrum, level, out source);
    }

    private float AddCore(float[] spectrum, float level, out string? source)
    {
        source = null;
        history[position] = spectrum;
        position = (position + 1) % history.Length;
        count = Math.Min(count + 1, history.Length);
        if (level < 1e-8f)
            return 0;

        float best = 0;
        foreach (var template in templates)
        {
            if (count < template.Fingerprint.Length)
                continue;
            float score = Score(template.Fingerprint);
            if (score > best)
            {
                best = score;
                source = template.Source;
            }
        }
        return best;
    }

    private float Score(Fingerprint template)
    {
        int length = template.Length;
        int start = (position - length + history.Length) % history.Length;
        bool hasShape = template.Shape.Length > 0;
        Span<double> sums = stackalloc double[Fingerprint.Bands];
        sums.Clear();
        double envelopeDot = 0, shapeDot = 0, totalSquares = 0;
        double frameSumSquares = 0, overallSum = 0;

        for (int frame = 0; frame < length; frame++)
        {
            var current = history[(start + frame) % history.Length];
            var envelope = template.Envelope[frame];
            var shape = hasShape ? template.Shape[frame] : null;
            double frameSum = 0;
            for (int band = 0; band < current.Length; band++)
            {
                double value = current[band];
                sums[band] += value;
                frameSum += value;
                totalSquares += value * value;
                envelopeDot += value * envelope[band];
                if (shape is not null)
                    shapeDot += value * shape[band];
            }
            overallSum += frameSum;
            frameSumSquares += frameSum * frameSum;
        }

        double envelopeEnergy = totalSquares;
        foreach (double sum in sums)
            envelopeEnergy -= sum * sum / length;

        // Removing the mean of every frame suppresses overall loudness changes.
        // A splash must also resemble the template's changing frequency balance.
        double shapeEnergy = envelopeEnergy - frameSumSquares / Fingerprint.Bands
            + overallSum * overallSum / (Fingerprint.Bands * length);
        double envelopeScore = Correlation(envelopeDot, envelopeEnergy);
        if (!hasShape)
            return (float)envelopeScore;
        double shapeScore = Correlation(shapeDot, shapeEnergy);
        return (float)(envelopeScore * 0.68 + shapeScore * 0.32);
    }

    private static double Correlation(double dot, double energy) =>
        energy > 1 ? Math.Clamp(dot / Math.Sqrt(energy), 0, 1) : 0;
}

sealed class BiteGate(float threshold)
{
    private const float ResetMargin = 0.07f;
    private const long CooldownMs = 1800;
    private long nextBiteAt;
    private bool insideMatch;

    public bool Accept(float score, long now)
    {
        if (score < threshold - ResetMargin)
            insideMatch = false;
        if (score < threshold || insideMatch)
            return false;

        insideMatch = true;
        if (now < nextBiteAt)
            return false;
        nextBiteAt = now + CooldownMs;
        return true;
    }
}
