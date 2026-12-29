using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia3DControl.Materials;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Views;

namespace HavenStudio.Rendering;

/// <summary>The signs of the map as pictures for the pins in the viewport, so that both look the same.</summary>
internal static class MapSignPictures
{
    private const int Size = 192;

    private static readonly Dictionary<(MapSign Sign, int? Number, bool IsSelected), ModelTexture> Pictures = [];

    /// <summary>A pin with the sign as its head. Its tip is in the middle of the lower edge.</summary>
    public static ModelTexture Get(MapSign sign, int? number, bool isSelected)
    {
        if (!Pictures.TryGetValue((sign, number, isSelected), out var picture))
        {
            Pictures[(sign, number, isSelected)] = picture = Draw(sign, number, isSelected);
        }
        return picture;
    }

    private static ModelTexture Draw(MapSign sign, int? number, bool isSelected)
    {
        var size = new PixelSize(Size, Size);
        using var target = new RenderTargetBitmap(size);
        using (var context = target.CreateDrawingContext())
        {
            MapSignPainter.DrawPin(context, sign, number, isSelected, Size);
        }
        using var bitmap = new WriteableBitmap(size, target.Dpi, PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var pixels = bitmap.Lock();
        target.CopyPixels(pixels, AlphaFormat.Unpremul);
        var data = new byte[Size * Size * 4];
        for (var row = 0; row < Size; row++)
        {
            Marshal.Copy(pixels.Address + row * pixels.RowBytes, data, row * Size * 4, Size * 4);
        }
        return new ModelTexture(Size, Size, ModelTexture.Rgba, data);
    }
}
