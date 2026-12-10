using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DidaLite.App.Behaviors;

/// <summary>
/// 输入框的键盘约定，给写备注 / 日程 / 便签的所有编辑框统一行为：
/// <list type="bullet">
///   <item>Tab：跳到下一个输入框（原生行为，到了最后一个会继续走到按钮——这里只处理换行框）；</item>
///   <item>Enter：在正文框里换行；在单行框里等同 Tab；</item>
///   <item>Shift+Enter、Ctrl+Enter：和 Tab 一样，跳到下一个输入框。</item>
/// </list>
/// <para>
/// 关键在"下一个输入框"怎么找：不能靠 TabIndex（项目里大多没设），
/// 而是从当前控件往上找最近的容器，按视觉顺序（从左到右、从上到下）取下一个 TextBox。
/// 跨容器（比如从标题到正文、从一个字段的日期到时间）也照这个规则走。
/// </para>
/// </summary>
public static class FormNavigation
{
    /// <summary>给 TextBox 打开这套约定。单行框默认就是原生 Tab，不必显式设。</summary>
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(FormNavigation),
            new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject obj) => (bool)obj.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject obj, bool value) => obj.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        if (e.NewValue is true) box.PreviewKeyDown += OnKeyDown;
        else box.PreviewKeyDown -= OnKeyDown;
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box) return;

        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        // Tab 在 WPF 里由 FocusManager 处理，但 Shift+Tab 是"上一个"，保持原生不动。
        if (e.Key == Key.Tab && !shift) { MoveNext(box); e.Handled = true; return; }

        if (e.Key != Key.Enter) return;

        // Alt+Enter 留给它自己（系统菜单 / 其它快捷键），不抢
        if (alt) return;

        if (shift || ctrl)
        {
            // Shift+Enter / Ctrl+Enter：跳下一个框
            e.Handled = true;
            MoveNext(box);
            return;
        }

        // 光秃秃的 Enter：多行框换行走原生；单行框等同 Tab
        if (box.AcceptsReturn) return;

        e.Handled = true;
        MoveNext(box);
    }

    /// <summary>
    /// 找视觉顺序上的下一个 TextBox。先在当前容器里找，找不到就往上一层继续，
    /// 直到窗口前面板。 PasswordBox / ComboBox 也算可跳转目标，保证"下一个填空格"连续。
    /// </summary>
    private static void MoveNext(TextBox from)
    {
        DependencyObject? scope = VisualTreeHelper.GetParent(from);
        var found = false;

        while (scope is not null)
        {
            var all = Descendants(scope).OfType<UIElement>()
                .Where(el => el is TextBox or PasswordBox or ComboBox)
                .Where(el => el.IsEnabled && el.Visibility == Visibility.Visible && el.IsVisible)
                .ToList();

            var index = all.IndexOf(from);
            if (index >= 0 && index + 1 < all.Count)
            {
                all[index + 1].Focus();
                (all[index + 1] as TextBox)?.SelectAll();
                return;
            }

            // 当前容器里已经是最后一个：继续往上一层找
            found = index >= 0;
            scope = VisualTreeHelper.GetParent(scope);
        }

        // 到头了：焦点留在原框，不瞎跳（免得循环回到第一个，用户会迷失）
        _ = found;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
