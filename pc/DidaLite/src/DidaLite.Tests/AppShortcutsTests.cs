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

    [Theory]
    [InlineData(Key.F5)]
    [InlineData(Key.F12)]
    [InlineData(Key.K)]
    [InlineData(Key.D7)]
    [InlineData(Key.OemComma)]
    public void Single_key_shortcut_is_allowed(Key key)
    {
        // 想要 F5 这种单键就能用：F 键、字母、数字、符号都收
        var s = new AppShortcuts(_store);

        Assert.True(s.Set(ShortcutAction.Focus, ModifierKeys.None, key));
        Assert.Equal(ShortcutAction.Focus, s.Match(ModifierKeys.None, key));
    }

    [Theory]
    [InlineData(Key.Escape)]
    [InlineData(Key.Tab)]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    [InlineData(Key.Back)]
    [InlineData(Key.Delete)]
    [InlineData(Key.Up)]
    [InlineData(Key.Left)]
    [InlineData(Key.LeftCtrl)]
    [InlineData(Key.LWin)]
    [InlineData(Key.None)]
    public void Keys_the_ui_needs_are_refused_as_bare_shortcuts(Key key)
    {
        // Esc 要关窗、Tab 要跳格、方向键要翻周，这些不能给自定义动作抢走
        var s = new AppShortcuts(_store);

        Assert.False(s.Set(ShortcutAction.Focus, ModifierKeys.None, key));
        Assert.Equal(AppShortcuts.EmptyText, s.Text(ShortcutAction.Focus));
    }

    [Fact]
    public void Comma_shows_as_a_symbol_not_the_enum_name()
    {
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Focus, ModifierKeys.Control, Key.OemComma);

        Assert.Equal("Ctrl+,", s.Text(ShortcutAction.Focus));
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
    public void Clear_reports_whether_anything_was_removed()
    {
        // 设置页每格的重置按钮靠返回值判断「本来就没设」，别让它把提示收回去又弹出来
        var s = new AppShortcuts(_store);

        Assert.False(s.Clear(ShortcutAction.Focus));   // 本来就是空

        s.Set(ShortcutAction.Focus, ModifierKeys.Control, Key.F);
        Assert.True(s.Clear(ShortcutAction.Focus));    // 真的删掉了
        Assert.False(s.Clear(ShortcutAction.Focus));   // 再删一次，没得删
        Assert.Equal(AppShortcuts.EmptyText, s.Text(ShortcutAction.Focus));
    }

    [Fact]
    public void Clearing_one_action_leaves_the_others()
    {
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Focus, ModifierKeys.Control, Key.F);
        s.Set(ShortcutAction.Notes, ModifierKeys.Control, Key.M);

        Assert.True(s.Clear(ShortcutAction.Focus));

        Assert.Equal(AppShortcuts.EmptyText, s.Text(ShortcutAction.Focus));
        Assert.Equal("Ctrl+M", s.Text(ShortcutAction.Notes));
    }

    [Fact]
    public void Cleared_bindings_stay_empty_after_reload()
    {
        var s = new AppShortcuts(_store);
        s.Set(ShortcutAction.Sync, ModifierKeys.Control, Key.Y);
        s.Clear(ShortcutAction.Sync);

        Assert.Equal(AppShortcuts.EmptyText, new AppShortcuts(_store).Text(ShortcutAction.Sync));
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
