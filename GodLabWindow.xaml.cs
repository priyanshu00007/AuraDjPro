using System.IO;
using System.Text.Json;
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

public partial class GodLabWindow : Window
{
    private readonly MasterDspEngine _master;
    private readonly DispatcherTimer _telemetryTimer;
    private string _rackCategory = "all";
    private bool _radarDragging;

    private readonly Slider[] _eqSliders = new Slider[10];
    private readonly TextBlock[] _eqLabels = new TextBlock[10];

    private Dictionary<string, SavedPresetDto> _savedPresets = new();
    private readonly string _presetsFilePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuraDJPro_Presets.json");

    private static readonly Dictionary<string, double[]> EqPresetMap = new()
    {
        ["Flat"]       = new double[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
        ["Club Bass"]  = new double[] { 6, 5, 3, 1, 0, 0, 1, 2, 3, 2 },
        ["Vocal"]      = new double[] { -3, -2, -1, 1, 4, 6, 5, 3, 1, 0 },
        ["Electronic"] = new double[] { 5, 4, 1, -2, -2, 1, 3, 5, 6, 5 },
        ["Air"]        = new double[] { -1, -1, 0, 0, 0, 1, 3, 5, 7, 8 }
    };

    public GodLabWindow(MasterDspEngine master)
    {
        _master = master;
        InitializeComponent();

        LoadSavedPresetsFromDisk();
        BuildRackGrid();
        BuildMasterEqUi();
        RefreshSavedPresetsList();

        _telemetryTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _telemetryTimer.Tick += (_, _) => DrawTelemetry();
        _telemetryTimer.Start();
        Closed += (_, _) => _telemetryTimer.Stop();
    }

    private void BuildRackGrid()
    {
        RackPanel.Children.Clear();
        var items = _rackCategory == "all"
            ? _master.RackRegistry
            : _master.RackRegistry.Where(p => p.Category == _rackCategory);

        foreach (var p in items)
        {
            bool active = _master.ActiveProcessors.Contains(p.Id);
            var card = new Border
            {
                Width = 248,
                Height = 86,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(10),
                Cursor = Cursors.Hand,
                Background = new SolidColorBrush(active ? Color.FromArgb(45, 236, 72, 153) : Color.FromRgb(18, 21, 31)),
                BorderBrush = new SolidColorBrush(active ? Color.FromRgb(236, 72, 153) : Color.FromRgb(38, 42, 60)),
                BorderThickness = new Thickness(active ? 1.5 : 1)
            };

            var stack = new StackPanel();
            var top = new Grid();
            top.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.Bold, FontSize = 12, Foreground = Brushes.White });
            top.Children.Add(new Ellipse
            {
                Width = 9, Height = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(active ? Color.FromRgb(236, 72, 153) : Color.FromRgb(63, 63, 70))
            });
            stack.Children.Add(top);
            stack.Children.Add(new TextBlock { Text = p.Category.ToUpperInvariant(), FontSize = 9, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(244, 114, 182)), Margin = new Thickness(0, 2, 0, 4) });
            stack.Children.Add(new TextBlock { Text = p.Description, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)), TextWrapping = TextWrapping.Wrap });

            card.Child = stack;
            card.MouseLeftButtonDown += (_, _) =>
            {
                if (_master.ActiveProcessors.Contains(p.Id)) _master.ActiveProcessors.Remove(p.Id);
                else _master.ActiveProcessors.Add(p.Id);
                _master.Recalculate();
                BuildRackGrid();
            };
            RackPanel.Children.Add(card);
        }
    }

    private void BtnCat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string cat)
        {
            _rackCategory = cat;
            foreach (var b in new[] { BtnCatAll, BtnCatSpace, BtnCatTime, BtnCatMangle, BtnCatPsycho })
                b.ClearValue(Control.BackgroundProperty);
            btn.Background = new SolidColorBrush(Color.FromRgb(236, 72, 153));
            BuildRackGrid();
        }
    }

    private void SliderIntensity_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_master == null || TxtIntensityVal == null) return;
        _master.GlobalIntensity = e.NewValue / 100.0;
        TxtIntensityVal.Text = $"{(int)e.NewValue}%";
        _master.Recalculate();
    }

    private void BtnResetRack_Click(object s, RoutedEventArgs e)
    {
        _master.ActiveProcessors.Clear();
        _master.Recalculate();
        BuildRackGrid();
    }

    private void ApplyMacro(params string[] ids)
    {
        _master.ActiveProcessors.Clear();
        foreach (string id in ids) _master.ActiveProcessors.Add(id);
        _master.Recalculate();
        BuildRackGrid();
    }

    private void BtnMacro8d_Click(object s, RoutedEventArgs e) => ApplyMacro("binaural_orbit", "concert_hall", "subwoofer_cab");
    private void BtnMacroWarm_Click(object s, RoutedEventArgs e) => ApplyMacro("vinyl_room", "crisp_air", "tube_harmonics");
    private void BtnMacroLofi_Click(object s, RoutedEventArgs e) => ApplyMacro("lofi_tape", "tape_drift", "vinyl_room");

    private void BuildMasterEqUi()
    {
        string[] labels = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
        for (int i = 0; i < 10; i++)
        {
            int idx = i;
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var valTxt = new TextBlock { Text = $"{_master.UserEqGains[i]:0}dB", FontFamily = new FontFamily("Consolas"), FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(244, 114, 182)), HorizontalAlignment = HorizontalAlignment.Center };
            var slider = new Slider { Style = (Style)FindResource("NeonEqSlider"), Value = _master.UserEqGains[i], Margin = new Thickness(0, 4, 0, 4) };
            slider.ValueChanged += (_, e) =>
            {
                _master.UserEqGains[idx] = e.NewValue;
                valTxt.Text = $"{(e.NewValue > 0 ? "+" : "")}{e.NewValue:0}dB";
                _master.Recalculate();
            };
            var freqTxt = new TextBlock { Text = labels[i], FontFamily = new FontFamily("Consolas"), FontSize = 10, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center };

            _eqSliders[i] = slider;
            _eqLabels[i] = valTxt;
            stack.Children.Add(valTxt);
            stack.Children.Add(slider);
            stack.Children.Add(freqTxt);
            EqSlidersGrid.Children.Add(stack);
        }

        foreach (var kv in EqPresetMap)
        {
            var btn = new Button { Content = kv.Key, Style = (Style)FindResource("HwButton"), Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(4, 0, 0, 0), FontSize = 10 };
            btn.Click += (_, _) =>
            {
                for (int i = 0; i < 10; i++) _eqSliders[i].Value = kv.Value[i];
            };
            EqPresetButtons.Children.Add(btn);
        }
    }

    private void SliderStereoWidth_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_master == null || TxtStereoWidth == null) return;
        _master.StereoWidth = e.NewValue / 100.0;
        TxtStereoWidth.Text = $"{(int)e.NewValue}%";
    }

    private void BtnMonoCheck_Click(object s, RoutedEventArgs e)
        => SliderStereoWidth.Value = (int)SliderStereoWidth.Value == 0 ? 100 : 0;

    private void BtnSpatialMode_Click(object s, RoutedEventArgs e)
    {
        _master.ManualSpatial = !_master.ManualSpatial;
        BtnSpatialMode.Content = _master.ManualSpatial ? "Manual Drag" : "Auto Orbit";
    }

    private void AimRadar(Point p)
    {
        double dx = (p.X - RadarCanvas.Width / 2) / (RadarCanvas.Width * 0.45);
        double dy = (p.Y - RadarCanvas.Height / 2) / (RadarCanvas.Height * 0.45);
        double len = Math.Min(1.2, Math.Sqrt(dx * dx + dy * dy));
        double ang = Math.Atan2(dx, dy);
        _master.ManualSpatial = true;
        _master.ManualX = Math.Sin(ang) * len * 3.0;
        _master.ManualZ = Math.Cos(ang) * len * 3.0;
        BtnSpatialMode.Content = "Manual Drag";
    }

    private void RadarCanvas_MouseDown(object s, MouseButtonEventArgs e) { _radarDragging = true; RadarCanvas.CaptureMouse(); AimRadar(e.GetPosition(RadarCanvas)); }
    private void RadarCanvas_MouseMove(object s, MouseEventArgs e) { if (_radarDragging) AimRadar(e.GetPosition(RadarCanvas)); }
    private void RadarCanvas_MouseUp(object s, MouseButtonEventArgs e) { if (_radarDragging) { _radarDragging = false; RadarCanvas.ReleaseMouseCapture(); } }

    private void DrawTelemetry()
    {
        RadarCanvas.Children.Clear();
        double rcx = RadarCanvas.Width / 2, rcy = RadarCanvas.Height / 2;
        foreach (double rad in new[] { 22.0, 44.0, 66.0 })
        {
            var ring = new Ellipse { Width = rad * 2, Height = rad * 2, Stroke = new SolidColorBrush(Color.FromArgb(60, 236, 72, 153)), StrokeThickness = 1 };
            Canvas.SetLeft(ring, rcx - rad); Canvas.SetTop(ring, rcy - rad);
            RadarCanvas.Children.Add(ring);
        }
        double px = _master.ManualSpatial ? rcx + (_master.ManualX / 3.0) * 48 : rcx + Math.Sin(_master.SpatialAngle) * 48;
        double py = _master.ManualSpatial ? rcy + (_master.ManualZ / 3.0) * 48 : rcy + Math.Cos(_master.SpatialAngle) * 48;
        RadarCanvas.Children.Add(new Line { X1 = rcx, Y1 = rcy, X2 = px, Y2 = py, Stroke = new SolidColorBrush(Color.FromArgb(140, 236, 72, 153)), StrokeThickness = 1.5 });
        var dot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(236, 72, 153)) };
        Canvas.SetLeft(dot, px - 5); Canvas.SetTop(dot, py - 5);
        RadarCanvas.Children.Add(dot);
        TxtSpatialCoord.Text = _master.SpatialStatusText;

        GoniometerCanvas.Children.Clear();
        double gcx = GoniometerCanvas.Width / 2, gcy = GoniometerCanvas.Height / 2;
        GoniometerCanvas.Children.Add(new Line { X1 = gcx, Y1 = 6, X2 = gcx, Y2 = 134, Stroke = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)) });
        GoniometerCanvas.Children.Add(new Line { X1 = 6, Y1 = gcy, X2 = 134, Y2 = gcy, Stroke = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)) });
        var poly = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(99, 102, 241)), StrokeThickness = 1.3 };
        for (int i = 0; i < 256; i++)
        {
            float l = _master.ScopeL[i], r = _master.ScopeR[i];
            double x = gcx + (l - r) * 0.707 * gcx * 0.9;
            double y = gcy - (l + r) * 0.707 * gcy * 0.9;
            poly.Points.Add(new Point(Math.Clamp(x, 2, 138), Math.Clamp(y, 2, 138)));
        }
        GoniometerCanvas.Children.Add(poly);

        float corr = _master.PhaseCorrelation;
        TxtPhaseCorr.Text = $"{(corr >= 0 ? "+" : "")}{corr:F2}";
        BarPhaseCorr.Value = corr;
        TxtLimiterGr.Text = $"GR: -{_master.LimiterGainReductionDb:F1} dB";

        EqRtaCanvas.Children.Clear();
        double w = EqRtaCanvas.ActualWidth, h = EqRtaCanvas.ActualHeight;
        if (w < 20 || h < 20) return;

        EqRtaCanvas.Children.Add(new Line { X1 = 0, Y1 = h / 2, X2 = w, Y2 = h / 2, Stroke = new SolidColorBrush(Color.FromArgb(35, 255, 255, 255)) });

        double minLog = Math.Log10(20), maxLog = Math.Log10(20000);
        double nyq = AudioSynthesizerAndBpm.EngineSampleRate / 2.0;

        for (int i = 1; i < 128; i++)
        {
            double freq = (i / 128.0) * nyq;
            if (freq < 20 || freq > 20000) continue;
            double x = ((Math.Log10(freq) - minLog) / (maxLog - minLog)) * w;
            double bh = Math.Clamp(_master.FftMagnitudes[i] * h * 4.5, 1, h * 0.92);
            var bar = new Rectangle { Width = 3.5, Height = bh, Fill = new SolidColorBrush(Color.FromArgb(95, 0, 229, 255)) };
            Canvas.SetLeft(bar, x); Canvas.SetTop(bar, h - bh);
            EqRtaCanvas.Children.Add(bar);
        }

        var eqLine = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(236, 72, 153)), StrokeThickness = 2.2 };
        for (int i = 0; i < 80; i++)
        {
            double f = Math.Pow(10, minLog + (i / 79.0) * (maxLog - minLog));
            double db = Math.Clamp(_master.GetMasterEqMagnitudeDb(f), -18, 18);
            double x = (i / 79.0) * w;
            double y = h / 2.0 - (db / 18.0) * (h * 0.44);
            eqLine.Points.Add(new Point(x, y));
        }
        EqRtaCanvas.Children.Add(eqLine);
    }

    private void LoadSavedPresetsFromDisk()
    {
        try
        {
            if (File.Exists(_presetsFilePath))
                _savedPresets = JsonSerializer.Deserialize<Dictionary<string, SavedPresetDto>>(File.ReadAllText(_presetsFilePath)) ?? new();
        }
        catch { _savedPresets = new(); }
    }

    private void SavePresetsToDisk()
    {
        try { File.WriteAllText(_presetsFilePath, JsonSerializer.Serialize(_savedPresets, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    private void RefreshSavedPresetsList()
    {
        ListSavedPresets.Items.Clear();
        foreach (var kv in _savedPresets)
        {
            var row = new Grid { Width = 470 };
            row.Children.Add(new TextBlock { Text = kv.Key, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var loadBtn = new Button { Content = "Load", Style = (Style)FindResource("HwButton"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0), Background = new SolidColorBrush(Color.FromRgb(236, 72, 153)), Foreground = Brushes.White };
            loadBtn.Click += (_, _) =>
            {
                _master.ActiveProcessors.Clear();
                foreach (var p in kv.Value.Processors) _master.ActiveProcessors.Add(p);
                for (int i = 0; i < 10 && i < kv.Value.EqGains.Length; i++) _eqSliders[i].Value = kv.Value.EqGains[i];
                SliderStereoWidth.Value = kv.Value.StereoWidth;
                _master.Recalculate();
                BuildRackGrid();
            };
            var delBtn = new Button { Content = "âœ•", Style = (Style)FindResource("HwButton"), Padding = new Thickness(8, 3, 8, 3), Foreground = Brushes.IndianRed };
            delBtn.Click += (_, _) => { _savedPresets.Remove(kv.Key); SavePresetsToDisk(); RefreshSavedPresetsList(); };
            btns.Children.Add(loadBtn); btns.Children.Add(delBtn);
            row.Children.Add(btns);
            ListSavedPresets.Items.Add(row);
        }
    }

    private void BtnSavePreset_Click(object s, RoutedEventArgs e)
    {
        string name = TxtPresetName.Text.Trim();
        if (string.IsNullOrEmpty(name)) return;
        _savedPresets[name] = new SavedPresetDto
        {
            Processors = _master.ActiveProcessors.ToList(),
            EqGains = (double[])_master.UserEqGains.Clone(),
            StereoWidth = (int)SliderStereoWidth.Value
        };
        TxtPresetName.Text = "";
        SavePresetsToDisk();
        RefreshSavedPresetsList();
    }

    private void BtnExportPresets_Click(object s, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "JSON Files|*.json", FileName = "AuraDJ_Presets.json" };
        if (dlg.ShowDialog() == true)
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_savedPresets, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void BtnImportPresets_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "JSON Files|*.json" };
        if (dlg.ShowDialog() == true)
        {
            var imported = JsonSerializer.Deserialize<Dictionary<string, SavedPresetDto>>(File.ReadAllText(dlg.FileName));
            if (imported != null)
            {
                foreach (var kv in imported) _savedPresets[kv.Key] = kv.Value;
                SavePresetsToDisk();
                RefreshSavedPresetsList();
            }
        }
    }
}
