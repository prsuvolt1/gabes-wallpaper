using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GabesWallpaper.Controls;
using GabesWallpaper.Core;
using GabesWallpaper.Engine;

namespace GabesWallpaper.Views;

public partial class LibraryPage : UserControl
{
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private ListBoxItem? _hovered;
    private TileImage? _previewing;
    private HoverPreview? _preview;
    private int _previewNumber;
    private Point _pressed;
    private ItemViewModel? _pressedItem;
    private ItemViewModel? _menuItem;

    public LibraryPage()
    {
        InitializeComponent();
        _hoverTimer.Tick += (_, _) => StartPreview();
        IsVisibleChanged += (_, _) => StopPreview();
        Unloaded += (_, _) => StopPreview();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel model)
            {
                model.PreviewStopRequested += StopPreview;
                model.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.Selected) && model.Selected is { } selected)
                    {
                        // opening the panel can drop a column and push the tile out of view
                        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Tiles.ScrollIntoView(selected));
                    }
                };
            }
        };
    }

    private MainViewModel Model => (MainViewModel)DataContext;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public void TakeFocus()
    {
        if (!IsVisible || Tiles.Items.Count == 0)
        {
            MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            return;
        }

        FocusTile(Math.Max(0, Tiles.SelectedIndex), select: false);
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Enter && Tiles.Items.Count > 0)
        {
            FocusTile(0, select: false);
            e.Handled = true;
        }
    }

    private void OnTilesKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || Keyboard.FocusedElement is not ListBoxItem { DataContext: ItemViewModel item })
        {
            return;
        }

        var index = Tiles.Items.IndexOf(item);
        var panel = FindPanel(Tiles);
        var columns = panel?.Columns ?? 1;
        var page = Math.Max(1, (int)((panel?.ViewportHeight ?? 1) / Math.Max(1, ((FrameworkElement)Keyboard.FocusedElement).ActualHeight))) * columns;
        var target = e.Key switch
        {
            Key.Left => index - 1,
            Key.Right => index + 1,
            Key.Up => index - columns,
            Key.Down => index / columns < (Tiles.Items.Count - 1) / columns ? Math.Min(index + columns, Tiles.Items.Count - 1) : index,
            Key.PageUp => Math.Max(index % columns, index - page),
            Key.PageDown => Math.Min(Tiles.Items.Count - 1, index + page),
            Key.Home => 0,
            Key.End => Tiles.Items.Count - 1,
            _ => int.MinValue,
        };

        if (target != int.MinValue)
        {
            if (target >= 0 && target < Tiles.Items.Count && target != index)
            {
                FocusTile(target, select: Model.IsPanelOpen);
            }

            e.Handled = true;
            return;
        }

        e.Handled = true;
        switch (e.Key)
        {
            case Key.Enter:
                Model.ApplyCommand.Execute(item);
                break;
            case Key.Space:
                Model.Selected = item;
                break;
            case Key.F2:
                Model.RenameCommand.Execute(item);
                break;
            case Key.Delete:
                Model.RemoveCommand.Execute(item);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private void FocusTile(int index, bool select)
    {
        var item = (ItemViewModel)Tiles.Items[index];
        if (select)
        {
            Model.Selected = item;
        }

        Tiles.UpdateLayout();
        Tiles.ScrollIntoView(item);
        Tiles.UpdateLayout();
        (Tiles.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
    }

    private static TilePanel? FindPanel(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as TilePanel ?? FindPanel(child)) is { } panel)
            {
                return panel;
            }
        }

        return null;
    }

    private void OnTileDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = e.GetPosition(this);
        _pressedItem = (sender as ListBoxItem)?.DataContext as ItemViewModel;
    }

    private void OnTileMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressedItem is not { } item)
        {
            return;
        }

        var moved = e.GetPosition(this) - _pressed;
        if (Math.Abs(moved.X) > SystemParameters.MinimumHorizontalDragDistance * 2 || Math.Abs(moved.Y) > SystemParameters.MinimumVerticalDragDistance * 2)
        {
            _pressedItem = null;
            StopPreview();
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(Sidebar.ItemFormat, item.Id), DragDropEffects.Move);
        }
    }

    private void OnTileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && sender is ListBoxItem { DataContext: ItemViewModel item })
        {
            Model.ApplyCommand.Execute(item);
        }
    }

    // menu only, don't open the panel
    private void OnTileRightClick(object sender, MouseButtonEventArgs e)
    {
        ((UIElement)sender).Focus();
        e.Handled = true;
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        _menuItem = (menu.PlacementTarget as FrameworkElement)?.DataContext as ItemViewModel;
        if (_menuItem is not { } item)
        {
            return;
        }

        var move = menu.Items.OfType<MenuItem>().First(m => m.Tag is "move");
        move.Items.Clear();
        foreach (var folder in Model.FolderChoices)
        {
            var entry = new MenuItem { Header = new TextBlock { Text = folder.Label }, IsChecked = folder.Value == item.FolderId };
            entry.Click += (_, _) => Model.Move(item, folder.Value);
            move.Items.Add(entry);
        }

        var create = new MenuItem { Header = "New folder..." };
        create.Click += (_, _) => Model.NewFolderCommand.Execute(item);
        move.Items.Add(create);
    }

    private void OnMenuClick(object sender, RoutedEventArgs e)
    {
        var command = ((MenuItem)sender).Tag switch
        {
            "apply" => Model.ApplyCommand,
            "rename" => Model.RenameCommand,
            "show" => Model.ShowFileCommand,
            _ => Model.RemoveCommand,
        };
        command.Execute(_menuItem);
    }

    private void OnTileEnter(object sender, MouseEventArgs e)
    {
        StopPreview();
        if (sender is ListBoxItem { DataContext: ItemViewModel { Kind: WallpaperKind.Video or WallpaperKind.Gif } } tile)
        {
            _hovered = tile;
            _hoverTimer.Start();
        }
    }

    private void OnTileLeave(object sender, MouseEventArgs e) => StopPreview();

    private void StartPreview()
    {
        _hoverTimer.Stop();
        if (_hovered is not { IsMouseOver: true, DataContext: ItemViewModel item } tile || Model.IsOverlayOpen
            || tile.Template.FindName("Picture", tile) is not TileImage picture)
        {
            return;
        }

        var width = Math.Clamp(picture.PixelWidth, 16, 960) & ~1;
        var height = Math.Clamp(picture.PixelHeight, 16, 720) & ~1;
        var frame = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        var number = ++_previewNumber;
        _previewing = picture;
        _preview = new HoverPreview(item.EntryPath, width, height, (pixels, stride) => Dispatcher.Invoke(() =>
        {
            if (number == _previewNumber)
            {
                frame.WritePixels(new Int32Rect(0, 0, width, height), pixels, stride * height, stride);
                picture.Live ??= frame;
            }
        }, DispatcherPriority.Render));
    }

    public void StopPreview()
    {
        _hoverTimer.Stop();
        _hovered = null;
        _previewNumber++;
        _preview?.Dispose();
        _preview = null;
        if (_previewing is not null)
        {
            _previewing.Live = null;
            _previewing = null;
        }
    }
}
