using Avalonia;
using Avalonia.Input;
using HavenStudio.Views;

namespace HavenStudio.Tests.Utilities;

public sealed class CardGridTests
{
    private static readonly Size Card = new(160, 170);

    [Fact]
    public void A_low_strip_is_one_row_with_pictures_that_follow_its_height()
    {
        var grid = CardGrid.Create(1000, new Size(double.PositiveInfinity, 200), Card);

        Assert.Equal((1000, 1), (grid.Columns, grid.Rows));
        Assert.Equal(new Size(200, 200), grid.Card);
        Assert.Equal(new Size(200_000, 200), grid.Extent);
        Assert.Equal((5, 11), grid.GetRange(new Rect(1100, 0, 1050, 200)));
        Assert.Equal((0, 2), grid.GetRange(new Rect(-300, 0, 600, 200)));
        Assert.Equal(96, CardGrid.Create(1, new Size(double.PositiveInfinity, 60), Card).Card.Width);
    }

    [Fact]
    public void A_tall_strip_has_rows_that_fill_the_width()
    {
        var grid = CardGrid.Create(1244, new Size(1000, double.PositiveInfinity), Card);

        Assert.Equal((6, 208), (grid.Columns, grid.Rows));
        Assert.Equal(1000, grid.Extent.Width, 6);
        Assert.Equal((6, 18), grid.GetRange(new Rect(0, 200, 1000, 300)));
        // The last row is not full.
        Assert.Equal((1242, 1244), grid.GetRange(new Rect(0, 207 * 170, 1000, 500)));
        Assert.Equal(new Point(0, 170), grid.GetBounds(6).Position);
        Assert.Equal((0, 0), CardGrid.Create(0, new Size(1000, double.PositiveInfinity), Card).GetRange(new Rect(0, 0, 9, 9)));
        Assert.Equal(1, CardGrid.Create(3, new Size(20, double.PositiveInfinity), Card).Columns);
    }

    [Theory]
    [InlineData(NavigationDirection.Right, 7, 8)]
    [InlineData(NavigationDirection.Left, 0, 0)]
    [InlineData(NavigationDirection.Down, 7, 13)]
    [InlineData(NavigationDirection.Down, 11, 14)]
    [InlineData(NavigationDirection.Down, 13, 13)]
    [InlineData(NavigationDirection.Up, 7, 1)]
    [InlineData(NavigationDirection.Up, 3, 3)]
    [InlineData(NavigationDirection.PageDown, 1, 13)]
    [InlineData(NavigationDirection.Last, 1, 14)]
    [InlineData(NavigationDirection.First, 14, 0)]
    [InlineData(NavigationDirection.Down, -1, 0)]
    public void Keys_move_between_rows(NavigationDirection direction, int from, int expected)
    {
        var grid = CardGrid.Create(15, new Size(1000, double.PositiveInfinity), Card);
        Assert.Equal(expected, grid.Move(from, direction, page: 12));
    }

    [Fact]
    public void Up_and_down_do_nothing_in_a_single_row()
    {
        var grid = CardGrid.Create(15, new Size(double.PositiveInfinity, 170), Card);
        Assert.Equal(4, grid.Move(4, NavigationDirection.Down, page: 5));
        Assert.Equal(9, grid.Move(4, NavigationDirection.PageDown, page: 5));
    }
}
