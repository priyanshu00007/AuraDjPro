using AuraDJPro.Models;

namespace AuraDJPro.Audio;

public sealed class MasterDspEngine : IFloatSampleSource, IDisposable
{
    public DeckEngine DeckA { get; } = new("A");
    public DeckEngine DeckB { get; } = new("B");

    private readonly NativeWaveOut _output;
    private readonly float[] _mixScratch = new float[8192];

    private sealed class SamplerVoice
    {
        public float[] Pcm = Array.Empty<float>();
        public int Pos;
    }
    private readonly List<SamplerVoice> _voices = new();
    private readonly object _voiceLock = new();

    public HashSet<string> ActiveProcessors { get; } = new();
    public double GlobalIntensity { get; set; } = 1.0;
    public double StereoWidth { get; set; } = 1.0;
    public float MasterVolume { get; set; } = 0.85f;
    public bool IsBypassed { get; set; }
    public bool ManualSpatial { get; set; }
    public double ManualX { get; set; }
    public double ManualZ { get; set; } = 2.0;
    public double SpatialAngle { get; private set; }
    public string SpatialStatusText { get; private set; } = "Center Stage";

    public static readonly double[] EqFreqs = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
    public double[] UserEqGains { get; } = new double[10];
    private readonly StereoBiquad[] _eqFilters = Enumerable.Range(0, 10).Select(_ => new StereoBiquad()).ToArray();
    private readonly StereoBiquad _hp = new();
    private readonly StereoBiquad _lp = new();
    private readonly StereoBiquad _lowShelf = new();
    private readonly StereoBiquad _highShelf = new();

    private int _waveShaperMode;
    private double _waveDrive = 1.0;
    private int _crushSteps = 10;

    private readonly DelayBuffer _modDelayL = new(AudioSynthesizerAndBpm.EngineSampleRate);
    private readonly DelayBuffer _modDelayR = new(AudioSynthesizerAndBpm.EngineSampleRate);
    private double _modDry = 1, _modWet, _lfoFreq = 2.5, _lfoAmt, _lfoPhase;

    private double _ringDepth, _ringPhase;
    private double _stutterDepth, _stutterHz = 6.5, _stutterPhase;
    private double _haasWet, _haasDelaySamples = 0.022 * AudioSynthesizerAndBpm.EngineSampleRate;
    private readonly DelayBuffer _haasR = new(AudioSynthesizerAndBpm.EngineSampleRate / 5);

    private double _compThreshDb, _compRatio = 1, _compEnv;
    private bool _oopsCancel;

    private readonly DelayBuffer _pingL = new(AudioSynthesizerAndBpm.EngineSampleRate * 2);
    private readonly DelayBuffer _pingR = new(AudioSynthesizerAndBpm.EngineSampleRate * 2);
    private double _pingSamples = 0.32 * AudioSynthesizerAndBpm.EngineSampleRate, _pingFb, _pingWet;

    private readonly AlgorithmicStereoReverb _reverb = new();
    private double _revWet, _revRoom = 0.82, _revDamp = 0.4;

    private double _binGain, _binFreqL = 200, _binFreqR = 210, _binPhaseL, _binPhaseR;

    private double _limiterEnv = 1.0;
    public float LimiterGainReductionDb { get; private set; }
    public float PeakLevelL { get; private set; }
    public float PeakLevelR { get; private set; }
    public float PhaseCorrelation { get; private set; } = 1.0f;

    public readonly float[] ScopeL = new float[256];
    public readonly float[] ScopeR = new float[256];
    public readonly float[] FftMagnitudes = new float[128];
    private readonly float[] _fftInput = new float[256];
    private int _scopeWriteIdx;

    private NativeWavWriter? _wavWriter;
    private readonly object _recLock = new();
    public bool IsRecording => _wavWriter != null;

    public List<DspProcessorInfo> RackRegistry { get; } = new()
    {
        new() { Id = "binaural_orbit", Name = "Binaural 3D Orbit", Category = "space", Description = "Continuous 360° spatial trajectory" },
        new() { Id = "cathedral_ir", Name = "Cathedral IR", Category = "space", Description = "Lush stone cathedral reverb" },
        new() { Id = "stadium_echo", Name = "Stadium Echo", Category = "space", Description = "Wide arena multi-tap delay reflection" },
        new() { Id = "subwoofer_cab", Name = "Subwoofer Cab", Category = "space", Description = "Resonant 75Hz acoustic cabinet warmth" },
        new() { Id = "decorrelation_wide", Name = "De-Correlation Wide", Category = "space", Description = "Micro-delayed stereo phase widening" },
        new() { Id = "studio_booth", Name = "Studio Dry Booth", Category = "space", Description = "Tight damped vocal booth ambience" },
        new() { Id = "concert_hall", Name = "Grand Concert Hall", Category = "space", Description = "Warm symphony hall reflection" },
        new() { Id = "canyon_reverb", Name = "Canyon Reverb", Category = "space", Description = "Bright expansive canyon decay" },
        new() { Id = "ambient_pad", Name = "Ambient Space Wash", Category = "space", Description = "Diffused ethereal reverb + soft air" },
        new() { Id = "binaural_headset", Name = "Binaural 360", Category = "space", Description = "Headphone elevated 3D depth" },
        new() { Id = "8d_figure8", Name = "8D Figure-8 Lissajous", Category = "space", Description = "Infinity-loop 3D spatial orbit" },
        new() { Id = "vinyl_room", Name = "Warm Listening Room", Category = "space", Description = "Intimate wooden lounge acoustics" },

        new() { Id = "daycore_slow", Name = "Daycore Wash", Category = "time", Description = "Lush slowed-style cathedral ambience" },
        new() { Id = "nightcore_bright", Name = "Nightcore Spark", Category = "time", Description = "Crisp exciter energy + tight room" },
        new() { Id = "polyrhythm_stutter", Name = "Polyrhythm Stutter", Category = "time", Description = "Rhythmic 6.5Hz trance gate chopper" },
        new() { Id = "pingpong_delay", Name = "Ping-Pong Delay", Category = "time", Description = "Alternating stereo L/R echo taps" },
        new() { Id = "leslie_rotary", Name = "Leslie Rotary", Category = "time", Description = "Rotating speaker Doppler swirl" },
        new() { Id = "haas_slapback", Name = "Haas Slapback", Category = "time", Description = "24ms psychoacoustic wideness" },
        new() { Id = "tape_drift", Name = "Tape Flutter Drift", Category = "time", Description = "Analog tape wow & flutter" },
        new() { Id = "reverse_gating", Name = "Swell Pulse Gate", Category = "time", Description = "Swelling rhythmic delay envelope" },
        new() { Id = "trippy_echo", Name = "Psychedelic Echo", Category = "time", Description = "High-feedback space delay loop" },
        new() { Id = "lofi_tape", Name = "Lo-Fi Tape Warmth", Category = "time", Description = "Warm 3.6kHz analog cassette rolloff" },
        new() { Id = "dub_chord_dly", Name = "Dub Techno Delay", Category = "time", Description = "Deep filtered rhythmic dub feedback" },

        new() { Id = "wavefolder_fold", Name = "Wavefolder Fold", Category = "mangle", Description = "Sinusoidal harmonic wavefolding" },
        new() { Id = "vocoder_ring", Name = "Vocoder Ring Mod", Category = "mangle", Description = "95Hz metallic ring modulation" },
        new() { Id = "tube_harmonics", Name = "Tube Harmonics", Category = "mangle", Description = "Warm asymmetric 2nd-order tube drive" },
        new() { Id = "transient_shaper", Name = "Transient Shaper", Category = "mangle", Description = "Punchy attack snap + crispness" },
        new() { Id = "digital_clip", Name = "Digital Hard Clip", Category = "mangle", Description = "Aggressive brickwall clipping grit" },
        new() { Id = "bitcrusher_grid", Name = "Bitcrusher Grid", Category = "mangle", Description = "8-bit quantization stair-stepping" },
        new() { Id = "fuzz_drive", Name = "Vintage Fuzz", Category = "mangle", Description = "Heavy square-wave fuzz saturation" },
        new() { Id = "sub_saturator", Name = "Sub Saturator", Category = "mangle", Description = "Thick bass boost + harmonic warmth" },
        new() { Id = "radio_crackle", Name = "Radio AM Mangle", Category = "mangle", Description = "350Hz–3kHz vintage AM bandpass" },
        new() { Id = "crisp_air", Name = "Exciter Air Drive", Category = "mangle", Description = "10kHz+ silky harmonic air sheen" },
        new() { Id = "telephone_lofi", Name = "Telco Bandpass", Category = "mangle", Description = "Narrow 450Hz–2.2kHz telephone filter" },

        new() { Id = "subharmonic_gen", Name = "Sub-Bass Focus", Category = "psycho", Description = "Deep 55Hz sub-bass rumble focus" },
        new() { Id = "theta_6hz_sync", Name = "6Hz Theta Sync", Category = "psycho", Description = "Meditative 200/206Hz binaural pulse" },
        new() { Id = "crisscross_pan", Name = "Crisscross Pan", Category = "psycho", Description = "Rapid stereo counter-phase panning" },
        new() { Id = "underwater_muffle", Name = "Underwater Muffle", Category = "psycho", Description = "Submerged 400Hz resonant lowpass" },
        new() { Id = "franssen_illusion", Name = "Franssen Illusion", Category = "psycho", Description = "Front-to-back localization shift" },
        new() { Id = "binaural_beats", Name = "Alpha Beats (10Hz)", Category = "psycho", Description = "Focused 200/210Hz alpha carrier" },
        new() { Id = "vocal_isolator", Name = "Vocal Isolator", Category = "psycho", Description = "Midrange vocal presence lift" },
        new() { Id = "vocal_remover", Name = "Vocal Remover (L-R)", Category = "psycho", Description = "Stereo L−R center cancellation" },
        new() { Id = "speech_clarity", Name = "Speech Clarity", Category = "psycho", Description = "250Hz cut + 3kHz articulation" },
        new() { Id = "night_compression", Name = "Night Compression", Category = "psycho", Description = "Heavy dynamic leveling" },
        new() { Id = "gamma_40hz_focus", Name = "40Hz Gamma Focus", Category = "psycho", Description = "180/220Hz gamma focus carrier" }
    };

    public MasterDspEngine()
    {
        Recalculate();
        _output = new NativeWaveOut(this, AudioSynthesizerAndBpm.EngineSampleRate);
    }

    public void TriggerSampler(float[] pcm)
    {
        lock (_voiceLock)
        {
            _voices.Add(new SamplerVoice { Pcm = pcm, Pos = 0 });
        }
    }

    public void Recalculate()
    {
        const int sr = AudioSynthesizerAndBpm.EngineSampleRate;
        double k = GlobalIntensity;
        bool Has(string id) => ActiveProcessors.Contains(id);

        double hpF = 20, lpF = 20000, lpQ = 0.707, lowS = 0, highS = 0;
        double rev = 0, room = 0.80, damp = 0.42;
        double pSec = 0.32, pFb = 0, pWet = 0;
        double mWet = 0, mDry = 1, lFreq = 2.5, lAmt = 0;
        double haas = 0, haasMs = 22, stut = 0, stutHz = 6.5, ring = 0;
        double cT = 0, cR = 1, bGain = 0, bL = 200, bR = 210;
        bool oCancel = false;
        int wsMode = 0;
        double wsDrive = 1.0;
        int crushSteps = 10;
        double[] eqOff = new double[10];

        if (Has("cathedral_ir")) { room = 0.90; damp = 0.35; rev = Math.Max(rev, 0.50 * k); }
        else if (Has("canyon_reverb")) { room = 0.94; damp = 0.20; rev = Math.Max(rev, 0.55 * k); }
        else if (Has("concert_hall")) { room = 0.84; damp = 0.45; rev = Math.Max(rev, 0.40 * k); }
        else if (Has("ambient_pad")) { room = 0.88; damp = 0.50; rev = Math.Max(rev, 0.48 * k); lpF = Math.Min(lpF, 8500); }
        else if (Has("vinyl_room")) { room = 0.65; damp = 0.60; rev = Math.Max(rev, 0.25 * k); lpF = Math.Min(lpF, 11500); }
        else if (Has("studio_booth")) { room = 0.45; damp = 0.72; rev = Math.Max(rev, 0.22 * k); }

        if (Has("stadium_echo")) { pSec = 0.42; pFb = 0.48 * Math.Min(1, k); pWet = 0.45 * k; }
        if (Has("subwoofer_cab")) { lowS += 7 * k; lpF = Math.Min(lpF, 4200); }
        if (Has("decorrelation_wide")) { haas = 0.85 * Math.Min(1, k); haasMs = 14; }
        if (Has("binaural_headset")) { haas = Math.Max(haas, 0.55 * Math.Min(1, k)); rev = Math.Max(rev, 0.16 * k); }

        if (Has("daycore_slow")) { room = 0.90; rev = Math.Max(rev, 0.42 * k); lpF = Math.Min(lpF, 7200); }
        if (Has("nightcore_bright")) { highS += 5 * k; }
        if (Has("lofi_tape")) { lpF = Math.Min(lpF, 3600); }
        if (Has("dub_chord_dly")) { pSec = 0.35; pFb = 0.62 * Math.Min(1, k); pWet = 0.50 * k; }
        if (Has("pingpong_delay")) { pSec = 0.30; pFb = 0.52 * Math.Min(1, k); pWet = 0.50 * k; }
        if (Has("trippy_echo")) { pSec = 0.22; pFb = 0.68 * Math.Min(1, k); pWet = 0.55 * k; }
        if (Has("reverse_gating")) { pSec = 0.18; pFb = 0.45 * Math.Min(1, k); pWet = 0.45 * k; stut = 0.35 * Math.Min(1, k); stutHz = 3; }
        if (Has("haas_slapback")) { haas = 1.0; haasMs = 24; }
        if (Has("tape_drift")) { mWet = 0.8 * Math.Min(1, k); mDry = 0.2; lFreq = 1.6; lAmt = 0.0028 * k; }
        if (Has("leslie_rotary")) { mWet = 0.65 * Math.Min(1, k); mDry = 0.45; lFreq = 5.2; lAmt = 0.0018 * k; }
        if (Has("polyrhythm_stutter")) { stut = 0.45 * Math.Min(1, k); stutHz = 6.5; }

        if (Has("tube_harmonics")) { wsMode = 1; wsDrive = 2.4 * k; }
        if (Has("wavefolder_fold")) { wsMode = 2; wsDrive = 2.2 * k; }
        if (Has("digital_clip")) { wsMode = 3; wsDrive = 3.5 * k; }
        if (Has("fuzz_drive")) { wsMode = 3; wsDrive = 7.5 * k; }
        if (Has("bitcrusher_grid")) { wsMode = 4; crushSteps = Math.Max(3, (int)Math.Round(10 / Math.Max(0.5, k))); }
        if (Has("vocoder_ring")) ring = 0.55 * Math.Min(1, k);
        if (Has("transient_shaper")) { cT = -16; cR = 4; highS += 4 * k; }
        if (Has("sub_saturator")) { lowS += 6 * k; wsMode = 1; wsDrive = 2.0 * k; }
        if (Has("radio_crackle")) { hpF = 350; lpF = Math.Min(lpF, 3100); wsMode = 1; wsDrive = 2.2 * k; }
        if (Has("telephone_lofi")) { hpF = Math.Max(hpF, 450); lpF = Math.Min(lpF, 2200); }
        if (Has("crisp_air")) highS += 7 * k;

        if (Has("subharmonic_gen")) { lowS += 9 * k; lpF = Math.Min(lpF, 180); }
        if (Has("underwater_muffle")) { lpF = Math.Min(lpF, 400); lpQ = 4.2; }
        if (Has("vocal_isolator")) { eqOff[4] += 4 * k; eqOff[5] += 6 * k; eqOff[6] += 4 * k; eqOff[0] -= 4 * k; }
        if (Has("speech_clarity")) { eqOff[3] -= 4 * k; eqOff[6] += 5 * k; eqOff[7] += 4 * k; }
        if (Has("vocal_remover")) oCancel = true;
        if (Has("night_compression")) { cT = -26; cR = 10; }
        if (Has("theta_6hz_sync")) { bGain = 0.04 * k; bL = 200; bR = 206; }
        if (Has("binaural_beats")) { bGain = 0.04 * k; bL = 200; bR = 210; }
        if (Has("gamma_40hz_focus")) { bGain = 0.035 * k; bL = 180; bR = 220; }

        _hp.SetCoefficients(BiquadType.HighPass, sr, hpF, 0.707);
        _lp.SetCoefficients(BiquadType.LowPass, sr, lpF, lpQ);
        _lowShelf.SetCoefficients(BiquadType.LowShelf, sr, 85, 0.707, lowS);
        _highShelf.SetCoefficients(BiquadType.HighShelf, sr, 10000, 0.707, highS);

        for (int i = 0; i < 10; i++)
            _eqFilters[i].SetCoefficients(BiquadType.Peaking, sr, EqFreqs[i], 1.4, Math.Clamp(UserEqGains[i] + eqOff[i], -18, 18));

        _waveShaperMode = wsMode;
        _waveDrive = wsDrive;
        _crushSteps = crushSteps;
        _revWet = rev; _revRoom = room; _revDamp = damp;
        _pingSamples = pSec * sr; _pingFb = pFb; _pingWet = pWet;
        _modWet = mWet; _modDry = mDry; _lfoFreq = lFreq; _lfoAmt = lAmt;
        _haasWet = haas; _haasDelaySamples = (haasMs / 1000.0) * sr;
        _stutterDepth = stut; _stutterHz = stutHz;
        _ringDepth = ring;
        _compThreshDb = cT; _compRatio = cR;
        _binGain = bGain; _binFreqL = bL; _binFreqR = bR;
        _oopsCancel = oCancel;
    }

    public double GetMasterEqMagnitudeDb(double freq)
    {
        const int sr = AudioSynthesizerAndBpm.EngineSampleRate;
        double sum = _hp.GetMagnitudeDb(freq, sr)
                   + _lp.GetMagnitudeDb(freq, sr)
                   + _lowShelf.GetMagnitudeDb(freq, sr)
                   + _highShelf.GetMagnitudeDb(freq, sr);
        for (int i = 0; i < 10; i++)
            sum += _eqFilters[i].GetMagnitudeDb(freq, sr);
        return sum;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        if (_mixScratch.Length < count) Array.Clear(buffer, offset, count);

        Array.Clear(_mixScratch, 0, count);
        DeckA.RenderStereoFrames(_mixScratch, frames);
        DeckB.RenderStereoFrames(_mixScratch, frames);

        lock (_voiceLock)
        {
            for (int v = _voices.Count - 1; v >= 0; v--)
            {
                var voice = _voices[v];
                for (int i = 0; i < frames; i++)
                {
                    if (voice.Pos + 1 >= voice.Pcm.Length) break;
                    _mixScratch[i * 2] += voice.Pcm[voice.Pos++];
                    _mixScratch[i * 2 + 1] += voice.Pcm[voice.Pos++];
                }
                if (voice.Pos + 1 >= voice.Pcm.Length) _voices.RemoveAt(v);
            }
        }

        const int sr = AudioSynthesizerAndBpm.EngineSampleRate;
        bool hasSpatialOrbit = ActiveProcessors.Contains("binaural_orbit")
                            || ActiveProcessors.Contains("binaural_headset")
                            || ActiveProcessors.Contains("leslie_rotary")
                            || ActiveProcessors.Contains("crisscross_pan")
                            || ActiveProcessors.Contains("8d_figure8")
                            || ActiveProcessors.Contains("franssen_illusion");

        double panSpeed = (ActiveProcessors.Contains("crisscross_pan") || ActiveProcessors.Contains("leslie_rotary")) ? 0.00018 : 0.000055;

        float peakL = 0, peakR = 0;
        double sumLR = 0, sumL2 = 0, sumR2 = 0;

        for (int i = 0; i < frames; i++)
        {
            float l = _mixScratch[i * 2];
            float r = _mixScratch[i * 2 + 1];

            if (!IsBypassed)
            {
                _hp.Process(ref l, ref r);
                _lp.Process(ref l, ref r);
                _lowShelf.Process(ref l, ref r);
                _highShelf.Process(ref l, ref r);

                if (_waveShaperMode == 1)
                {
                    l = (float)Math.Tanh(l * _waveDrive + 0.12 * l * l);
                    r = (float)Math.Tanh(r * _waveDrive + 0.12 * r * r);
                }
                else if (_waveShaperMode == 2)
                {
                    l = (float)Math.Sin(l * Math.PI * _waveDrive * 0.55);
                    r = (float)Math.Sin(r * Math.PI * _waveDrive * 0.55);
                }
                else if (_waveShaperMode == 3)
                {
                    l = Math.Clamp((float)(l * _waveDrive), -0.85f, 0.85f);
                    r = Math.Clamp((float)(r * _waveDrive), -0.85f, 0.85f);
                }
                else if (_waveShaperMode == 4)
                {
                    l = (float)(Math.Round(l * _crushSteps) / _crushSteps);
                    r = (float)(Math.Round(r * _crushSteps) / _crushSteps);
                }

                for (int b = 0; b < 10; b++) _eqFilters[b].Process(ref l, ref r);

                if (_modWet > 0.001)
                {
                    _lfoPhase += 2.0 * Math.PI * _lfoFreq / sr;
                    double modSamples = (0.008 + Math.Sin(_lfoPhase) * _lfoAmt) * sr;
                    _modDelayL.Write(l);
                    _modDelayR.Write(r);
                    l = (float)(l * _modDry + _modDelayL.ReadInterpolated(modSamples) * _modWet);
                    r = (float)(r * _modDry + _modDelayR.ReadInterpolated(modSamples) * _modWet);
                }

                if (_ringDepth > 0.001)
                {
                    _ringPhase += 2.0 * Math.PI * 95.0 / sr;
                    float mod = (float)(1.0 + Math.Sin(_ringPhase) * _ringDepth);
                    l *= mod; r *= mod;
                }

                if (_stutterDepth > 0.001)
                {
                    _stutterPhase = (_stutterPhase + _stutterHz / sr) % 1.0;
                    float gate = _stutterPhase < 0.5 ? 1f : (float)(1.0 - _stutterDepth);
                    l *= gate; r *= gate;
                }

                if (_compRatio > 1.05)
                {
                    float level = Math.Max(Math.Abs(l), Math.Abs(r));
                    _compEnv = level > _compEnv ? level : _compEnv * 0.9992 + level * 0.0008;
                    double db = 20.0 * Math.Log10(Math.Max(1e-5, _compEnv));
                    if (db > _compThreshDb)
                    {
                        double over = db - _compThreshDb;
                        double gainDb = -over * (1.0 - 1.0 / _compRatio);
                        float g = (float)Math.Pow(10.0, gainDb / 20.0);
                        l *= g; r *= g;
                    }
                }

                _haasR.Write(r);
                if (_haasWet > 0.001)
                {
                    float delayedR = _haasR.ReadInterpolated(_haasDelaySamples);
                    r = (float)(r * (1.0 - _haasWet) + delayedR * _haasWet);
                }

                float mid = (l + r) * 0.5f;
                float side = (l - r) * 0.5f * (float)StereoWidth;
                l = mid + side;
                r = mid - side;

                if (_oopsCancel)
                {
                    float diff = (l - r) * 0.8f;
                    l = diff; r = -diff;
                }

                float pan = 0f;
                if (ManualSpatial)
                {
                    pan = Math.Clamp((float)(ManualX / 3.0), -0.95f, 0.95f);
                }
                else if (hasSpatialOrbit)
                {
                    SpatialAngle = (SpatialAngle + panSpeed * GlobalIntensity) % (2.0 * Math.PI);
                    pan = (float)(Math.Sin(SpatialAngle) * 0.85);
                }
                float panL = MathF.Cos((pan + 1f) * MathF.PI * 0.25f) * 1.15f;
                float panR = MathF.Sin((pan + 1f) * MathF.PI * 0.25f) * 1.15f;
                l *= panL; r *= panR;

                float ppL = _pingL.ReadInterpolated(_pingSamples);
                float ppR = _pingR.ReadInterpolated(_pingSamples);
                _pingL.Write(l + ppR * (float)_pingFb);
                _pingR.Write(r + ppL * (float)_pingFb);
                if (_pingWet > 0.001)
                {
                    l += ppL * (float)_pingWet;
                    r += ppR * (float)_pingWet;
                }

                if (_revWet > 0.001)
                {
                    _reverb.Process(l, r, (float)_revRoom, (float)_revDamp, out float rvL, out float rvR);
                    l += rvL * (float)_revWet;
                    r += rvR * (float)_revWet;
                }

                if (_binGain > 0.0001)
                {
                    _binPhaseL += 2.0 * Math.PI * _binFreqL / sr;
                    _binPhaseR += 2.0 * Math.PI * _binFreqR / sr;
                    l += (float)(Math.Sin(_binPhaseL) * _binGain);
                    r += (float)(Math.Sin(_binPhaseR) * _binGain);
                }

                float maxSample = Math.Max(Math.Abs(l), Math.Abs(r));
                const float ceiling = 0.912f;
                double targetGain = maxSample > ceiling ? ceiling / maxSample : 1.0;
                _limiterEnv = targetGain < _limiterEnv ? targetGain : _limiterEnv * 0.995 + targetGain * 0.005;
                l *= (float)_limiterEnv;
                r *= (float)_limiterEnv;
            }

            l *= MasterVolume;
            r *= MasterVolume;

            buffer[offset + i * 2] = l;
            buffer[offset + i * 2 + 1] = r;

            peakL = Math.Max(peakL, Math.Abs(l));
            peakR = Math.Max(peakR, Math.Abs(r));
            sumLR += l * r; sumL2 += l * l; sumR2 += r * r;

            ScopeL[_scopeWriteIdx] = l;
            ScopeR[_scopeWriteIdx] = r;
            _fftInput[_scopeWriteIdx] = (l + r) * 0.5f;
            _scopeWriteIdx = (_scopeWriteIdx + 1) & 255;
        }

        PeakLevelL = peakL;
        PeakLevelR = peakR;
        double denom = Math.Sqrt(sumL2 * sumR2);
        PhaseCorrelation = denom > 1e-6 ? (float)(sumLR / denom) : 1.0f;
        LimiterGainReductionDb = (float)Math.Abs(20.0 * Math.Log10(Math.Max(0.05, _limiterEnv)));

        if (IsBypassed) SpatialStatusText = "DSP Bypassed";
        else if (ManualSpatial) SpatialStatusText = $"Manual: {(int)(((Math.Atan2(ManualX, ManualZ) * 180 / Math.PI) + 360) % 360)}°";
        else if (hasSpatialOrbit) SpatialStatusText = $"Auto Orbit: {(int)((SpatialAngle * 180 / Math.PI) % 360)}°";
        else SpatialStatusText = "Center Stage";

        var fft = FastFft.ComputeMagnitudes(_fftInput, 256);
        Array.Copy(fft, FftMagnitudes, 128);

        lock (_recLock)
        {
            _wavWriter?.WriteSamples(buffer, offset, count);
        }

        return count;
    }

    public void StartRecording(string wavFilePath)
    {
        lock (_recLock)
        {
            _wavWriter?.Dispose();
            _wavWriter = new NativeWavWriter(wavFilePath, AudioSynthesizerAndBpm.EngineSampleRate);
        }
    }

    public void StopRecording()
    {
        lock (_recLock)
        {
            _wavWriter?.Dispose();
            _wavWriter = null;
        }
    }

    public void Dispose()
    {
        StopRecording();
        _output.Dispose();
    }
}