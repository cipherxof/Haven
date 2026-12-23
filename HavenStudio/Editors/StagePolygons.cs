using System.Globalization;

namespace HavenStudio.Editors;

/// <summary>How many polygons the models of the open stage have.</summary>
/// <param name="Built">Those of the models that were made for the stage.</param>
/// <param name="Objects">Those of the objects that the script places. Every copy counts.</param>
/// <param name="Grass">Those of the plants that the game spreads over the ground. They are not in the total.</param>
/// <remarks>
/// The usual size is what the makers of MGS4 say about their stages in "Game Graphics 2008", page 27: about 150,000 to
/// 250,000 polygons. They count triangles: the oil drum with 60 polygons on that page has 60 triangles in the files.
/// It is no limit of the game. The original maps of MGO2 have 110,000 to 238,000, but n018a has 374,000 with its trees.
/// </remarks>
public sealed record StagePolygons(int Built, int Objects, int Grass)
{
    private const int UsualLeast = 150_000;
    private const int UsualMost = 250_000;

    public int Total => Built + Objects;
    public bool HasAny => Total > 0;
    /// <summary>How full the bar is. More than 1 is more than usual.</summary>
    public double Share => (double)Total / UsualMost;
    public bool IsMoreThanUsual => Total > UsualMost;

    public string Text => string.Create(CultureInfo.InvariantCulture, $"{Total / 1000.0:0} / {UsualMost / 1000}k");

    public string Details
    {
        get
        {
            var grass = Grass > 0 ? $"\nGrass: {Format(Grass)}, not in the total" : string.Empty;
            return $"Polygons: {Format(Total)}\n\nStage: {Format(Built)}\nObjects: {Format(Objects)}{grass}\n\n" +
                   $"The makers of MGS4 used about {Format(UsualLeast)} to {Format(UsualMost)} for a stage. " +
                   "More is possible, but can make the game slower.";
        }
    }

    private static string Format(int count) => count.ToString("N0", CultureInfo.InvariantCulture);
}
