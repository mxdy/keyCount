using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Loc = BrimDeck.ModuleLocalization;
using UI = BrimDeck.ModuleUi;

namespace BrimDeck.KeyCount;

internal sealed class KeyCompactPart(KeyCountModel model) : IModuleCompactPart
{
    public bool Active => model.CompactActive;
    public IModuleView CreateView(ModuleViewContext context) => new KeyCompactView(model, context);
}

// The collapsed-row reading is transient: the host creates this view when a key press opens the hold window and
// removes it when the window closes. Normal typing pops and fades quietly. Keys pressed within FastGapMs chain into
// a combo: 10 in a row add sharp sparks, 20 add lightning around the reading and a shake.
internal sealed class KeyCompactView : Grid, IModuleView, IModuleCompactWidth, IModuleLayoutView
{
    private const double ChipWidth = 42, ChipHeight = 22, DigitsWidth = 58, DigitsHeight = 24, Gap = 5;
    private readonly KeyCountModel _model;
    private readonly IDisposable _appearance;
    private readonly StackPanel _row = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _chip = new();
    private readonly TextBlock _glyph = new();
    private readonly ScaleTransform _pop = new();
    private readonly TranslateTransform _shake = new();
    private readonly RollingDigitsView _count = new(20);
    private readonly Viewbox _countHost = new();
    private readonly Canvas _fx = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Random _rnd = new();
    private double _scale = 1, _viewportWidth = double.PositiveInfinity, _viewportHeight = 24;
    private long _lastSequence = -1;
    private string _shownGlyph = "";
    private int _pending;
    private bool _disposed;

    public FrameworkElement Element => this;
    public bool IsAdjusting => false;
    public bool CancelAdjustment() => false;
    public double? PreferredWidth => Math.Ceiling((ChipWidth + Gap + DigitsWidth) * _scale);
    public double? PreferredHeight => Math.Ceiling((ChipHeight + Gap + DigitsHeight) * _scale);

    internal KeyCompactView(KeyCountModel model, ModuleViewContext context)
    {
        _model = model;
        _chip.RenderTransformOrigin = new Point(.5, .5); _chip.RenderTransform = _pop;
        _chip.SetResourceReference(Border.BackgroundProperty, "PanelAccent");
        _glyph.FontFamily = UI.PanelFont; _glyph.FontWeight = FontWeights.SemiBold;
        _glyph.TextAlignment = TextAlignment.Center; _glyph.HorizontalAlignment = HorizontalAlignment.Center;
        _glyph.VerticalAlignment = VerticalAlignment.Center;
        _chip.Child = _glyph;
        _row.RenderTransform = _shake;
        _row.Children.Add(_chip);
        _countHost.Stretch = Stretch.Uniform; _countHost.StretchDirection = StretchDirection.DownOnly;
        _countHost.VerticalAlignment = VerticalAlignment.Center; _countHost.Child = _count;
        _row.Children.Add(_countHost);
        Children.Add(_row);
        Panel.SetZIndex(_fx, 1);
        Children.Add(_fx);
        _appearance = context.OnAppearanceChanged(_ => Refresh());
        model.Changed += OnModelChanged;
        Rebuild();
    }

    public void SetViewport(ModuleViewport viewport) => SetViewport(viewport.Width, viewport.Height, viewport.ContentScale);

    public void SetViewport(double width, double height, double scale = 1)
    {
        _viewportWidth = width; _viewportHeight = height;
        scale = Math.Clamp(scale, .75, 2);
        if (Math.Abs(scale - _scale) < .001) { ArrangeReading(); return; }
        _scale = scale;
        Rebuild();
        _model.InvalidatePresentation();
    }

    public void Refresh()
    {
        if (_disposed) return;
        _glyph.Foreground = UI.Brush(UI.OnAccent);
        _count.Foreground = UI.Brush(UI.Accent);
        SyncContent();
    }

    private void Rebuild()
    {
        _chip.Width = ChipWidth * _scale; _chip.Height = ChipHeight * _scale;
        _chip.CornerRadius = new CornerRadius(7 * _scale);
        _countHost.Width = DigitsWidth * _scale; _countHost.Height = DigitsHeight * _scale;
        _count.FontSize = 20 * _scale;
        ApplyGlyphSize();
        ArrangeReading();
        Refresh();
    }

    private void ArrangeReading()
    {
        bool stacked = _viewportHeight > 24 && _viewportWidth < PreferredWidth.GetValueOrDefault();
        _row.Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;
        _chip.Margin = stacked ? new Thickness(0, 0, 0, Gap * _scale) : new Thickness(0, 0, Gap * _scale, 0);
    }

    private void ApplyGlyphSize()
    {
        // Single glyphs stay large; longer names shrink so the keycap size never changes.
        double size = _shownGlyph.Length <= 1 ? 16 : _shownGlyph.Length == 2 ? 12 : 9.5;
        _glyph.FontSize = size * _scale;
    }

    private void SyncContent()
    {
        var (latest, today, _, sequence, streak) = _model.CompactState();
        string glyph = latest is null ? "—" : KeyNames.Display(latest);
        if (glyph != _shownGlyph)
        {
            _shownGlyph = glyph; _glyph.Text = glyph;
            ApplyGlyphSize();
        }
        _count.Text = today.ToString(CultureInfo.InvariantCulture);
        string description = latest is null
            ? Loc.T($"按键统计：今日 {today} 次", $"Key count: {today} today")
            : Loc.T($"最近按键 {glyph}，今日 {today} 次", $"Last key {glyph}, {today} today");
        ToolTip = description;
        AutomationProperties.SetName(this, description);
        if (sequence != _lastSequence)
        {
            _lastSequence = sequence;
            if (latest is null) return;
            Pop();
            if (streak >= KeyCountModel.SuperCombo)
            {
                Shake();
                // Lightning only on every other super press: dense enough to crackle, sparse enough not to pile up.
                if ((streak - KeyCountModel.SuperCombo) % 2 == 0) Lightning();
                Smoke(); Sparks();
            }
            else if (streak >= KeyCountModel.FastCombo) { Smoke(); Sparks(); }
        }
    }

    // Quiet by default: the keycap jumps out, the digits roll on their own, then the whole reading fades.
    private void Pop()
    {
        if (!ModuleMotion.Enabled || !UI.AnimationsEnabled) return;
        _pop.ScaleX = _pop.ScaleY = .62;
        ModuleMotion.Animate(_pop, ScaleTransform.ScaleXProperty, 1, true, 190);
        ModuleMotion.Animate(_pop, ScaleTransform.ScaleYProperty, 1, true, 190);
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(KeyCountModel.CompactFadeMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(KeyCountModel.CompactFadeDelayMs)
        };
        BeginAnimation(OpacityProperty, fade);
    }

    // Super combo only: the reading row rattles briefly.
    private void Shake()
    {
        if (!ModuleMotion.Enabled || !UI.AnimationsEnabled) return;
        double swing = 4 * _scale;
        var shake = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(240) };
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-swing, KeyTime.FromPercent(0)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(swing, KeyTime.FromPercent(.22)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-swing * .65, KeyTime.FromPercent(.45)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(swing * .65, KeyTime.FromPercent(.68)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        _shake.BeginAnimation(TranslateTransform.XProperty, shake);
    }

    // Fast combo: sharp tapered streaks burst out of the rolling digits only, staying close to the numbers.
    private void Sparks()
    {
        if (!ModuleMotion.Enabled || !UI.AnimationsEnabled) return;
        var spot = LastDigitSpot();
        Point origin = spot.Center;
        int count = 9;
        for (int i = 0; i < count; i++)
        {
            double length = (4 + _rnd.NextDouble() * 5) * _scale;
            double thickness = (.9 + _rnd.NextDouble() * .8) * _scale;
            var streak = new Polygon
            {
                Points = new PointCollection { new(0, 0), new(length, -thickness / 2), new(length, thickness / 2) },
                Fill = StreakBrush(), IsHitTestVisible = false
            };
            double startX = origin.X + (_rnd.NextDouble() - .5) * spot.Width * .9;
            double startY = origin.Y + (_rnd.NextDouble() - .5) * spot.Height * .8;
            Canvas.SetLeft(streak, startX);
            Canvas.SetTop(streak, startY);
            double angle = _rnd.NextDouble() * Math.PI * 2;
            _fx.Children.Add(streak);
            double distance = (8 + _rnd.NextDouble() * 14) * _scale;
            var slide = new TranslateTransform();
            streak.RenderTransform = new TransformGroup { Children = { new RotateTransform(angle * 180 / Math.PI), slide } };
            var duration = TimeSpan.FromMilliseconds(180 + _rnd.Next(120));
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Math.Cos(angle) * distance, duration) { EasingFunction = ease });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Math.Sin(angle) * distance, duration) { EasingFunction = ease });
            var fade = new DoubleAnimationUsingKeyFrames { Duration = duration };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(.9, KeyTime.FromPercent(.45)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            streak.BeginAnimation(OpacityProperty, fade);
            _ = RemoveLater(streak, (int)duration.TotalMilliseconds + 60);
        }
    }

    // A touch of smoke: soft translucent puffs that swell, drift up and fade away over the digits.
    private void Smoke()
    {
        if (!ModuleMotion.Enabled || !UI.AnimationsEnabled) return;
        var spot = LastDigitSpot();
        Point origin = spot.Center;
        int puffs = 3;
        for (int i = 0; i < puffs; i++)
        {
            double size = (7 + _rnd.NextDouble() * 6) * _scale;
            double startX = origin.X + (_rnd.NextDouble() - .5) * spot.Width * 1.1;
            double startY = origin.Y + (_rnd.NextDouble() - .5) * spot.Height;
            var scale = new ScaleTransform(.55, .55);
            var slide = new TranslateTransform();
            var puff = new Ellipse
            {
                Width = size, Height = size, Fill = SmokeBrush(), IsHitTestVisible = false,
                RenderTransformOrigin = new Point(.5, .5),
                RenderTransform = new TransformGroup { Children = { scale, slide } }
            };
            Canvas.SetLeft(puff, startX - size / 2);
            Canvas.SetTop(puff, startY - size / 2);
            _fx.Children.Add(puff);
            var duration = TimeSpan.FromMilliseconds(420 + _rnd.Next(220));
            var delay = TimeSpan.FromMilliseconds(_rnd.Next(90));
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.55, 1.5, duration) { BeginTime = delay, EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(.55, 1.5, duration) { BeginTime = delay, EasingFunction = ease });
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, (_rnd.NextDouble() - .5) * 14 * _scale, duration) { BeginTime = delay, EasingFunction = ease });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, (-5 - _rnd.NextDouble() * 9) * _scale, duration) { BeginTime = delay, EasingFunction = ease });
            var fade = new DoubleAnimationUsingKeyFrames { Duration = duration + delay };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(.16 + delay.TotalMilliseconds / 2 / duration.TotalMilliseconds)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(.7, KeyTime.FromPercent(.5)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            puff.BeginAnimation(OpacityProperty, fade);
            _ = RemoveLater(puff, (int)(duration + delay).TotalMilliseconds + 70);
        }
    }

    private static Brush SmokeBrush()
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(70, 208, 214, 224), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(42, 190, 198, 210), .55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 180, 188, 200), 1));
        brush.Freeze();
        return brush;
    }

    private static Brush StreakBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 200, 110), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(210, 255, 190, 90), .55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(255, 255, 246, 214), 1));
        brush.Freeze();
        return brush;
    }

    // Super combo: bolts land anywhere in a loose cloud of points around the reading, in random directions —
    // short strikes over the keycap or digits, diagonals, a few reaching toward the row's edge. Everything stays
    // inside the reading's own box with a margin, so the host's view clip never cuts the bolts into a rectangle:
    // a screenful of them reads as a ragged electric cloud instead.
    private void Lightning()
    {
        if (!ModuleMotion.Enabled || !UI.AnimationsEnabled) return;
        double width = ActualWidth > 0 ? ActualWidth : PreferredWidth.GetValueOrDefault();
        double height = ActualHeight > 0 ? ActualHeight : PreferredHeight.GetValueOrDefault();
        double cx = width / 2, cy = height / 2;
        double rx = Math.Max(8 * _scale, width / 2 - 4.5 * _scale), ry = Math.Max(5 * _scale, height / 2 - 4.5 * _scale);
        int bolts = 4 + _rnd.Next(2);
        for (int b = 0; b < bolts; b++)
        {
            Point from = default, to = default;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                from = CloudPoint(cx, cy, rx, ry, 1.0);
                to = CloudPoint(cx, cy, rx, ry, 1.0);
                double ddx = to.X - from.X, ddy = to.Y - from.Y;
                if (ddx * ddx + ddy * ddy >= 64 * _scale * _scale) break;
            }
            double length = Math.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y));
            if (length < 7 * _scale) continue;
            int segments = Math.Clamp((int)(length / (4.6 * _scale)), 4, 9);
            var points = Jagged(from, to, segments, (1.6 + _rnd.NextDouble() * 1.8) * _scale);
            Clamp(points, width, height);
            DrawBolt(points, 2.9, 1.0);
            int forks = _rnd.Next(3);
            for (int f = 0; f < forks; f++)
            {
                int at = 1 + _rnd.Next(Math.Max(1, points.Count - 2));
                Point root = points[at];
                double mainAngle = Math.Atan2(to.Y - from.Y, to.X - from.X);
                double forkAngle = mainAngle + (_rnd.NextDouble() < .5 ? -1 : 1) * (.45 + _rnd.NextDouble() * .75);
                double forkLength = length * (.2 + _rnd.NextDouble() * .3);
                Point tip = new(root.X + Math.Cos(forkAngle) * forkLength, root.Y + Math.Sin(forkAngle) * forkLength);
                var forkPoints = Jagged(root, tip, 3 + _rnd.Next(2), 1.5 * _scale);
                Clamp(forkPoints, width, height);
                DrawBolt(forkPoints, 2.0, .75);
            }
        }
    }

    // A random point in the oval cloud around the reading.
    private Point CloudPoint(double cx, double cy, double rx, double ry, double spread)
    {
        double angle = _rnd.NextDouble() * Math.PI * 2;
        double reach = Math.Sqrt(_rnd.NextDouble()) * spread;
        return new Point(cx + Math.Cos(angle) * rx * reach, cy + Math.Sin(angle) * ry * reach);
    }

    // Keep every vertex away from the view's rectangle so the host's ClipToBounds never slices a stroke flat.
    private void Clamp(List<Point> points, double width, double height)
    {
        double inset = 2.4 * _scale;
        for (int i = 0; i < points.Count; i++)
            points[i] = new Point(Math.Clamp(points[i].X, inset, width - inset), Math.Clamp(points[i].Y, inset, height - inset));
    }

    // Zigzag between the endpoints with alternating kinks on both sides of the straight line.
    private List<Point> Jagged(Point from, Point to, int segments, double amplitude)
    {
        var points = new List<Point> { from };
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < .01) return points;
        double nx = -dy / length, ny = dx / length;
        for (int i = 1; i < segments; i++)
        {
            double t = (double)i / segments;
            double side = i % 2 == 0 ? 1 : -1;
            double offset = side * amplitude * (.35 + _rnd.NextDouble() * .9);
            points.Add(new Point(from.X + dx * t + nx * offset, from.Y + dy * t + ny * offset));
        }
        points.Add(to);
        return points;
    }

    private void DrawBolt(List<Point> points, double glowThickness, double coreThickness)
    {
        var collection = new PointCollection(points);
        var glow = new Polyline
        {
            Points = collection, Stroke = UI.Brush("#66C8FF"), StrokeThickness = glowThickness * _scale,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        var core = new Polyline
        {
            Points = collection, Stroke = UI.Brush("#F2FBFF"), StrokeThickness = coreThickness * _scale,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        _fx.Children.Add(glow);
        _fx.Children.Add(core);
        var duration = TimeSpan.FromMilliseconds(150 + _rnd.Next(110));
        foreach (var line in new[] { glow, core })
        {
            double peak = line == glow ? .55 : 1;
            var flicker = new DoubleAnimationUsingKeyFrames { Duration = duration };
            flicker.KeyFrames.Add(new LinearDoubleKeyFrame(peak, KeyTime.FromPercent(0)));
            flicker.KeyFrames.Add(new LinearDoubleKeyFrame(peak * .35, KeyTime.FromPercent(.32)));
            flicker.KeyFrames.Add(new LinearDoubleKeyFrame(peak, KeyTime.FromPercent(.52)));
            flicker.KeyFrames.Add(new LinearDoubleKeyFrame(peak * .25, KeyTime.FromPercent(.72)));
            flicker.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            line.BeginAnimation(OpacityProperty, flicker);
            _ = RemoveLater(line, (int)duration.TotalMilliseconds + 60);
        }
    }

    // Where the rightmost (ones-place) digit sits inside this view. The digits are drawn by RollingDigitsView inside
    // a Viewbox fitted uniformly to the digits host, so the last digit's spot depends on the number of digits; the
    // sparks and smoke are anchored here instead of the whole digits box.
    private (Point Center, double Width, double Height) LastDigitSpot()
    {
        double glyph = 20 * _scale;
        double cellW = Math.Ceiling(glyph * .62), cellH = Math.Ceiling(glyph * 1.45);
        string text = _count.Text;
        int digits = Math.Clamp(text.Length, 1, 6);
        double contentW = digits * cellW;
        double hostW = _countHost.ActualWidth > 0 ? _countHost.ActualWidth : DigitsWidth * _scale;
        double hostH = _countHost.ActualHeight > 0 ? _countHost.ActualHeight : DigitsHeight * _scale;
        double fit = Math.Min(hostW / contentW, hostH / cellH);
        double drawnW = contentW * fit, drawnH = cellH * fit, digitW = cellW * fit, digitH = cellH * fit;
        Point origin;
        try
        {
            origin = _countHost.ActualWidth > 0
                ? _countHost.TranslatePoint(new Point(0, 0), this)
                : _row.Orientation == Orientation.Vertical ? new Point(0, (ChipHeight + Gap) * _scale) : new Point((ChipWidth + Gap) * _scale, 0);
        }
        catch (InvalidOperationException)
        {
            origin = _row.Orientation == Orientation.Vertical ? new Point(0, (ChipHeight + Gap) * _scale) : new Point((ChipWidth + Gap) * _scale, 0);
        }
        double cx = origin.X + (hostW - drawnW) / 2 + drawnW - digitW / 2;
        double cy = origin.Y + (hostH - drawnH) / 2 + drawnH / 2;
        return (new Point(cx, cy), digitW, digitH);
    }

    private async Task RemoveLater(UIElement element, int delay)
    {
        try
        {
            await Task.Delay(delay);
            if (!_disposed && !Dispatcher.HasShutdownStarted) _fx.Children.Remove(element);
        }
        catch { /* the view or dispatcher is gone */ }
    }

    // Key events arrive on the hook thread; the view keeps one pending UI update and animates the latest state.
    private void OnModelChanged()
    {
        if (_disposed) return;
        if (Dispatcher.CheckAccess()) { _pending = 0; SyncContent(); return; }
        if (Interlocked.Exchange(ref _pending, 1) == 0)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(new Action(() => { if (_disposed) return; _pending = 0; SyncContent(); }));
        }
    }

    public void Dispose()
    {
        _disposed = true;
        BeginAnimation(OpacityProperty, null);
        _shake.BeginAnimation(TranslateTransform.XProperty, null);
        _fx.Children.Clear();
        _appearance.Dispose();
        _model.Changed -= OnModelChanged;
        Children.Clear();
    }
}
