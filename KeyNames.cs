using System.Windows.Input;
using Loc = BrimDeck.ModuleLocalization;

namespace BrimDeck.KeyCount;

// Stored names are language-neutral so saved counts survive a language change; Display() is the short face.
internal static class KeyNames
{
    internal static string Stored(int virtualKey)
    {
        var key = KeyInterop.KeyFromVirtualKey(virtualKey);
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key >= Key.A && key <= Key.Z) return key.ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num" + (key - Key.NumPad0);
        if (key >= Key.F1 && key <= Key.F24) return key.ToString();
        return key switch
        {
            Key.None => $"VK{virtualKey:X2}",
            Key.Space => "Space", Key.Return => "Enter", Key.Back => "Backspace", Key.Tab => "Tab", Key.Escape => "Esc",
            Key.LeftShift or Key.RightShift => "Shift", Key.LeftCtrl or Key.RightCtrl => "Ctrl",
            Key.LeftAlt or Key.RightAlt => "Alt", Key.LWin or Key.RWin => "Win",
            Key.Up => "Up", Key.Down => "Down", Key.Left => "Left", Key.Right => "Right",
            Key.OemPlus => "+", Key.OemMinus => "-", Key.OemComma => ",", Key.OemPeriod => ".", Key.OemQuestion => "/",
            Key.Oem1 => ";", Key.Oem3 => "`", Key.Oem4 => "[", Key.Oem5 => "\\", Key.Oem6 => "]", Key.Oem7 => "'",
            Key.Delete => "Del", Key.Insert => "Ins", Key.Home => "Home", Key.End => "End",
            Key.PageUp => "PgUp", Key.PageDown => "PgDn", Key.CapsLock => "Caps", Key.Snapshot => "PrtSc", Key.Scroll => "ScrLk",
            _ => key.ToString()
        };
    }

    internal static string Display(string stored) => stored switch
    {
        "Space" => Loc.T("空格", "Space"),
        "Backspace" => Loc.T("退格", "Bksp"),
        "Enter" => Loc.T("回车", "Enter"),
        "Up" => "↑", "Down" => "↓", "Left" => "←", "Right" => "→",
        _ => stored
    };
}
