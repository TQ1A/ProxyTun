using System.Windows;
using System.Windows.Threading;
using ShotBox.Core;
using ShotBox.Providers;
using ShotBox.Services;
using ShotBox.ViewModels;

namespace ShotBox;

public partial class App : Application
{
    Mutex? mutex;
    EventWaitHandle? showEvent;
    TrayService? tray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        mutex = new Mutex(true, "ShotBox-single-instance-5d2a", out bool first);
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "ShotBox-show-5d2a");
        if (!first)
        {
            showEvent.Set();
            Shutdown();
            return;
        }

        if (SynchronizationContext.Current == null)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));

        var store = SettingsStore.Load();
        tray = new TrayService();
        var connection = new ConnectionService(store);
        var providers = new ProviderService(store);
        var viewModel = new MainViewModel(store, connection, providers, new WpfPlatform(), tray);

        var window = new Views.MainWindow { DataContext = viewModel };
        MainWindow = window;

        viewModel.IsWindowVisible = () => window.IsVisible;
        viewModel.ShowWindowRequested += window.ShowFromTray;
        viewModel.ExitRequested += window.Close;
        window.Closed += (_, _) =>
        {
            viewModel.Shutdown();
            tray.Dispose();
            Shutdown();
        };
        SessionEnding += (_, _) => viewModel.PrepareExit();

        var waiter = new Thread(() =>
        {
            while (true)
            {
                showEvent.WaitOne();
                Dispatcher.Invoke(window.ShowFromTray);
            }
        }) { IsBackground = true };
        waiter.Start();

        bool hidden = e.Args.Contains("--autostart") && viewModel.TrayEnabled;
        if (!hidden) window.Show();

        await viewModel.StartupAsync();
    }
}
