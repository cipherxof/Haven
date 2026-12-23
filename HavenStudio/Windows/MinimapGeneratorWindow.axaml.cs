using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using HavenStudio.Editors;

namespace HavenStudio.Windows;

/// <summary>Draws a minimap from the collision of the open stage.</summary>
public partial class MinimapGeneratorWindow : Window
{
    public static readonly FuncValueConverter<MinimapPicture?, Bitmap?> ToBitmap = new(picture =>
    {
        if (picture == null)
        {
            return null;
        }
        var bitmap = new WriteableBitmap(
            new PixelSize(picture.Width, picture.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        for (var row = 0; row < picture.Height; row++)
        {
            Marshal.Copy(picture.Rgba, row * picture.Width * 4, buffer.Address + row * buffer.RowBytes, picture.Width * 4);
        }
        return bitmap;
    });

    public MinimapGeneratorWindow()
    {
        InitializeComponent();
    }

    private MinimapGeneratorViewModel? Generator => DataContext as MinimapGeneratorViewModel;

    private void OnSuggest(object? sender, RoutedEventArgs e) => Generator?.SuggestHeights();

    private async void OnApply(object? sender, RoutedEventArgs e)
    {
        if (Generator is { } generator)
        {
            await generator.ApplyAsync();
        }
    }

    private void OnPreviewPressed(object? sender, PointerPressedEventArgs e)
    {
        var place = e.GetPosition(Preview);
        if (e.GetCurrentPoint(Preview).Properties.IsLeftButtonPressed && Generator is { ShowsCurrent: false } generator)
        {
            generator.ToggleArea(place.X / Preview.Bounds.Width, place.Y / Preview.Bounds.Height);
        }
    }
}
