using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaHex;
using HavenStudio.Editors;
using HavenStudio.Services.Scripting;
using HavenStudio.Utils;
using HavenStudio.Windows;

namespace HavenStudio.Views;

public partial class GcxEditorView : UserControl
{
    private MainWindowViewModel? _viewModel;

    public GcxEditorView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        ScriptTab.IsCheckedChanged += OnTabChanged;
        ResourcesTab.IsCheckedChanged += OnTabChanged;
        HexTab.IsCheckedChanged += OnTabChanged;
    }

    public HexEditor? HexEditor => this.FindControl<HexEditor>("ScriptHexEditor");
    public bool IsTextShown => HexTab.IsChecked != true;

    private GclEditorViewModel? Text => _viewModel?.GcxEditor.Text;

    /// <summary>Adds a command from the insert dialog below the caret.</summary>
    public void InsertCommand(byte[] code)
    {
        if (Text is { IsEditable: true } text)
        {
            Show(text.InsertCommand(code, ScriptEditor.CaretOffset));
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.GcxEditor.PropertyChanged -= OnGcxPropertyChanged;
            _viewModel.GcxEditor.Text.NavigationRequested -= Show;
        }
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.GcxEditor.PropertyChanged += OnGcxPropertyChanged;
            _viewModel.GcxEditor.Text.NavigationRequested += Show;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsScriptingSelected))
        {
            RefreshText();
        }
    }

    private void OnGcxPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GcxEditorViewModel.IsDirty) or nameof(GcxEditorViewModel.HasDocument))
        {
            RefreshText();
        }
    }

    /// <summary>Text is only decompiled while it is on screen, because large scripts take a moment.</summary>
    private void RefreshText()
    {
        if (_viewModel is { IsScriptingSelected: true } && IsTextShown)
        {
            _ = OwnerWindow?.RunGcxOperationAsync(_viewModel.GcxEditor.Text.RefreshAsync);
        }
    }

    private async void OnTabChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { IsChecked: true } || _viewModel == null || OwnerWindow is not { } owner)
        {
            return;
        }
        var gcx = _viewModel.GcxEditor;
        await owner.RunGcxOperationAsync(async token =>
        {
            if (IsTextShown)
            {
                await gcx.CommitHexAsync(token);
                await gcx.Text.RefreshAsync(token);
            }
            else if (!await gcx.Text.ApplyAsync(token))
            {
                MessageDialog.Warning("The bytes do not include your text edits", gcx.Text.ApplyError);
            }
        });
    }

    private void Show(GclLocation location)
    {
        (location.IsInResources ? ResourcesTab : ScriptTab).IsChecked = true;
        (location.IsInResources ? ResourceEditor : ScriptEditor).GoTo(location.Offset);
    }

    private void ShowFromList(GclLocation location)
    {
        ScriptEditor.RememberPosition();
        Show(location);
    }

    private void OnOutlineTapped(object? sender, TappedEventArgs e) => OpenOutlineItem();

    private void OnOutlineKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenOutlineItem();
            e.Handled = true;
        }
    }

    private void OpenOutlineItem()
    {
        if (OutlineList.SelectedItem is GclOutlineItem item)
        {
            ShowFromList(new GclLocation(item.Offset, false));
        }
    }

    private void OnResultTapped(object? sender, TappedEventArgs e) => OpenResult();

    private void OnResultKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenResult();
            e.Handled = true;
        }
    }

    private void OpenResult()
    {
        if (ResultList.SelectedItem is GclResultItem item)
        {
            ShowFromList(item.Location);
        }
    }

    private void OnApplyFix(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: GclResultItem item })
        {
            Text?.ApplyFix(item);
        }
    }

    private async void OnLoadChanges(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } owner && Text is { } text)
        {
            await owner.RunGcxOperationAsync(_ => text.DiscardEditsAsync());
        }
    }

    private void OnKeepText(object? sender, RoutedEventArgs e) => Text?.KeepEdits();
    private void OnCloseUses(object? sender, RoutedEventArgs e) => Text?.CloseUses();
    private void OnGoToDefinition(object? sender, RoutedEventArgs e) => ScriptEditor.GoToDefinition();
    private void OnFindUses(object? sender, RoutedEventArgs e) => ScriptEditor.ShowUses();
    private void OnGoBack(object? sender, RoutedEventArgs e) => ScriptEditor.GoBack();
    private void OnCut(object? sender, RoutedEventArgs e) => ScriptEditor.Cut();
    private void OnCopy(object? sender, RoutedEventArgs e) => ScriptEditor.Copy();
    private void OnPaste(object? sender, RoutedEventArgs e) => ScriptEditor.Paste();
    private void OnToggleComment(object? sender, RoutedEventArgs e) => ScriptEditor.ToggleComment();
    private void OnFind(object? sender, RoutedEventArgs e) => ScriptEditor.SearchPanel?.Open();

    public void CloseContextMenu()
    {
        if (this.FindControl<ContextMenu>("HexEditorContextMenu") is { } menu)
        {
            menu.Close();
        }
    }

    private MainWindow? OwnerWindow => TopLevel.GetTopLevel(this) as MainWindow;

    private async void OnAddProc(object? sender, RoutedEventArgs e)
    {
        if (IsTextShown && Text is { IsEditable: true } text)
        {
            Show(text.AddProc());
        }
        else if (OwnerWindow is { } owner)
        {
            await owner.AddGcxProcedureAsync();
        }
    }

    private async void OnInsertCommand(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } owner)
        {
            await owner.InsertGcxCommandAsync();
        }
    }

    private async void OnSaveScript(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } owner)
        {
            await owner.SaveGcxScriptAsync();
        }
    }

    private async void OnCheckGcxErrors(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } owner)
        {
            await owner.CheckGcxErrorsAsync();
        }
    }

    private void OnHexEditorKeyDown(object? sender, KeyEventArgs e) => OwnerWindow?.HandleHexEditorKeyDown(sender, e);
    private void OnHexCopy(object? sender, RoutedEventArgs e) => OwnerWindow?.CopyHexSelection();
    private void OnHexPaste(object? sender, RoutedEventArgs e) => OwnerWindow?.PasteHexSelection(insert: false);
    private void OnHexPasteInsert(object? sender, RoutedEventArgs e) => OwnerWindow?.PasteHexSelection(insert: true);
    private void OnHexDelete(object? sender, RoutedEventArgs e) => OwnerWindow?.DeleteHexSelection();
    private async void OnUpdateProcSize(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } owner)
        {
            await owner.UpdateGcxProcedureSizeAsync();
        }
    }
}
