using System;
using Avalonia;
using Avalonia.Controls;
using HavenStudio.Editors.Lighting;

namespace HavenStudio.Views;

/// <summary>Chooses a color of the look. The map follows it, and closing the picker makes one edit of all of it.</summary>
public partial class LookColorPicker : UserControl
{
    // Kept, because the data context is gone when the picker closes.
    private LookColor? _setting;

    public LookColorPicker()
    {
        InitializeComponent();
        Picker.ColorChanged += (_, e) =>
        {
            // Without its data context, the view goes back to white. Nobody picked that.
            if (DataContext is LookColor setting)
            {
                setting.PreviewPicked(e.NewColor);
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is LookColor setting)
        {
            _setting = setting;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _setting?.Commit();
    }
}
