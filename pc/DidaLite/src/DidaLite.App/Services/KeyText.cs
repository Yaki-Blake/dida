using System.Windows.Input;

namespace DidaLite.App.Services;

/// <summary>
/// 按键名给人看：逗号显示成「,」而不是 WPF 的枚举名 OemComma，方向键显示成箭头。
/// 展示和解析都从这里走，保证存进 meta 的文本能原样读回来。
/// </summary>
public static class KeyText
{
    /// <summary>符号键：显示名 ↔ Key。</summary>
    private static readonly (Key Key, string Symbol)[] Symbols =
    [
        (Key.OemComma, ","),
        (Key.OemPeriod, "."),
        (Key.OemMinus, "-"),
        (Key.OemPlus, "="),
        (Key.OemSemicolon, ";"),
        (Key.OemQuotes, "'"),
        (Key.OemOpenBrackets, "["),
        (Key.OemCloseBrackets, "]"),
        (Key.OemBackslash, "\\"),
        (Key.OemPipe, "|"),
        (Key.OemQuestion, "/"),
        (Key.OemTilde, "~"),
    ];

    /// <summary>功能键的中文/惯用名。</summary>
    private static readonly (Key Key, string Name)[] Named =
    [
        (Key.Escape, "Esc"),
        (Key.Enter, "Enter"),
        (Key.Tab, "Tab"),
        (Key.Space, "空格"),
        (Key.Back, "退格"),
        (Key.Delete, "Delete"),
        (Key.Insert, "Insert"),
        (Key.Home, "Home"),
        (Key.End, "End"),
        (Key.PageUp, "PgUp"),
        (Key.PageDown, "PgDn"),
        (Key.PrintScreen, "PrtSc"),
        (Key.Scroll, "ScrollLock"),
        (Key.Pause, "Pause"),
        (Key.Up, "↑"),
        (Key.Down, "↓"),
        (Key.Left, "←"),
        (Key.Right, "→"),
    ];

    /// <summary>单个键的展示名。</summary>
    public static string Name(Key key)
    {
        if (key is >= Key.D0 and <= Key.D9)
            return ((int)key - (int)Key.D0).ToString();

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
            return "小键盘" + ((int)key - (int)Key.NumPad0);

        if (key is >= Key.F1 and <= Key.F24)
            return key.ToString();

        foreach (var (k, symbol) in Symbols)
        {
            if (k == key) return symbol;
        }

        foreach (var (k, name) in Named)
        {
            if (k == key) return name;
        }

        return key.ToString();
    }

    /// <summary>整条组合的展示名，如「Ctrl+Shift+F」「F5」「Ctrl+,」。</summary>
    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Name(key));
        return string.Join("+", parts);
    }

    /// <summary>解析「Ctrl+Shift+F」「F5」「Ctrl+,」这类整条组合。</summary>
    public static bool TryParseCombo(string? text, out ModifierKeys modifiers, out Key key)
    {
        modifiers = ModifierKeys.None;
        key = Key.None;

        if (string.IsNullOrWhiteSpace(text)) return false;

        // 允许单键（"F5"），也允许符号（"Ctrl+,"）
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win": modifiers |= ModifierKeys.Windows; break;
                default: return false;
            }
        }

        return TryKey(parts[^1], out key);
    }

    /// <summary>把展示名解析回 Key；先认 Enum 名（兼容旧存档），再认符号表。</summary>
    public static bool TryKey(string? name, out Key key)
    {
        key = Key.None;
        if (string.IsNullOrWhiteSpace(name)) return false;

        var trimmed = name.Trim();

        // 数字键
        if (trimmed.Length == 1 && char.IsDigit(trimmed[0]))
        {
            key = (Key)((int)Key.D0 + (trimmed[0] - '0'));
            return true;
        }

        foreach (var (k, symbol) in Symbols)
        {
            if (symbol == trimmed)
            {
                key = k;
                return true;
            }
        }

        foreach (var (k, display) in Named)
        {
            if (string.Equals(display, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                key = k;
                return true;
            }
        }

        return Enum.TryParse(trimmed, ignoreCase: true, out key) && key != Key.None;
    }
}
