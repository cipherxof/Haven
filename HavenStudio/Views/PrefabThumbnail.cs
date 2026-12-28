using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;

namespace HavenStudio.Views;

/// <summary>Shows a model of the tray. It turns while the pointer is over it.</summary>
public sealed class PrefabThumbnail : Control
{
    public static readonly StyledProperty<PrefabCard?> CardProperty =
        AvaloniaProperty.Register<PrefabThumbnail, PrefabCard?>(nameof(Card));

    /// <summary>The size and polygons of the model. Null until its picture is loaded.</summary>
    public static readonly DirectProperty<PrefabThumbnail, ModelFacts?> FactsProperty =
        AvaloniaProperty.RegisterDirect<PrefabThumbnail, ModelFacts?>(nameof(Facts), thumbnail => thumbnail.Facts);

    private const float TurnsPerSecond = 0.16f;
    private const int Samples = 2;
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan FrameTime = TimeSpan.FromMilliseconds(33);

    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _turning;
    private Bitmap? _image;
    private Bitmap? _frame;
    private bool _isLoaded;
    private ModelFacts? _facts;

    static PrefabThumbnail()
    {
        ClipToBoundsProperty.OverrideDefaultValue<PrefabThumbnail>(true);
    }

    public PrefabCard? Card
    {
        get => GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    public ModelFacts? Facts
    {
        get => _facts;
        private set => SetAndRaise(FactsProperty, ref _facts, value);
    }

    /// <summary>The picture that is shown now.</summary>
    public Bitmap? Image => _frame ?? _image;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _loading?.Cancel();
        StopTurning();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CardProperty && VisualRoot != null &&
            change.GetOldValue<PrefabCard?>()?.Source != change.GetNewValue<PrefabCard?>()?.Source)
        {
            Load();
        }
    }

    private async void Load()
    {
        _loading?.Cancel();
        StopTurning();
        _image = null;
        Facts = null;
        _isLoaded = false;
        InvalidateVisual();
        if (Card is not { } card)
        {
            return;
        }
        if (card.Thumbnails.TryGet(card.Source, out var known))
        {
            Show(known);
            return;
        }
        var loading = _loading = new CancellationTokenSource();
        try
        {
            var image = await card.Thumbnails.GetAsync(card.Source, loading.Token);
            if (!loading.IsCancellationRequested)
            {
                Show(image);
            }
        }
        catch (OperationCanceledException)
        {
        }

        void Show(Bitmap? image)
        {
            _image = image;
            Facts = card.Thumbnails.GetFacts(card.Source);
            _isLoaded = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (Card is { } card)
        {
            StopTurning();
            _turning = new CancellationTokenSource();
            _ = TurnAsync(card, _turning.Token);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        StopTurning();
    }

    private void StopTurning()
    {
        _turning?.Cancel();
        _turning = null;
        if (_frame != null)
        {
            _frame = null;
            InvalidateVisual();
        }
    }

    private async Task TurnAsync(PrefabCard card, CancellationToken token)
    {
        try
        {
            await Task.Delay(HoverDelay, token);
            if (await card.Thumbnails.GetPictureAsync(card.Source, token) is not { } model)
            {
                return;
            }
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var width = Math.Max(1, (int)(Bounds.Width * scaling));
            var height = Math.Max(1, (int)(Bounds.Height * scaling));
            // The compositor may still read the frame before, so two bitmaps take turns.
            WriteableBitmap[]? frames = null;
            var start = Environment.TickCount64;
            for (var count = 0; !token.IsCancellationRequested; count++)
            {
                var yaw = ModelPicture.DefaultYaw +
                          (Environment.TickCount64 - start) / 1000f * TurnsPerSecond * MathF.Tau;
                var pixels = await Task.Run(() => model.Draw(yaw, width, height, Samples), token);
                token.ThrowIfCancellationRequested();
                frames ??=
                [
                    ModelThumbnails.CreateBitmap(pixels, width, height),
                    ModelThumbnails.CreateBitmap(pixels, width, height)
                ];
                var frame = frames[count % 2];
                ModelThumbnails.Fill(frame, pixels);
                _frame = frame;
                InvalidateVisual();
                await Task.Delay(FrameTime, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override void Render(DrawingContext context)
    {
        // Something has to be drawn everywhere for the pointer to be noticed.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Image is { } image)
        {
            var scale = Math.Min(Bounds.Width / image.Size.Width, Bounds.Height / image.Size.Height);
            using var quality = context.PushRenderOptions(new RenderOptions
            {
                BitmapInterpolationMode = BitmapInterpolationMode.HighQuality
            });
            context.DrawImage(image, new Rect(Bounds.Size).CenterRect(new Rect(image.Size * scale)));
            return;
        }
        var text = new FormattedText(
            _isLoaded ? "No preview" : "Loading…", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12.5, this.FindResource("MutedTextBrush") as IBrush ?? Brushes.Gray);
        context.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (Bounds.Height - text.Height) / 2));
    }
}
