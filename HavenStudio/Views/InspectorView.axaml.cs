using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HavenStudio.Editors;
using HavenStudio.Editors.Navigation;
using HavenStudio.Utils;
using HavenStudio.Windows;

namespace HavenStudio.Views;

public partial class InspectorView : UserControl
{
    public InspectorView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnFieldKeyDown);
        AddHandler(LostFocusEvent, OnFieldLostFocus);
        AddHandler(PointerReleasedEvent, OnSliderReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, OnSliderKeyUp, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;
    private MapEditorViewModel? Map => ViewModel?.MapEditor;
    private NavigationEditorViewModel? Navigation => Map?.NavigationEditor;

    private void OnLookImportOpened(object? sender, EventArgs e)
    {
        if (sender is Flyout { Content: LookImportView view } flyout && ViewModel is { } viewModel)
        {
            view.Finished = flyout.Hide;
            view.Open(viewModel.LookImport, TopLevel.GetTopLevel(this) as MainWindow);
        }
    }

    private void OnLookImportClosed(object? sender, EventArgs e) => ViewModel?.LookImport.Clear();

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not TextBox field || field.IsReadOnly)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            Commit(field);
            // Leave the field, so undo and the viewport keys act on the map again.
            ViewModel?.SceneHost.ViewportControl.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (field.Classes.Contains("node"))
            {
                Navigation?.RevertNodeEdits();
            }
            else
            {
                BindingOperations.GetBindingExpressionBase(field, TextBox.TextProperty)?.UpdateTarget();
            }
            ViewModel?.SceneHost.ViewportControl.Focus();
            e.Handled = true;
        }
    }

    private void OnFieldLostFocus(object? sender, RoutedEventArgs e)
    {
        // Ordinary fields commit through their bindings; these two kinds need an explicit edit.
        if (e.Source is TextBox field && (field.Classes.Contains("node") || field.Classes.Contains("distance")))
        {
            Commit(field);
        }
    }

    private void Commit(TextBox field)
    {
        if (field.Classes.Contains("node"))
        {
            Navigation?.ApplyNodeEdits();
        }
        else if (field.Classes.Contains("distance"))
        {
            if (field.DataContext is NavigationLinkItem link &&
                field.Text != link.Distance.ToString(CultureInfo.InvariantCulture))
            {
                Navigation?.SetLinkDistance(link.Slot, field.Text ?? string.Empty);
            }
        }
        else
        {
            BindingOperations.GetBindingExpressionBase(field, TextBox.TextProperty)?.UpdateSource();
        }
    }

    // A slider drag is one edit, so it is applied on release instead of at every step.
    private void OnSliderReleased(object? sender, PointerReleasedEventArgs e) => CommitSlider(e.Source);

    private void OnSliderKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            CommitSlider(e.Source);
        }
    }

    private static void CommitSlider(object? source)
    {
        // The event starts inside the slider's template, where the thumb has the value as its data context.
        if (source is Visual visual &&
            visual.FindAncestorOfType<Slider>(includeSelf: true) is { DataContext: LightEntity light } slider &&
            // Pressing the thumb without moving it must not round the stored value.
            (float)slider.Value != light.RangeValue)
        {
            light.RangeValue = MathF.Round((float)slider.Value);
        }
    }

    private void OnLookThrough(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CameraEntity camera })
        {
            ViewModel?.MapEditor.LookThrough(camera);
        }
    }

    private void OnSetToCurrentView(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CameraEntity camera })
        {
            Map?.SetToCurrentView(camera);
        }
    }

    private void OnFrame(object? sender, RoutedEventArgs e) => Map?.FocusSelected();

    private async void OnDuplicatePlacement(object? sender, RoutedEventArgs e)
    {
        if (Map is { } map && sender is Control { DataContext: PlacementEntity placement })
        {
            await map.DuplicatePlacementAsync(placement);
        }
    }

    private void OnAddLight(object? sender, RoutedEventArgs e) => Map?.AddLightToSelectedGroup();
    private void OnDelete(object? sender, RoutedEventArgs e) => Map?.DeleteSelected();
    private void OnDeleteLightGroup(object? sender, RoutedEventArgs e) => Map?.DeleteSelectedLightGroup();
    private void OnGrowLightBounds(object? sender, RoutedEventArgs e) => Map?.GrowSelectedLightBounds();
    private void OnSnapEffectToCamera(object? sender, RoutedEventArgs e) => ViewModel?.CollisionEditor.SnapSelectedEffectToCamera();

    private void OnIsolate(object? sender, RoutedEventArgs e) => Navigation?.IsolateSelection();
    private void OnShowAllNavigation(object? sender, RoutedEventArgs e) => Navigation?.ClearFilter();
    private void OnAddLink(object? sender, RoutedEventArgs e) => Navigation?.SetLink(false);
    private void OnPreviewRoute(object? sender, RoutedEventArgs e) => Navigation?.PreviewRoute();
    private void OnLocateInNv2(object? sender, RoutedEventArgs e) => Navigation?.LocateInNv2();

    private void OnPickConnection(object? sender, RoutedEventArgs e) => StartTool(MapTool.ConnectNode);
    private void OnPickRoute(object? sender, RoutedEventArgs e) => StartTool(MapTool.RouteTo);

    private void StartTool(MapTool tool)
    {
        if (Map is { } map)
        {
            map.ActiveTool = tool;
        }
    }

    private void OnSelectLinkedNode(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: NavigationLinkItem link })
        {
            Navigation?.SelectSlot(link.Slot);
        }
    }

    private void OnDisconnectNode(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: NavigationLinkItem link })
        {
            Navigation?.DisconnectFrom(link.Slot);
        }
    }
}
