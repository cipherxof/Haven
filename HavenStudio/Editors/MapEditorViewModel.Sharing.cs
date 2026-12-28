using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Lit;

namespace HavenStudio.Editors;

/// <summary>Changing the same thing of several objects or lights.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>Gives several objects another model, as one step to undo.</summary>
    public void ReplaceModel(IReadOnlyList<PlacementEntity> objects, ProjectModelOption model)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(model);
        var description = $"change the model of {Count(objects.Count, "object")}";
        var problems = new List<string>();
        using (var group = _history.BeginGroup(description))
        {
            foreach (var script in objects.Select(entity => entity.Placement).GroupBy(placement => placement.Binding!.Source))
            {
                EditScript(description, script.Key, () =>
                {
                    problems.AddRange(_gcxEditor.UpdatePlacementModelHashes(script.ToArray(), model.Hash));
                    return null;
                });
            }
            group.Complete();
        }
        SetManipulationStatus(string.Join(" ", problems.Distinct()));
    }

    /// <summary>Changes a value of several lights as one step to undo.</summary>
    internal void EditSelectedLights<T>(
        string description,
        IReadOnlyList<LightEntity> lights,
        Func<LightEntity, T> get,
        Func<T, T> change,
        Action<LightEntity, T> set)
    {
        using var group = _history.BeginGroup(description);
        EditLights(description, lights, get, (_, value) => change(value), set);
        group.Complete();
        OnPropertyChanged(nameof(LightBoundsWarning));
        OnPropertyChanged(nameof(HasLightBoundsWarning));
    }

    private void EditLights<T>(
        string description,
        IEnumerable<LightEntity> lights,
        Func<LightEntity, T> get,
        Func<LightEntity, T, T> change,
        Action<LightEntity, T> set)
    {
        foreach (var file in lights.GroupBy(light => light.Session))
        {
            var values = file
                .Select(light => (Light: light, Before: get(light)))
                .Select(item => (item.Light, item.Before, After: change(item.Light, item.Before)))
                .Where(item => !EqualityComparer<T>.Default.Equals(item.Before, item.After))
                .ToArray();
            if (values.Length == 0)
            {
                continue;
            }
            // The bounds of a group follow its character lights.
            var groups = values
                .Select(item => item.Light.Group)
                .OfType<LitGroup>()
                .Distinct()
                .Select(group => (Group: group, group.BoundsMin, group.BoundsMax))
                .ToArray();
            _history.Execute(description, () => Apply(isBack: false), () => Apply(isBack: true));

            void Apply(bool isBack)
            {
                foreach (var (light, before, after) in values)
                {
                    set(light, isBack ? before : after);
                    light.NotifyAllChanged();
                }
                foreach (var (group, min, max) in isBack ? groups : [])
                {
                    (group.BoundsMin, group.BoundsMax) = (min, max);
                }
                // The lights are drawn again once for all of them.
                file.Key.MarkDirty();
            }
        }
    }
}
