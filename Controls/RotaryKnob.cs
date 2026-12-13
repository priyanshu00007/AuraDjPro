using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AuraDJPro.Controls;

public sealed class RotaryKnob : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(RotaryKnob),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValuePropChanged));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(RotaryKnob), new PropertyMetadata(-1.0));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(RotaryKnob), new PropertyMetadata(1.0));

    public static readonly DependencyProperty DefaultValueProperty =
        DependencyProperty.Register(nameof(DefaultValue), typeof(double), typeof(RotaryKnob), new PropertyMetadata(0.0));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(RotaryKnob),
            new FrameworkPropertyMetadata("KNOB", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentColorProperty =
        DependencyProperty.Register(nameof(AccentColor), typeof(Color), typeof(RotaryKnob),
            new FrameworkPropertyMetadata(Colors.Cyan, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double DefaultValue { get => (double)GetValue(DefaultValueProperty); set => SetValue(DefaultValueProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Color AccentColor { get => (Color)GetValue(AccentColorProperty); set => SetValue(AccentColorProperty, value); }

    public event EventHandler<double>? ValueChanged;

    private bool _dragging;
    private Point _dragStart;
    private double _startVal;

    public RotaryKnob()
    {
        Width = 50;
        Height = 56;
        Cursor = Cursors.SizeNS;
        ToolTip = "Drag up/down • Double-click to reset";
    }

    private static void OnValuePropChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var k = (RotaryKnob)d;
        k.ValueChanged?.Invoke(k, (double)e.NewValue);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            Value = DefaultValue;
            e.Handled = true;
            return;
        }
        _dragging = true;
        _dragStart = e.GetPosition(this);
        _startVal = Value;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        double deltaY = _dragStart.Y - e.GetPosition(this).Y;
        double range = Maximum - Minimum;
        Value = Math.Clamp(_startVal + (deltaY / 110.0) * range, Minimum, Maximum);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double cx = w / 2.0, cy = (h - 14) / 2.0;
        double rOuter = Math.Min(cx, cy) - 4;
        double rBody = rOuter - 5;

        DrawArc(dc, cx, cy, rOuter, -135, 135, Color.FromArgb(40, 255, 255, 255), 2.5);

        double norm = Math.Clamp((Value - Minimum) / Math.Max(1e-6, Maximum - Minimum), 0, 1);
        double valDeg = -135 + norm * 270;

        if (Minimum < 0 && Maximum > 0)
        {
            double midNorm = (0 - Minimum) / (Maximum - Minimum);
            double midDeg = -135 + midNorm * 270;
            DrawArc(dc, cx, cy, rOuter, Math.Min(midDeg, valDeg), Math.Max(midDeg, valDeg), AccentColor, 2.8);
        }
        else
        {
            DrawArc(dc, cx, cy, rOuter, -135, valDeg, AccentColor, 2.8);
        }

        var bodyBrush = new RadialGradientBrush(Color.FromRgb(56, 62, 78), Color.FromRgb(16, 18, 25))
        {
            GradientOrigin = new Point(0.35, 0.3)
        };
        dc.DrawEllipse(bodyBrush, new Pen(new SolidColorBrush(Color.FromRgb(8, 10, 14)), 1.8), new Point(cx, cy), rBody, rBody);

        double rad = (valDeg - 90) * Math.PI / 180.0;
        var p1 = new Point(cx + Math.Cos(rad) * (rBody * 0.25), cy + Math.Sin(rad) * (rBody * 0.25));
        var p2 = new Point(cx + Math.Cos(rad) * (rBody - 2), cy + Math.Sin(rad) * (rBody - 2));
        dc.DrawLine(new Pen(new SolidColorBrush(AccentColor), 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, p1, p2);

        var ft = new FormattedText(Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            8.5, new SolidColorBrush(Color.FromRgb(161, 161, 170)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(cx - ft.Width / 2, h - 12));
    }

    private static void DrawArc(DrawingContext dc, double cx, double cy, double r, double startDeg, double endDeg, Color color, double thickness)
    {
        if (Math.Abs(endDeg - startDeg) < 0.5) return;
        double a1 = (startDeg - 90) * Math.PI / 180.0;
        double a2 = (endDeg - 90) * Math.PI / 180.0;
        var p1 = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1));
        var p2 = new Point(cx + r * Math.Cos(a2), cy + r * Math.Sin(a2));

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p1, false, false);
            ctx.ArcTo(p2, new Size(r, r), 0, Math.Abs(endDeg - startDeg) > 180, SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
    }
}