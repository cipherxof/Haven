using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using HavenStudio.Services.Game;

namespace HavenStudio.Views;

/// <summary>A small picture of gear. It is only drawn while it is on screen.</summary>
public sealed class GearThumbnail : Control
{
    public static readonly StyledProperty<GearView?> ViewProperty =
        AvaloniaProperty.Register<GearThumbnail, GearView?>(nameof(View));
    public static readonly StyledProperty<GearPictures?> PicturesProperty =
        AvaloniaProperty.Register<GearThumbnail, GearPictures?>(nameof(Pictures));

    private CancellationTokenSource? _loading;
    private Bitmap? _image;

    public GearView? View
    {
        get => GetValue(ViewProperty);
        set => SetValue(ViewProperty, value);
    }

    public GearPictures? Pictures
    {
        get => GetValue(PicturesProperty);
        set => SetValue(PicturesProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _loading?.Cancel();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == ViewProperty || change.Property == PicturesProperty) && VisualRoot != null)
        {
            Load();
        }
    }

    private async void Load()
    {
        _loading?.Cancel();
        if (View is not { } view || Pictures is not { } pictures)
        {
            Show(null);
            return;
        }
        if (pictures.TryGet(view, out var known))
        {
            Show(known);
            return;
        }
        Show(null);
        var loading = _loading = new CancellationTokenSource();
        try
        {
            var image = await pictures.GetAsync(view, loading.Token);
            if (!loading.IsCancellationRequested)
            {
                Show(image);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Show(Bitmap? image)
    {
        _image = image;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_image is not { } image)
        {
            return;
        }
        var scale = Math.Min(Bounds.Width / image.Size.Width, Bounds.Height / image.Size.Height);
        using var quality = context.PushRenderOptions(new RenderOptions
        {
            BitmapInterpolationMode = BitmapInterpolationMode.HighQuality
        });
        context.DrawImage(image, new Rect(Bounds.Size).CenterRect(new Rect(image.Size * scale)));
    }
}
