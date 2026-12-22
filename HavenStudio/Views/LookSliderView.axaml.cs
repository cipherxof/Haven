using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using HavenStudio.Editors.Lighting;

namespace HavenStudio.Views;

/// <summary>A slider with a text box. The map follows the slider, and a whole drag is one edit.</summary>
public partial class LookSliderView : UserControl
{
    // The slider also changes when its limits or its value come from the setting, which is not an edit.
    private bool _isUsed;

    public LookSliderView()
    {
        InitializeComponent();
        Track.AddHandler(PointerPressedEvent, (_, _) => _isUsed = true, RoutingStrategies.Tunnel);
        Track.AddHandler(KeyDownEvent, (_, _) => _isUsed = true, RoutingStrategies.Tunnel);
        Track.AddHandler(PointerReleasedEvent, (_, _) => Finish(), RoutingStrategies.Bubble, handledEventsToo: true);
        Track.AddHandler(PointerCaptureLostEvent, (_, _) => Finish(), RoutingStrategies.Bubble, handledEventsToo: true);
        Track.AddHandler(KeyUpEvent, (_, _) => Finish(), RoutingStrategies.Bubble, handledEventsToo: true);
        Track.ValueChanged += (_, e) =>
        {
            if (_isUsed)
            {
                Setting?.Preview(e.NewValue);
            }
        };
        Field.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                BindingOperations.GetBindingExpressionBase(Field, TextBox.TextProperty)?.UpdateSource();
            }
        };
    }

    private LookSlider? Setting => DataContext as LookSlider;

    private void Finish()
    {
        if (_isUsed)
        {
            _isUsed = false;
            Setting?.Commit();
        }
    }
}
