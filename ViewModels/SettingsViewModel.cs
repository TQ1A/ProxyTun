using ShotBox.Core;

namespace ShotBox.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    readonly AppSettings settings;
    string errorText = "";

    public SettingsViewModel(AppSettings settings) => this.settings = settings;

    public bool AutostartWithSystem
    {
        get => settings.AutostartWithSystem;
        set
        {
            if (settings.AutostartWithSystem == value) return;
            settings.AutostartWithSystem = value;
            Raise();
            _ = ApplyAutostartAsync(value);
        }
    }

    public bool AutoConnectOnStart
    {
        get => settings.AutoConnectOnStart;
        set { settings.AutoConnectOnStart = value; Raise(); }
    }

    public bool MinimizeToTray
    {
        get => settings.MinimizeToTray;
        set { settings.MinimizeToTray = value; Raise(); }
    }

    public bool UdpEnabled
    {
        get => settings.UdpEnabled;
        set { settings.UdpEnabled = value; Raise(); }
    }

    public bool LogDebug
    {
        get => settings.LogDebug;
        set { settings.LogDebug = value; Raise(); }
    }

    public string ErrorText
    {
        get => errorText;
        private set { if (Set(ref errorText, value)) Raise(nameof(HasError)); }
    }

    public bool HasError => errorText.Length > 0;

    async Task ApplyAutostartAsync(bool on)
    {
        var result = await Task.Run(() => on ? Autostart.Enable() : Autostart.Disable());
        if (result.Ok) { ErrorText = ""; return; }

        ErrorText = result.Message;
        if (on)
        {
            settings.AutostartWithSystem = false;
            Raise(nameof(AutostartWithSystem));
        }
    }
}
