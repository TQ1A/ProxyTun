using System.Threading;
using System.Windows;

namespace ProxyTun;

public partial class App : Application
{
    Mutex? _mutex;
    EventWaitHandle? _showEvent;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;   // окно может быть скрыто в трей — это не повод завершаться

        // Только один экземпляр: второй запуск просто показывает окно первого
        _mutex = new Mutex(true, "ProxyTun-single-instance-7c1f", out bool first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "ProxyTun-show-7c1f");
        if (!first)
        {
            _showEvent.Set();
            Shutdown();
            return;
        }

        var w = new ProxyTun.MainWindow();
        this.MainWindow = w;
        SessionEnding += (_, _) => w.PrepareExit();   // не мешаем выключению Windows

        new Thread(() =>
        {
            while (true)
            {
                _showEvent.WaitOne();
                Dispatcher.Invoke(w.ShowFromTray);
            }
        }) { IsBackground = true }.Start();

        // При автозапуске (--autostart) окно не показываем, если включено сворачивание в трей
        bool hidden = e.Args.Contains("--autostart") && w.TrayEnabled;
        if (!hidden) w.Show();

        await w.StartupAsync();
    }
}
