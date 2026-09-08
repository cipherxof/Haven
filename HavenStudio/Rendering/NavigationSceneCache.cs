using System.Collections.Generic;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;

namespace HavenStudio.Rendering;

/// <summary>Retains one NV2 display variant so ZON selection/edits never rebuild its filtered batches.</summary>
public sealed class NavigationSceneCache
{
    private readonly object _gate = new();
    private Nv2File? _file;
    private NavigationSceneFilter? _filter;
    private (IReadOnlyList<Model3D> Models, IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> Picking) _result;

    public (IReadOnlyList<Model3D> Models, IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> Picking) GetNv2(
        Nv2File? file, IReadOnlyList<Model3D> models,
        IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> picking, NavigationSceneFilter filter)
    {
        lock (_gate)
        {
            if (ReferenceEquals(file, _file) && _filter != null && _filter.MinimumY == filter.MinimumY &&
                _filter.MaximumY == filter.MaximumY && ReferenceEquals(_filter.PortalOffsets, filter.PortalOffsets)) return _result;
            _file = file;
            _filter = filter with { ZoneIndex = null };
            _result = _filter.Apply(models, picking, null, file);
            return _result;
        }
    }
}
