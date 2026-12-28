using System.Windows.Controls;
using System.Windows.Input;

namespace GabesWallpaper.Views;

public partial class LinksPage : UserControl
{
    public LinksPage() => InitializeComponent();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ((MainViewModel)DataContext).AddLinkCommand.Execute(null);
            e.Handled = true;
        }
    }
}
