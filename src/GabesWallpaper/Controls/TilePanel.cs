using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace GabesWallpaper.Controls;

// WPF has no virtualising wrap panel, so here's one
public sealed class TilePanel : VirtualizingPanel, IScrollInfo
{
    private const double MinTileWidth = 256;
    private const double Gap = 20;
    private const double CaptionHeight = 56;
    private const double WheelStep = 120;

    private Size _extent;
    private Size _viewport;
    private double _offset;
    private Size _tile = new(MinTileWidth, MinTileWidth);

    public int Columns { get; private set; } = 1;

    private double RowHeight => _tile.Height + Gap;
    private int Count => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 1000 : available.Width;
        Columns = Math.Max(1, (int)((width + Gap) / (MinTileWidth + Gap)));
        var tileWidth = Math.Floor((width - (Columns - 1) * Gap) / Columns);
        _tile = new Size(Math.Max(1, tileWidth), Math.Round(tileWidth * 9 / 16) + CaptionHeight);

        var count = Count;
        var rows = (count + Columns - 1) / Columns;
        var height = Math.Max(0, rows * RowHeight - Gap);
        _extent = new Size(width, height);
        _viewport = new Size(width, double.IsInfinity(available.Height) ? height : available.Height);
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        ScrollOwner?.InvalidateScrollInfo();

        var first = (int)(_offset / RowHeight) * Columns;
        var last = Math.Min(count - 1, (int)Math.Ceiling((_offset + _viewport.Height) / RowHeight) * Columns - 1);
        Realize(first, last);
        return new Size(width, double.IsInfinity(available.Height) ? height : available.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (index >= 0)
            {
                InternalChildren[i].Arrange(new Rect(
                    new Point(index % Columns * (_tile.Width + Gap), index / Columns * RowHeight - _offset), _tile));
            }
        }

        return size;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move
            && args.ItemUICount > 0)
        {
            RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
        }
    }

    protected override void BringIndexIntoView(int index)
    {
        var top = index / Columns * RowHeight;
        if (top < _offset)
        {
            SetVerticalOffset(top);
        }
        else if (top + _tile.Height > _offset + _viewport.Height)
        {
            SetVerticalOffset(top + _tile.Height - _viewport.Height);
        }

        UpdateLayout();
    }

    private void Realize(int first, int last)
    {
        var children = InternalChildren; // touching this creates the generator
        var generator = ItemContainerGenerator;
        for (var i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(position);
            if (index < first || index > last)
            {
                if (children[i].IsKeyboardFocusWithin)
                {
                    ItemsControl.GetItemsOwner(this)?.Focus();
                }

                generator.Remove(position, 1);
                RemoveInternalChildRange(i, 1);
            }
        }

        if (last < first)
        {
            return;
        }

        var start = generator.GeneratorPositionFromIndex(first);
        var child = start.Offset == 0 ? start.Index : start.Index + 1;
        using (generator.StartAt(start, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
        {
            for (var index = first; index <= last; index++, child++)
            {
                if (generator.GenerateNext(out var isNew) is not UIElement element)
                {
                    break;
                }

                if (isNew)
                {
                    if (child >= children.Count)
                    {
                        AddInternalChild(element);
                    }
                    else
                    {
                        InsertInternalChild(child, element);
                    }

                    generator.PrepareItemContainer(element);
                }

                element.Measure(_tile);
            }
        }
    }

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _offset;

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        if (offset != _offset)
        {
            _offset = offset;
            ScrollOwner?.InvalidateScrollInfo();
            InvalidateMeasure();
        }
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            if (InternalChildren[i] == visual || InternalChildren[i].IsAncestorOf(visual))
            {
                BringIndexIntoView(ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)));
                break;
            }
        }

        return rectangle;
    }

    public void LineUp() => SetVerticalOffset(_offset - 40);
    public void LineDown() => SetVerticalOffset(_offset + 40);
    public void PageUp() => SetVerticalOffset(_offset - _viewport.Height * 0.9);
    public void PageDown() => SetVerticalOffset(_offset + _viewport.Height * 0.9);
    public void MouseWheelUp() => SetVerticalOffset(_offset - WheelStep);
    public void MouseWheelDown() => SetVerticalOffset(_offset + WheelStep);
    public void SetHorizontalOffset(double offset) { }
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
}
