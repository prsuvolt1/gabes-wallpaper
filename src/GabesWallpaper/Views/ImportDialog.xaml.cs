using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GabesWallpaper.Core;
using Microsoft.Win32;

namespace GabesWallpaper.Views;

public partial class ImportDialog : UserControl
{
    public ImportDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel model)
            {
                model.Drafts.CollectionChanged += (_, e) =>
                {
                    model.DraftsChanged();
                    if (e.Action == NotifyCollectionChangedAction.Add && model.Drafts.Count == 1)
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Input, TakeFocus);
                    }
                };
            }
        };
    }

    private MainViewModel Model => (MainViewModel)DataContext;

    public void TakeFocus()
    {
        if (!Model.HasDrafts)
        {
            FilesButton.Focus();
            return;
        }

        DraftList.UpdateLayout();
        if (FindBox(DraftList) is { } box)
        {
            box.Focus();
            box.SelectAll();

            // the name shows up once the file's been checked, reselect it unless it was typed over
            var draft = Model.Drafts[0];
            draft.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ImportDraft.Name) && box.IsKeyboardFocused && box.Text == draft.Source?.SuggestedName)
                {
                    box.SelectAll();
                }
            };
        }
    }

    private void OnPickFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose wallpapers",
            Multiselect = true,
            Filter = $"Wallpapers|{string.Join(';', FileTypes.Extensions.Select(x => "*" + x))}|All files|*.*",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            Model.OpenImport(dialog.FileNames);
        }
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the folder with the web page in it" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            Model.OpenImport([dialog.FolderName]);
        }
    }

    private static TextBox? FindBox(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as TextBox ?? FindBox(child)) is { } box)
            {
                return box;
            }
        }

        return null;
    }
}
