using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ShotBox.ViewModels;

namespace ShotBox.Views;

public partial class ConnectionView : UserControl
{
    bool syncing;

    public ConnectionView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PassBox.PasswordChanged += OnPasswordChanged;
    }

    ConnectionViewModel? Vm => DataContext as ConnectionViewModel;

    void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ConnectionViewModel oldVm) oldVm.PropertyChanged -= OnVmChanged;
        if (e.NewValue is ConnectionViewModel newVm)
        {
            newVm.PropertyChanged += OnVmChanged;
            Pull();
        }
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionViewModel.Password)) Pull();
    }

    void Pull()
    {
        var value = Vm?.Password ?? "";
        if (PassBox.Password == value) return;
        syncing = true;
        PassBox.Password = value;
        syncing = false;
    }

    void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!syncing && Vm != null) Vm.Password = PassBox.Password;
    }
}
