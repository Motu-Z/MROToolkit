using System.Windows;
using System.Windows.Controls;

namespace MROToolkit.Desktop;

public enum FluentTitleBarButtonKind
{
    None,
    Minimize,
    Maximize,
    Restore,
    Close
}

/// <summary>
/// 标题栏窗口按钮。鼠标输入由窗口命中测试处理，因此单独暴露悬停与按下状态。
/// </summary>
public sealed class FluentTitleBarButton : Button
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(FluentTitleBarButtonKind),
        typeof(FluentTitleBarButton),
        new PropertyMetadata(FluentTitleBarButtonKind.None, OnKindChanged));

    public static readonly DependencyProperty IsHoveredProperty = DependencyProperty.Register(
        nameof(IsHovered),
        typeof(bool),
        typeof(FluentTitleBarButton),
        new PropertyMetadata(false));

    public static readonly DependencyProperty IsPressedStateProperty = DependencyProperty.Register(
        nameof(IsPressedState),
        typeof(bool),
        typeof(FluentTitleBarButton),
        new PropertyMetadata(false));

    public FluentTitleBarButton()
    {
        Focusable = false;
        IsTabStop = false;
    }

    public FluentTitleBarButtonKind Kind
    {
        get => (FluentTitleBarButtonKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public bool IsHovered
    {
        get => (bool)GetValue(IsHoveredProperty);
        set => SetValue(IsHoveredProperty, value);
    }

    public bool IsPressedState
    {
        get => (bool)GetValue(IsPressedStateProperty);
        set => SetValue(IsPressedStateProperty, value);
    }

    internal void SetHovered(bool value)
    {
        if (IsHovered != value)
        {
            SetCurrentValue(IsHoveredProperty, value);
        }
    }

    internal void SetPressed(bool value)
    {
        if (IsPressedState != value)
        {
            SetCurrentValue(IsPressedStateProperty, value);
        }
    }

    internal void InvokeClick()
    {
        if (IsEnabled)
        {
            OnClick();
        }
    }

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        FluentTitleBarButton button = (FluentTitleBarButton)d;
        button.Content = (FluentTitleBarButtonKind)e.NewValue switch
        {
            FluentTitleBarButtonKind.Minimize => "\uE921",
            FluentTitleBarButtonKind.Maximize => "\uE922",
            FluentTitleBarButtonKind.Restore => "\uE923",
            FluentTitleBarButtonKind.Close => "\uE8BB",
            _ => string.Empty
        };
    }
}
