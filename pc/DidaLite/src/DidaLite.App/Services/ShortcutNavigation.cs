using DidaLite.App.ViewModels;

namespace DidaLite.App.Services;

/// <summary>按下某条跳转快捷键时，最终要做的那一个动作。</summary>
public enum ShortcutOutcome
{
    /// <summary>切到这条动作对应的页面。</summary>
    EnterPage,

    /// <summary>已经在那页了：再按一次回主页面。</summary>
    ReturnHome,

    /// <summary>打开设置。</summary>
    OpenSettings,

    /// <summary>设置已经开着：再按一次关掉它。</summary>
    CloseSettings,

    /// <summary>立即同步，不涉及页面切换。</summary>
    Sync,
}

/// <summary>
/// 跳转快捷键的语义：第一次按去那页，已经在就回主页面（Today）。
/// 纯逻辑单独放一份，顺序和边界都能用单元测试盯住。
/// </summary>
public static class ShortcutNavigation
{
    /// <summary>主页面。</summary>
    public const ViewMode Home = ViewMode.Today;

    /// <summary>这一条动作当前该做什么。</summary>
    public static ShortcutOutcome Decide(ShortcutAction action, ViewMode currentMode, bool settingsOpen) =>
        action switch
        {
            ShortcutAction.Focus => currentMode == ViewMode.Focus ? ShortcutOutcome.ReturnHome : ShortcutOutcome.EnterPage,
            ShortcutAction.Notes => currentMode == ViewMode.Notes ? ShortcutOutcome.ReturnHome : ShortcutOutcome.EnterPage,
            ShortcutAction.Settings => settingsOpen ? ShortcutOutcome.CloseSettings : ShortcutOutcome.OpenSettings,
            ShortcutAction.Sync => ShortcutOutcome.Sync,
            _ => ShortcutOutcome.EnterPage,
        };
}
