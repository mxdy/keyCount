using System.Globalization;
using System.IO;
using BrimDeck.Modules;

namespace BrimDeck.KeyCount;

public sealed record KeyEntry(string Key, int Count);
public sealed record KeyStats(string Day, KeyEntry[] Counts, long AllTime);
public sealed record KeyOptions(bool Enabled = true, bool Compact = true);

// A normal, separately loaded module. The only host entry point is the public SDK context.
public sealed class KeyCountModule : IModule
{
    internal const string Id = "keycount";
    internal const string IconPath = "M7,5 H17 A3,3 0 0 1 20,8 V16 A3,3 0 0 1 17,19 H7 A3,3 0 0 1 4,16 V8 A3,3 0 0 1 7,5 Z M8,10 H15 M8,14 H12";

    public ValueTask ActivateAsync(IModuleContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var platform = context.Platform();
        var model = new KeyCountModel(context);
        context.Own(model);
        var registries = platform.Registries;
        registries.Register<IModuleSettings>("general", new KeyCountSettings(model));
        registries.Register<IModuleCompactPart>("readout", new KeyCompactPart(model));
        registries.Register("widget", new ModuleWidget("按键统计", "Key count", Id + ":general",
            () => model.Options.Enabled, model.SetEnabled) { IconPath = IconPath });
        IModuleRegistration? page = null;
        void SynchronizePage()
        {
            if (model.Options.Enabled && page is null)
                page = registries.Register("page", new ModulePage("按键统计", "Key count",
                    view => new KeyCountPageView(model, view), 300) { IconPath = IconPath });
            else if (!model.Options.Enabled && page is not null) { page.Dispose(); page = null; }
        }
        SynchronizePage();
        model.OptionsChanged += SynchronizePage;
        platform.Events.On<ModuleSuspending>(_ => model.Flush());
        context.OnDispose(() => { model.OptionsChanged -= SynchronizePage; page?.Dispose(); });
        return ValueTask.CompletedTask;
    }
}

internal sealed class KeyCountModel : IDisposable
{
    // The compact reading is shown for a key press and then taken down again; these timings are shared with the view.
    internal const int CompactHoldMs = 1000, CompactFadeDelayMs = 540, CompactFadeMs = 400;
    // Three keys in a row each within this gap count as a fast burst (the view adds sparks while it lasts).
    internal const int FastGapMs = 200;
    private readonly IModuleContext _context;
    private readonly IModulePresentation _presentation;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly KeyHook _hook;
    private string _day = Today();
    private long _allTime, _sequence, _activeUntil;
    private long _lastPressTick, _lastGap = long.MaxValue;
    private bool _rapid;
    private string? _latest;
    private bool _dirty, _disposed, _presented;

    internal KeyOptions Options { get; private set; } = new();
    internal int HookFailure { get; }
    internal event Action? Changed;
    internal event Action? OptionsChanged;

    internal KeyCountModel(IModuleContext context)
    {
        _context = context;
        _presentation = context.Platform().Services.Get<IModulePresentation>();
        var preferences = context.Storage.ReadResult<KeyOptions>("preferences");
        if (preferences.Status is ModuleReadStatus.Corrupt or ModuleReadStatus.Unsupported)
            throw new InvalidOperationException(preferences.Error ?? "Cannot read preferences; original data retained.");
        if (preferences.Value is { } saved) Options = new(saved.Enabled, saved.Compact);
        var stats = context.Storage.ReadResult<KeyStats>("stats");
        if (stats.Status is ModuleReadStatus.Corrupt or ModuleReadStatus.Unsupported)
            throw new InvalidOperationException(stats.Error ?? "Cannot read key statistics; original data retained.");
        if (stats.Value is { } value)
        {
            _allTime = Math.Max(0, value.AllTime);
            if (value.Day == _day && value.Counts is not null)
                foreach (var entry in value.Counts)
                    if (!string.IsNullOrEmpty(entry.Key) && entry.Count > 0)
                        _counts[entry.Key] = (_counts.TryGetValue(entry.Key, out int existing) ? existing : 0) + entry.Count;
        }
        _hook = new KeyHook(OnKey);
        HookFailure = _hook.Failure;
        if (HookFailure != 0)
            _context.Report("start keyboard hook", new System.ComponentModel.Win32Exception(HookFailure, "SetWindowsHookEx(WH_KEYBOARD_LL) failed."));
        _context.Every(TimeSpan.FromSeconds(5), Tick);
        _context.Every(TimeSpan.FromMilliseconds(100), Pulse);
    }

    private static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private bool RollLocked()
    {
        string today = Today();
        if (today == _day) return false;
        _day = today; _counts.Clear(); _latest = null; _dirty = true;
        return true;
    }

    private void OnKey(int virtualKey)
    {
        string name = KeyNames.Stored(virtualKey);
        if (name.Length == 0) return;
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            RollLocked();
            long now = Environment.TickCount64;
            long gap = _lastPressTick == 0 ? long.MaxValue : now - _lastPressTick;
            _rapid = _lastGap <= FastGapMs && gap <= FastGapMs;
            _lastGap = gap; _lastPressTick = now;
            _counts.TryGetValue(name, out int count);
            _counts[name] = count + 1;
            _allTime++; _latest = name; _sequence++; _dirty = true;
            _activeUntil = now + CompactHoldMs;
            changed = TransitionLocked();
        }
        Raise();
        if (changed) InvalidatePresentation();
    }

    // True while the compact row should carry the reading: a key was pressed in the last CompactHoldMs.
    internal bool CompactActive => Options.Enabled && Options.Compact && Environment.TickCount64 < Volatile.Read(ref _activeUntil);

    private bool TransitionLocked()
    {
        bool wanted = Options.Enabled && Options.Compact && Environment.TickCount64 < _activeUntil;
        if (wanted == _presented) return false;
        _presented = wanted;
        return true;
    }

    private void Pulse()
    {
        bool changed;
        lock (_gate) changed = !_disposed && TransitionLocked();
        if (changed) InvalidatePresentation();
    }

    private void Tick()
    {
        bool rolled;
        lock (_gate) rolled = !_disposed && RollLocked();
        if (rolled) Raise();
        Flush();
    }

    internal void Flush()
    {
        KeyStats snapshot;
        lock (_gate)
        {
            if (!_dirty) return;
            _dirty = false;
            snapshot = new KeyStats(_day, _counts.Select(pair => new KeyEntry(pair.Key, pair.Value)).ToArray(), _allTime);
        }
        try { _context.Storage.Write("stats", snapshot); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            lock (_gate) _dirty = true;
            _context.Report("save key statistics", error);
        }
    }

    internal (string? Latest, int Today, long AllTime, long Sequence, bool Rapid) CompactState()
    {
        lock (_gate)
        {
            int today = 0;
            foreach (int count in _counts.Values) today += count;
            return (_latest, today, _allTime, _sequence, _rapid);
        }
    }

    internal (KeyEntry[] Counts, int Today, long AllTime) PageState()
    {
        lock (_gate)
        {
            int today = 0;
            var entries = new KeyEntry[_counts.Count];
            int at = 0;
            foreach (var pair in _counts) { today += pair.Value; entries[at++] = new KeyEntry(pair.Key, pair.Value); }
            Array.Sort(entries, (a, b) =>
            {
                int byCount = b.Count.CompareTo(a.Count);
                return byCount != 0 ? byCount : StringComparer.Ordinal.Compare(a.Key, b.Key);
            });
            return (entries, today, _allTime);
        }
    }

    internal void SetEnabled(bool enabled) => SaveOptions(Options with { Enabled = enabled });
    internal void SetCompact(bool compact) => SaveOptions(Options with { Compact = compact });

    // Manual reset from the panel: clears today's per-key counts and the all-time total, then persists immediately.
    internal void ResetAll()
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            _counts.Clear(); _latest = null; _allTime = 0; _sequence++; _dirty = true;
            _activeUntil = 0; _rapid = false; _lastPressTick = 0; _lastGap = long.MaxValue;
            changed = TransitionLocked();
        }
        Raise();
        Flush();
        if (changed) InvalidatePresentation();
    }

    private void SaveOptions(KeyOptions next)
    {
        if (next == Options) return;
        Options = next;
        try { _context.Storage.Write("preferences", next); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { _context.Report("save preferences", error); }
        lock (_gate) _presented = Options.Enabled && Options.Compact && Environment.TickCount64 < _activeUntil;
        OptionsChanged?.Invoke();
        Raise();
        InvalidatePresentation();
    }

    internal void InvalidatePresentation()
    {
        if (_disposed || _context.Lifetime.IsCancellationRequested) return;
        try { _presentation.Invalidate(); }
        catch (Exception error) { _context.Report("refresh presentation", error); }
    }

    private void Raise()
    {
        if (_disposed) return;
        foreach (var listener in Changed?.GetInvocationList() ?? [])
            try { ((Action)listener)(); } catch (Exception error) { _context.Report("key count view", error); }
    }

    public void Dispose()
    {
        _hook.Dispose();
        Flush();
        lock (_gate) _disposed = true;
        Changed = null; OptionsChanged = null;
    }
}

internal sealed class KeyCountSettings(KeyCountModel model) : IModuleSettingsNavigation
{
    public string Name => "按键统计";
    public string NameEn => "Key count";
    public bool Visible => true;
    public ModuleSettingsPlacement Placement => ModuleSettingsPlacement.Modules;
    public string IconPath => KeyCountModule.IconPath;
    public IReadOnlyList<ModuleSetting> Fields => [
        new("compact", "在灵动岛显示最近按键", "Show the latest key on the island", ModuleSettingKind.Toggle)
        {
            Group = "岛内显示", GroupEn = "Island",
            Description = "关闭后收起行不再显示按键，面板和统计保留。", DescriptionEn = "The collapsed row hides the reading; the panel and counts stay."
        }
    ];
    public object Read(string key) => key == "compact" ? model.Options.Compact : throw new ArgumentException("Unknown setting.", nameof(key));
    public void Write(string key, object value)
    {
        if (key != "compact" || value is not bool compact) throw new ArgumentException("Invalid setting value.", nameof(value));
        model.SetCompact(compact);
    }
    public void Reset() => model.SetCompact(true);
}
