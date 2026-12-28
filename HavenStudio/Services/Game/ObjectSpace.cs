using System.Linq;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;

namespace HavenStudio.Services.Game;

/// <summary>The space that a model takes up, without its place in a stage.</summary>
/// <param name="StopsPlayers">Whether its own collision mesh does that, so that the stage does not have to.</param>
/// <param name="StopsBullets">See <paramref name="StopsPlayers"/>.</param>
public sealed record ObjectSpace(Vector3 Minimum, Vector3 Maximum, bool StopsPlayers = false, bool StopsBullets = false)
{
    public Vector3 Size => Maximum - Minimum;

    /// <summary>The space of the object that a collision mesh was made for. Null when the GEOM does not have the mesh.</summary>
    public static ObjectSpace? Read(GeomFile geometry, uint mesh)
    {
        var polygons = GeomMeshExchange.ReadMeshPolygons(geometry, mesh);
        if (polygons.Count == 0)
        {
            return null;
        }
        var corners = polygons.SelectMany(polygon => polygon.Corners).ToArray();
        return new ObjectSpace(
            corners.Aggregate(Vector3.ComponentMin),
            corners.Aggregate(Vector3.ComponentMax),
            polygons.Any(polygon => polygon.StopsPlayers),
            polygons.Any(polygon => polygon.StopsBullets));
    }
}
