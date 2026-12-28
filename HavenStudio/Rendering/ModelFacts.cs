using System;
using System.Globalization;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>What a model needs of the map: its place and its share of the polygons.</summary>
/// <param name="Size">Width, height and depth in millimetres.</param>
/// <param name="Polygons">Triangles, as the polygons of a stage are counted.</param>
public sealed record ModelFacts(Vector3 Size, int Polygons)
{
    private const float Centimeter = 10;
    private const float Meter = 1000;

    public string SizeText
    {
        get
        {
            var (unit, name) = MathF.Max(Size.X, MathF.Max(Size.Y, Size.Z)) < Meter ? (Centimeter, "cm") : (Meter, "m");
            return $"{Format(Size.X)} × {Format(Size.Y)} × {Format(Size.Z)} {name}";

            string Format(float length) => (length / unit)
                .ToString(unit == Meter && length < 10 * Meter ? "0.#" : "0", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Short enough for a card.</summary>
    public string PolygonsText => Polygons < 10_000
        ? Polygons.ToString("N0", CultureInfo.InvariantCulture)
        : string.Create(CultureInfo.InvariantCulture, $"{Polygons / 1000.0:0}k");

    public string Description => string.Create(
        CultureInfo.InvariantCulture, $"{SizeText} (width × height × depth)\n{Polygons:N0} polygons");

    /// <summary>The form in which it is stored beside the picture of the model.</summary>
    public string Serialize() =>
        string.Create(CultureInfo.InvariantCulture, $"{Size.X:R} {Size.Y:R} {Size.Z:R} {Polygons}");

    /// <returns>Null for a text in another form.</returns>
    public static ModelFacts? Parse(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.TrimEntries);
        var numbers = parts
            .Take(3)
            .Select(part => float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : -1)
            .ToArray();
        return parts.Length == 4 && numbers.All(number => number >= 0) &&
               int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var polygons)
            ? new ModelFacts(new Vector3(numbers[0], numbers[1], numbers[2]), polygons)
            : null;
    }
}
