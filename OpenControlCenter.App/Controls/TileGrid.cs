using System.Collections;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace OpenControlCenter.App.Controls;

/// <summary>Responsive equal-width column grid panel that minimizes orphaned empty cells.</summary>
public sealed partial class TileGrid : Panel
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(object), typeof(TileGrid),
        new PropertyMetadata(null, (d, e) => ((TileGrid)d).OnItemsSourceChanged(e.OldValue)));

    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate), typeof(DataTemplate), typeof(TileGrid),
        new PropertyMetadata(null, (d, _) => ((TileGrid)d).Generate()));

    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(TileGrid),
        new PropertyMetadata(220.0, (d, _) => ((TileGrid)d).InvalidateMeasure()));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(TileGrid),
        new PropertyMetadata(4, (d, _) => ((TileGrid)d).InvalidateMeasure()));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(TileGrid),
        new PropertyMetadata(16.0, (d, _) => ((TileGrid)d).InvalidateMeasure()));

    private readonly List<UIElement> _generated = new();
    private readonly List<UIElement> _visible = new();
    private readonly List<double> _rowHeights = new();
    private bool _listening;

    public TileGrid()
    {
        Loaded += (_, _) => Listen(true);
        Unloaded += (_, _) => Listen(false);
    }

    public object? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    public int MaxColumns
    {
        get => (int)GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        CollectVisible();
        if (_visible.Count == 0)
        {
            return default;
        }

        int columns = Columns(availableSize.Width, _visible.Count);
        double columnWidth = double.IsInfinity(availableSize.Width) ? MinColumnWidth : ColumnWidth(availableSize.Width, columns);
        foreach (UIElement child in _visible)
        {
            child.Measure(new Size(columnWidth, double.PositiveInfinity));
        }

        ComputeRowHeights(columns);
        double height = Spacing * (_rowHeights.Count - 1);
        foreach (double rh in _rowHeights)
        {
            height += rh;
        }

        double width = double.IsInfinity(availableSize.Width) ? columns * columnWidth + (columns - 1) * Spacing : availableSize.Width;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        CollectVisible();
        if (_visible.Count == 0)
        {
            return finalSize;
        }

        int columns = Columns(finalSize.Width, _visible.Count);
        double columnWidth = ColumnWidth(finalSize.Width, columns);
        ComputeRowHeights(columns);
        double y = 0.0;
        for (int i = 0; i < _visible.Count; i++)
        {
            (int row, int column) = Math.DivRem(i, columns);
            if (column == 0 && row > 0)
            {
                y += _rowHeights[row - 1] + Spacing;
            }
            _visible[i].Arrange(new Rect(column * (columnWidth + Spacing), y, columnWidth, _rowHeights[row]));
        }
        return finalSize;
    }

    private void CollectVisible()
    {
        _visible.Clear();
        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Visible)
            {
                _visible.Add(child);
            }
        }
    }

    private void OnItemsSourceChanged(object? old)
    {
        if (_listening && old is INotifyCollectionChanged observable)
        {
            observable.CollectionChanged -= OnItemsChanged;
        }
        _listening = false;
        if (IsLoaded)
        {
            Listen(true);
        }
        Generate();
    }

    private void Listen(bool on)
    {
        if (on == _listening)
        {
            return;
        }
        if (ItemsSource is INotifyCollectionChanged observable)
        {
            if (on) observable.CollectionChanged += OnItemsChanged;
            else observable.CollectionChanged -= OnItemsChanged;
            _listening = on;
        }
        if (on)
        {
            Generate();
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Generate();

    private void Generate()
    {
        foreach (UIElement tile in _generated)
        {
            Children.Remove(tile);
        }
        _generated.Clear();
        if (ItemTemplate is not { } template || ItemsSource is not IEnumerable items)
        {
            return;
        }
        foreach (object item in items)
        {
            if (template.LoadContent() is not FrameworkElement tile)
            {
                continue;
            }
            tile.DataContext = item;
            _generated.Add(tile);
            Children.Add(tile);
        }
    }

    private int Columns(double width, int count)
    {
        int fit = double.IsInfinity(width) ? count : (int)Math.Floor((width + Spacing) / (MinColumnWidth + Spacing));
        int most = Math.Clamp(Math.Min(fit, MaxColumns), 1, count);
        int best = most;
        for (int columns = most; columns >= (most + 1) / 2; columns--)
        {
            if (EmptyCells(count, columns) < EmptyCells(count, best))
            {
                best = columns;
            }
        }
        return best;
    }

    private static int EmptyCells(int count, int columns) => RowCount(count, columns) * columns - count;

    private static int RowCount(int count, int columns) => (count + columns - 1) / columns;

    private double ColumnWidth(double width, int columns) => Math.Max(0, (width - Spacing * (columns - 1)) / columns);

    private void ComputeRowHeights(int columns)
    {
        int rowCount = RowCount(_visible.Count, columns);
        _rowHeights.Clear();
        for (int r = 0; r < rowCount; r++)
        {
            _rowHeights.Add(0);
        }
        for (int i = 0; i < _visible.Count; i++)
        {
            int row = i / columns;
            _rowHeights[row] = Math.Max(_rowHeights[row], _visible[i].DesiredSize.Height);
        }
    }
}
