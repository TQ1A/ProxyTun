using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using ShotBox.Core;

namespace ShotBox.ViewModels;

public sealed class ConnectionViewModel : ObservableObject
{
    readonly SettingsStore store;
    ProxyServer? hooked;
    bool locked;
    bool showPassword;

    public ConnectionViewModel(SettingsStore store)
    {
        this.store = store;
        AddCommand = new RelayCommand(Add);
        DeleteCommand = new RelayCommand(Delete);
        TogglePasswordCommand = new RelayCommand(() => ShowPassword = !ShowPassword);

        store.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.ActiveServerId)) OnSelectionChanged();
        };
        OnSelectionChanged();
    }

    public ObservableCollection<ProxyServer> Servers => store.Servers;

    public ICommand AddCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand TogglePasswordCommand { get; }

    public ProxyServer? SelectedServer
    {
        get => store.ActiveServer;
        set
        {
            if (value == null || ReferenceEquals(value, store.ActiveServer)) return;
            store.ActiveServer = value;
        }
    }

    public bool HasSelection => SelectedServer != null;
    public bool EditorEnabled => HasSelection && !locked;
    public bool CanEditList => !locked;

    public bool ShowPassword
    {
        get => showPassword;
        set
        {
            if (!Set(ref showPassword, value)) return;
            Raise(nameof(PasswordHidden));
            Raise(nameof(PasswordToggleText));
        }
    }

    public string PasswordToggleText => showPassword ? "скрыть" : "показать";

    public bool PasswordHidden => !showPassword;

    public string Password
    {
        get => SelectedServer?.Password ?? "";
        set
        {
            if (SelectedServer is { } s && s.Password != value) s.Password = value;
        }
    }

    public void SetLocked(bool value)
    {
        locked = value;
        Raise(nameof(EditorEnabled));
        Raise(nameof(CanEditList));
    }

    void OnSelectionChanged()
    {
        if (hooked != null) hooked.PropertyChanged -= OnServerChanged;
        hooked = SelectedServer;
        if (hooked != null) hooked.PropertyChanged += OnServerChanged;

        Raise(nameof(SelectedServer));
        Raise(nameof(HasSelection));
        Raise(nameof(EditorEnabled));
        Raise(nameof(Password));
    }

    void OnServerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProxyServer.Password)) Raise(nameof(Password));
    }

    void Add()
    {
        var s = new ProxyServer();
        Servers.Add(s);
        store.ActiveServer = s;
    }

    void Delete()
    {
        if (locked || SelectedServer is not { } s) return;
        var index = Servers.IndexOf(s);
        Servers.Remove(s);
        if (Servers.Count == 0) Servers.Add(new ProxyServer());
        store.ActiveServer = Servers[Math.Min(index, Servers.Count - 1)];
        OnSelectionChanged();
    }
}
