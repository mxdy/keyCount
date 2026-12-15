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
// removes it when the window closes. Every key pops the keycap again, shakes the reading and restarts the fade;
// three quick keys in a row throw a handful of sparks out of the keycap.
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
        var (latest, today, _, sequence, rapid) = _model.CompactState();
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
            if (latest is not null)
            {
                Pop();
                if (rapid) Sparks();
            }
        }
    }

    // Jump out (scale up), shake the reading row, hold for a moment, then fade to nothing; the host removes the part right after.
    private void Pop()
    {
        if (!ModuleMotion.Enabled || !UI.AnimationsEnabled) return;
        _pop.ScaleX = _pop.ScaleY = .62;
        ModuleMotion.Animate(_pop, ScaleTransform.ScaleXProperty, 1, true, 190);
        ModuleMotion.Animate(_pop, ScaleTransform.ScaleYProperty, 1, true, 190);
        double swing = 3 * _scale;
        var shake = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(220) };
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-swing, KeyTime.FromPercent(0)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(swing, KeyTime.FromPercent(.22)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-swing * .65, KeyTime.FromPercent(.45)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(swing * .65, KeyTime.FromPercent(.68)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        _shake.BeginAnimation(TranslateTransform.XProperty, shake);
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(KeyCountModel.CompactFadeMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(KeyCountModel.CompactFadeDelayMs)
        };
        BeginAnimation(OpacityProperty, fade);
    }

    // Fast typing: a few glowing sparks fly up and outward from the keycap. They leave the reading's box
    // (neither this view nor the host's part layer clips), then fade and remove themselves.
    private void Sparks()
    {
        if (!ModuleMotion.Enabled || !UI.AnimationsEnabled) return;
        Point origin;
        try
        {
            origin = _chip.ActualWidth > 0
                ? _chip.TranslatePoint(new Point(_chip.ActualWidth / 2, _chip.ActualHeight / 2), this)
                : new Point(ChipWidth * _scale / 2, ChipHeight * _scale / 2);
        }
        catch (InvalidOperationException)
        {
            origin = new Point(ChipWidth * _scale / 2, ChipHeight * _scale / 2);
        }
        string[] colors = ["#FFE28A", "#FFC24A", "#FF9F1C", "#FFF3C4"];
        int count = 7;
        for (int i = 0; i < count; i++)
        {
            double size = (1.4 + _rnd.NextDouble() * 1.8) * _scale;
            var spark = new Ellipse
            {
                Width = size, Height = size, Fill = UI.Brush(colors[_rnd.Next(colors.Length)]),
                IsHitTestVisible = false, RenderTransform = new TranslateTransform()
            };
            double startX = origin.X + (_rnd.NextDouble() - .5) * ChipWidth * _scale * .8;
            double startY = origin.Y + (_rnd.NextDouble() - .5) * ChipHeight * _scale * .7;
            Canvas.SetLeft(spark, startX - size / 2);
            Canvas.SetTop(spark, startY - size / 2);
            _fx.Children.Add(spark);
            double dx = (_rnd.NextDouble() - .5) * 48 * _scale;
            double dy = (-10 - _rnd.NextDouble() * 26) * _scale;
            var duration = TimeSpan.FromMilliseconds(340 + _rnd.Next(220));
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            var transform = (TranslateTransform)spark.RenderTransform;
            spark.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, duration) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dy, duration) { EasingFunction = ease });
            _ = RemoveLater(spark, (int)duration.TotalMilliseconds + 80);
        }
    }

    private async Task RemoveLater(Ellipse spark, int delay)
    {
        try
        {
            await Task.Delay(delay);
            if (!_disposed && !Dispatcher.HasShutdownStarted) _fx.Children.Remove(spark);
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
