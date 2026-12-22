using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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

public enum SaveChoice
{
    Cancel,
    Save,
    Discard
}

public static class MessageDialog
{
    /// <summary>A button of a dialog. The accepting button is highlighted and reacts to Enter.</summary>
    private sealed record Choice(string Text, object? Result, bool IsAccept = false, bool IsCancel = false);

    /// <summary>For programs without a window, where only <see cref="Shown"/> gets the messages.</summary>
    public static bool IsHidden { get; set; }

    /// <summary>Raised with every message.</summary>
    public static event Action<string>? Shown;

    public static void Info(string title, string message) => Show(title, message, MessageType.Info);
    public static void Warning(string title, string message) => Show(title, message, MessageType.Warning);
    public static void Error(string title, string message) => Show(title, message, MessageType.Error);

    public static void Show(string title, string message, MessageType type = MessageType.None)
    {
        Shown?.Invoke(message);
        if (IsHidden)
        {
            return;
        }
        var dialog = Build(title, message, type, [new Choice("OK", null, IsAccept: true, IsCancel: true)]);
        if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { } owner)
        {
            _ = dialog.ShowDialog(owner);
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
        }
    }

    /// <summary>Asks before something is done. Closing the dialog declines.</summary>
    public static async Task<bool> ConfirmAsync(
        Window owner, string title, string message, string accept, MessageType type = MessageType.Info,
        string decline = "Cancel") =>
        await Build(title, message, type,
        [
            new Choice(decline, null, IsCancel: true),
            new Choice(accept, true, IsAccept: true)
        ]).ShowDialog<object?>(owner) is true;

    /// <summary>Asks what to do with unsaved documents before they are closed.</summary>
    public static async Task<SaveChoice> AskToSaveAsync(Window owner, IReadOnlyList<string> documents) =>
        await Build(
            "Save your changes?",
            $"{string.Join(", ", documents)} {(documents.Count == 1 ? "has" : "have")} changes that are not saved yet.",
            MessageType.Warning,
            [
                new Choice("Cancel", null, IsCancel: true),
                new Choice("Don't save", SaveChoice.Discard),
                new Choice("Save", SaveChoice.Save, IsAccept: true)
            ]).ShowDialog<object?>(owner) is SaveChoice choice
            ? choice
            : SaveChoice.Cancel;

    private static Window Build(string title, string message, MessageType type, IReadOnlyList<Choice> choices)
    {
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
            var heading = new TextBlock { Text = title, FontSize = 16, TextWrapping = TextWrapping.Wrap };
            heading.Classes.Add("heading");
            text.Children.Add(heading);
        }
        text.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });

        var body = new DockPanel { HorizontalSpacing = 12 };
        if (iconBrush != null)
        {
            var mark = new LucideIcon { Kind = icon, Size = 20, VerticalAlignment = VerticalAlignment.Top };
            mark[!TemplatedControl.ForegroundProperty] = new DynamicResourceExtension(iconBrush);
            DockPanel.SetDock(mark, Dock.Left);
            body.Children.Add(mark);
        }
        body.Children.Add(text);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var dialog = new Window
        {
            Title = windowTitle,
            Width = 520,
            MaxHeight = 640,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new DockPanel
            {
                Margin = new Thickness(20),
                VerticalSpacing = 18,
                Children = { buttons, new ScrollViewer { Content = body } }
            }
        };
        foreach (var choice in choices)
        {
            var button = new Button
            {
                Content = choice.Text,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                MinWidth = 92,
                IsDefault = choice.IsAccept,
                IsCancel = choice.IsCancel
            };
            button.Click += (_, _) => dialog.Close(choice.Result);
            buttons.Children.Add(button);
            if (choice.IsAccept)
            {
                button.Classes.Add("primary");
                dialog.Opened += (_, _) => button.Focus();
            }
        }
        return dialog;
    }
}
