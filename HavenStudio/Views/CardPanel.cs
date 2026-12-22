using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace HavenStudio.Views;

/// <summary>Where cards of one size go: in a single row, or in as many columns as fit.</summary>
public readonly record struct CardGrid(int Count, int Columns, Size Card, double ColumnWidth)
{
    private const double PictureAspect = 4.0 / 3;
    private const double MinimumCardWidth = 96;

    public int Rows => (Count + Columns - 1) / Columns;
    public Size Extent => new(Columns * ColumnWidth, Rows * Card.Height);

    /// <param name="available">An unlimited width makes one row, whose pictures grow with the height.</param>
    public static CardGrid Create(int count, Size available, Size card)
    {
        if (double.IsInfinity(available.Width))
        {
            if (!double.IsInfinity(available.Height))
            {
                var width = card.Width + (available.Height - card.Height) * PictureAspect;
                card = new Size(Math.Max(MinimumCardWidth, width), available.Height);
            }
            return new CardGrid(count, Math.Max(1, count), card, card.Width);
        }
        var columns = Math.Max(1, (int)(available.Width / card.Width));
        return new CardGrid(count, columns, card, Math.Max(card.Width, available.Width / columns));
    }

    public Rect GetBounds(int index) =>
        new(new Point(index % Columns * ColumnWidth, index / Columns * Card.Height), Card);

    /// <summary>The cards that touch an area. The end is not included.</summary>
    public (int Start, int End) GetRange(Rect area)
    {
        if (Columns >= Count)
        {
            var first = (int)Math.Clamp(area.Left / ColumnWidth, 0, Count);
            return (first, (int)Math.Clamp(Math.Ceiling(area.Right / ColumnWidth), first, Count));
        }
        var row = (int)Math.Clamp(area.Top / Card.Height, 0, Rows);
        var end = (int)Math.Clamp(Math.Ceiling(area.Bottom / Card.Height), row, Rows);
        return (Math.Min(Count, row * Columns), Math.Min(Count, end * Columns));
    }

    /// <summary>The card that an arrow or page key leads to, or the same one at an edge.</summary>
    /// <param name="page">The number of cards that are visible at once.</param>
    public int Move(int index, NavigationDirection direction, int page)
    {
        if (index < 0)
        {
            return 0;
        }
        var isRow = Columns >= Count;
        var step = direction switch
        {
            NavigationDirection.Next or NavigationDirection.Right => 1,
            NavigationDirection.Previous or NavigationDirection.Left => -1,
            NavigationDirection.Down when !isRow => Columns,
            NavigationDirection.Up when !isRow => -Columns,
            NavigationDirection.PageDown => Math.Max(1, page),
            NavigationDirection.PageUp => -Math.Max(1, page),
            NavigationDirection.First => -Count,
            NavigationDirection.Last => Count,
            _ => 0
        };
        var target = index + step;
        if (direction is NavigationDirection.Up && target < 0 ||
            direction is NavigationDirection.Down && index / Columns == Rows - 1)
        {
            return index;
        }
        return Math.Clamp(target, 0, Count - 1);
    }
}

/// <summary>
/// Shows cards in one row when the height is limited and in rows below each other when the width is. Only cards that
/// are visible have controls, because a game has more than a thousand models.
/// </summary>
public sealed class CardPanel : VirtualizingPanel
{
    public static readonly StyledProperty<Size> CardSizeProperty =
        AvaloniaProperty.Register<CardPanel, Size>(nameof(CardSize), new Size(160, 160));

    private static readonly Size ViewportGuess = new(2000, 600);

    private readonly Dictionary<int, Control> _cards = [];
    private readonly Stack<Control> _unused = new();
    private Rect _viewport = new(ViewportGuess);
    private CardGrid _grid = CardGrid.Create(0, default, new Size(1, 1));
    private int _scrollTarget = -1;

    static CardPanel()
    {
        AffectsMeasure<CardPanel>(CardSizeProperty);
    }

    public CardPanel()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    /// <summary>The size of a card, including its margin, when there are several rows.</summary>
    public Size CardSize
    {
        get => GetValue(CardSizeProperty);
        set => SetValue(CardSizeProperty, value);
    }

    /// <summary>The first card that is completely visible.</summary>
    public int FirstVisible => Enumerable.Range(0, Items.Count)
        .Skip(_grid.GetRange(_viewport).Start)
        .FirstOrDefault(index => _viewport.Contains(_grid.GetBounds(index)), _grid.GetRange(_viewport).Start);

    protected override Size MeasureOverride(Size availableSize)
    {
        _grid = CardGrid.Create(Items.Count, availableSize, CardSize);
        // One more card on each side, so that scrolling a little does not show gaps.
        var (start, end) = _grid.GetRange(_viewport.Inflate(new Thickness(_grid.Card.Width, _grid.Card.Height)));
        foreach (var (index, card) in _cards.ToArray())
        {
            // The keyboard focus would be lost with its card.
            if ((index < start || index >= end) && index != _scrollTarget && !card.IsKeyboardFocusWithin)
            {
                Release(index, card);
            }
        }
        for (var index = start; index < end; index++)
        {
            Realize(index);
        }
        foreach (var card in _cards.Values)
        {
            card.Measure(_grid.Card);
        }
        return _grid.Extent;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, card) in _cards)
        {
            card.Arrange(_grid.GetBounds(index));
        }
        return finalSize;
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_viewport != e.EffectiveViewport)
        {
            _viewport = e.EffectiveViewport;
            InvalidateMeasure();
        }
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);
        foreach (var (index, card) in _cards.ToArray())
        {
            Release(index, card);
        }
        _scrollTarget = -1;
        InvalidateMeasure();
    }

    private Control Realize(int index)
    {
        if (_cards.TryGetValue(index, out var card))
        {
            return card;
        }
        var generator = ItemContainerGenerator!;
        var item = Items[index];
        if (_unused.TryPop(out card))
        {
            card.SetCurrentValue(IsVisibleProperty, true);
            generator.PrepareItemContainer(card, item, index);
        }
        else
        {
            generator.NeedsContainer(item, index, out var kind);
            card = generator.CreateContainer(item, index, kind);
            generator.PrepareItemContainer(card, item, index);
            AddInternalChild(card);
        }
        generator.ItemContainerPrepared(card, item, index);
        return _cards[index] = card;
    }

    private void Release(int index, Control card)
    {
        _cards.Remove(index);
        ItemContainerGenerator!.ClearItemContainer(card);
        card.SetCurrentValue(IsVisibleProperty, false);
        _unused.Push(card);
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !this.IsAttachedToVisualTree())
        {
            return null;
        }
        _scrollTarget = index;
        if (!IsMeasureValid || !IsArrangeValid)
        {
            // The scroll viewer has to know about new cards first.
            UpdateLayout();
        }
        var card = Realize(index);
        card.Measure(_grid.Card);
        card.Arrange(_grid.GetBounds(index));
        card.BringIntoView();
        return card;
    }

    protected override Control? ContainerFromIndex(int index) => _cards.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container) =>
        _cards.FirstOrDefault(pair => pair.Value == container, new KeyValuePair<int, Control>(-1, container)).Key;

    protected override IEnumerable<Control> GetRealizedContainers() => _cards.Values;

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        if (Items.Count == 0)
        {
            return null;
        }
        var current = from is Control control ? IndexFromContainer(control) : -1;
        var visibleColumns = Math.Min(_grid.Columns, (int)(_viewport.Width / _grid.ColumnWidth));
        var visibleRows = Math.Min(_grid.Rows, (int)(_viewport.Height / _grid.Card.Height));
        var page = Math.Max(1, visibleColumns) * Math.Max(1, visibleRows);
        return ScrollIntoView(_grid.Move(current, direction, page));
    }
}
