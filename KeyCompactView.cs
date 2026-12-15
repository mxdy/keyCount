using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Loc = BrimDeck.ModuleLocalization;
using UI = BrimDeck.ModuleUi;

namespace BrimDeck.KeyCount;

internal sealed class KeyCompactPart(KeyCountModel model) : IModuleCompactPart
{
    public bool Active => model.CompactActive;
    public IModuleView CreateView(ModuleViewContext context) => new KeyCompactView(model, context);
}

// The collapsed-row reading is transient: the host creates this view when a key press opens the hold window and
// removes it when the window closes. Every key pops the keycap again and restarts the fade, so the reading
// "jumps out and fades away" beside the island without leaving an empty slot behind.
internal sealed class KeyCompactView : StackPanel, IModuleView, IModuleCompactWidth, IModuleLayoutView
{
    private const double ChipWidth = 40, ChipHeight = 20, DigitsWidth = 44, DigitsHeight = 18, Gap = 4;
    private readonly KeyCountModel _model;
    private readonly IDisposable _appearance;
    private readonly Border _chip = new();
    private readonly TextBlock _glyph = new();
    private readonly ScaleTransform _pop = new();
    private readonly RollingDigitsView _count = new(13);
    private readonly Viewbox _countHost = new();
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
        Orientation = Orientation.Horizontal; VerticalAlignment = VerticalAlignment.Center;
        _chip.RenderTransformOrigin = new Point(.5, .5); _chip.RenderTransform = _pop;
        _chip.SetResourceReference(Border.BackgroundProperty, "PanelAccent");
        _glyph.FontFamily = UI.PanelFont; _glyph.FontWeight = FontWeights.SemiBold;
        _glyph.TextAlignment = TextAlignment.Center; _glyph.HorizontalAlignment = HorizontalAlignment.Center;
        _glyph.VerticalAlignment = VerticalAlignment.Center;
        _chip.Child = _glyph;
        Children.Add(_chip);
        _countHost.Stretch = Stretch.Uniform; _countHost.StretchDirection = StretchDirection.DownOnly;
        _countHost.VerticalAlignment = VerticalAlignment.Center; _countHost.Child = _count;
        Children.Add(_countHost);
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
        _chip.CornerRadius = new CornerRadius(6 * _scale);
        _countHost.Width = DigitsWidth * _scale; _countHost.Height = DigitsHeight * _scale;
        _count.FontSize = 13 * _scale;
        ApplyGlyphSize();
        ArrangeReading();
        Refresh();
    }

    private void ArrangeReading()
    {
        bool stacked = _viewportHeight > 24 && _viewportWidth < PreferredWidth.GetValueOrDefault();
        Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Center;
        _chip.HorizontalAlignment = HorizontalAlignment.Center;
        _chip.Margin = stacked ? new Thickness(0, 0, 0, Gap * _scale) : new Thickness(0, 0, Gap * _scale, 0);
    }

    private void ApplyGlyphSize()
    {
        // Single glyphs stay large; longer names shrink so the keycap size never changes.
        double size = _shownGlyph.Length <= 1 ? 15 : _shownGlyph.Length == 2 ? 11.5 : 9;
        _glyph.FontSize = size * _scale;
    }

    private void SyncContent()
    {
        var (latest, today, _, sequence) = _model.CompactState();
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
            if (latest is not null) Pop();
        }
    }

    // Jump out (scale up), hold for a moment, then fade to nothing; the host removes the part right after.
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
        _appearance.Dispose();
        _model.Changed -= OnModelChanged;
        Children.Clear();
    }
}
