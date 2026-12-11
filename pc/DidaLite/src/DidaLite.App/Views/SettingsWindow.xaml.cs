using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DidaLite.App.Services;
using DidaLite.App.ViewModels;
using DidaLite.Core;
using DidaLite.Data.Sync;

namespace DidaLite.App.Views;

/// <summary>
/// 设置窗口：服务器登录、同步、快捷键、外观都在这里。
/// 打开时是模态的；快捷键录制需要窗口自己拿到按键，所以捕获逻辑放在这个窗口。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly Func<ModifierKeys, Key, bool> _applyHotkey;
    private readonly Func<bool, bool> _setHotkeyEnabled;
    private readonly Func<bool> _clearHotkey;
    private readonly AppShortcuts _shortcuts;

    private bool _capturingHotkey;

    /// <summary>正在录制的自定义动作；null 表示录的是全局唤起键。</summary>
    private ShortcutAction? _capturingAction;

    /// <summary>正在等按键的那一格（值格显示「请按组合键…」）；null 表示没在等。</summary>
    private ShortcutAction? _capturingPrompt;
    private string _capturingOriginal = string.Empty;

    /// <summary>录制前的有效快捷键，Esc 或关窗时用它恢复。</summary>
    private string _effectiveHotkey;

    public SettingsWindow(MainViewModel vm, Func<ModifierKeys, Key, bool> applyHotkey,
        Func<bool, bool> setHotkeyEnabled, Func<bool> clearHotkey, AppShortcuts shortcuts)
    {
        InitializeComponent();

        _vm = vm;
        _applyHotkey = applyHotkey;
        _setHotkeyEnabled = setHotkeyEnabled;
        _clearHotkey = clearHotkey;
        _shortcuts = shortcuts;
        _effectiveHotkey = vm.HotkeyText;

        DataContext = vm;

        // 地址和用户名回显；密码不回显（.env 里有明文，但没必要摊在界面上）
        RemoteUrlBox.Text = MainViewModel.RemoteUrl;
        RemoteUserBox.Text = MainViewModel.RemoteUserName;

        RefreshLoginUi();
        RefreshShortcutButtons();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>
    /// 是否已登录：远程模式下账号和密码都在就算已登录。
    /// 密码不回显，所以用 .env 里是否有密码来判断，而不是看密码框。
    /// </summary>
    private bool IsLoggedIn =>
        _vm.IsRemoteSync
        && MainViewModel.RemoteUserName.Length > 0
        && !string.IsNullOrWhiteSpace(EnvFile.Get(RemoteConfig.PasswordKey));

    /// <summary>
    /// 按登录态切换界面：已登录时只看得到服务器地址和账号，密码框收起、按钮变「登出」。
    /// </summary>
    private void RefreshLoginUi()
    {
        var loggedIn = IsLoggedIn;

        RemoteUrlBox.IsReadOnly = loggedIn;
        RemoteUserBox.IsReadOnly = loggedIn;
        PasswordLabel.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        RemotePasswordBox.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        LoginButton.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        LogoutButton.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;

        if (loggedIn)
        {
            RemoteUrlBox.Text = MainViewModel.RemoteUrl;
            RemoteUserBox.Text = MainViewModel.RemoteUserName;
            RemotePasswordBox.Password = string.Empty;
            ModeStatus.Text = $"已登录为 {MainViewModel.RemoteUserName}，可直接同步；换账号请先登出。";
        }
        else
        {
            RemotePasswordBox.Password = string.Empty;
            ModeStatus.Text = ModeStatus.Text.Contains("登出") ? "已登出，请重新登录。" : ModeStatus.Text;
        }
    }

    /// <summary>
    /// 「登录」：拿界面上现填的地址和账号真发一次 /login，成功才写 .env。
    /// 把这步做实的好处是——地址填成网站首页、服务器没起、密码不对，
    /// 都能当场看到具体原因，而不是等后台同步默默失败。
    /// 配置只在启动时读，所以登录成功后问一句要不要重启。
    /// </summary>
    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        var raw = RemoteUrlBox.Text.Trim();
        if (raw.Length == 0)
        {
            ModeStatus.Text = "请填服务器地址";
            RemoteUrlBox.Focus();
            return;
        }

        var url = RemoteConfig.Normalize(raw);
        // Normalize 会把「只写了 IP:端口」补成 http://，但补不出主机名，这种要挡住
        if ((!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            || url.EndsWith("://", StringComparison.Ordinal))
        {
            ModeStatus.Text = "地址要以 http:// 或 https:// 开头，并带上主机名";
            RemoteUrlBox.Focus();
            return;
        }

        var name = RemoteUserBox.Text.Trim();
        if (name.Length == 0)
        {
            ModeStatus.Text = "请填用户名";
            RemoteUserBox.Focus();
            return;
        }

        var password = RemotePasswordBox.Password;
        if (password.Length == 0)
        {
            ModeStatus.Text = "请填密码";
            RemotePasswordBox.Focus();
            return;
        }

        var cfg = new RemoteConfig(url, name, password);

        LoginButton.IsEnabled = false;
        ModeStatus.Text = $"正在连接 {url} …";
        try
        {
            var result = await SyncClient.TestLoginAsync(cfg);

            if (!result.Ok)
            {
                ModeStatus.Text = "登录失败：" + result.Message;
                return;
            }

            EnvFile.Set(RemoteConfig.UrlKey, cfg.BaseUrl);
            EnvFile.Set(RemoteConfig.UserKey, cfg.Name);
            EnvFile.Set(RemoteConfig.PasswordKey, cfg.Password);

            // 让运行中的同步客户端立即用上新账号，无需重启
            _vm.RefreshSyncConfig();

            RemoteUrlBox.Text = cfg.BaseUrl;
            ModeStatus.Text = $"登录成功，已连 {cfg.BaseUrl}";
            RefreshLoginUi();
        }
        finally
        {
            LoginButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 「登出」：清掉账号和密码，保留服务器地址。
    /// 同时清掉缓存 token 并让同步客户端退回未登录态，立即生效、无需重启。
    /// </summary>
    private void Logout_Click(object sender, RoutedEventArgs e)
    {
        var url = MainViewModel.RemoteUrl;

        EnvFile.Set(RemoteConfig.UserKey, string.Empty);
        EnvFile.Set(RemoteConfig.PasswordKey, string.Empty);

        _vm.ClearSyncToken();
        _vm.RefreshSyncConfig();

        RemoteUrlBox.Text = url;   // 服务器地址不清空
        RemoteUserBox.Text = string.Empty;
        RefreshLoginUi();
        ModeStatus.Text = "已登出，服务器地址已保留；填账号密码即可重新登录。";
    }

    private void HotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_capturingHotkey) return;

        _capturingHotkey = true;
        _capturingAction = null;
        _effectiveHotkey = _vm.HotkeyText;
        _vm.HotkeyText = "请按组合键…";
    }

    /// <summary>点某个自定义动作的按钮开始录制。</summary>
    private void ShortcutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_capturingHotkey || sender is not Button button) return;
        if (!Enum.TryParse(button.Tag as string, out ShortcutAction action)) return;

        _capturingHotkey = true;
        _capturingAction = action;
        _capturingOriginal = _shortcuts.Text(action);
        _capturingPrompt = action;

        RefreshShortcutButtons();
    }

    /// <summary>
    /// 每格右上角的「重置」：把这一个键单独恢复成未设置，别的键不动。
    /// Tag 里是动作名就清对应的应用内快捷键，Tag 为空就清全局唤起键。
    /// </summary>
    private void ResetShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: var tag}) return;
        e.Handled = true;

        // 正在录这一格就先退出录制，免得录完又把刚清掉的写回来。
        // 不管这一格本来有没有值，都要刷新一遍：提示「请按组合键…」也要跟着收回去。
        if (tag is not null && Enum.TryParse<ShortcutAction>(tag as string, out var action))
        {
            if (_capturingAction == action) EndCapture();
            _shortcuts.Clear(action);
            RefreshShortcutButtons();
            return;
        }

        // 唤起键：清空后不再注册，格子显示「未设置」
        if (_capturingHotkey && _capturingAction is null)
        {
            EndCapture();
            _vm.HotkeyText = _effectiveHotkey;
        }
        _clearHotkey();
        _effectiveHotkey = _vm.HotkeyText;
    }

    /// <summary>退出录制，并把界面上「请按组合键…」的提示收回去。</summary>
    private void EndCapture()
    {
        _capturingHotkey = false;
        _capturingAction = null;
        _capturingPrompt = null;
    }

    /// <summary>右键 / 长按清除某条自定义快捷键。这里用按钮右键，简单直接。</summary>
    private void ShortcutButton_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not Button button) return;
        if (!Enum.TryParse(button.Tag as string, out ShortcutAction action)) return;

        _shortcuts.Clear(action);
        RefreshShortcutButtons();
        e.Handled = true;
    }

    /// <summary>把每条自定义快捷键当前的值写回对应格子；正在录制的那格显示提示。</summary>
    private void RefreshShortcutButtons()
    {
        ShortcutFocusValue.Text = Display(ShortcutAction.Focus);
        ShortcutSettingsValue.Text = Display(ShortcutAction.Settings);
        ShortcutNotesValue.Text = Display(ShortcutAction.Notes);
        ShortcutSyncValue.Text = Display(ShortcutAction.Sync);

        string Display(ShortcutAction action) =>
            _capturingPrompt == action ? "请按组合键…" : _shortcuts.Text(action);
    }

    /// <summary>
    /// 标题右边的总开关：显示「已开启 / 已关闭」，点一下切换。
    /// 关掉后全局热键彻底不响应；再点一下按原来的组合恢复（从未设过键就停在「已关闭」）。
    /// 正在录制时先退出录制，免得两三处状态打架。
    /// </summary>
    private async void HotkeyToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_capturingHotkey)
        {
            _capturingHotkey = false;
            _vm.HotkeyText = _effectiveHotkey;
        }

        // 关着就开、开着就关
        if (_setHotkeyEnabled(_vm.IsHotkeyOff))
        {
            _effectiveHotkey = _vm.HotkeyText;
            return;
        }

        // 开启失败通常是组合被别的程序占用了：按「已关闭」收尾，别留下半开状态
        _vm.HotkeyText = "该组合已被占用";
        await Task.Delay(1500);
        _vm.HotkeyText = HotkeyService.Disabled;
        _effectiveHotkey = _vm.HotkeyText;
    }

    /// <summary>录制快捷键：Esc 取消，只按修饰键时继续等，组合可用就立即生效。</summary>
    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 没在录制：Esc 直接把设置关掉（录制中 Esc 是取消录制，优先级更高）
        if (!_capturingHotkey)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }

            // 「设置」这条快捷键是开 / 关同一个键：主窗口负责开，这里负责关。
            // 输入框里打字时让给输入框，免得单键快捷键把窗口打没了。
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
                or ComboBox or PasswordBox) return;

            var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
            if (_shortcuts.Match(Keyboard.Modifiers, pressed) == ShortcutAction.Settings)
            {
                e.Handled = true;
                Close();
            }

            return;
        }

        e.Handled = true;

        if (e.Key == Key.Escape)
        {
            _capturingHotkey = false;
            if (_capturingAction is not null)
            {
                _capturingPrompt = null;
                RefreshShortcutButtons();      // 取消：恢复原显示
            }
            else
            {
                _vm.HotkeyText = _effectiveHotkey;
            }
            _capturingAction = null;
            return;
        }

        // Alt 组合在 WPF 里报成 System，真实按键放在 SystemKey 里
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // 中文输入法开着时 F 键等会先报成 ImeProcessed：这一下不算，继续等
        if (key is Key.ImeProcessed or Key.DeadCharProcessed or Key.None) return;

        // 只按了修饰键：还没成组合，继续等主键
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        var modifiers = Keyboard.Modifiers;

        // 自定义动作：带修饰键、或者单个可用键（F5、字母、符号）都收
        if (_capturingAction is { } action)
        {
            var ok = _shortcuts.Set(action, modifiers, key);
            _capturingPrompt = null;
            RefreshShortcutButtons();

            if (!ok)
            {
                // 冲突或这个单键被界面留着用：值格短暂闪一下原因，再恢复原值
                var cell = ValueText(action);
                var why = modifiers == ModifierKeys.None && !AppShortcuts.CanBindBare(key)
                    ? "这个键界面自己要用"
                    : "组合冲突";
                _ = RestoreLater(cell, why, _shortcuts.Text(action));
            }

            _capturingHotkey = false;
            _capturingAction = null;
            return;
        }

        // 唤起键：单键只认 F1–F24，其余必须带修饰键，否则全系统的那个键都会被它吃掉
        if (modifiers == ModifierKeys.None && key is not (>= Key.F1 and <= Key.F24))
        {
            _capturingHotkey = false;
            _vm.HotkeyText = "唤起键要么带修饰键，要么单用 F1~F12";
            await Task.Delay(1800);
            if (!_capturingHotkey) _vm.HotkeyText = _effectiveHotkey;
            return;
        }

        if (!_applyHotkey(modifiers, key))
        {
            _capturingHotkey = false;
            _vm.HotkeyText = "该组合已被占用";
            await Task.Delay(1500);
            if (!_capturingHotkey) _vm.HotkeyText = _effectiveHotkey;
            return;
        }

        _capturingHotkey = false;
        _effectiveHotkey = _vm.HotkeyText;
    }

    private TextBlock ValueText(ShortcutAction action) => action switch
    {
        ShortcutAction.Focus => ShortcutFocusValue,
        ShortcutAction.Settings => ShortcutSettingsValue,
        ShortcutAction.Notes => ShortcutNotesValue,
        _ => ShortcutSyncValue,
    };

    private static async Task RestoreLater(TextBlock cell, string hint, string actual)
    {
        cell.Text = hint;
        await Task.Delay(1200);
        cell.Text = actual;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_capturingHotkey)
        {
            if (_capturingAction is not null)
            {
                _capturingPrompt = null;
                RefreshShortcutButtons();
            }
            else
            {
                _vm.HotkeyText = _effectiveHotkey;
            }
        }

        base.OnClosed(e);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
