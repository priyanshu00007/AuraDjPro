using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AuraDJPro.Controls;

public sealed class JogWheelControl : FrameworkElement
{
    public static readonly DependencyProperty AccentColorProperty =
        DependencyProperty.Register(nameof(AccentColor), typeof(Color), typeof(JogWheelControl),
            new FrameworkPropertyMetadata(Color.FromRgb(0, 229, 255), FrameworkPropertyMetadataOptions.AffectsRender));

    public Color AccentColor { get => (Color)GetValue(AccentColorProperty); set => SetValue(AccentColorProperty, value); }

    public double AngleDegrees { get; set; }
    public double EffectiveBpm { get; set; } = 128.0;
    public double PitchPercent { get; set; }
    public bool IsPlaying { get; set; }

    public event EventHandler? ScratchStarted;
    public event EventHandler<double>? ScratchDeltaSeconds;
    public event EventHandler? ScratchEnded;

    private bool _dragging;
    private double _lastAngle;

    public JogWheelControl()
    {
        Cursor = Cursors.Hand;
        ToolTip = "Drag platter to Vinyl Scratch / Seek";
    }

    private double GetPointerAngle(Point p) => Math.Atan2(p.Y - ActualHeight / 2.0, p.X - ActualWidth / 2.0);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragging = true;
        _lastAngle = GetPointerAngle(e.GetPosition(this));
        CaptureMouse();
        ScratchStarted?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        double ang = GetPointerAngle(e.GetPosition(this));
        double diff = ang - _lastAngle;
        if (diff > Math.PI) diff -= Math.PI * 2;
        if (diff < -Math.PI) diff += Math.PI * 2;
        _lastAngle = ang;
        AngleDegrees = (AngleDegrees + diff * 180.0 / Math.PI) % 360.0;
        ScratchDeltaSeconds?.Invoke(this, diff * 0.45);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
            ScratchEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 40) return;
        double cx = ActualWidth / 2.0, cy = ActualHeight / 2.0;
        double r = size / 2.0 - 6;

        Color glowCol = Color.FromArgb(IsPlaying ? (byte)240 : (byte)130, AccentColor.R, AccentColor.G, AccentColor.B);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(12, 14, 20)),
            new Pen(new SolidColorBrush(glowCol), IsPlaying ? 5.5 : 3.5), new Point(cx, cy), r, r);

        for (double gr = r - 10; gr > r * 0.42; gr -= 6)
        {
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)), 1), new Point(cx, cy), gr, gr);
        }

        double rad = (AngleDegrees - 90) * Math.PI / 180.0;
        var pIn = new Point(cx + Math.Cos(rad) * (r * 0.36), cy + Math.Sin(rad) * (r * 0.36));
        var pOut = new Point(cx + Math.Cos(rad) * (r - 5), cy + Math.Sin(rad) * (r - 5));
        dc.DrawLine(new Pen(new SolidColorBrush(AccentColor), 3.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, pIn, pOut);

        double rInner = r * 0.44;
        var centerBrush = new RadialGradientBrush(Color.FromRgb(38, 42, 56), Color.FromRgb(14, 16, 23));
        dc.DrawEllipse(centerBrush, new Pen(new SolidColorBrush(Color.FromRgb(64, 70, 92)), 2), new Point(cx, cy), rInner, rInner);

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tfMono = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        string pitchStr = $"{(PitchPercent >= 0 ? "+" : "")}{PitchPercent:F1}%";
        var ftPitch = new FormattedText(pitchStr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfMono, 11, Brushes.LightGray, dpi);
        dc.DrawText(ftPitch, new Point(cx - ftPitch.Width / 2, cy - rInner * 0.55));

        var rainbow = new LinearGradientBrush(Color.FromRgb(0, 229, 255), Color.FromRgb(255, 42, 109), 0);
        dc.DrawLine(new Pen(rainbow, 2), new Point(cx - rInner * 0.65, cy - 2), new Point(cx + rInner * 0.65, cy - 2));

        var ftBpm = new FormattedText($"{EffectiveBpm:F1}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfMono, 15, Brushes.White, dpi);
        dc.DrawText(ftBpm, new Point(cx - ftBpm.Width / 2, cy + 4));

        var ftLbl = new FormattedText("BPM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tfMono, 8, Brushes.Gray, dpi);
        dc.DrawText(ftLbl, new Point(cx - ftLbl.Width / 2, cy + 23));
    }
}