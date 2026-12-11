using System.Windows.Input;
using DidaLite.App.Services;
using Xunit;

namespace DidaLite.Tests;

/// <summary>按键显示名与解析：符号键别再露出 OemComma 这种枚举名。</summary>
public sealed class KeyTextTests
{
    [Theory]
    [InlineData(Key.OemComma, ",")]
    [InlineData(Key.OemPeriod, ".")]
    [InlineData(Key.OemMinus, "-")]
    [InlineData(Key.OemPlus, "=")]
    [InlineData(Key.OemSemicolon, ";")]
    [InlineData(Key.OemQuotes, "'")]
    [InlineData(Key.OemQuestion, "/")]
    public void Symbol_keys_show_the_symbol(Key key, string expected)
    {
        Assert.Equal(expected, KeyText.Name(key));
    }

    [Theory]
    [InlineData(Key.D0, "0")]
    [InlineData(Key.D9, "9")]
    [InlineData(Key.F5, "F5")]
    [InlineData(Key.F12, "F12")]
    [InlineData(Key.Up, "↑")]
    public void Digits_function_and_arrow_keys_are_readable(Key key, string expected)
    {
        Assert.Equal(expected, KeyText.Name(key));
    }

    [Fact]
    public void Comma_combination_reads_naturally()
    {
        Assert.Equal("Ctrl+,", KeyText.Format(ModifierKeys.Control, Key.OemComma));
        Assert.Equal("Ctrl+Shift+.", KeyText.Format(ModifierKeys.Control | ModifierKeys.Shift, Key.OemPeriod));
    }

    [Fact]
    public void Bare_key_has_no_plus_sign()
    {
        Assert.Equal("F5", KeyText.Format(ModifierKeys.None, Key.F5));
    }

    [Theory]
    [InlineData(",", Key.OemComma)]
    [InlineData("F5", Key.F5)]
    [InlineData("OemComma", Key.OemComma)]   // 旧存档里的枚举名仍要认
    [InlineData("7", Key.D7)]
    [InlineData("↑", Key.Up)]
    public void Names_parse_back_to_the_same_key(string text, Key expected)
    {
        Assert.True(KeyText.TryKey(text, out var key));
        Assert.Equal(expected, key);
    }

    [Fact]
    public void Format_then_parse_round_trips_for_symbols()
    {
        var text = KeyText.Format(ModifierKeys.Alt, Key.OemComma);
        Assert.Equal("Alt+,", text);

        Assert.True(KeyText.TryParseCombo(text, out var modifiers, out var key));
        Assert.Equal(ModifierKeys.Alt, modifiers);
        Assert.Equal(Key.OemComma, key);
    }
}
