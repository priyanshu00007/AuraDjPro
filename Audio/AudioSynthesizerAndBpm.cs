using System.IO;
using System.Windows.Media;
using AuraDJPro.Models;

namespace AuraDJPro.Audio;

public static class AudioSynthesizerAndBpm
{
    public const int EngineSampleRate = 44100;

    private static readonly (Color C1, Color C2)[] Palette =
    {
        (Color.FromRgb(0, 229, 255), Color.FromRgb(99, 102, 241)),
        (Color.FromRgb(255, 42, 109), Color.FromRgb(250, 204, 21)),
        (Color.FromRgb(168, 85, 247), Color.FromRgb(236, 72, 153)),
        (Color.FromRgb(16, 185, 129), Color.FromRgb(6, 182, 212)),
        (Color.FromRgb(249, 115, 22), Color.FromRgb(239, 68, 68)),
    };

    public static TrackItem LoadFromFile(string path, int colorSeed = 0)
    {
        float[] pcm = NativeMediaDecoder.DecodeTo44100StereoFloat(path);
        double bpm = DetectBpm(pcm);
        string rawName = Path.GetFileNameWithoutExtension(path);
        string artist = "Local Library";
        string title = rawName;
        if (rawName.Contains(" - "))
        {
            var parts = rawName.Split(" - ", 2);
            artist = parts[0].Trim();
            title = parts[1].Trim();
        }

        var pal = Palette[Math.Abs(colorSeed) % Palette.Length];
        return new TrackItem
        {
            Title = title,
            Artist = artist,
            Genre = Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
            Format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
            Bpm = bpm,
            Key = EstimateKeyFromSeed(title),
            StereoPcm = pcm,
            WaveformBins = BuildRgbWaveform(pcm, 320),
            CoverColor1 = pal.C1,
            CoverColor2 = pal.C2
        };
    }

    public static List<TrackItem> CreateDemoTracks()
    {
        return new List<TrackItem>
        {
            SynthesizeDemo("Midnight House Groove", "Aura Synth Lab", "Deep House", 124, "8A", 0, 32, 0),
            SynthesizeDemo("Neon Cyber Pulse", "Aura Synth Lab", "Electro House", 128, "11B", 1, 30, 1),
            SynthesizeDemo("Subzero 808 Drop", "Aura Synth Lab", "Bass Trap", 140, "5A", 2, 28, 2),
            SynthesizeDemo("Celestial Rhodes Chill", "Aura Synth Lab", "Melodic Chill", 105, "9B", 3, 32, 3),
            SynthesizeDemo("Hyperdrive Acid Rave", "Aura Synth Lab", "Techno", 134, "6A", 4, 30, 4),
        };
    }

    private static TrackItem SynthesizeDemo(string title, string artist, string genre, double bpm, string key, int style, double durSec, int palIdx)
    {
        int frames = (int)(EngineSampleRate * durSec);
        float[] pcm = new float[frames * 2];
        double beatSec = 60.0 / bpm;
        var rng = new Random(style * 97 + 13);

        void MixTone(double startSec, double lenSec, double fStart, double fEnd, float amp, float pan, int waveType)
        {
            int s0 = (int)(startSec * EngineSampleRate);
            int len = (int)(lenSec * EngineSampleRate);
            float gL = Math.Clamp(1f - pan, 0f, 1.4f) * 0.7f;
            float gR = Math.Clamp(1f + pan, 0f, 1.4f) * 0.7f;
            double phase = 0;

            for (int i = 0; i < len && (s0 + i) < frames; i++)
            {
                double t = (double)i / len;
                double freq = fStart + (fEnd - fStart) * Math.Pow(t, 0.45);
                phase += 2.0 * Math.PI * freq / EngineSampleRate;
                float env = (float)(Math.Min(1.0, i / 200.0) * Math.Exp(-t * 4.5));
                float s = waveType switch
                {
                    0 => (float)Math.Sin(phase),
                    1 => (float)((phase % (2 * Math.PI)) / Math.PI - 1.0),
                    2 => Math.Sin(phase) >= 0 ? 0.7f : -0.7f,
                    _ => (float)(rng.NextDouble() * 2.0 - 1.0)
                };
                int idx = (s0 + i) * 2;
                pcm[idx] += s * env * amp * gL;
                pcm[idx + 1] += s * env * amp * gR;
            }
        }

        int totalBeats = (int)(durSec / beatSec);
        double[] scale = { 130.81, 155.56, 174.61, 196.00, 233.08, 261.63 };

        for (int b = 0; b < totalBeats; b++)
        {
            double t = b * beatSec;
            if (style != 3 || b % 2 == 0)
                MixTone(t, 0.30, 140, 42, 0.55f, 0f, 0);

            MixTone(t + beatSec * 0.5, 0.06, 8000, 8000, 0.14f, (b % 2 == 0 ? -0.3f : 0.3f), 3);
            if (style == 1 || style == 4)
                MixTone(t + beatSec * 0.25, 0.04, 9000, 9000, 0.08f, 0.25f, 3);

            double bassFreq = scale[(b / 4) % 4] * 0.5;
            MixTone(t + (style == 0 ? beatSec * 0.5 : 0), beatSec * 0.45, bassFreq, bassFreq, 0.24f, 0f, 1);

            double leadFreq = scale[(b * 3 + style) % scale.Length] * (style == 4 ? 2.0 : 1.0);
            MixTone(t, beatSec * 0.65, leadFreq, leadFreq, 0.12f, (float)Math.Sin(b) * 0.6f, style == 1 ? 2 : 0);
        }

        for (int i = 0; i < pcm.Length; i++) pcm[i] = MathF.Tanh(pcm[i]);

        var pal = Palette[palIdx % Palette.Length];
        return new TrackItem
        {
            Title = title,
            Artist = artist,
            Genre = genre,
            Format = "SYNTH WAV",
            Bpm = bpm,
            Key = key,
            StereoPcm = pcm,
            WaveformBins = BuildRgbWaveform(pcm, 320),
            CoverColor1 = pal.C1,
            CoverColor2 = pal.C2
        };
    }

    public static float[] SynthesizeSamplerPad(string padId)
    {
        int sr = EngineSampleRate;
        double dur = padId is "sub" or "riser" or "horn" ? 0.85 : 0.35;
        int frames = (int)(sr * dur);
        float[] pcm = new float[frames * 2];
        var rng = new Random(padId.GetHashCode());

        double phase = 0;
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / frames;
            float s = 0f;
            switch (padId)
            {
                case "kick":
                case "sub":
                    {
                        double f = (padId == "sub" ? 115 : 155) * Math.Exp(-t * 7) + 36;
                        phase += 2 * Math.PI * f / sr;
                        s = (float)(Math.Sin(phase) * Math.Exp(-t * (padId == "sub" ? 3.0 : 6.0))) * 0.9f;
                        break;
                    }
                case "snare":
                case "clap":
                case "hat":
                    {
                        double decay = padId == "hat" ? 18.0 : 8.5;
                        float noise = (float)(rng.NextDouble() * 2 - 1);
                        phase += 2 * Math.PI * 190 / sr;
                        float body = padId == "snare" ? (float)Math.Sin(phase) * 0.35f : 0f;
                        s = (noise * 0.65f + body) * (float)Math.Exp(-t * decay);
                        break;
                    }
                case "laser":
                    {
                        double f = 1700 * Math.Exp(-t * 6.5) + 90;
                        phase += 2 * Math.PI * f / sr;
                        s = (float)(((phase % (2 * Math.PI)) / Math.PI - 1) * Math.Exp(-t * 4.0)) * 0.45f;
                        break;
                    }
                case "riser":
                    {
                        double f = 220 * Math.Pow(8.0, t);
                        phase += 2 * Math.PI * f / sr;
                        s = (float)(((phase % (2 * Math.PI)) / Math.PI - 1) * Math.Min(1.0, t * 4) * (1 - t)) * 0.45f;
                        break;
                    }
                case "horn":
                    {
                        double f1 = 440, f2 = 554.37, f3 = 659.25;
                        double timeSec = (double)i / sr;
                        float h = (float)(Math.Sin(2 * Math.PI * f1 * timeSec) + Math.Sin(2 * Math.PI * f2 * timeSec) + Math.Sin(2 * Math.PI * f3 * timeSec));
                        s = MathF.Tanh(h * 0.8f) * (float)(1.0 - Math.Pow(t, 4)) * 0.45f;
                        break;
                    }
            }
            pcm[i * 2] = s;
            pcm[i * 2 + 1] = s;
        }
        return pcm;
    }

    public static double DetectBpm(float[] stereoPcm)
    {
        try
        {
            int sr = EngineSampleRate;
            int maxFrames = Math.Min(stereoPcm.Length / 2, sr * 35);
            double lp = 0;
            var peaks = new List<int>();
            float maxAmp = 0;

            for (int i = 0; i < maxFrames; i++)
            {
                float mono = (stereoPcm[i * 2] + stereoPcm[i * 2 + 1]) * 0.5f;
                lp = lp * 0.96 + mono * 0.04;
                if (Math.Abs(lp) > maxAmp) maxAmp = (float)Math.Abs(lp);
            }

            double threshold = maxAmp * 0.42;
            int minGap = (int)(sr * 0.28);
            lp = 0;
            for (int i = 0; i < maxFrames; i++)
            {
                float mono = (stereoPcm[i * 2] + stereoPcm[i * 2 + 1]) * 0.5f;
                lp = lp * 0.96 + mono * 0.04;
                if (Math.Abs(lp) > threshold)
                {
                    peaks.Add(i);
                    i += minGap;
                }
            }

            var hist = new Dictionary<int, int>();
            for (int i = 0; i < peaks.Count; i++)
            {
                for (int j = i + 1; j < Math.Min(i + 8, peaks.Count); j++)
                {
                    double sec = (double)(peaks[j] - peaks[i]) / sr;
                    double bpm = 60.0 / sec;
                    while (bpm < 82) bpm *= 2;
                    while (bpm > 165) bpm /= 2;
                    int rounded = (int)Math.Round(bpm);
                    hist[rounded] = hist.GetValueOrDefault(rounded) + 1;
                }
            }

            return hist.Count > 0 ? hist.OrderByDescending(kv => kv.Value).First().Key : 128.0;
        }
        catch { return 128.0; }
    }

    public static WaveformBin[] BuildRgbWaveform(float[] stereoPcm, int bins)
    {
        var result = new WaveformBin[bins];
        int totalFrames = stereoPcm.Length / 2;
        if (totalFrames == 0) return result;
        int framesPerBin = Math.Max(1, totalFrames / bins);

        double lp = 0, prev = 0;
        for (int b = 0; b < bins; b++)
        {
            int start = b * framesPerBin;
            int end = Math.Min(totalFrames, start + framesPerBin);
            float maxL = 0, maxM = 0, maxH = 0;
            int step = Math.Max(1, (end - start) / 120);

            for (int f = start; f < end; f += step)
            {
                float s = (stereoPcm[f * 2] + stereoPcm[f * 2 + 1]) * 0.5f;
                lp = lp * 0.92 + s * 0.08;
                float hp = s - (float)prev;
                prev = s;
                float mid = s - (float)lp - hp * 0.5f;

                maxL = Math.Max(maxL, Math.Abs((float)lp * 1.4f));
                maxM = Math.Max(maxM, Math.Abs(mid));
                maxH = Math.Max(maxH, Math.Abs(hp * 1.3f));
            }
            result[b] = new WaveformBin
            {
                Low = Math.Clamp(maxL, 0, 1),
                Mid = Math.Clamp(maxM, 0, 1),
                High = Math.Clamp(maxH, 0, 1)
            };
        }
        return result;
    }

    private static string EstimateKeyFromSeed(string title)
    {
        string[] keys = { "1A", "4A", "5A", "6A", "8A", "9A", "10A", "11A", "8B", "9B", "11B" };
        return keys[Math.Abs(title.GetHashCode()) % keys.Length];
    }
}
