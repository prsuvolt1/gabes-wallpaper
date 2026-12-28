using System.Windows.Controls;

namespace GabesWallpaper.Views;

public partial class QuestionDialog : UserControl
{
    public QuestionDialog() => InitializeComponent();

    public void TakeFocus()
    {
        if (DataContext is not DialogViewModel dialog)
        {
            return;
        }

        if (dialog.HasInput)
        {
            Input.Focus();
            Input.SelectAll();
        }
        else
        {
            // don't let a stray Enter delete something
            (dialog.IsDanger ? CancelButton : ConfirmButton).Focus();
        }
    }
}
