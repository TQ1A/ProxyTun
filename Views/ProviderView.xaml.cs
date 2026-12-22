using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ShotBox.ViewModels;

namespace ShotBox.Views;

public partial class ProviderView : UserControl
{
    bool syncing;

    public ProviderView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        KeyBox.PasswordChanged += OnKeyChanged;
    }

    ProviderViewModel? Vm => DataContext as ProviderViewModel;

    void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ProviderViewModel oldVm) oldVm.PropertyChanged -= OnVmChanged;
        if (e.NewValue is ProviderViewModel newVm)
        {
            newVm.PropertyChanged += OnVmChanged;
            Pull();
        }
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProviderViewModel.ApiKey)) Pull();
    }

    void Pull()
    {
        var value = Vm?.ApiKey ?? "";
        if (KeyBox.Password == value) return;
        syncing = true;
        KeyBox.Password = value;
        syncing = false;
    }

    void OnKeyChanged(object sender, RoutedEventArgs e)
    {
        if (!syncing && Vm != null) Vm.ApiKey = KeyBox.Password;
    }
}
