using DidaLite.App.Services;
using DidaLite.App.ViewModels;
using Xunit;

namespace DidaLite.Tests;

/// <summary>跳转快捷键的来回语义：去那页 / 已经在就回主页面。</summary>
public sealed class ShortcutNavigationTests
{
    [Fact]
    public void Home_is_the_today_page()
    {
        Assert.Equal(ViewMode.Today, ShortcutNavigation.Home);
    }

    [Fact]
    public void Focus_enters_the_page_when_elsewhere()
    {
        Assert.Equal(ShortcutOutcome.EnterPage,
            ShortcutNavigation.Decide(ShortcutAction.Focus, ViewMode.Today, settingsOpen: false));
        Assert.Equal(ShortcutOutcome.EnterPage,
            ShortcutNavigation.Decide(ShortcutAction.Focus, ViewMode.Notes, settingsOpen: false));
    }

    [Fact]
    public void Focus_returns_home_when_already_there()
    {
        Assert.Equal(ShortcutOutcome.ReturnHome,
            ShortcutNavigation.Decide(ShortcutAction.Focus, ViewMode.Focus, settingsOpen: false));
    }

    [Fact]
    public void Notes_returns_home_when_already_there()
    {
        Assert.Equal(ShortcutOutcome.ReturnHome,
            ShortcutNavigation.Decide(ShortcutAction.Notes, ViewMode.Notes, settingsOpen: false));
        Assert.Equal(ShortcutOutcome.EnterPage,
            ShortcutNavigation.Decide(ShortcutAction.Notes, ViewMode.Focus, settingsOpen: false));
    }

    [Fact]
    public void Settings_toggles_the_window()
    {
        Assert.Equal(ShortcutOutcome.OpenSettings,
            ShortcutNavigation.Decide(ShortcutAction.Settings, ViewMode.Today, settingsOpen: false));
        Assert.Equal(ShortcutOutcome.CloseSettings,
            ShortcutNavigation.Decide(ShortcutAction.Settings, ViewMode.Today, settingsOpen: true));
    }

    [Fact]
    public void Sync_never_navigates()
    {
        Assert.Equal(ShortcutOutcome.Sync,
            ShortcutNavigation.Decide(ShortcutAction.Sync, ViewMode.Focus, settingsOpen: true));
    }

    [Fact]
    public void Other_pages_are_left_alone()
    {
        // 课表、月、年这些页没有「再按一次回主页」的语义，按快捷键照常切过去
        foreach (var mode in new[] { ViewMode.Schedule, ViewMode.Month, ViewMode.Year, ViewMode.Week })
        {
            Assert.Equal(ShortcutOutcome.EnterPage,
                ShortcutNavigation.Decide(ShortcutAction.Focus, mode, settingsOpen: false));
        }
    }
}
