using AuraDJPro.Models;

namespace AuraDJPro.Audio;

public sealed class DeckEngine
{
    public string Id { get; }
    public TrackItem? CurrentTrack { get; private set; }

    public volatile bool IsPlaying;
    public double PlayheadFrames;
    public double JogAngleDegrees;

    public double PitchOffset { get; set; }
    public double PitchRange { get; set; } = 0.16;
    public double BendOffset { get; set; }

    public double MainCueSeconds { get; set; }
    public double?[] HotCues { get; } = new double?[8];
    public bool ClearCueMode { get; set; }
    public bool LoopActive { get; set; }
    public double LoopStartSeconds { get; set; }
    public double LoopEndSeconds { get; set; }
    public double? ActiveLoopBeats { get; set; }

    public float TrimGain { get; set; } = 1.0f;
    public float ChannelFader { get; set; } = 0.85f;
    public float CrossfaderGain { get; set; } = 0.707f;
    public bool DubEchoEnabled { get; set; }

    private readonly StereoBiquad _eqLow = new();
    private readonly StereoBiquad _eqMid = new();
    private readonly StereoBiquad _eqHigh = new();
    private readonly StereoBiquad _filterLp = new();
    private readonly StereoBiquad _filterHp = new();

    private readonly DelayBuffer _echoL = new(AudioSynthesizerAndBpm.EngineSampleRate * 2);
    private readonly DelayBuffer _echoR = new(AudioSynthesizerAndBpm.EngineSampleRate * 2);

    private volatile bool _isScratching;
    private double _scratchDeltaFrames;
    private readonly object _scratchLock = new();

    public DeckEngine(string id)
    {
        Id = id;
        SetEq(0, 0, 0);
        SetFilter(0);
    }

    public double EffectiveRate => Math.Clamp(1.0 + PitchOffset * PitchRange + BendOffset, 0.25, 2.0);
    public double BaseBpm => CurrentTrack?.Bpm ?? 128.0;
    public double EffectiveBpm => BaseBpm * EffectiveRate;
    public double PlayheadSeconds => PlayheadFrames / AudioSynthesizerAndBpm.EngineSampleRate;
    public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0.0;

    public void LoadTrack(TrackItem track)
    {
        bool wasPlaying = IsPlaying;
        IsPlaying = false;
        CurrentTrack = track;
        track.PlayCount++;
        PlayheadFrames = 0;
        MainCueSeconds = 0;
        Array.Fill(HotCues, null);
        LoopActive = false;
        ActiveLoopBeats = null;
        if (wasPlaying) IsPlaying = true;
    }

    public void SeekSeconds(double sec)
    {
        if (CurrentTrack == null) return;
        double maxFrames = (CurrentTrack.StereoPcm.Length / 2.0) - 2;
        PlayheadFrames = Math.Clamp(sec * AudioSynthesizerAndBpm.EngineSampleRate, 0, Math.Max(0, maxFrames));
    }

    public void BeginScratch() => _isScratching = true;

    public void AddScratchDelta(double deltaSeconds)
    {
        lock (_scratchLock)
        {
            _scratchDeltaFrames += deltaSeconds * AudioSynthesizerAndBpm.EngineSampleRate;
        }
    }

    public void EndScratch() => _isScratching = false;

    public void SetEq(double lowDb, double midDb, double highDb)
    {
        const int sr = AudioSynthesizerAndBpm.EngineSampleRate;
        _eqLow.SetCoefficients(BiquadType.LowShelf, sr, 250, 0.707, lowDb);
        _eqMid.SetCoefficients(BiquadType.Peaking, sr, 1000, 1.0, midDb);
        _eqHigh.SetCoefficients(BiquadType.HighShelf, sr, 4000, 0.707, highDb);
    }

    public void SetFilter(double val)
    {
        const int sr = AudioSynthesizerAndBpm.EngineSampleRate;
        if (val < -0.04)
        {
            double freq = Math.Max(80, 20000.0 * Math.Pow(10.0, val * 1.9));
            _filterLp.SetCoefficients(BiquadType.LowPass, sr, freq, 2.0);
            _filterHp.SetCoefficients(BiquadType.HighPass, sr, 20, 0.707);
        }
        else if (val > 0.04)
        {
            double freq = Math.Min(12000, 20.0 * Math.Pow(10.0, val * 2.5));
            _filterHp.SetCoefficients(BiquadType.HighPass, sr, freq, 2.0);
            _filterLp.SetCoefficients(BiquadType.LowPass, sr, 20000, 0.707);
        }
        else
        {
            _filterLp.SetCoefficients(BiquadType.LowPass, sr, 20000, 0.707);
            _filterHp.SetCoefficients(BiquadType.HighPass, sr, 20, 0.707);
        }
    }

    public void RenderStereoFrames(float[] outInterleaved, int frames)
    {
        var track = CurrentTrack;
        if (track == null || track.StereoPcm.Length < 4) return;

        float[] pcm = track.StereoPcm;
        int totalFrames = pcm.Length / 2;
        double rate = EffectiveRate;
        double loopStartF = LoopStartSeconds * AudioSynthesizerAndBpm.EngineSampleRate;
        double loopEndF = LoopEndSeconds * AudioSynthesizerAndBpm.EngineSampleRate;
        double echoSamples = (60.0 / EffectiveBpm) * 0.75 * AudioSynthesizerAndBpm.EngineSampleRate;

        double scratchStep = 0;
        if (_isScratching)
        {
            lock (_scratchLock)
            {
                scratchStep = _scratchDeltaFrames / Math.Max(1, frames);
                _scratchDeltaFrames = 0;
            }
        }

        for (int i = 0; i < frames; i++)
        {
            float l = 0f, r = 0f;
            bool audible = IsPlaying || (_isScratching && Math.Abs(scratchStep) > 0.02);

            if (audible)
            {
                int idx0 = (int)PlayheadFrames;
                if (idx0 >= 0 && idx0 < totalFrames - 1)
                {
                    float frac = (float)(PlayheadFrames - idx0);
                    int p0 = idx0 * 2;
                    int p1 = (idx0 + 1) * 2;
                    l = pcm[p0] * (1f - frac) + pcm[p1] * frac;
                    r = pcm[p0 + 1] * (1f - frac) + pcm[p1 + 1] * frac;
                }

                double step = _isScratching ? scratchStep : rate;
                PlayheadFrames += step;
                JogAngleDegrees = (JogAngleDegrees + (step / AudioSynthesizerAndBpm.EngineSampleRate) * 200.0) % 360.0;

                if (LoopActive && loopEndF > loopStartF + 100 && !_isScratching)
                {
                    if (PlayheadFrames >= loopEndF)
                        PlayheadFrames = loopStartF + ((PlayheadFrames - loopStartF) % (loopEndF - loopStartF));
                }
                else if (PlayheadFrames >= totalFrames - 1)
                {
                    PlayheadFrames = 0;
                    IsPlaying = false;
                }
                else if (PlayheadFrames < 0)
                {
                    PlayheadFrames = 0;
                }
            }

            l *= TrimGain;
            r *= TrimGain;

            _eqLow.Process(ref l, ref r);
            _eqMid.Process(ref l, ref r);
            _eqHigh.Process(ref l, ref r);
            _filterLp.Process(ref l, ref r);
            _filterHp.Process(ref l, ref r);

            float dL = _echoL.ReadInterpolated(echoSamples);
            float dR = _echoR.ReadInterpolated(echoSamples);
            float feedL = DubEchoEnabled ? l : 0f;
            float feedR = DubEchoEnabled ? r : 0f;
            _echoL.Write(feedL + dL * 0.42f);
            _echoR.Write(feedR + dR * 0.42f);

            if (DubEchoEnabled)
            {
                l += dL * 0.45f;
                r += dR * 0.45f;
            }

            float vol = ChannelFader * CrossfaderGain;
            outInterleaved[i * 2] += l * vol;
            outInterleaved[i * 2 + 1] += r * vol;
        }
    }
}