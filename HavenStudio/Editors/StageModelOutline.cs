using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;

namespace HavenStudio.Editors;

/// <summary>A scene list entry with a switch of its own.</summary>
public abstract class SwitchableOutline : INotifyPropertyChanged
{
    private bool _isVisible;

    protected SwitchableOutline(bool isVisible) => _isVisible = isVisible;

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value)
            {
                return;
            }
            _isVisible = value;
            OnSwitched();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected abstract void OnSwitched();
}

/// <summary>A model of the stage itself, such as a part of the ground or the sky.</summary>
public sealed class StageModelEntity(
    StageModelReference reference,
    string name,
    IReadOnlyList<Model3D> models,
    bool isVisible,
    Action<StageModelEntity> onSwitched) : SwitchableOutline(isVisible)
{
    public StageModelReference Reference { get; } = reference;
    public string Name { get; } = name;
    public IReadOnlyList<Model3D> Models { get; } = models;

    protected override void OnSwitched() => onSwitched(this);
}

/// <summary>The models that the script loads only under one condition.</summary>
public sealed class StageBranchOutline(
    ScriptBranch branch,
    IReadOnlyList<StageModelEntity> models,
    bool isVisible,
    Action<StageBranchOutline> onSwitched) : SwitchableOutline(isVisible)
{
    public ScriptBranch Branch { get; } = branch;
    public IReadOnlyList<StageModelEntity> Models { get; } = models;

    protected override void OnSwitched() => onSwitched(this);
}
