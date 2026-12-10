using System;
using System.IO;
using System.Windows.Input;
using DidaLite.App.Services;
using DidaLite.Data;
using Xunit;

namespace DidaLite.Tests;

/// <summary>应用内自定义快捷键：默认全空、录制、冲突、清除、持久化。</summary>
public sealed class AppShortcutsTests : IDisposable
{
    private readonly string _dir;
    private readonly LocalStore _store;

    public AppShortcutsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"dida-keys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _store = new LocalStore(Path.Combine(_dir, "dida.db"));
        _store.Initialize();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* SQLite 句柄可能还没放，留着无妨 */ }
    }

    [Fact]
    public void All_shortcuts_start_empty()
    {
        var s = new AppShortcuts(_store);

        Assert.All(AppShortcuts.All, a => Assert.Equal(AppShortcuts.EmptyText, s.Text(a)));
        Assert.Null(s.Match(ModifierKeys.Control, Key.D));
    }

    [Fact]
    public void Set_and_match_a_shortcut()
    {
        var s = new AppShortcuts(_store);

        Assert.True(s.Set(ShortcutAction.Focus, ModifierKeys.Control | ModifierKeys.Shift, Key.F));

        Assert.Equal("Ctrl+Shift+F", s.Text(ShortcutAction.Focus));
        Assert.Equal(ShortcutAction.Focus,
            s.Match(ModifierKeys.Control | ModifierKeys.Shift, Key.F));
    }

    [Fact]
    public void Modifier_order_does_not_matter()
    {
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Notes, ModifierKeys.Shift | ModifierKeys.Control, Key.D2);

        Assert.Equal(ShortcutAction.Notes,
            s.Match(ModifierKeys.Control | ModifierKeys.Shift, Key.D2));
    }

    [Fact]
    public void Wrong_modifier_or_key_does_not_match()
    {
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Sync, ModifierKeys.Alt, Key.S);

        Assert.Null(s.Match(ModifierKeys.Control, Key.S));
        Assert.Null(s.Match(ModifierKeys.Alt, Key.D));
        Assert.Null(s.Match(ModifierKeys.None, Key.S));
    }

    [Fact]
    public void Duplicate_combination_is_rejected()
    {
        var s = new AppShortcuts(_store);
        Assert.True(s.Set(ShortcutAction.Focus, ModifierKeys.Control | ModifierKeys.Shift, Key.F));

        // 同一个组合不能绑到别的动作
        Assert.False(s.Set(ShortcutAction.Notes, ModifierKeys.Control | ModifierKeys.Shift, Key.F));
        Assert.Equal(ShortcutAction.Focus,
            s.Match(ModifierKeys.Control | ModifierKeys.Shift, Key.F));
    }

    [Fact]
    public void Rebinding_the_same_action_is_allowed()
    {
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Focus, ModifierKeys.Control, Key.F);

        Assert.True(s.Set(ShortcutAction.Focus, ModifierKeys.Control, Key.G));
        Assert.Null(s.Match(ModifierKeys.Control, Key.F));
        Assert.Equal(ShortcutAction.Focus, s.Match(ModifierKeys.Control, Key.G));
    }

    [Fact]
    public void Builtin_combinations_are_protected()
    {
        var s = new AppShortcuts(_store);

        // Ctrl+R 是内置同步、Ctrl+N 是新建任务，不能被自定义动作抢走
        Assert.False(s.Set(ShortcutAction.Focus, ModifierKeys.Control, Key.R));
        Assert.False(s.Set(ShortcutAction.Settings, ModifierKeys.Control, Key.N));
    }

    [Fact]
    public void Single_key_without_modifier_is_rejected()
    {
        var s = new AppShortcuts(_store);

        Assert.False(s.Set(ShortcutAction.Focus, ModifierKeys.None, Key.F1));
        Assert.Equal(AppShortcuts.EmptyText, s.Text(ShortcutAction.Focus));
    }

    [Fact]
    public void Clear_removes_binding()
    {
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Settings, ModifierKeys.Control, Key.K);
        s.Clear(ShortcutAction.Settings);

        Assert.Equal(AppShortcuts.EmptyText, s.Text(ShortcutAction.Settings));
        Assert.Null(s.Match(ModifierKeys.Control, Key.K));
    }

    [Fact]
    public void Shortcuts_survive_reload()
    {
        new AppShortcuts(_store).Set(ShortcutAction.Notes, ModifierKeys.Alt | ModifierKeys.Shift, Key.N);

        var reopened = new AppShortcuts(_store);

        Assert.Equal(ShortcutAction.Notes,
            reopened.Match(ModifierKeys.Alt | ModifierKeys.Shift, Key.N));
    }

    [Fact]
    public void Composite_modifiers_round_trip_through_storage()
    {
        // [Flags] 枚举的拼接串不能 TryParse，必须存数字，否则复合修饰键会读丢
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Focus, ModifierKeys.Control | ModifierKeys.Shift, Key.F);

        var reopened = new AppShortcuts(_store);
        Assert.Equal(ShortcutAction.Focus,
            reopened.Match(ModifierKeys.Control | ModifierKeys.Shift, Key.F));
        Assert.Equal("Ctrl+Shift+F", reopened.Text(ShortcutAction.Focus));
    }

    [Fact]
    public void Labels_and_hints_are_defined_for_every_action()
    {
        Assert.All(AppShortcuts.All, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(AppShortcuts.Label(a)));
            Assert.False(string.IsNullOrWhiteSpace(AppShortcuts.Hint(a)));
        });
    }
}
