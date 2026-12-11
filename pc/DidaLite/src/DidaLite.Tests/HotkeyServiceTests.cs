using System.Windows.Input;
using DidaLite.App.Services;
using Xunit;

namespace DidaLite.Tests;

/// <summary>全局唤起键的默认值与 meta 标记：出厂必须是一个键都不设。</summary>
public sealed class HotkeyServiceTests
{
    [Fact]
    public void Default_is_unset_not_a_real_combination()
    {
        // 默认值就是「未设置」，不是 Alt+D：新装 / 清空之后不该偷偷注册任何全局键
        Assert.Equal(HotkeyService.Unset, HotkeyService.Default);
        Assert.Equal("none", HotkeyService.Unset);
        Assert.False(HotkeyService.TryParse(HotkeyService.Default, out _, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("none")]
    [InlineData("NONE")]
    public void Empty_or_none_means_unset(string? saved)
    {
        Assert.True(HotkeyService.IsUnset(saved));
    }

    [Theory]
    [InlineData("Alt+D")]
    [InlineData("Ctrl+Shift+F")]
    [InlineData("off")]
    public void Real_values_are_not_unset(string saved)
    {
        Assert.False(HotkeyService.IsUnset(saved));
    }

    [Fact]
    public void Off_marker_is_still_recognised()
    {
        // 「已关闭」和「未设置」是两回事：前者是用户主动关的，后者是还没设
        Assert.True(HotkeyService.IsOff("off"));
        Assert.False(HotkeyService.IsUnset("off"));
    }

    [Fact]
    public void Parse_and_format_round_trip()
    {
        Assert.True(HotkeyService.TryParse("Ctrl+Alt+G", out var modifiers, out var key));
        Assert.Equal(ModifierKeys.Control | ModifierKeys.Alt, modifiers);
        Assert.Equal(Key.G, key);
        Assert.Equal("Ctrl+Alt+G", HotkeyService.Format(modifiers, key));
    }

    [Fact]
    public void Bare_function_key_is_a_valid_combination()
    {
        // 唤起键可以只用一个 F 键，也能原样读写回来
        Assert.True(HotkeyService.TryParse("F5", out var modifiers, out var key));
        Assert.Equal(ModifierKeys.None, modifiers);
        Assert.Equal(Key.F5, key);
        Assert.Equal("F5", HotkeyService.Format(modifiers, key));
    }

    [Fact]
    public void Symbol_key_keeps_its_symbol_through_storage()
    {
        // 逗号以前会存成 OemComma，现在存成「,」并且还能解析回来
        var text = HotkeyService.Format(ModifierKeys.Control, Key.OemComma);
        Assert.Equal("Ctrl+,", text);

        Assert.True(HotkeyService.TryParse(text, out var modifiers, out var key));
        Assert.Equal(ModifierKeys.Control, modifiers);
        Assert.Equal(Key.OemComma, key);
    }

    [Fact]
    public void Unset_text_is_what_the_cell_shows()
    {
        Assert.Equal("未设置", HotkeyService.UnsetText);
        Assert.NotEqual(HotkeyService.UnsetText, HotkeyService.Disabled);
    }
}
