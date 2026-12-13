using System.Windows.Media;

namespace AuraDJPro.Models;

public class TrackItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "Untitled Track";
    public string Artist { get; set; } = "Unknown Artist";
    public string Genre { get; set; } = "Electronic";
    public string Format { get; set; } = "WAV 32-Bit";
    public double Bpm { get; set; } = 128.0;
    public string Key { get; set; } = "8A";
    public int PlayCount { get; set; } = 0;

    public float[] StereoPcm { get; set; } = Array.Empty<float>();
    public double DurationSeconds => StereoPcm.Length / (44100.0 * 2.0);
    public string LengthFormatted
    {
        get
        {
            var ts = TimeSpan.FromSeconds(DurationSeconds);
            return $"{(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";
        }
    }

    public WaveformBin[] WaveformBins { get; set; } = Array.Empty<WaveformBin>();
    public Color CoverColor1 { get; set; } = Color.FromRgb(6, 182, 212);
    public Color CoverColor2 { get; set; } = Color.FromRgb(168, 85, 247);
}

public struct WaveformBin
{
    public float Low;
    public float Mid;
    public float High;
    public float Peak => Math.Max(Low, Math.Max(Mid, High));
}

public class DspProcessorInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public string BadgeColor { get; set; } = "#EC4899";
}

public class SavedPresetDto
{
    public List<string> Processors { get; set; } = new();
    public double[] EqGains { get; set; } = new double[10];
    public int StereoWidth { get; set; } = 100;
}