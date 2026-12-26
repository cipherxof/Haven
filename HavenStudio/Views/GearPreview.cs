using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;

namespace HavenStudio.Views;

/// <summary>A large picture of gear that can be turned with the mouse.</summary>
public sealed class GearPreview : Control
{
    public static readonly StyledProperty<GearView?> ViewProperty =
        AvaloniaProperty.Register<GearPreview, GearView?>(nameof(View));
    public static readonly StyledProperty<GearPictures?> PicturesProperty =
        AvaloniaProperty.Register<GearPreview, GearPictures?>(nameof(Pictures));
    /// <summary>What to say when there is no picture.</summary>
    public static readonly StyledProperty<string?> EmptyTextProperty =
        AvaloniaProperty.Register<GearPreview, string?>(nameof(EmptyText));

    private const float RadiansPerPixel = 0.011f;
    /// <summary>A model that is turned has at most this many pixels, because a new picture has to be there at once.</summary>
    private const double MovingPixels = 700_000;

    private CancellationTokenSource? _loading;
    private ModelPicture? _model;
    private WriteableBitmap? _image;
    private float _yaw = ModelPicture.DefaultYaw;
    private Point? _grabbed;
    private bool _isDrawing;
    private bool _isOutdated;
    private bool _isLoading;

    static GearPreview()
    {
        ClipToBoundsProperty.OverrideDefaultValue<GearPreview>(true);
        AffectsRender<GearPreview>(EmptyTextProperty);
    }

    public GearPreview()
    {
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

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

    public string? EmptyText
    {
        get => GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    /// <summary>Raised with the textures that a color needs and the game does not load for it.</summary>
    public event Action<IReadOnlyList<uint>>? TexturesChecked;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ViewProperty || change.Property == PicturesProperty)
        {
            Load();
        }
        else if (change.Property == BoundsProperty)
        {
            Draw();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _loading?.Cancel();
    }

    private async void Load()
    {
        _loading?.Cancel();
        if (View is not { } view || Pictures is not { } pictures)
        {
            (_model, _image, _isLoading) = (null, null, false);
            InvalidateVisual();
            return;
        }
        var loading = _loading = new CancellationTokenSource();
        _isLoading = true;
        InvalidateVisual();
        try
        {
            var look = await pictures.ReadAsync(view, loading.Token);
            loading.Token.ThrowIfCancellationRequested();
            (_model, _isLoading) = (look.Picture, false);
            if (_model == null)
            {
                _image = null;
                InvalidateVisual();
            }
            TexturesChecked?.Invoke(look.MissingTextures);
            Draw();
        }
        catch (OperationCanceledException)
        {
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _grabbed = e.GetPosition(this);
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_grabbed is { } from)
        {
            var place = e.GetPosition(this);
            _yaw += (float)(place.X - from.X) * RadiansPerPixel;
            _grabbed = place;
            Draw();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_grabbed != null)
        {
            _grabbed = null;
            // The pictures while it was turned are not as sharp.
            Draw();
        }
    }

    /// <summary>Draws in the background. What changes in the meantime is drawn right after it.</summary>
    private async void Draw()
    {
        if (_isDrawing)
        {
            _isOutdated = true;
            return;
        }
        _isDrawing = true;
        try
        {
            do
            {
                _isOutdated = false;
                var isMoving = _grabbed != null;
                var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
                if (isMoving)
                {
                    scaling = Math.Min(scaling, Math.Sqrt(MovingPixels / Math.Max(1, Bounds.Width * Bounds.Height)));
                }
                var (width, height) = ((int)(Bounds.Width * scaling), (int)(Bounds.Height * scaling));
                if (_model is not { } model || width < 1 || height < 1)
                {
                    break;
                }
                var yaw = _yaw;
                var pixels = await Task.Run(() => model.Draw(yaw, width, height, isMoving ? 1 : 2));
                if (_model == model)
                {
                    _image = ModelThumbnails.CreateBitmap(pixels, width, height);
                    InvalidateVisual();
                }
            }
            while (_isOutdated);
        }
        finally
        {
            _isDrawing = false;
        }
    }

    public override void Render(DrawingContext context)
    {
        // Something has to be drawn everywhere for the pointer to be noticed.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_image is { } image)
        {
            using var quality = context.PushRenderOptions(new RenderOptions
            {
                BitmapInterpolationMode = BitmapInterpolationMode.HighQuality
            });
            context.DrawImage(image, new Rect(Bounds.Size));
            return;
        }
        var text = new FormattedText(
            _isLoading || _model != null ? "Loading…" : EmptyText ?? string.Empty, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 13, this.FindResource("MutedTextBrush") as IBrush ?? Brushes.Gray)
        {
            MaxTextWidth = Math.Max(1, Bounds.Width - 48),
            TextAlignment = TextAlignment.Center
        };
        context.DrawText(text, new Point(24, (Bounds.Height - text.Height) / 2));
    }
}
