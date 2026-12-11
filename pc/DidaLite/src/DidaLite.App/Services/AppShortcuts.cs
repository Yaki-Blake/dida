using System.Text.Json;
using System.Windows.Input;
using DidaLite.Data;

namespace DidaLite.App.Services;

/// <summary>
/// 应用内快捷键：默认全空，由用户在设置里自己录。
/// 与全局唤起热键（HotkeyService，Alt+D 那种系统级组合）完全分开——
/// 这里只管窗口内有焦点时的按键，不占系统组合。
/// </summary>
public enum ShortcutAction
{
    Focus,
    Settings,
    Notes,
    Sync,
}

public sealed record ShortcutBinding(ModifierKeys Modifiers, Key Key)
{
    /// <summary>"Ctrl+Shift+F" 这样给用户看；逗号之类的符号键显示成符号本身。</summary>
    public string Display => KeyText.Format(Modifiers, Key);

    /// <summary>和一次按键事件是否相符。忽略左右修饰键差异。</summary>
    public bool Matches(ModifierKeys modifiers, Key key) => Modifiers == modifiers && Key == key;
}

/// <summary>
/// 快捷键的存取：落在 SQLite 的 meta 表，一个键一份 JSON。
/// 换机器不跟着走（跟主题一样属于这台电脑的设置），但升级、重装都不丢。
/// </summary>
public sealed class AppShortcuts
{
    private const string MetaKey = "app_shortcuts";

    /// <summary>空绑定显示成「未设置」，跟设置里其它开关的口径一致。</summary>
    public const string EmptyText = "未设置";

    private readonly LocalStore _store;
    private readonly Dictionary<ShortcutAction, ShortcutBinding> _map = new();

    public AppShortcuts(LocalStore store)
    {
        _store = store;
        Load();
    }

    public static string Label(ShortcutAction action) => action switch
    {
        ShortcutAction.Focus => "专注页",
        ShortcutAction.Settings => "设置",
        ShortcutAction.Notes => "便签页",
        ShortcutAction.Sync => "同步",
        _ => action.ToString(),
    };

    public static string Hint(ShortcutAction action) => action switch
    {
        ShortcutAction.Focus => "一键切到专注页",
        ShortcutAction.Settings => "打开设置窗口",
        ShortcutAction.Notes => "一键切到便签页",
        ShortcutAction.Sync => "立即同步",
        _ => string.Empty,
    };

    /// <summary>
    /// 不带修饰键的单个键能不能当快捷键。
    /// 放开 F 键、字母、数字与符号（打字时焦点在输入框，窗口不会抢），
    /// 但 Esc / Tab / Enter / 空格 / 退格 / Delete / 方向键 / 单按修饰键 一律留着给界面自己用。
    /// </summary>
    public static bool CanBindBare(Key key) => key switch
    {
        Key.None => false,
        Key.Escape or Key.Tab or Key.Enter or Key.Space => false,
        Key.Back or Key.Delete or Key.Insert => false,
        Key.Up or Key.Down or Key.Left or Key.Right => false,
        Key.Home or Key.End or Key.PageUp or Key.PageDown => false,
        Key.LeftCtrl or Key.RightCtrl => false,
        Key.LeftAlt or Key.RightAlt => false,
        Key.LeftShift or Key.RightShift => false,
        Key.LWin or Key.RWin => false,
        Key.Apps or Key.Sleep or Key.Pause => false,
        Key.ImeProcessed or Key.DeadCharProcessed => false,
        _ => true,
    };

    /// <summary>所有动作的固定顺序，设置页照这个顺序渲染。</summary>
    public static readonly ShortcutAction[] All =
    [
        ShortcutAction.Focus, ShortcutAction.Settings, ShortcutAction.Notes, ShortcutAction.Sync,
    ];

    public string Text(ShortcutAction action) =>
        _map.TryGetValue(action, out var b) ? b.Display : EmptyText;

    /// <summary>设置一条；返回 false 表示和其它动作或已有快捷键冲突。</summary>
    public bool Set(ShortcutAction action, ModifierKeys modifiers, Key key)
    {
        // 单键也允许（F5、字母、符号都行），但会把「打字 / 系统操作」抢走的键一律拒掉
        if (modifiers == ModifierKeys.None && !CanBindBare(key)) return false;

        var binding = new ShortcutBinding(modifiers, key);

        // 同一组合不能绑到两个动作上——否则按一下到底去哪就没准了
        foreach (var (other, existing) in _map)
        {
            if (other != action && existing.Matches(modifiers, key)) return false;
        }

        // 内置快捷键：Ctrl+R 同步、Ctrl+N 新建任务。录成别的动作会打架。
        if (key == Key.R && modifiers == ModifierKeys.Control && action != ShortcutAction.Sync)
            return false;
        if (key == Key.N && modifiers == ModifierKeys.Control)
            return false;

        _map[action] = binding;
        Save();
        return true;
    }

    /// <summary>清掉一条；返回 false 表示本来就是未设置。</summary>
    public bool Clear(ShortcutAction action)
    {
        if (!_map.Remove(action)) return false;
        Save();
        return true;
    }

    /// <summary>全局 Handler 用：这一下按键该触发哪个动作，没有就返回 null。单键也算。</summary>
    public ShortcutAction? Match(ModifierKeys modifiers, Key key)
    {
        if (key == Key.None) return null;
        foreach (var (action, binding) in _map)
            if (binding.Matches(modifiers, key)) return action;
        return null;
    }

    private void Load()
    {
        var raw = _store.GetMeta(MetaKey);
        if (string.IsNullOrWhiteSpace(raw)) return;

        try
        {
            var doc = JsonSerializer.Deserialize<Dictionary<string, BindingDto>>(raw);
            if (doc is null) return;

            foreach (var (name, dto) in doc)
            {
                if (!Enum.TryParse<ShortcutAction>(name, out var action)) continue;
                // ModifierKeys 是 [Flags]，"Control, Shift" 这种拼接串 TryParse 会失败，
                // 所以存数字、读时转回枚举
                if (!Enum.TryParse<Key>(dto.Key, out var key)) continue;
                if (!int.TryParse(dto.Modifiers, out var modInt)) continue;
                var modifiers = (ModifierKeys)modInt;
                _map[action] = new ShortcutBinding(modifiers, key);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"快捷键读取失败：{ex.Message}");
        }
    }

    private void Save()
    {
        var doc = _map.ToDictionary(
            kv => kv.Key.ToString(),
            kv => new BindingDto(((int)kv.Value.Modifiers).ToString(), kv.Value.Key.ToString()));
        _store.SetMeta(MetaKey, JsonSerializer.Serialize(doc));
    }

    private sealed record BindingDto(string Modifiers, string Key);
}
