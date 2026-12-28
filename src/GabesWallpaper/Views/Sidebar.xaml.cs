using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Highlight = GabesWallpaper.Controls.Drop;

namespace GabesWallpaper.Views;

public partial class Sidebar : UserControl
{
    public const string ItemFormat = "GabesWallpaper.Item";

    private FolderEntry? _menuFolder;

    public Sidebar() => InitializeComponent();

    private MainViewModel Model => (MainViewModel)DataContext;

    private static bool IsTarget(object sender) =>
        sender is ListBoxItem { DataContext: FolderEntry or NavEntry { Page: Page.Library } };

    private void OnFolderDrag(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ItemFormat))
        {
            e.Effects = IsTarget(sender) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            Highlight.SetIsOver((DependencyObject)sender, IsTarget(sender));
        }
    }

    private void OnFolderDragLeave(object sender, DragEventArgs e) => Highlight.SetIsOver((DependencyObject)sender, false);

    private void OnFolderDrop(object sender, DragEventArgs e)
    {
        Highlight.SetIsOver((DependencyObject)sender, false);
        if (IsTarget(sender) && e.Data.GetData(ItemFormat) is string id && Model.Items.FirstOrDefault(i => i.Id == id) is { } item)
        {
            e.Handled = true;
            Model.Move(item, (((ListBoxItem)sender).DataContext as FolderEntry)?.Id);
        }
    }

    // menu only, don't switch folders
    private void OnFolderRightClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnFolderMenu(object sender, ContextMenuEventArgs e) => _menuFolder = (sender as ListBoxItem)?.DataContext as FolderEntry;

    private void OnFolderMenuClick(object sender, RoutedEventArgs e) =>
        ((sender as MenuItem)?.Tag is "rename" ? Model.RenameFolderCommand : Model.DeleteFolderCommand).Execute(_menuFolder);

    private void OnFolderKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.F2 or Key.Delete && FolderList.SelectedItem is FolderEntry folder)
        {
            (e.Key == Key.F2 ? Model.RenameFolderCommand : Model.DeleteFolderCommand).Execute(folder);
            e.Handled = true;
        }
    }
}
