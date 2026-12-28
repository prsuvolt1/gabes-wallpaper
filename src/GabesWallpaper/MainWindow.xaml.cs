using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using GabesWallpaper.Views;

namespace GabesWallpaper;

public partial class MainWindow : Window
{
    private const double PanelFitsWidth = 1060;
    private readonly MainViewModel _model;
    private IInputElement? _focusBeforeOverlay;
    private bool _closing;

    public MainWindow()
    {
        _model = new MainViewModel();
        DataContext = _model;
        InitializeComponent();

        _model.PropertyChanged += OnModelChanged;
        _model.ActivateRequested += BringToFront;
        _model.CloseRequested += () =>
        {
            _closing = true;
            Close();
        };
        _model.ImportsFinished += () =>
        {
            if (!IsVisible)
            {
                Close();
            }
        };

        SourceInitialized += (_, _) =>
        {
            // dark window frame
            var dark = 1;
            _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
            FitToScreen();
        };
        Loaded += (_, _) => _model.Start();
        SizeChanged += (_, _) => PlacePanel();
        StateChanged += (_, _) => OnWindowStateChanged();
        PreviewKeyDown += OnKey;
        DragEnter += OnDrag;
        DragOver += OnDrag;
        DragLeave += (_, _) => DropHint.Visibility = Visibility.Collapsed;
        Drop += OnDrop;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _model.Selected?.SaveNow();
        if (_model.IsImporting && !_closing)
        {
            // hide and finish copying first
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    private void BringToFront()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            SystemCommands.RestoreWindow(this);
        }

        Activate();
    }

    private void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 24);
        Height = Math.Min(Height, area.Height - 24);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
    }

    // not enough room, let the panel cover the grid
    private void PlacePanel()
    {
        var fits = ActualWidth >= PanelFitsWidth;
        Grid.SetColumn(Panel, fits ? 2 : 1);
        Panel.HorizontalAlignment = fits ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
    }

    private void OnWindowStateChanged()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "Restore" : "Maximise");

        // maximised windows hang off the screen by the frame width
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var frame = GetSystemMetricsForDpi(33, (uint)dpi.PixelsPerInchY) + GetSystemMetricsForDpi(92, (uint)dpi.PixelsPerInchY);
        Root.Margin = maximized ? new Thickness(frame / dpi.DpiScaleX) : default;
        if (WindowState == WindowState.Minimized)
        {
            LibraryView.StopPreview();
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsOverlayOpen))
        {
            return;
        }

        LibraryView.StopPreview();
        if (_model.IsOverlayOpen)
        {
            _focusBeforeOverlay ??= Keyboard.FocusedElement;
            Page.IsHitTestVisible = false;
            KeyboardNavigation.SetTabNavigation(Page, KeyboardNavigationMode.None);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_model.IsDialogOpen)
                {
                    QuestionView.TakeFocus();
                }
                else if (_model.IsImportOpen)
                {
                    ImportView.TakeFocus();
                }
            });
        }
        else
        {
            Page.IsHitTestVisible = true;
            KeyboardNavigation.SetTabNavigation(Page, KeyboardNavigationMode.Continue);
            var focus = _focusBeforeOverlay;
            _focusBeforeOverlay = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (focus is not UIElement { IsVisible: true } element || !element.Focus())
                {
                    LibraryView.TakeFocus();
                }
            });
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_model.Dialog is { } dialog)
            {
                dialog.CancelCommand.Execute(null);
            }
            else if (_model.IsImportOpen)
            {
                _model.CloseImportCommand.Execute(null);
            }
            else if (_model.IsPanelOpen)
            {
                LibraryView.TakeFocus();
                _model.Selected = null;
            }
            else
            {
                e.Handled = false;
            }
        }
        else if (control && !_model.IsOverlayOpen && e.Key == Key.F && _model.IsLibrary)
        {
            LibraryView.FocusSearch();
            e.Handled = true;
        }
        else if (control && !_model.IsOverlayOpen && e.Key is Key.I or Key.O && control)
        {
            _model.OpenImportCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDrag(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(Sidebar.ItemFormat))
        {
            return; // dragging a wallpaper to a folder
        }

        var files = e.Data.GetDataPresent(DataFormats.FileDrop) && _model.Dialog is null;
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        DropHint.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            e.Handled = true;
            Activate();
            _model.OpenImport(paths);
        }
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);
}
