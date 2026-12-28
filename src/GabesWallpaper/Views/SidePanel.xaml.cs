using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GabesWallpaper.Views;

public partial class SidePanel : UserControl
{
    public SidePanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && SystemParameters.ClientAreaAnimation)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(28, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            }
        };
    }

    private void OnSpeedDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (((MainViewModel)DataContext).Selected is { } item)
        {
            item.Speed = 1;
            e.Handled = true;
        }
    }
}
