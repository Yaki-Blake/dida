using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DidaLite.App.Behaviors;

/// <summary>
/// 课表格子里「当前选中那门课」的提示动效。
/// <para>
/// 动效写在代码里而不是 XAML 触发器：DataTemplate 里的 Style 属于控件模板的命名作用域，
/// Storyboard 按名字找不到模板里的元素（编译期会报 MC4011），
/// 所以这里用附加属性在属性变化回调里直接对 Border 做动画。
/// </para>
/// <para>
/// 选中：轻轻弹一下（0.90 → 1.04 → 1），像卡片被按了一下又弹回来；
/// 取消选中：轻轻一缩（1 → 0.97），让「换课」这件事有交代。
/// </para>
/// </summary>
public static class CoursePulse
{
    /// <summary>绑到 ScheduleEvent.IsSelected 上的附加属性。</summary>
    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.RegisterAttached(
            "IsSelected",
            typeof(bool),
            typeof(CoursePulse),
            new PropertyMetadata(false, OnIsSelectedChanged));

    public static void SetIsSelected(DependencyObject element, bool value)
        => element.SetValue(IsSelectedProperty, value);

    public static bool GetIsSelected(DependencyObject element)
        => (bool)element.GetValue(IsSelectedProperty);

    private static void OnIsSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border) return;

        // 动效挂在卡片自己身上：框与卡片一起缩放，不会错位
        if (border.RenderTransform is not ScaleTransform) return;

        bool selected = (bool)e.NewValue;

        border.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        border.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        if (selected)
        {
            // 选中：整块轻轻弹一下（0.88 → 1.06 → 1），比之前更明显，一眼能看出落在哪
            var ease = new BackEase { Amplitude = 1.6, EasingMode = EasingMode.EaseOut };

            border.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.88, 1.06, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = ease,
            });
            border.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, 1.06, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = ease,
            });

            // 回落到 1：第二个动画从 1.06 起，FillBehavior=Stop 让它停在 1
            border.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.06, 1.0, TimeSpan.FromMilliseconds(130))
            {
                BeginTime = TimeSpan.FromMilliseconds(180),
                FillBehavior = FillBehavior.Stop,
            });
            border.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.06, 1.0, TimeSpan.FromMilliseconds(130))
            {
                BeginTime = TimeSpan.FromMilliseconds(180),
                FillBehavior = FillBehavior.Stop,
            });

            return;
        }

        // 取消选中：轻轻一缩再回来
        var shrink = new DoubleAnimation(1.0, 0.94, TimeSpan.FromMilliseconds(110))
        {
            FillBehavior = FillBehavior.Stop,
        };
        border.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        border.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
    }
}
