using System;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.MapChanges;

namespace HavenStudio.Editors;

/// <summary>Gives objects back the command that they had in the original script.</summary>
public sealed partial class GcxEditorViewModel
{
    /// <param name="original">The same object in another script. It has a command of its own, like the placement.</param>
    /// <returns>Why it is not possible. Null when it was done.</returns>
    public string? ReturnPlacement(PlacedModelReference placement, PlacedModelReference original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var (script, site) = (original.Binding!.Script.Bytes, original.Binding.Site);
        return EditPlacement(placement, binding =>
        {
            // A command can place an object at each of several markers.
            var affected = FindSharing(placement, binding, _ => null);
            StoreScript(binding.Source, GcxScriptSplicer.Replace(
                binding.Script.Bytes,
                binding.Site.CommandOffset,
                binding.Site.CommandLength,
                script.AsSpan(site.CommandOffset, site.CommandLength)));
            if (ObjectState.HasOwnPlace(original))
            {
                placement.Position = original.Position;
                placement.Rotation = original.Rotation;
            }
            var hasSameModel = placement.ModelHash == original.ModelHash;
            foreach (var changed in affected)
            {
                changed.CollisionReferenceHash = original.CollisionReferenceHash;
                changed.ModelHash = original.ModelHash;
            }
            if (!hasSameModel)
            {
                _ = RefreshPlacementModelsSafelyAsync(affected);
            }
        });
    }
}
