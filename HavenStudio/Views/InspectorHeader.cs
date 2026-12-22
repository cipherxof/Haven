using Avalonia;
using Avalonia.Controls;
using HavenStudio.Editors;

namespace HavenStudio.Views;

/// <summary>The inspector's top block: layer icon, name, subtitle, then action buttons as content.</summary>
public sealed class InspectorHeader : ContentControl
{
    public static readonly StyledProperty<OutlineLayer> LayerProperty =
        AvaloniaProperty.Register<InspectorHeader, OutlineLayer>(nameof(Layer));
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<InspectorHeader, string?>(nameof(Title));
    public static readonly StyledProperty<string?> SubtitleProperty =
        AvaloniaProperty.Register<InspectorHeader, string?>(nameof(Subtitle));

    public OutlineLayer Layer
    {
        get => GetValue(LayerProperty);
        set => SetValue(LayerProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }
}
