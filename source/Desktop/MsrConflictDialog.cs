using System.Windows;
using System.Windows.Controls;
using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop;

internal static class MsrConflictDialog
{
	internal static bool ConfirmContinue(Window? owner)
	{
		var confirm = new Button
		{
			Content = WpfStrings.L("确定", "OK"),
			IsDefault = true,
			MinWidth = 76,
			Margin = new Thickness(0, 0, 8, 0)
		};
		var cancel = new Button
		{
			Content = WpfStrings.L("取消", "Cancel"),
			IsCancel = true,
			MinWidth = 76
		};
		var dialog = new Window
		{
			Title = WpfStrings.L("MSR 设置冲突", "MSR settings conflict"),
			Width = 400,
			SizeToContent = SizeToContent.Height,
			ResizeMode = ResizeMode.NoResize,
			ShowInTaskbar = false,
			WindowStartupLocation = owner == null
				? WindowStartupLocation.CenterScreen
				: WindowStartupLocation.CenterOwner
		};
		if (owner != null)
		{
			dialog.Owner = owner;
		}
		dialog.SetResourceReference(Window.BackgroundProperty, "WindowBgBrush");
		dialog.SetResourceReference(Window.ForegroundProperty, "TextBrush");
		confirm.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
		cancel.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
		var buttons = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			HorizontalAlignment = HorizontalAlignment.Right,
			Margin = new Thickness(0, 16, 0, 0)
		};
		buttons.Children.Add(confirm);
		buttons.Children.Add(cancel);
		dialog.Content = new StackPanel
		{
			Margin = new Thickness(18),
			Children =
			{
				new TextBlock
				{
					Text = WpfStrings.L(
						"检测到 ThrottleStop 或 Intel XTU 正在运行，或无法确认其状态。继续应用 MSR 功耗或温度设置，可能与其他调节软件相互覆盖，导致设置不稳定。是否继续？",
						"ThrottleStop or Intel XTU is running, or its status could not be verified. Continuing to apply MSR power or temperature settings may conflict with the other software and make the settings unstable. Continue anyway?"),
					TextWrapping = TextWrapping.Wrap
				},
				buttons
			}
		};
		confirm.Click += (_, _) => dialog.DialogResult = true;
		return dialog.ShowDialog() == true;
	}
}
