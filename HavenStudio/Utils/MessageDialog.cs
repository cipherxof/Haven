using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Lucide.Avalonia;

namespace HavenStudio.Utils;

public enum MessageType
{
    None,
    Info,
    Warning,
    Error
}

public static class MessageDialog
{
    public static void Show(string title, string message, MessageType type = MessageType.None)
    {
        var lifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var owner = lifetime?.MainWindow;

        var (icon, iconBrush, windowTitle) = type switch
        {
            MessageType.Info => (LucideIconKind.Info, "FocusBrush", "Info"),
            MessageType.Warning => (LucideIconKind.TriangleExclamationPoint, "LightsBrush", "Warning"),
            MessageType.Error => (LucideIconKind.CircleX, "AxisXBrush", "Error"),
            _ => (default, null, string.Empty)
        };

        var text = new StackPanel { Spacing = 6 };
        if (!string.IsNullOrEmpty(title))
        {
            var heading = new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap };
            heading.Classes.Add("heading");
            text.Children.Add(heading);
        }
        text.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });

        var okButton = new Button
        {
            Content = "OK",
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinWidth = 80,
            IsDefault = true,
            IsCancel = true
        };
        okButton.Classes.Add("primary");

        var body = new DockPanel { HorizontalSpacing = 12 };
        if (iconBrush != null)
        {
            var mark = new LucideIcon { Kind = icon, Size = 20, VerticalAlignment = VerticalAlignment.Top };
            mark[!TemplatedControl.ForegroundProperty] = new DynamicResourceExtension(iconBrush);
            DockPanel.SetDock(mark, Dock.Left);
            body.Children.Add(mark);
        }
        body.Children.Add(text);

        var dialog = new Window
        {
            Title = windowTitle,
            Width = 450,
            MaxHeight = 640,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new DockPanel
            {
                Margin = new Thickness(18),
                VerticalSpacing = 18,
                Children = { okButton, new ScrollViewer { Content = body } }
            }
        };
        DockPanel.SetDock(okButton, Dock.Bottom);

        okButton.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => okButton.Focus();
        if (owner != null)
        {
            _ = dialog.ShowDialog(owner);
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
        }
    }

    public static void Info(string title, string message)  => Show(title, message, MessageType.Info);
    public static void Warning(string title, string message) => Show(title, message, MessageType.Warning);
    public static void Error(string title, string message)   => Show(title, message, MessageType.Error);
}
