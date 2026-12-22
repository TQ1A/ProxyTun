using System.ComponentModel;
using System.Windows;
using ShotBox.Services;
using ShotBox.ViewModels;

namespace ShotBox.Views;

public partial class MainWindow : Window
{
    const double LogExtraHeight = 150;

    public MainWindow()
    {
        InitializeComponent();
        WindowCorners.Square(this);
        DataContextChanged += OnDataContextChanged;
        LogBox.TextChanged += (_, _) => LogBox.ScrollToEnd();
        StateChanged += (_, _) =>
            RootBorder.Margin = WindowState == WindowState.Maximized
                ? SystemParameters.WindowResizeBorderThickness
                : new Thickness(0);
    }

    MainViewModel? Vm => DataContext as MainViewModel;

    void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is MainViewModel vm) vm.PropertyChanged += OnViewModelChanged;
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.LogVisible) && Vm != null) ResizeForLog(Vm.LogVisible);
    }

    void ResizeForLog(bool visible)
    {
        if (WindowState != WindowState.Normal) return;
        Height = visible
            ? Math.Min(Height + LogExtraHeight, SystemParameters.WorkArea.Height)
            : Math.Max(MinHeight, Height - LogExtraHeight);
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Vm?.ShouldHideOnClose() == true)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
