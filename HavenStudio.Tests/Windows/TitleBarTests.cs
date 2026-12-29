using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using HavenStudio.Windows;
using Xunit;

namespace HavenStudio.Tests.Windows;

public sealed class TitleBarTests
{
    [Fact]
    public void OnlyTheBarItselfMovesTheWindow()
    {
        var label = new TextBlock();
        var menuItem = new MenuItem();
        var bar = new Border { Child = new StackPanel { Children = { label, new Popup { Child = menuItem } } } };

        Assert.True(MainWindow.IsOnTitleBar(bar, bar));
        Assert.True(MainWindow.IsOnTitleBar(bar, label));
        Assert.False(MainWindow.IsOnTitleBar(bar, menuItem));
    }
}
