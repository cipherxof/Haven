using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace HavenStudio.Rendering;

/// <summary>
/// One color for each movement zone. The list is long enough for the largest stages, its neighbors are easy to tell
/// apart, and it stays clear of the colors of effects, portals and the selection.
/// </summary>
public static class ZoneColors
{
    private static readonly IImmutableSolidColorBrush[] Brushes = new[]
    {
        "#FF86B8", "#7FE0C8", "#B18E15", "#F8EA21", "#33A3B4", "#AE6DEE", "#FDD5FF", "#F1B77E", "#EF5B36", "#B082A0",
        "#B1CC46", "#C4A4FE", "#83FE8B", "#E7E9B4", "#DF58AC", "#8EB086", "#DA8F74", "#E8B2CA", "#E57BEC"
    }.Select(color => (IImmutableSolidColorBrush)new ImmutableSolidColorBrush(Color.Parse(color))).ToArray();

    public static int Count => Brushes.Length;

    public static IImmutableSolidColorBrush Of(int zoneIndex) => Brushes[zoneIndex % Brushes.Length];
}
