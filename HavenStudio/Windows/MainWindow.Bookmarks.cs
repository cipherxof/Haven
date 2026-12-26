using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace HavenStudio.Windows;

/// <summary>Views of the stage that can be found again.</summary>
public partial class MainWindow
{
    private static IEnumerable<int> BookmarkNumbers => Enumerable.Range(1, MainWindowViewModel.BookmarkCount);

    private void BuildBookmarkMenus()
    {
        GoToBookmarkMenu.ItemsSource = BuildItems(KeyModifiers.Shift, _viewModel.GoToBookmark);
        SetBookmarkMenu.ItemsSource = BuildItems(CommandKey | KeyModifiers.Shift, _viewModel.SetBookmark);

        static IReadOnlyList<MenuItem> BuildItems(KeyModifiers modifiers, Action<int> run) => BookmarkNumbers
            .Select(number =>
            {
                var item = new MenuItem
                {
                    Header = $"Bookmark {number}", Tag = number, InputGesture = new KeyGesture(Key.D0 + number, modifiers)
                };
                item.Click += (_, _) => run(number);
                return item;
            })
            .ToArray();
    }

    private void OnGoToBookmarkMenuOpened(object? sender, RoutedEventArgs e)
    {
        foreach (var item in GoToBookmarkMenu.Items.OfType<MenuItem>())
        {
            item.IsEnabled = item.Tag is int number && _viewModel.HasBookmark(number);
        }
    }

    private IEnumerable<PaletteEntry> BuildBookmarkCommands() => BookmarkNumbers
        .Select(number => new PaletteEntry($"Go to bookmark {number}", $"Shift+{number}", () => _viewModel.GoToBookmark(number)))
        .Concat(BookmarkNumbers.Select(number =>
            new PaletteEntry($"Set bookmark {number}", $"Ctrl+Shift+{number}", () => _viewModel.SetBookmark(number))));
}
