using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Loc = BrimDeck.ModuleLocalization;
using UI = BrimDeck.ModuleUi;

namespace BrimDeck.KeyCount;

// The panel page: today's total up front, every key's count as a keycap grid. Tile order stays put while the
// page is open; a fresh open re-ranks by count.
internal sealed class KeyCountPageView : Grid, IModuleView
{
    private const double TileWidth = 58, TileHeight = 52, TileGap = 3;
    private readonly KeyCountModel _model;
    private readonly IDisposable _appearance;
    private readonly RollingDigitsView _total = new(34) { VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _caption, _unit, _allTime, _kinds, _warning, _emptyTitle, _emptyHint;
    private readonly Button _reset;
    private bool _confirming;
    private long _confirmUntil;
    private readonly WrapPanel _tiles = new();
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _empty;
    private readonly Dictionary<string, TextBlock> _countLabels = new(StringComparer.Ordinal);
    private readonly List<string> _shownOrder = new();
    private int _pending;
    private bool _disposed;

    public FrameworkElement Element => this;
    public bool IsAdjusting => false;
    public bool CancelAdjustment() => false;
    public void SetViewport(double width, double height, double scale = 1) { }

    internal KeyCountPageView(KeyCountModel model, ModuleViewContext context)
    {
        _model = model;
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = new GridLength(8) });
        RowDefinitions.Add(new());

        var header = new Grid();
        header.ColumnDefinitions.Add(new());
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var left = new StackPanel();
        _caption = Label(Loc.T("今日按键", "Keys today"), 11, "PanelSecondary");
        left.Children.Add(_caption);
        var number = new StackPanel { Orientation = Orientation.Horizontal };
        number.Children.Add(_total);
        _unit = Label(Loc.T("次", "presses"), 12, "PanelSecondary");
        _unit.Margin = new Thickness(6, 0, 0, 5); _unit.VerticalAlignment = VerticalAlignment.Bottom;
        number.Children.Add(_unit);
        left.Children.Add(number);
        header.Children.Add(left);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _warning = Label("", 11, "PanelSecondary"); _warning.TextWrapping = TextWrapping.Wrap; _warning.Visibility = Visibility.Collapsed;
        _allTime = Label("", 12, "PanelSecondary");
        _kinds = Label("", 11, "PanelTertiary");
        foreach (var line in new[] { _warning, _allTime, _kinds }) { line.HorizontalAlignment = HorizontalAlignment.Right; right.Children.Add(line); }
        _reset = UI.Button(context, Loc.T("重置", "Reset"), Reset);
        _reset.FontSize = 11; _reset.Height = 22; _reset.Padding = new Thickness(8, 0, 8, 0);
        _reset.HorizontalAlignment = HorizontalAlignment.Right; _reset.Margin = new Thickness(0, 4, 0, 0);
        right.Children.Add(_reset);
        Grid.SetColumn(right, 1);
        header.Children.Add(right);
        Children.Add(header);

        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 4, 0), Content = _tiles
        };
        Grid.SetRow(_scroll, 2);
        Children.Add(_scroll);

        _emptyTitle = Label("", 13, "PanelSecondary");
        _emptyTitle.TextWrapping = TextWrapping.Wrap; _emptyTitle.TextAlignment = TextAlignment.Center;
        _emptyHint = Label("", 11, "PanelTertiary"); _emptyHint.TextAlignment = TextAlignment.Center;
        _empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _empty.Children.Add(_emptyTitle); _empty.Children.Add(_emptyHint);
        Grid.SetRow(_empty, 2);
        Children.Add(_empty);

        _appearance = context.OnAppearanceChanged(_ => Refresh());
        context.EveryVisible(TimeSpan.FromSeconds(1), ExpireConfirmation);
        model.Changed += OnModelChanged;
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed) return;
        _total.Foreground = UI.Brush(UI.Accent);
        _caption.Text = Loc.T("今日按键", "Keys today");
        _unit.Text = Loc.T("次", "presses");
        _emptyTitle.Text = Loc.T("开始敲击键盘后，这里会出现每个按键的次数", "Type on your keyboard and each key's count appears here");
        _emptyHint.Text = Loc.T("统计在本模组启用期间累计", "Counting runs while this module is enabled");
        _confirming = false;
        _reset.Content = Loc.T("重置", "Reset");
        _reset.ToolTip = Loc.T("清空今日计数和累计次数，3 秒内再点一次确认", "Clear today's counts and the all-time total; click again within 3 s to confirm");
        AutomationProperties.SetName(_reset, Loc.T("重置今日计数和累计次数", "Reset today's counts and the all-time total"));
        Update(true);
    }

    // Two-step confirm: the first click arms the button for three seconds, the second clears the statistics.
    private void Reset()
    {
        if (!_confirming)
        {
            _confirming = true;
            _confirmUntil = Environment.TickCount64 + 3000;
            _reset.Content = Loc.T("再点清零", "Click again");
            return;
        }
        _confirming = false;
        _reset.Content = Loc.T("重置", "Reset");
        _model.ResetAll();
    }

    private void ExpireConfirmation()
    {
        if (!_confirming || Environment.TickCount64 < _confirmUntil) return;
        _confirming = false;
        _reset.Content = Loc.T("重置", "Reset");
    }

    private void Update(bool rerank)
    {
        if (_disposed) return;
        var (entries, today, allTime) = _model.PageState();
        _total.Text = today.ToString(CultureInfo.InvariantCulture);
        _allTime.Text = Loc.T($"累计 {allTime:N0} 次", $"{allTime:N0} total");
        _kinds.Text = Loc.T($"今日 {entries.Length} 个按键", $"{entries.Length} keys today");
        if (_model.HookFailure != 0)
        {
            _warning.Text = Loc.T("键盘监听未能启动，请检查活动窗口权限", "The keyboard listener could not start");
            _warning.Visibility = Visibility.Visible;
        }
        else _warning.Visibility = Visibility.Collapsed;

        bool any = entries.Length > 0;
        _scroll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        if (!any) { _tiles.Children.Clear(); _countLabels.Clear(); _shownOrder.Clear(); return; }

        var counts = new Dictionary<string, int>(entries.Length, StringComparer.Ordinal);
        foreach (var entry in entries) counts[entry.Key] = entry.Count;
        if (rerank)
        {
            _shownOrder.Clear();
            foreach (var entry in entries) _shownOrder.Add(entry.Key);
            BuildTiles(counts);
            return;
        }
        bool dropped = _shownOrder.Any(key => !counts.ContainsKey(key));
        var fresh = entries.Where(entry => !_countLabels.ContainsKey(entry.Key)).Select(entry => entry.Key).ToList();
        if (dropped || fresh.Count > 0)
        {
            if (dropped)
            {
                _shownOrder.Clear();
                foreach (var entry in entries) _shownOrder.Add(entry.Key);
            }
            else _shownOrder.AddRange(fresh);
            BuildTiles(counts);
        }
        else
            foreach (var entry in entries) _countLabels[entry.Key].Text = entry.Count.ToString(CultureInfo.InvariantCulture);
    }

    private void BuildTiles(Dictionary<string, int> counts)
    {
        _tiles.Children.Clear(); _countLabels.Clear();
        foreach (var key in _shownOrder)
        {
            var tile = CreateTile(key, counts[key], out var countLabel);
            _tiles.Children.Add(tile);
            _countLabels[key] = countLabel;
        }
    }

    private static Border CreateTile(string key, int count, out TextBlock countLabel)
    {
        string glyph = KeyNames.Display(key);
        var label = new TextBlock
        {
            Text = glyph, FontFamily = UI.PanelFont, FontWeight = FontWeights.SemiBold,
            FontSize = glyph.Length <= 1 ? 17 : glyph.Length == 2 ? 12 : 9.5,
            TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "PanelPrimary");
        countLabel = new TextBlock
        {
            Text = count.ToString(CultureInfo.InvariantCulture), FontFamily = UI.PanelFont, FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5)
        };
        countLabel.SetResourceReference(TextBlock.ForegroundProperty, "PanelSecondary");
        var grid = new Grid();
        grid.RowDefinitions.Add(new());
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(label);
        Grid.SetRow(countLabel, 1);
        grid.Children.Add(countLabel);
        var tile = new Border { Width = TileWidth, Height = TileHeight, CornerRadius = new CornerRadius(10), Margin = new Thickness(TileGap), Child = grid };
        tile.SetResourceReference(Border.BackgroundProperty, "PanelFill");
        return tile;
    }

    private static TextBlock Label(string text, double size, string resource)
    {
        var label = new TextBlock { Text = text, FontFamily = UI.PanelFont, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.ForegroundProperty, resource);
        return label;
    }

    // Key events arrive on the hook thread; one pending UI update is enough for the latest counts.
    private void OnModelChanged()
    {
        if (_disposed) return;
        if (Dispatcher.CheckAccess()) { _pending = 0; Update(false); return; }
        if (Interlocked.Exchange(ref _pending, 1) == 0)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(new Action(() => { if (_disposed) return; _pending = 0; Update(false); }));
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _appearance.Dispose();
        _model.Changed -= OnModelChanged;
        Children.Clear();
    }
}
