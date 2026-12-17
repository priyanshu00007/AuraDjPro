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
    public int StemMode { get; private set; } // 0=Full, 1=Vocal, 2=Inst, 3=NoBass

    private double _userLowDb, _userMidDb, _userHighDb, _userFilterVal;
    private readonly StereoBiquad _eqLow = new();
    private readonly StereoBiquad _eqMid = new();
    private readonly StereoBiquad _eqHigh = new();
    private readonly StereoBiquad _filterLp = new();
    private readonly StereoBiquad _filterHp = new();
    private readonly StereoBiquad _stemSubLp = new();

    private readonly DelayBuffer _echoL = new(AudioSynthesizerAndBpm.EngineSampleRate * 2);
    private readonly DelayBuffer _echoR = new(AudioSynthesizerAndBpm.EngineSampleRate * 2);

    private volatile bool _isScratching;
    private double _scratchDeltaFrames;
    private readonly object _scratchLock = new();

    public DeckEngine(string id)
    {
        Id = id;
        _stemSubLp.SetCoefficients(BiquadType.LowPass, AudioSynthesizerAndBpm.EngineSampleRate, 160, 0.707);
        ApplyToneFilters();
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
        _userLowDb = lowDb;
        _userMidDb = midDb;
        _userHighDb = highDb;
        ApplyToneFilters();
    }

    public void SetFilter(double val)
    {
        _userFilterVal = val;
        ApplyToneFilters();
    }

    public void SetStemMode(int mode)
    {
        StemMode = mode % 4;
        ApplyToneFilters();
    }

    private void ApplyToneFilters()
    {
        const int sr = AudioSynthesizerAndBpm.EngineSampleRate;
        double lowDb = _userLowDb, midDb = _userMidDb, highDb = _userHighDb;
        double lpFreq = 20000, lpQ = 0.707, hpFreq = 20, hpQ = 0.707;

        if (_userFilterVal < -0.04)
        {
            lpFreq = Math.Max(80, 20000.0 * Math.Pow(10.0, _userFilterVal * 1.9));
            lpQ = 2.0;
        }
        else if (_userFilterVal > 0.04)
        {
            hpFreq = Math.Min(12000, 20.0 * Math.Pow(10.0, _userFilterVal * 2.5));
            hpQ = 2.0;
        }

        if (StemMode == 1) // Vocal Focus
        {
            lowDb = -20;
            midDb += 5;
            hpFreq = Math.Max(hpFreq, 280);
            lpFreq = Math.Min(lpFreq, 6500);
        }
        else if (StemMode == 3) // Bass Kill
        {
            lowDb = -24;
            hpFreq = Math.Max(hpFreq, 210);
        }

        _eqLow.SetCoefficients(BiquadType.LowShelf, sr, 250, 0.707, lowDb);
        _eqMid.SetCoefficients(BiquadType.Peaking, sr, 1000, 1.0, midDb);
        _eqHigh.SetCoefficients(BiquadType.HighShelf, sr, 4000, 0.707, highDb);
        _filterLp.SetCoefficients(BiquadType.LowPass, sr, lpFreq, lpQ);
        _filterHp.SetCoefficients(BiquadType.HighPass, sr, hpFreq, hpQ);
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

            if (StemMode == 2) // Instrumental: Center Vocal Cancel + Keep 160Hz Sub-Bass
            {
                float subL = l, subR = r;
                _stemSubLp.Process(ref subL, ref subR);
                float subMono = (subL + subR) * 0.5f;
                float side = (l - r) * 0.78f;
                l = subMono + side;
                r = subMono - side;
            }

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