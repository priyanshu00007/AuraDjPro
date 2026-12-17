using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AuraDJPro.Audio;
using AuraDJPro.Models;
using Microsoft.Win32;

namespace AuraDJPro;

public partial class MainWindow : Window
{
    public MasterDspEngine Master { get; } = new();
    private readonly List<TrackItem> _crate = new();
    private readonly DispatcherTimer _uiTimer;
    private GodLabWindow? _godLabWindow;

    private readonly Button[] _cueBtnsA = new Button[8];
    private readonly Button[] _cueBtnsB = new Button[8];
    private readonly Dictionary<double, Button> _loopBtnsA = new();
    private readonly Dictionary<double, Button> _loopBtnsB = new();
    private readonly List<Rectangle> _vuSegsL = new();
    private readonly List<Rectangle> _vuSegsR = new();

    private string _currentFolderFilter = "all";

    private bool _loadNextToA = true;

    private bool _autoMixEnabled;
    private bool _autoMixFading;
    private bool _autoMixFadeToB;
    private static readonly Color[] CueColors =
    {
        Color.FromRgb(6, 182, 212),   Color.FromRgb(236, 72, 153),
        Color.FromRgb(249, 115, 22),  Color.FromRgb(34, 197, 94),
        Color.FromRgb(168, 85, 247),  Color.FromRgb(217, 70, 239),
        Color.FromRgb(234, 179, 8),   Color.FromRgb(59, 130, 246)
    };

    public MainWindow()
    {
        InitializeComponent();

        BuildCueAndLoopGrids();
        BuildVuMeters();
        BuildSamplerPads();
        WireMixerAndJogEvents();

        _crate.AddRange(AudioSynthesizerAndBpm.CreateDemoTracks());
        LoadTrackToDeck("A", _crate[0]);
        LoadTrackToDeck("B", _crate[1]);
        RefreshCrateUI();

        _uiTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        Closed += (_, _) =>
        {
            _uiTimer.Stop();
            _godLabWindow?.Close();
            Master.Dispose();
        };
    }

    private void BuildCueAndLoopGrids()
    {
        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            var col = CueColors[i];

            var btnA = new Button
            {
                Content = (i + 1).ToString(),
                Style = (Style)FindResource("HwButton"),
                Height = 26,
                Margin = new Thickness(2),
                BorderBrush = new SolidColorBrush(col),
                Foreground = new SolidColorBrush(col)
            };
            btnA.Click += (_, _) => HandleHotCue("A", idx);
            _cueBtnsA[i] = btnA;
            GridCuesA.Children.Add(btnA);

            var btnB = new Button
            {
                Content = (i + 1).ToString(),
                Style = (Style)FindResource("HwButton"),
                Height = 26,
                Margin = new Thickness(2),
                BorderBrush = new SolidColorBrush(col),
                Foreground = new SolidColorBrush(col)
            };
            btnB.Click += (_, _) => HandleHotCue("B", idx);
            _cueBtnsB[i] = btnB;
            GridCuesB.Children.Add(btnB);
        }

        double[] beats = { 0.125, 0.25, 0.5, 1, 2, 4, 8, 16 };
        string[] labels = { "1/8", "1/4", "1/2", "1", "2", "4", "8", "16" };
        for (int i = 0; i < beats.Length; i++)
        {
            double b = beats[i];
            var la = new Button { Content = labels[i], Style = (Style)FindResource("HwButton"), Height = 23, Margin = new Thickness(1.5) };
            la.Click += (_, _) => ToggleAutoLoop("A", b);
            _loopBtnsA[b] = la;
            GridLoopsA.Children.Add(la);

            var lb = new Button { Content = labels[i], Style = (Style)FindResource("HwButton"), Height = 23, Margin = new Thickness(1.5) };
            lb.Click += (_, _) => ToggleAutoLoop("B", b);
            _loopBtnsB[b] = lb;
            GridLoopsB.Children.Add(lb);
        }
    }

    private void BuildVuMeters()
    {
        for (int i = 15; i >= 0; i--)
        {
            var rL = new Rectangle { Height = 6, Margin = new Thickness(0, 1, 0, 1), RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(Color.FromRgb(25, 28, 38)) };
            var rR = new Rectangle { Height = 6, Margin = new Thickness(0, 1, 0, 1), RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(Color.FromRgb(25, 28, 38)) };
            _vuSegsL.Add(rL);
            _vuSegsR.Add(rR);
            VuLeftPanel.Children.Add(rL);
            VuRightPanel.Children.Add(rR);
        }
    }

    private void BuildSamplerPads()
    {
        var pads = new (string Id, string Title, Color Col)[]
        {
            ("kick", "808 KICK", Color.FromRgb(0, 229, 255)),
            ("snare", "SNARE SNAP", Color.FromRgb(236, 72, 153)),
            ("clap", "CLUB CLAP", Color.FromRgb(250, 204, 21)),
            ("hat", "CRISP HAT", Color.FromRgb(52, 211, 153)),
            ("sub", "SUB DROP", Color.FromRgb(168, 85, 247)),
            ("laser", "LASER ZAP", Color.FromRgb(59, 130, 246)),
            ("riser", "SWEEP UP", Color.FromRgb(249, 115, 22)),
            ("horn", "AIRHORN", Color.FromRgb(239, 68, 68))
        };

        foreach (var pad in pads)
        {
            float[] pcm = AudioSynthesizerAndBpm.SynthesizeSamplerPad(pad.Id);
            var btn = new Button
            {
                Content = pad.Title,
                Style = (Style)FindResource("HwButton"),
                Margin = new Thickness(2.5),
                BorderBrush = new SolidColorBrush(pad.Col),
                Foreground = new SolidColorBrush(pad.Col),
                FontSize = 11
            };
            btn.PreviewMouseLeftButtonDown += (_, _) => Master.TriggerSampler(pcm);
            GridSamplerPads.Children.Add(btn);
        }
    }

    private void WireMixerAndJogEvents()
    {
        KnobFilterA.ValueChanged += (_, v) => Master.DeckA.SetFilter(v);
        KnobGainA.ValueChanged += (_, v) => Master.DeckA.TrimGain = (float)v;
        KnobHighA.ValueChanged += (_, _) => Master.DeckA.SetEq(KnobLowA.Value, KnobMidA.Value, KnobHighA.Value);
        KnobMidA.ValueChanged += (_, _) => Master.DeckA.SetEq(KnobLowA.Value, KnobMidA.Value, KnobHighA.Value);
        KnobLowA.ValueChanged += (_, _) => Master.DeckA.SetEq(KnobLowA.Value, KnobMidA.Value, KnobHighA.Value);

        KnobFilterB.ValueChanged += (_, v) => Master.DeckB.SetFilter(v);
        KnobGainB.ValueChanged += (_, v) => Master.DeckB.TrimGain = (float)v;
        KnobHighB.ValueChanged += (_, _) => Master.DeckB.SetEq(KnobLowB.Value, KnobMidB.Value, KnobHighB.Value);
        KnobMidB.ValueChanged += (_, _) => Master.DeckB.SetEq(KnobLowB.Value, KnobMidB.Value, KnobHighB.Value);
        KnobLowB.ValueChanged += (_, _) => Master.DeckB.SetEq(KnobLowB.Value, KnobMidB.Value, KnobHighB.Value);

        KnobMasterVol.ValueChanged += (_, v) => Master.MasterVolume = (float)v;

        JogA.ScratchStarted += (_, _) => Master.DeckA.BeginScratch();
        JogA.ScratchDeltaSeconds += (_, dt) => Master.DeckA.AddScratchDelta(dt);
        JogA.ScratchEnded += (_, _) => Master.DeckA.EndScratch();

        JogB.ScratchStarted += (_, _) => Master.DeckB.BeginScratch();
        JogB.ScratchDeltaSeconds += (_, dt) => Master.DeckB.AddScratchDelta(dt);
        JogB.ScratchEnded += (_, _) => Master.DeckB.EndScratch();
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        TxtClock.Text = DateTime.Now.ToString("HH:mm:ss");
        UpdateDeckHud(Master.DeckA, JogA, TxtTimeA, TxtBpmA, TxtTopBpmA, BtnPlayA, PhaseBarA);
        UpdateDeckHud(Master.DeckB, JogB, TxtTimeB, TxtBpmB, TxtTopBpmB, BtnPlayB, PhaseBarB);
        DrawOverviewWave(WaveOverviewA, Master.DeckA, Color.FromRgb(0, 229, 255));
        DrawOverviewWave(WaveOverviewB, Master.DeckB, Color.FromRgb(255, 42, 109));
        DrawScrollingWave(TopScrollCanvasA, Master.DeckA, Color.FromRgb(0, 229, 255));
        DrawScrollingWave(TopScrollCanvasB, Master.DeckB, Color.FromRgb(255, 42, 109));
        UpdateVuColumn(_vuSegsL, Master.PeakLevelL);
        UpdateVuColumn(_vuSegsR, Master.PeakLevelR);
        BtnOpenGodLab.Content = $"⚛ 45-DSP LAB ({Master.ActiveProcessors.Count})";
        RunAutoMixStep();
    }
    
    private static void UpdateDeckHud(DeckEngine d, Controls.JogWheelControl jog,
        TextBlock txtTime, TextBlock txtBpm, TextBlock txtTopBpm, Button btnPlay, Rectangle phaseBar)
    {
        var cur = TimeSpan.FromSeconds(d.PlayheadSeconds);
        var dur = TimeSpan.FromSeconds(d.DurationSeconds);
        txtTime.Text = $"{(int)cur.TotalMinutes:D2}:{cur.Seconds:D2} / {(int)dur.TotalMinutes:D2}:{dur.Seconds:D2}";
        txtBpm.Text = $"{d.EffectiveBpm:F1} BPM";
        txtTopBpm.Text = $"{d.EffectiveBpm:F1}";
        btnPlay.Content = d.IsPlaying ? "⏸ PAUSE" : "▶ PLAY";

        jog.AngleDegrees = d.JogAngleDegrees;
        jog.EffectiveBpm = d.EffectiveBpm;
        jog.PitchPercent = (d.EffectiveRate - 1.0) * 100.0;
        jog.IsPlaying = d.IsPlaying;
        jog.InvalidateVisual();

        double beatDur = 60.0 / Math.Max(40, d.EffectiveBpm);
        double phase = (d.PlayheadSeconds % beatDur) / beatDur;
        phaseBar.Width = Math.Clamp(phase * 110.0, 2, 110);
    }

    private static void DrawOverviewWave(Canvas canvas, DeckEngine deck, Color playedAccent)
    {
        canvas.Children.Clear();
        var track = deck.CurrentTrack;
        if (track == null || canvas.ActualWidth < 10 || canvas.ActualHeight < 6) return;

        double w = canvas.ActualWidth, h = canvas.ActualHeight;
        var bins = track.WaveformBins;
        double barW = w / bins.Length;
        double pct = deck.DurationSeconds > 0 ? deck.PlayheadSeconds / deck.DurationSeconds : 0;

        for (int i = 0; i < bins.Length; i++)
        {
            double normX = (double)i / bins.Length;
            bool played = normX <= pct;
            var bin = bins[i];

            byte r = (byte)Math.Clamp(bin.Low * 255, 40, 255);
            byte g = (byte)Math.Clamp(bin.Mid * 220, 40, 255);
            byte b = (byte)Math.Clamp(bin.High * 255, 60, 255);
            Color c = played ? playedAccent : Color.FromArgb(145, r, g, b);

            double bh = Math.Max(2, bin.Peak * h * 0.92);
            var rect = new Rectangle { Width = Math.Max(1.2, barW - 0.6), Height = bh, Fill = new SolidColorBrush(c) };
            Canvas.SetLeft(rect, i * barW);
            Canvas.SetTop(rect, (h - bh) / 2.0);
            canvas.Children.Add(rect);
        }

        if (deck.LoopActive && deck.DurationSeconds > 0 && deck.LoopEndSeconds > deck.LoopStartSeconds)
        {
            double lx = (deck.LoopStartSeconds / deck.DurationSeconds) * w;
            double lw = ((deck.LoopEndSeconds - deck.LoopStartSeconds) / deck.DurationSeconds) * w;
            var loopRect = new Rectangle
            {
                Width = Math.Max(2, lw),
                Height = h,
                Fill = new SolidColorBrush(Color.FromArgb(65, playedAccent.R, playedAccent.G, playedAccent.B)),
                Stroke = new SolidColorBrush(playedAccent),
                StrokeThickness = 1
            };
            Canvas.SetLeft(loopRect, lx);
            canvas.Children.Add(loopRect);
        }

        var head = new Rectangle { Width = 2, Height = h, Fill = Brushes.White };
        Canvas.SetLeft(head, pct * w);
        canvas.Children.Add(head);
    }

    private static void DrawScrollingWave(Canvas canvas, DeckEngine deck, Color accent)
    {
        canvas.Children.Clear();
        var track = deck.CurrentTrack;
        if (track == null || canvas.ActualWidth < 20 || canvas.ActualHeight < 6) return;

        double w = canvas.ActualWidth, h = canvas.ActualHeight;
        var bins = track.WaveformBins;
        double curBin = deck.DurationSeconds > 0 ? (deck.PlayheadSeconds / deck.DurationSeconds) * bins.Length : 0;
        const int visibleHalfBins = 45;
        double binPx = w / (visibleHalfBins * 2);

        for (int offset = -visibleHalfBins; offset <= visibleHalfBins; offset++)
        {
            int idx = (int)Math.Round(curBin + offset);
            if (idx < 0 || idx >= bins.Length) continue;
            var bin = bins[idx];
            double bh = Math.Max(2, bin.Peak * h * 0.9);
            Color c = Color.FromArgb((byte)(offset < 0 ? 120 : 230), accent.R, accent.G, accent.B);
            var rect = new Rectangle { Width = Math.Max(1.5, binPx - 1), Height = bh, Fill = new SolidColorBrush(c) };
            Canvas.SetLeft(rect, w / 2.0 + offset * binPx);
            Canvas.SetTop(rect, (h - bh) / 2.0);
            canvas.Children.Add(rect);
        }
    }

    private static void UpdateVuColumn(List<Rectangle> segs, float level)
    {
        int lit = (int)Math.Round(Math.Clamp(level * 1.15f, 0, 1) * segs.Count);
        for (int i = 0; i < segs.Count; i++)
        {
            int idxFromBottom = segs.Count - 1 - i;
            if (idxFromBottom < lit)
            {
                Color c = idxFromBottom < 10 ? Color.FromRgb(16, 185, 129)
                        : idxFromBottom < 13 ? Color.FromRgb(245, 158, 11)
                        : Color.FromRgb(239, 68, 68);
                segs[i].Fill = new SolidColorBrush(c);
            }
            else
            {
                segs[i].Fill = new SolidColorBrush(Color.FromRgb(25, 28, 38));
            }
        }
    }

    private void LoadTrackToDeck(string deckId, TrackItem track)
    {
        var deck = deckId == "A" ? Master.DeckA : Master.DeckB;
        deck.LoadTrack(track);

        if (deckId == "A")
        {
            TxtTitleA.Text = track.Title;
            TxtArtistA.Text = track.Artist;
            TopTileA.Background = new LinearGradientBrush(track.CoverColor1, track.CoverColor2, 45);
            ResetCueStyles(_cueBtnsA);
        }
        else
        {
            TxtTitleB.Text = track.Title;
            TxtArtistB.Text = track.Artist;
            TopTileB.Background = new LinearGradientBrush(track.CoverColor1, track.CoverColor2, 45);
            ResetCueStyles(_cueBtnsB);
        }
        RefreshLoopButtons(deckId);
    }

    private static void ResetCueStyles(Button[] btns)
    {
        for (int i = 0; i < btns.Length; i++)
        {
            btns[i].ClearValue(Control.BackgroundProperty);
            btns[i].Foreground = new SolidColorBrush(CueColors[i]);
        }
    }

    private DeckEngine Deck(string id) => id == "A" ? Master.DeckA : Master.DeckB;
    private void TogglePlay(string id) => Deck(id).IsPlaying = !Deck(id).IsPlaying;

    private void HandleHotCue(string id, int idx)
    {
        var d = Deck(id);
        var btn = (id == "A" ? _cueBtnsA : _cueBtnsB)[idx];
        if (d.ClearCueMode)
        {
            d.HotCues[idx] = null;
            btn.ClearValue(Control.BackgroundProperty);
            btn.Foreground = new SolidColorBrush(CueColors[idx]);
            d.ClearCueMode = false;
            (id == "A" ? BtnClearCueA : BtnClearCueB).ClearValue(Control.BackgroundProperty);
            return;
        }
        if (d.HotCues[idx] == null)
        {
            d.HotCues[idx] = d.PlayheadSeconds;
            btn.Background = new SolidColorBrush(CueColors[idx]);
            btn.Foreground = Brushes.Black;
        }
        else
        {
            d.SeekSeconds(d.HotCues[idx]!.Value);
            d.IsPlaying = true;
        }
    }

    private void ToggleAutoLoop(string id, double beats)
    {
        var d = Deck(id);
        if (d.LoopActive && d.ActiveLoopBeats == beats)
        {
            d.LoopActive = false;
            d.ActiveLoopBeats = null;
        }
        else
        {
            double dur = beats * (60.0 / d.BaseBpm);
            d.LoopStartSeconds = d.PlayheadSeconds;
            d.LoopEndSeconds = Math.Min(d.DurationSeconds, d.PlayheadSeconds + dur);
            d.LoopActive = true;
            d.ActiveLoopBeats = beats;
        }
        RefreshLoopButtons(id);
    }

    private void RefreshLoopButtons(string id)
    {
        var d = Deck(id);
        var map = id == "A" ? _loopBtnsA : _loopBtnsB;
        var accent = id == "A" ? Color.FromRgb(0, 229, 255) : Color.FromRgb(255, 42, 109);
        foreach (var kv in map)
        {
            bool active = d.LoopActive && d.ActiveLoopBeats == kv.Key;
            kv.Value.BorderBrush = active ? new SolidColorBrush(accent) : new SolidColorBrush(Color.FromRgb(45, 51, 71));
            kv.Value.Foreground = active ? new SolidColorBrush(accent) : Brushes.LightGray;
        }
        var reloop = id == "A" ? BtnReloopA : BtnReloopB;
        reloop.BorderBrush = d.LoopActive ? new SolidColorBrush(accent) : new SolidColorBrush(Color.FromRgb(45, 51, 71));
    }

    private void SyncDeck(string id)
    {
        var target = Deck(id);
        var other = Deck(id == "A" ? "B" : "A");
        double neededRate = other.EffectiveBpm / target.BaseBpm;
        target.PitchOffset = Math.Clamp((neededRate - 1.0) / target.PitchRange, -1.0, 1.0);
        (id == "A" ? SliderPitchA : SliderPitchB).Value = target.PitchOffset;
    }

    private void CyclePitchRange(string id)
    {
        var d = Deck(id);
        double[] ranges = { 0.08, 0.16, 0.50 };
        int next = (Array.IndexOf(ranges, d.PitchRange) + 1) % ranges.Length;
        d.PitchRange = ranges[next];
        (id == "A" ? BtnPitchRangeA : BtnPitchRangeB).Content = $"±{(int)(d.PitchRange * 100)}%";
    }

    private void BtnPlayA_Click(object s, RoutedEventArgs e) => TogglePlay("A");
    private void BtnPlayB_Click(object s, RoutedEventArgs e) => TogglePlay("B");
    private void BtnCueA_Click(object s, RoutedEventArgs e) { if (!Master.DeckA.IsPlaying) Master.DeckA.MainCueSeconds = Master.DeckA.PlayheadSeconds; else { Master.DeckA.IsPlaying = false; Master.DeckA.SeekSeconds(Master.DeckA.MainCueSeconds); } }
    private void BtnCueB_Click(object s, RoutedEventArgs e) { if (!Master.DeckB.IsPlaying) Master.DeckB.MainCueSeconds = Master.DeckB.PlayheadSeconds; else { Master.DeckB.IsPlaying = false; Master.DeckB.SeekSeconds(Master.DeckB.MainCueSeconds); } }
    private void BtnSyncA_Click(object s, RoutedEventArgs e) => SyncDeck("A");
    private void BtnSyncB_Click(object s, RoutedEventArgs e) => SyncDeck("B");
    private void BtnJumpBackA_Click(object s, RoutedEventArgs e) => Master.DeckA.SeekSeconds(Master.DeckA.PlayheadSeconds - 4 * (60.0 / Master.DeckA.BaseBpm));
    private void BtnJumpFwdA_Click(object s, RoutedEventArgs e) => Master.DeckA.SeekSeconds(Master.DeckA.PlayheadSeconds + 4 * (60.0 / Master.DeckA.BaseBpm));
    private void BtnJumpBackB_Click(object s, RoutedEventArgs e) => Master.DeckB.SeekSeconds(Master.DeckB.PlayheadSeconds - 4 * (60.0 / Master.DeckB.BaseBpm));
    private void BtnJumpFwdB_Click(object s, RoutedEventArgs e) => Master.DeckB.SeekSeconds(Master.DeckB.PlayheadSeconds + 4 * (60.0 / Master.DeckB.BaseBpm));

    private void BtnClearCueA_Click(object s, RoutedEventArgs e)
    {
        Master.DeckA.ClearCueMode = !Master.DeckA.ClearCueMode;
        if (Master.DeckA.ClearCueMode) BtnClearCueA.Background = Brushes.DarkRed;
        else BtnClearCueA.ClearValue(Control.BackgroundProperty);
    }

    private void BtnClearCueB_Click(object s, RoutedEventArgs e)
    {
        Master.DeckB.ClearCueMode = !Master.DeckB.ClearCueMode;
        if (Master.DeckB.ClearCueMode) BtnClearCueB.Background = Brushes.DarkRed;
        else BtnClearCueB.ClearValue(Control.BackgroundProperty);
    }

    private void BtnLoopInA_Click(object s, RoutedEventArgs e) => Master.DeckA.LoopStartSeconds = Master.DeckA.PlayheadSeconds;
    private void BtnLoopOutA_Click(object s, RoutedEventArgs e) { if (Master.DeckA.PlayheadSeconds > Master.DeckA.LoopStartSeconds + 0.05) { Master.DeckA.LoopEndSeconds = Master.DeckA.PlayheadSeconds; Master.DeckA.LoopActive = true; RefreshLoopButtons("A"); } }
    private void BtnLoopInB_Click(object s, RoutedEventArgs e) => Master.DeckB.LoopStartSeconds = Master.DeckB.PlayheadSeconds;
    private void BtnLoopOutB_Click(object s, RoutedEventArgs e) { if (Master.DeckB.PlayheadSeconds > Master.DeckB.LoopStartSeconds + 0.05) { Master.DeckB.LoopEndSeconds = Master.DeckB.PlayheadSeconds; Master.DeckB.LoopActive = true; RefreshLoopButtons("B"); } }
    private void BtnReloopA_Click(object s, RoutedEventArgs e) { if (Master.DeckA.LoopEndSeconds > Master.DeckA.LoopStartSeconds) { Master.DeckA.LoopActive = !Master.DeckA.LoopActive; RefreshLoopButtons("A"); } }
    private void BtnReloopB_Click(object s, RoutedEventArgs e) { if (Master.DeckB.LoopEndSeconds > Master.DeckB.LoopStartSeconds) { Master.DeckB.LoopActive = !Master.DeckB.LoopActive; RefreshLoopButtons("B"); } }
    private void BtnEchoA_Click(object s, RoutedEventArgs e) { Master.DeckA.DubEchoEnabled = !Master.DeckA.DubEchoEnabled; BtnEchoA.Content = $"DUB ECHO: {(Master.DeckA.DubEchoEnabled ? "ON" : "OFF")}"; }
    private void BtnEchoB_Click(object s, RoutedEventArgs e) { Master.DeckB.DubEchoEnabled = !Master.DeckB.DubEchoEnabled; BtnEchoB.Content = $"DUB ECHO: {(Master.DeckB.DubEchoEnabled ? "ON" : "OFF")}"; }
    private void BtnPitchRangeA_Click(object s, RoutedEventArgs e) => CyclePitchRange("A");
    private void BtnPitchRangeB_Click(object s, RoutedEventArgs e) => CyclePitchRange("B");

    private void BendDownA_Minus(object s, MouseButtonEventArgs e) => Master.DeckA.BendOffset = -0.06;
    private void BendDownA_Plus(object s, MouseButtonEventArgs e) => Master.DeckA.BendOffset = 0.06;
    private void BendUpA(object s, MouseButtonEventArgs e) => Master.DeckA.BendOffset = 0;
    private void BendDownB_Minus(object s, MouseButtonEventArgs e) => Master.DeckB.BendOffset = -0.06;
    private void BendDownB_Plus(object s, MouseButtonEventArgs e) => Master.DeckB.BendOffset = 0.06;
    private void BendUpB(object s, MouseButtonEventArgs e) => Master.DeckB.BendOffset = 0;

    private void SliderPitchA_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e) { if (Master != null) Master.DeckA.PitchOffset = e.NewValue; }
    private void SliderPitchB_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e) { if (Master != null) Master.DeckB.PitchOffset = e.NewValue; }
    private void SliderVolA_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e) { if (Master != null) Master.DeckA.ChannelFader = (float)e.NewValue; }
    private void SliderVolB_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e) { if (Master != null) Master.DeckB.ChannelFader = (float)e.NewValue; }

    private void SliderCrossfader_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Master == null) return;
        double pos = e.NewValue;
        Master.DeckA.CrossfaderGain = (float)Math.Cos(pos * Math.PI * 0.5);
        Master.DeckB.CrossfaderGain = (float)Math.Sin(pos * Math.PI * 0.5);
    }
    private void SliderCrossfader_DoubleClick(object s, MouseButtonEventArgs e) => SliderCrossfader.Value = 0.5;

    private void WaveOverviewA_MouseDown(object s, MouseButtonEventArgs e)
    {
        double pct = Math.Clamp(e.GetPosition(WaveOverviewA).X / Math.Max(1, WaveOverviewA.ActualWidth), 0, 1);
        Master.DeckA.SeekSeconds(pct * Master.DeckA.DurationSeconds);
    }
    private void WaveOverviewB_MouseDown(object s, MouseButtonEventArgs e)
    {
        double pct = Math.Clamp(e.GetPosition(WaveOverviewB).X / Math.Max(1, WaveOverviewB.ActualWidth), 0, 1);
        Master.DeckB.SeekSeconds(pct * Master.DeckB.DurationSeconds);
    }

    private void RefreshCrateUI()
    {
        string q = (TxtSearchCrate.Text ?? "").Trim().ToLowerInvariant();
        IEnumerable<TrackItem> filtered = _crate;

        filtered = _currentFolderFilter switch
        {
            "synth" => filtered.Where(t => t.Format == "SYNTH WAV"),
            "local" => filtered.Where(t => t.Format != "SYNTH WAV"),
            "midbpm" => filtered.Where(t => t.Bpm >= 120 && t.Bpm <= 130),
            "highbpm" => filtered.Where(t => t.Bpm > 130),
            "chill" => filtered.Where(t => t.Bpm < 118),
            _ => filtered
        };

        if (!string.IsNullOrEmpty(q))
            filtered = filtered.Where(t => t.Title.ToLowerInvariant().Contains(q) || t.Artist.ToLowerInvariant().Contains(q) || t.Bpm.ToString("F0").Contains(q));

        var list = filtered.ToList();
        GridTracks.ItemsSource = list;

        CoverFlowList.Items.Clear();
        foreach (var track in list)
        {
            var card = new Border
            {
                Width = 92,
                Height = 84,
                Margin = new Thickness(0, 0, 8, 0),
                CornerRadius = new CornerRadius(8),
                BorderBrush = new SolidColorBrush(track.CoverColor1),
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand,
                Background = new LinearGradientBrush(track.CoverColor1, track.CoverColor2, 45),
                Padding = new Thickness(6)
            };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            sp.Children.Add(new TextBlock { Text = $"{track.Bpm:F0} BPM", FontSize = 9, FontWeight = FontWeights.Black, Foreground = Brushes.White });
            sp.Children.Add(new TextBlock { Text = track.Title, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
            card.Child = sp;
            card.MouseLeftButtonDown += (_, ev) =>
            {
                GridTracks.SelectedItem = track;
                if (ev.ClickCount == 2)
                {
                    LoadTrackToDeck(_loadNextToA ? "A" : "B", track);
                    _loadNextToA = !_loadNextToA;
                }
            };
            CoverFlowList.Items.Add(card);
        }
    }

    private void ListCrateFolders_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (ListCrateFolders.SelectedItem is ListBoxItem item && item.Tag is string tag)
        {
            _currentFolderFilter = tag;
            if (IsLoaded) RefreshCrateUI();
        }
    }

    private void TxtSearchCrate_TextChanged(object s, TextChangedEventArgs e) => RefreshCrateUI();

    private void GridTracks_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (GridTracks.SelectedItem is TrackItem t)
        {
            TxtInspectorTitle.Text = $"{t.Title} — {t.Artist}";
            TxtInspectorMeta.Text = $"BPM: {t.Bpm:F1}  •  Key: {t.Key}  •  {t.LengthFormatted}  •  {t.Format}";
        }
    }

    private void GridTracks_MouseDoubleClick(object s, MouseButtonEventArgs e)
    {
        if (GridTracks.SelectedItem is TrackItem t)
        {
            LoadTrackToDeck(_loadNextToA ? "A" : "B", t);
            _loadNextToA = !_loadNextToA;
        }
    }

    private void BtnLoadSelectedA_Click(object s, RoutedEventArgs e) { if (GridTracks.SelectedItem is TrackItem t) LoadTrackToDeck("A", t); }
    private void BtnLoadSelectedB_Click(object s, RoutedEventArgs e) { if (GridTracks.SelectedItem is TrackItem t) LoadTrackToDeck("B", t); }

    private void BtnImportFiles_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Audio Files|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.wma|All Files|*.*"
        };
        if (dlg.ShowDialog() == true) ImportAudioPaths(dlg.FileNames);
    }

    private void Window_Drop(object s, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            ImportAudioPaths((string[])e.Data.GetData(DataFormats.FileDrop));
    }

    private async void ImportAudioPaths(string[] paths)
    {
        int seed = _crate.Count;
        foreach (string p in paths)
        {
            try
            {
                var track = await Task.Run(() => AudioSynthesizerAndBpm.LoadFromFile(p, seed++));
                _crate.Insert(0, track);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not decode {System.IO.Path.GetFileName(p)}:\n{ex.Message}", "Import Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        RefreshCrateUI();
    }
    private void BtnDspBypass_Click(object s, RoutedEventArgs e)
    {
        Master.IsBypassed = !Master.IsBypassed;
        BtnDspBypass.Content = Master.IsBypassed ? "DSP: BYPASS" : "DSP: ON";
        BtnDspBypass.Foreground = Master.IsBypassed ? Brushes.Gold : new SolidColorBrush(Color.FromRgb(52, 211, 153));
    }

    private void BtnOpenGodLab_Click(object s, RoutedEventArgs e)
    {
        if (_godLabWindow == null || !_godLabWindow.IsVisible)
        {
            _godLabWindow = new GodLabWindow(Master) { Owner = this };
            _godLabWindow.Show();
        }
        else
        {
            _godLabWindow.Activate();
        }
    }

    private void BtnRecMix_Click(object s, RoutedEventArgs e)
    {
        if (!Master.IsRecording)
        {
            var dlg = new SaveFileDialog
            {
                Filter = "Lossless WAV Audio|*.wav",
                FileName = $"AuraDJ_LiveMix_{DateTime.Now:yyyyMMdd_HHmmss}.wav"
            };
            if (dlg.ShowDialog() == true)
            {
                Master.StartRecording(dlg.FileName);
                BtnRecMix.Content = "■ STOP REC";
                BtnRecMix.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                BtnRecMix.Foreground = Brushes.White;
            }
        }
        else
        {
            Master.StopRecording();
            BtnRecMix.Content = "● REC WAV";
            BtnRecMix.ClearValue(Control.BackgroundProperty);
            BtnRecMix.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            MessageBox.Show("Lossless WAV Mix Saved!", "Aura DJ Recorder", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnResetMixer_Click(object s, RoutedEventArgs e)
    {
        KnobFilterA.Value = 0; KnobGainA.Value = 1; KnobHighA.Value = 0; KnobMidA.Value = 0; KnobLowA.Value = 0;
        KnobFilterB.Value = 0; KnobGainB.Value = 1; KnobHighB.Value = 0; KnobMidB.Value = 0; KnobLowB.Value = 0;
        KnobMasterVol.Value = 0.85;
        SliderVolA.Value = 0.85; SliderVolB.Value = 0.85;
        SliderCrossfader.Value = 0.5;
        SliderPitchA.Value = 0; SliderPitchB.Value = 0;
    }

    private void Window_KeyDown(object s, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        switch (e.Key)
        {
            case Key.Q: TogglePlay("A"); break;
            case Key.P: TogglePlay("B"); break;
            case Key.S: SyncDeck("A"); break;
            case Key.L: SyncDeck("B"); break;
            case Key.D: BtnDspBypass_Click(s, new RoutedEventArgs()); break;
            case Key.D1: SliderCrossfader.Value = 0; break;
            case Key.D2: SliderCrossfader.Value = 0.5; break;
            case Key.D3: SliderCrossfader.Value = 1; break;
        }
    }

}
