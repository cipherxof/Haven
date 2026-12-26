using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Services;

/// <summary>Where the camera of the 3D view is and where it looks. The angles are in radians.</summary>
public sealed record CameraView(float X, float Y, float Z, float Yaw, float Pitch)
{
    public bool IsFinite() => new[] { X, Y, Z, Yaw, Pitch }.All(float.IsFinite);
}

/// <summary>The views of a stage that Haven remembers.</summary>
/// <param name="Last">Where the camera was when the stage was left. Null when that is not known.</param>
/// <param name="Bookmarks">By their numbers. Null when the user has set none.</param>
public sealed record StageViews(
    string Folder, CameraView? Last = null, IReadOnlyDictionary<int, CameraView>? Bookmarks = null)
{
    public const int StageLimit = 50;

    /// <summary>Puts the views of a stage in front of those of the others and forgets what is too much.</summary>
    /// <param name="stages">Newest first.</param>
    public static IReadOnlyList<StageViews> Remember(IEnumerable<StageViews> stages, StageViews views)
    {
        var remembered = stages.Where(stage => stage.Folder != views.Folder).Prepend(views).ToList();
        while (remembered.Count > StageLimit)
        {
            // Bookmarks were set on purpose, so stages without any are forgotten first.
            var index = remembered.FindLastIndex(stage => stage.Bookmarks == null);
            remembered.RemoveAt(index > 0 ? index : remembered.Count - 1);
        }
        return remembered;
    }
}
