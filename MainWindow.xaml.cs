using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ProxyTun;

public partial class MainWindow : Window
{
    /// На сколько увеличивается окно, когда открывается журнал
    const double LogExtra = 172;

    readonly CoreRunner _core = new();
    readonly ProxySettings _settings = ProxySettings.Load();
    readonly ObservableCollection<ProxyServer> _servers;
    readonly ObservableCollection<ListGroup> _groups;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    /// Задержка перед сохранением и применением правок (чтобы не перезапускать ядро на каждую букву)
    readonly DispatcherTimer _persistTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    readonly TrayController _tray = new();
    DateTime _since;
    bool _logOpen;
    bool _suppressSelection;
    bool _loadingGroup;
    bool _loadingServer;
    bool _initializing = true;
    bool _exiting;
    bool _balloonShown;
    bool _connecting;
    bool _reapplying;
    bool _pendingReapply;
    bool _wantConnected;
    bool _tunRetried;
    List<PlProxy> _plList = new();

    /// Включено ли сворачивание в трей (нужно App при автозапуске, чтобы не показывать окно)
    public bool TrayEnabled => _settings.MinimizeToTray;

    ProxyServer? SelectedServer => ServerList.SelectedItem as ProxyServer;
    ListGroup? SelectedGroup => GroupList.SelectedItem as ListGroup;
    bool IsSocks => SelectedServer?.Type == "socks5";

    public MainWindow()
    {
        InitializeComponent();

        PlKeyBox.Password = _settings.GetApiKey();
        PlAuto.IsChecked = _settings.ProxyLineAuto;
        AutostartCheck.IsChecked = _settings.AutostartWithSystem;
        AutoConnectCheck.IsChecked = _settings.AutoConnectOnStart;
        TrayCheck.IsChecked = _settings.MinimizeToTray;
        UdpCheck.IsChecked = _settings.UdpEnabled;
        LogDebugCheck.IsChecked = _settings.LogDebug;

        _servers = new ObservableCollection<ProxyServer>(_settings.Servers);
        ServerList.ItemsSource = _servers;
        ServerList.SelectedItem = _servers.FirstOrDefault(s => s.Id == _settings.ActiveServerId) ?? _servers.FirstOrDefault();

        _groups = new ObservableCollection<ListGroup>(_settings.Groups);
        GroupList.ItemsSource = _groups;
        GroupList.SelectedIndex = _groups.Count > 0 ? 0 : -1;

        UpdateModeUi();

        _core.Log += line => Dispatcher.Invoke(() =>
        {
            LogBox.AppendText(line + "\n");
            LogBox.ScrollToEnd();
        });

        _core.Exited += () => Dispatcher.InvokeAsync(async () =>
        {
            // Известная проблема Windows: адаптер с таким именем уже существует (остался от прошлого запуска
            // или занят другим процессом). Пробуем один раз создать адаптер под другим именем.
            if (!_tunRetried && _wantConnected && _core.LastLogContains("create adapter", "already exists"))
            {
                _tunRetried = true;
                ConfigBuilder.TunName = "ProxyTun-" + Guid.NewGuid().ToString("N")[..4];
                ConfigBuilder.TunAddress = "198.18.0.1/30";   // другая подсеть, на случай пересечения с Hyper-V/WSL/Docker
                SubText.Foreground = (Brush)FindResource("MutedBrush");
                SubText.Text = "Адаптер занят — пробую создать его под другим именем…";
                await Task.Delay(1500);
                try
                {
                    var server = SelectedServer;
                    if (_wantConnected && IsValid(server))
                    {
                        _core.Start(ConfigBuilder.Build(CurrentSettings(), server!));
                        return;
                    }
                }
                catch { /* падаем в обычную ветку ошибки ниже */ }
            }

            SetState(false);
            ShowError("Ядро остановилось неожиданно — смотрите журнал");
            SetLogOpen(true);
        });

        _tick.Tick += (_, _) => TimerText.Text = (DateTime.Now - _since).ToString(@"hh\:mm\:ss");

        _persistTimer.Tick += async (_, _) =>
        {
            _persistTimer.Stop();
            PersistSettings();
            if (_core.IsRunning) await ReapplyAsync();
        };

        _tray.ShowRequested += () => Dispatcher.Invoke(ShowFromTray);
        _tray.ToggleRequested += () => Dispatcher.InvokeAsync(ToggleAsync);
        _tray.ExitRequested += () => Dispatcher.Invoke(RequestExit);

        // В развёрнутом виде окно без рамки вылезает за края экрана — подтягиваем содержимое обратно
        StateChanged += (_, _) =>
            RootBorder.Margin = WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);

        Closed += (_, _) => Application.Current.Shutdown();
        _initializing = false;
    }

    // ---------- сохранение ----------
    void SyncCollections()
    {
        _settings.Servers = _servers.ToList();
        _settings.Groups = _groups.ToList();
        _settings.ActiveServerId = SelectedServer?.Id ?? "";
    }

    void PersistSettings()
    {
        SyncCollections();
        _settings.SetApiKey(PlKeyBox.Password.Trim());
        try { _settings.Save(); } catch { }
    }

    /// Отложенное сохранение; если прокси запущен — после паузы ядро перезапускается с новыми данными
    void SchedulePersist()
    {
        if (_initializing) return;
        _persistTimer.Stop();
        _persistTimer.Start();
    }

    // ---------- запуск / трей / выход ----------

    /// Вызывается из App после создания окна (окно при этом может быть скрыто)
    public async Task StartupAsync()
    {
        try
        {
            if (_settings.AutostartWithSystem)
            {
                // Пересоздаём задание при каждом запуске: путь к exe мог измениться
                _ = Task.Run(() =>
                {
                    var r = Autostart.Enable();
                    if (!r.Ok) Dispatcher.Invoke(() => SetSettingsStatus(r.Message, true));
                });
            }

            bool hasKey = PlKeyBox.Password.Trim().Length > 0;
            bool hasServer = SelectedServer is { Host.Length: > 0 };
            bool canConnect = hasServer || (_settings.ProxyLineAuto && hasKey);

            if (_settings.AutoConnectOnStart && canConnect)
            {
                await ConnectAsync(auto: true);
                return;
            }
            if (hasKey) await PlRefreshAsync(applyNewest: _settings.ProxyLineAuto);
        }
        catch { /* запуск не должен падать из-за сети */ }
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void PrepareExit() => _exiting = true;

    void RequestExit()
    {
        _exiting = true;
        Close();
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        // Крестик: прячем в трей вместо закрытия
        if (!_exiting && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            if (!_balloonShown)
            {
                _balloonShown = true;
                _tray.Balloon("ProxyTun", "Приложение продолжает работать в трее.");
            }
            return;
        }

        _persistTimer.Stop();
        _core.Stop();
        PersistSettings();
        _tray.Dispose();
    }

    // ---------- заголовок ----------
    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---------- вкладки ----------
    void ConnTab_Click(object sender, RoutedEventArgs e) => ShowTab(0);
    void ListsTab_Click(object sender, RoutedEventArgs e) => ShowTab(1);
    void PlTab_Click(object sender, RoutedEventArgs e) => ShowTab(2);
    void SettingsTab_Click(object sender, RoutedEventArgs e) => ShowTab(3);
    void TransferTab_Click(object sender, RoutedEventArgs e) => ShowTab(4);

    void ShowTab(int i)
    {
        ConnCard.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListsCard.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PlCard.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
        SettingsCard.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
        TransferCard.Visibility = i == 4 ? Visibility.Visible : Visibility.Collapsed;
        ConnTab.Tag = i == 0 ? "on" : null;
        ListsTab.Tag = i == 1 ? "on" : null;
        PlTab.Tag = i == 2 ? "on" : null;
        SettingsTab.Tag = i == 3 ? "on" : null;
        TransferTab.Tag = i == 4 ? "on" : null;
    }

    // ---------- серверы ----------

    /// Загружает выбранный сервер в поля редактора
    void LoadServerToEditor()
    {
        _loadingServer = true;
        var s = SelectedServer;
        NameBox.Text = s?.Name ?? "";
        HostBox.Text = s?.Host ?? "";
        PortBox.Text = s != null ? s.Port.ToString() : "";
        UserBox.Text = s?.Username ?? "";
        var pass = s?.GetPassword() ?? "";
        PassBox.Password = pass;
        PassPlain.Text = pass;
        _loadingServer = false;
        UpdateTypeUi();
        UpdateEditorEnabled();
    }

    /// Редактировать сервер можно только когда нет подключения
    void UpdateEditorEnabled()
    {
        bool editable = SelectedServer != null && !_wantConnected;
        NameBox.IsEnabled = HostBox.IsEnabled = PortBox.IsEnabled = UserBox.IsEnabled =
            PassBox.IsEnabled = PassPlain.IsEnabled = TypeHttpBtn.IsEnabled = TypeSocksBtn.IsEnabled = editable;
    }

    void ServerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LoadServerToEditor();
        if (_initializing) return;
        // Если подключено — смена сервера перезапустит ядро после короткой паузы
        SchedulePersist();
    }

    void ServerText_Changed(object sender, TextChangedEventArgs e) => OnServerEdited();
    void ServerPass_Changed(object sender, RoutedEventArgs e) => OnServerEdited();

    void OnServerEdited()
    {
        if (_loadingServer || SelectedServer is not { } s) return;
        s.Name = NameBox.Text;
        s.Host = HostBox.Text.Trim();
        if (int.TryParse(PortBox.Text, out var port) && port is >= 1 and <= 65535) s.Port = port;
        s.Username = UserBox.Text.Trim();
        s.SetPassword(GetPass());
        SchedulePersist();
    }

    void AddServer_Click(object sender, RoutedEventArgs e)
    {
        var s = new ProxyServer { Type = SelectedServer?.Type ?? "http" };
        _servers.Add(s);
        ServerList.SelectedItem = s;
        HostBox.Focus();
    }

    void DeleteServer_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedServer is not { } s) return;
        if (_wantConnected) { ShowError("Нельзя удалить сервер, пока идёт подключение"); return; }

        if (s.Host.Length > 0 && MessageBox.Show(this, $"Удалить сервер «{s.Display}»?", "Удаление сервера",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int idx = _servers.IndexOf(s);
        _servers.Remove(s);
        ServerList.SelectedIndex = _servers.Count == 0 ? -1 : Math.Min(idx, _servers.Count - 1);
        SchedulePersist();
    }

    void Type_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedServer is not { } s) return;
        s.Type = sender == TypeSocksBtn ? "socks5" : "http";
        UpdateTypeUi();

        // Для прокси из ProxyLine подставляем порт под выбранный тип
        if (s.PlId != 0 && _plList.FirstOrDefault(x => x.Id == s.PlId) is { } p)
        {
            var port = s.Type == "socks5" ? p.SocksPort : p.HttpPort;
            if (port > 0) { s.Port = port; _loadingServer = true; PortBox.Text = port.ToString(); _loadingServer = false; }
            else SetPlStatus(s.Type == "socks5" ? "У этого прокси нет SOCKS5-порта." : "У этого прокси нет HTTP-порта.", true);
        }
        SchedulePersist();
    }

    void UpdateTypeUi()
    {
        TypeHttpBtn.Tag = SelectedServer != null && !IsSocks ? "on" : null;
        TypeSocksBtn.Tag = IsSocks ? "on" : null;
        TypeHint.Text = IsSocks
            ? "SOCKS5 может передавать и UDP, если сервер это поддерживает (включается в «Настройках»)."
            : "HTTP-прокси передаёт только TCP. UDP (голос Discord, звонки, игры) см. в «Настройках».";
    }

    // ---------- списки и группы ----------
    void Mode_Click(object sender, RoutedEventArgs e)
    {
        _settings.WhitelistMode = sender == ModeWhiteBtn;
        UpdateModeUi();
        if (_wantConnected) UpdateSubText();
        SchedulePersist();
    }

    void UpdateModeUi()
    {
        bool wl = _settings.WhitelistMode;
        ModeBlackBtn.Tag = wl ? null : "on";
        ModeWhiteBtn.Tag = wl ? "on" : null;
        ModeHint.Text = wl
            ? "Через прокси идёт только то, что есть в активных группах. Всё остальное — напрямую. Галочка слева включает или выключает группу."
            : "Через прокси идёт всё, кроме сайтов и программ из активных групп. Галочка слева включает или выключает группу.";
    }

    void LoadGroupToEditor()
    {
        _loadingGroup = true;
        var g = SelectedGroup;
        DomainsBox.Text = g?.Domains ?? "";
        AppsBox.Text = g?.Apps ?? "";
        DomainsBox.IsEnabled = AppsBox.IsEnabled = BrowseBtn.IsEnabled = g != null;
        _loadingGroup = false;
    }

    void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e) => LoadGroupToEditor();

    void GroupCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_wantConnected) UpdateSubText();
        SchedulePersist();
    }

    void Lists_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingGroup || SelectedGroup is not { } g) return;
        g.Domains = DomainsBox.Text;
        g.Apps = AppsBox.Text;
        SchedulePersist();
    }

    /// Когда фокус уходит из поля сайтов — приводим записи к аккуратному виду
    void Domains_LostFocus(object sender, RoutedEventArgs e)
    {
        var norm = string.Join("\n", ConfigBuilder.ParseDomains(DomainsBox.Text));
        if (norm != DomainsBox.Text) DomainsBox.Text = norm;
    }

    void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        var name = Prompt("Новая группа", $"Группа {_groups.Count + 1}");
        if (name == null) return;
        var g = new ListGroup { Name = name };
        _groups.Add(g);
        GroupList.SelectedItem = g;
        SchedulePersist();
    }

    void RenameGroup_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGroup is not { } g) return;
        var name = Prompt("Переименовать группу", g.Name);
        if (name == null) return;
        g.Name = name;
        SchedulePersist();
    }

    void DeleteGroup_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGroup is not { } g) return;
        bool hasData = g.Domains.Trim().Length > 0 || g.Apps.Trim().Length > 0;
        if (hasData && MessageBox.Show(this, $"Удалить группу «{g.Name}» вместе с её записями?", "Удаление группы",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int idx = _groups.IndexOf(g);
        _groups.Remove(g);
        GroupList.SelectedIndex = _groups.Count == 0 ? -1 : Math.Min(idx, _groups.Count - 1);
        if (_wantConnected) UpdateSubText();
        SchedulePersist();
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGroup == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Программы (*.exe)|*.exe",
            Multiselect = true,
            Title = "Выберите программы"
        };
        if (dlg.ShowDialog(this) != true) return;

        var current = ConfigBuilder.ParseApps(AppsBox.Text);
        foreach (var f in dlg.FileNames)
            if (!current.Contains(f, StringComparer.OrdinalIgnoreCase)) current.Add(f);
        AppsBox.Text = string.Join("\n", current);   // TextChanged сам сохранит в группу
    }

    /// Небольшое окно ввода названия
    string? Prompt(string title, string initial)
    {
        var box = new TextBox { Text = initial, Style = (Style)FindResource("Field"), Margin = new Thickness(0, 0, 0, 14) };
        var ok = new Button { Content = "OK", Style = (Style)FindResource("PrimaryButton"), Width = 100, Height = 36, IsDefault = true };
        var cancel = new Button { Content = "Отмена", Style = (Style)FindResource("GhostButton"), Width = 100, Height = 36,
                                  IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var w = new Window
        {
            Title = title, Owner = this, Content = panel, Width = 340,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("BgBrush"), ShowInTaskbar = false
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }

    // ---------- настройки ----------
    void SetSettingsStatus(string text, bool error = false)
    {
        SettingsStatus.Text = text;
        SettingsStatus.Foreground = (Brush)FindResource(error ? "DangerBrush" : "MutedBrush");
    }

    async void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        _settings.AutostartWithSystem = AutostartCheck.IsChecked == true;
        _settings.AutoConnectOnStart = AutoConnectCheck.IsChecked == true;
        _settings.MinimizeToTray = TrayCheck.IsChecked == true;
        _settings.UdpEnabled = UdpCheck.IsChecked == true;
        _settings.LogDebug = LogDebugCheck.IsChecked == true;
        PersistSettings();

        if (sender == AutostartCheck)
        {
            bool on = _settings.AutostartWithSystem;
            var r = await Task.Run(() => on ? Autostart.Enable() : Autostart.Disable());
            SetSettingsStatus(r.Message, !r.Ok);
            if (!r.Ok && on)
            {
                // Включить не получилось — возвращаем переключатель обратно
                _initializing = true;
                AutostartCheck.IsChecked = false;
                _initializing = false;
                _settings.AutostartWithSystem = false;
                PersistSettings();
            }
        }
        else if (sender == UdpCheck || sender == LogDebugCheck)
        {
            SetSettingsStatus(_core.IsRunning ? "Применяю…" : "Сохранено.");
            SchedulePersist();   // если прокси запущен — перезапустит ядро с новым правилом UDP
        }
        else
        {
            SetSettingsStatus("Сохранено.");
        }
    }

    // ---------- ProxyLine ----------
    void SetPlStatus(string text, bool error = false)
    {
        PlStatus.Text = text;
        PlStatus.Foreground = (Brush)FindResource(error ? "DangerBrush" : "MutedBrush");
    }

    /// Создаёт или обновляет сервер для прокси из ProxyLine и выбирает его
    ProxyServer ApplyPlProxy(PlProxy p)
    {
        var s = _servers.FirstOrDefault(x => x.PlId == p.Id);
        bool isNew = s == null;
        if (s == null)
        {
            // Новый сервер наследует тип (HTTP/SOCKS5) от текущего выбранного
            s = new ProxyServer { Name = $"ProxyLine {p.Ip}", Type = SelectedServer?.Type ?? "http", PlId = p.Id };
            // Если подходящего порта нет — берём тот тип, который у прокси есть
            if ((s.Type == "socks5" ? p.SocksPort : p.HttpPort) == 0) s.Type = s.Type == "socks5" ? "http" : "socks5";
        }

        var port = s.Type == "socks5" ? p.SocksPort : p.HttpPort;
        if (port == 0) SetPlStatus(s.Type == "socks5" ? "У этого прокси нет SOCKS5-порта." : "У этого прокси нет HTTP-порта.", true);
        else s.Port = port;

        s.Host = p.Ip;
        s.Username = p.Username;
        s.SetPassword(p.Password);
        _settings.ProxyLineSelectedId = p.Id;

        if (isNew) _servers.Add(s);
        if (ServerList.SelectedItem != s) ServerList.SelectedItem = s;
        LoadServerToEditor();
        SchedulePersist();
        return s;
    }

    /// Убирает из списка серверы ProxyLine, которых больше нет среди активных (истекли или удалены)
    void PruneProxyLineServers()
    {
        var stale = _servers.Where(s => s.PlId != 0 && _plList.All(p => p.Id != s.PlId)).ToList();
        if (stale.Count == 0) return;
        foreach (var s in stale) _servers.Remove(s);
        if (SelectedServer == null) ServerList.SelectedItem = _servers.FirstOrDefault();
        if (_servers.Count == 0) { var blank = new ProxyServer(); _servers.Add(blank); ServerList.SelectedItem = blank; }
    }

    /// Загружает список активных прокси. applyNewest — сразу выбрать самый новый.
    async Task<bool> PlRefreshAsync(bool applyNewest)
    {
        var key = PlKeyBox.Password.Trim();
        if (key.Length == 0) { SetPlStatus("Введите API-ключ ProxyLine.", true); return false; }

        _settings.SetApiKey(key);
        PlRefreshBtn.IsEnabled = PlRefreshBtn2.IsEnabled = false;
        SetPlStatus("Загружаю…");
        try
        {
            _plList = await ProxyLineClient.GetActiveAsync(key);
        }
        catch (Exception ex)
        {
            SetPlStatus(ex.Message, true);
            return false;
        }
        finally { PlRefreshBtn.IsEnabled = PlRefreshBtn2.IsEnabled = !_wantConnected; }

        if (!_wantConnected) PruneProxyLineServers();

        _suppressSelection = true;
        PlList.ItemsSource = _plList;
        var current = SelectedServer;
        PlList.SelectedItem = applyNewest ? _plList.FirstOrDefault()
            : _plList.FirstOrDefault(p => current != null && p.Id == current.PlId)
              ?? _plList.FirstOrDefault(p => p.Id == _settings.ProxyLineSelectedId);
        _suppressSelection = false;

        PlHint.Text = "Активных прокси не найдено";
        PlHint.Visibility = _plList.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_plList.Count == 0)
        {
            SetPlStatus("Активных прокси нет — купите прокси в панели ProxyLine.");
            return true;
        }
        SetPlStatus($"Найдено активных: {_plList.Count}");
        if (applyNewest) ApplyPlProxy(_plList[0]);
        return true;
    }

    async void PlRefresh_Click(object sender, RoutedEventArgs e) => await PlRefreshAsync(applyNewest: false);

    void PlList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || PlList.SelectedItem is not PlProxy p) return;
        ApplyPlProxy(p);
        SetPlStatus("Прокси добавлен в список серверов и выбран.");
    }

    void PlAuto_Changed(object sender, RoutedEventArgs e) => _settings.ProxyLineAuto = PlAuto.IsChecked == true;

    // ---------- пароль ----------
    string GetPass() => PassPlain.Visibility == Visibility.Visible ? PassPlain.Text : PassBox.Password;

    void ShowPass_Click(object sender, RoutedEventArgs e)
    {
        if (PassPlain.Visibility == Visibility.Visible)
        {
            PassBox.Password = PassPlain.Text;
            PassPlain.Visibility = Visibility.Collapsed;
            PassBox.Visibility = Visibility.Visible;
            ShowPassBtn.Content = "показать";
        }
        else
        {
            PassPlain.Text = PassBox.Password;
            PassBox.Visibility = Visibility.Collapsed;
            PassPlain.Visibility = Visibility.Visible;
            ShowPassBtn.Content = "скрыть";
        }
    }

    // ---------- экспорт / импорт ----------
    ExportOptions TransferOptions =>
        new(ExpServersCheck.IsChecked == true, ExpListsCheck.IsChecked == true, ExpKeyCheck.IsChecked == true);

    void SetTransferStatus(string text, bool error = false)
    {
        TransferStatus.Text = text;
        TransferStatus.Foreground = (Brush)FindResource(error ? "DangerBrush" : "MutedBrush");
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var o = TransferOptions;
        if (!o.Servers && !o.Lists && !o.ApiKey)
        {
            SetTransferStatus("Отметьте, что нужно экспортировать.", true);
            return;
        }

        var key = PlKeyBox.Password.Trim();
        var text = DataTransfer.Export(_servers, _groups, _settings.WhitelistMode, key, o);
        DataBox.Text = text;

        var note = o.ApiKey && key.Length == 0 ? " API-ключ не задан, поэтому не включён." : "";
        try
        {
            Clipboard.SetText(text);
            SetTransferStatus("Готово, данные скопированы в буфер обмена." + note);
        }
        catch
        {
            SetTransferStatus("Готово. Скопируйте данные из поля вручную." + note);
        }
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var o = TransferOptions;
        if (!o.Servers && !o.Lists && !o.ApiKey)
        {
            SetTransferStatus("Отметьте, что нужно импортировать.", true);
            return;
        }

        ExportPayload p;
        try { p = DataTransfer.Parse(DataBox.Text); }
        catch (Exception ex) { SetTransferStatus(ex.Message, true); return; }

        int servers = 0, groups = 0;
        bool key = false;

        if (o.Servers && p.Servers != null)
        {
            foreach (var dto in p.Servers)
            {
                if (dto.Host.Length == 0) continue;
                var type = dto.Type == "socks5" ? "socks5" : "http";
                // Совпадение по Id, а если Id нет — по адресу, порту, типу и логину (чтобы не плодить дубли)
                var s = _servers.FirstOrDefault(x => dto.Id.Length > 0 && x.Id == dto.Id)
                     ?? _servers.FirstOrDefault(x => x.Host == dto.Host && x.Port == dto.Port && x.Type == type && x.Username == dto.Username);
                if (s == null)
                {
                    s = new ProxyServer();
                    if (dto.Id.Length > 0) s.Id = dto.Id;
                    _servers.Add(s);
                }
                s.Name = dto.Name; s.Type = type; s.Host = dto.Host; s.Port = dto.Port > 0 ? dto.Port : 8080;
                s.Username = dto.Username; s.PlId = dto.PlId; s.SetPassword(dto.Password);
                servers++;
            }
            // Пустая заготовка больше не нужна, если появились настоящие серверы
            if (servers > 0)
                foreach (var blank in _servers.Where(x => x.Host.Length == 0 && x.Name.Length == 0).ToList())
                    if (_servers.Count > 1 && blank != SelectedServer) _servers.Remove(blank);
            if (SelectedServer == null) ServerList.SelectedItem = _servers.FirstOrDefault();
            LoadServerToEditor();
        }

        if (o.Lists && p.Groups != null)
        {
            foreach (var dto in p.Groups)
            {
                var g = _groups.FirstOrDefault(x => dto.Id.Length > 0 && x.Id == dto.Id);
                if (g == null)
                {
                    g = new ListGroup();
                    if (dto.Id.Length > 0) g.Id = dto.Id;
                    _groups.Add(g);
                }
                g.Name = dto.Name; g.Enabled = dto.Enabled; g.Domains = dto.Domains; g.Apps = dto.Apps;
                groups++;
            }
            if (p.WhitelistMode is { } wl) { _settings.WhitelistMode = wl; UpdateModeUi(); }
            if (SelectedGroup == null) GroupList.SelectedItem = _groups.FirstOrDefault();
            LoadGroupToEditor();
        }

        if (o.ApiKey && !string.IsNullOrEmpty(p.ApiKey))
        {
            PlKeyBox.Password = p.ApiKey;
            key = true;
        }

        if (servers == 0 && groups == 0 && !key)
        {
            SetTransferStatus("В этих данных нет ничего из отмеченного.", true);
            return;
        }

        PersistSettings();
        SchedulePersist();   // если прокси запущен — применится после короткой паузы
        var parts = new List<string>();
        if (servers > 0) parts.Add($"серверов: {servers}");
        if (groups > 0) parts.Add($"групп: {groups}");
        if (key) parts.Add("API-ключ");
        SetTransferStatus("Импортировано — " + string.Join(", ", parts) + ".");
    }

    void CopyData_Click(object sender, RoutedEventArgs e)
    {
        if (DataBox.Text.Length == 0) { SetTransferStatus("Нечего копировать.", true); return; }
        try { Clipboard.SetText(DataBox.Text); SetTransferStatus("Скопировано в буфер обмена."); }
        catch { SetTransferStatus("Не удалось скопировать — выделите текст и нажмите Ctrl+C.", true); }
    }

    void SaveFile_Click(object sender, RoutedEventArgs e)
    {
        if (DataBox.Text.Length == 0) { SetTransferStatus("Сначала нажмите «Экспортировать».", true); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Текстовый файл (*.txt)|*.txt|Все файлы (*.*)|*.*",
            FileName = "proxytun-export.txt"
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, DataBox.Text); SetTransferStatus("Сохранено в файл."); }
        catch (Exception ex) { SetTransferStatus("Не удалось сохранить: " + ex.Message, true); }
    }

    void LoadFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Текстовый файл (*.txt)|*.txt|Все файлы (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            DataBox.Text = File.ReadAllText(dlg.FileName);
            SetTransferStatus("Файл загружен. Выберите галочки и нажмите «Импортировать».");
        }
        catch (Exception ex) { SetTransferStatus("Не удалось прочитать файл: " + ex.Message, true); }
    }

    // ---------- проверка сервера ----------
    async void Test_Click(object sender, RoutedEventArgs e)
    {
        TestResult.Visibility = Visibility.Visible;
        if (SelectedServer is not { } s || !IsValid(s))
        {
            TestResult.Foreground = (Brush)FindResource("DangerBrush");
            TestResult.Text = "Заполните адрес и порт сервера.";
            return;
        }

        TestBtn.IsEnabled = false;
        TestBtn.Content = "проверяю…";
        TestResult.Foreground = (Brush)FindResource("MutedBrush");
        TestResult.Text = "Проверяю, это займёт до полуминуты…";
        try
        {
            var steps = await ProxyTester.RunAsync(s);
            TestResult.Text = ProxyTester.Format(steps);
            TestResult.Foreground = (Brush)FindResource(steps.All(x => x.Ok) ? "AccentBrush" : "DangerBrush");
        }
        catch (Exception ex)
        {
            TestResult.Text = "Проверка не удалась: " + ex.Message;
            TestResult.Foreground = (Brush)FindResource("DangerBrush");
        }
        finally
        {
            TestBtn.IsEnabled = true;
            TestBtn.Content = "проверить сервер";
        }
    }

    // ---------- журнал ----------
    void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        if (LogBox.Text.Length == 0) return;
        try { Clipboard.SetText(LogBox.Text); CopyLogBtn.Content = "скопировано"; }
        catch { CopyLogBtn.Content = "не удалось"; }
    }

    void LogToggle_Click(object sender, RoutedEventArgs e) => SetLogOpen(!_logOpen);

    void SetLogOpen(bool open)
    {
        if (open == _logOpen) return;
        _logOpen = open;
        LogBox.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        LogToggle.Content = open ? "Скрыть журнал" : "Показать журнал";

        // Окно растёт вместе с журналом, но не выходит за пределы экрана
        if (WindowState != WindowState.Normal) return;
        Height = open ? Math.Min(Height + LogExtra, SystemParameters.WorkArea.Height)
                      : Math.Max(MinHeight, Height - LogExtra);
    }

    // ---------- подключение ----------
    async void Toggle_Click(object sender, RoutedEventArgs e) => await ToggleAsync();

    async Task ToggleAsync()
    {
        if (_reapplying) return;
        if (_core.IsRunning) Disconnect();
        else await ConnectAsync(auto: false);
    }

    void Disconnect()
    {
        _core.Stop();
        SetState(false);
    }

    /// Ошибку показываем в окне, а если окно скрыто в трее — всплывающей подсказкой
    void ShowError(string message)
    {
        SubText.Text = message;
        SubText.Foreground = (Brush)FindResource("DangerBrush");
        if (!IsVisible) _tray.Balloon("ProxyTun", message);
    }

    static bool IsValid(ProxyServer? s) => s is { Host.Length: > 0, Port: >= 1 and <= 65535 };

    /// Текст под статусом, когда подключено
    void UpdateSubText()
    {
        if (!_wantConnected || SelectedServer is not { } s) return;
        var where = $"{s.TypeLabel} {s.Host}:{s.Port}";
        int n = ConfigBuilder.GetEntries(CurrentSettings()).Count;
        SubText.Foreground = (Brush)FindResource("MutedBrush");
        SubText.Text = (_settings.WhitelistMode, n) switch
        {
            (true, 0) => "Белый список пуст — всё идёт напрямую",
            (true, _) => $"Через {where} только белый список",
            (false, 0) => $"Весь трафик идёт через {where}",
            _ => $"Через {where}, кроме чёрного списка"
        };
    }

    ProxySettings CurrentSettings()
    {
        SyncCollections();
        return _settings;
    }

    /// auto = true при автоподключении на старте: если ProxyLine недоступен (например, сеть ещё не поднялась),
    /// используем последний выбранный сервер.
    async Task ConnectAsync(bool auto)
    {
        if (_core.IsRunning || _connecting) return;
        _connecting = true;
        _tunRetried = false;
        ConfigBuilder.TunName = "ProxyTun";
        ConfigBuilder.TunAddress = "172.19.0.1/30";
        try
        {
            // Автоматический режим: перед подключением берём актуальный прокси из ProxyLine
            if (PlAuto.IsChecked == true && PlKeyBox.Password.Trim().Length > 0)
            {
                ToggleBtn.IsEnabled = false;
                SubText.Text = "Получаю актуальный прокси из ProxyLine…";
                SubText.Foreground = (Brush)FindResource("MutedBrush");
                bool ok = await PlRefreshAsync(applyNewest: true);
                ToggleBtn.IsEnabled = true;

                bool fallback = !ok && auto && IsValid(SelectedServer);
                if (!fallback && (!ok || _plList.Count == 0))
                {
                    ShowError("ProxyLine: " + PlStatus.Text);
                    return;
                }
            }

            var server = SelectedServer;
            if (server == null || !IsValid(server))
            {
                ShowError("Выберите сервер или проверьте адрес и порт");
                return;
            }

            if (_settings.WhitelistMode && ConfigBuilder.GetEntries(CurrentSettings()).Count == 0)
            {
                ShowError("Белый список пуст: добавьте сайты или программы на вкладке «Списки»");
                return;
            }

            PersistSettings();

            try
            {
                LogBox.Clear();
                _core.Start(ConfigBuilder.Build(CurrentSettings(), server));
                SetState(true);
                if (auto && !IsVisible)
                    _tray.Balloon("ProxyTun", $"Подключено через {server.Host}:{server.Port}");
            }
            catch (Exception ex)
            {
                SetState(false);
                ShowError(ex.Message);
            }
        }
        finally
        {
            ToggleBtn.IsEnabled = true;
            _connecting = false;
        }
    }

    /// Перезапускает ядро с новым конфигом (смена сервера, правки списков, UDP).
    /// У sing-box на Windows нет перезагрузки конфига «на горячую», поэтому ядро запускается заново (~1–2 с).
    async Task ReapplyAsync()
    {
        if (_reapplying) { _pendingReapply = true; return; }
        _reapplying = true;
        try
        {
            do
            {
                _pendingReapply = false;
                if (!_wantConnected) return;

                var server = SelectedServer;
                if (!IsValid(server))
                {
                    ShowError("У выбранного сервера не заполнен адрес или порт");
                    return;   // старое подключение остаётся как было
                }

                SubText.Foreground = (Brush)FindResource("MutedBrush");
                SubText.Text = "Применяю изменения…";

                var cfg = ConfigBuilder.Build(CurrentSettings(), server!);
                await Task.Run(() => _core.Stop());
                if (!_wantConnected) return;   // пользователь успел нажать «Отключить»

                _core.Start(cfg);
                UpdateSubText();
            } while (_pendingReapply);
        }
        catch (Exception ex)
        {
            SetState(false);
            ShowError(ex.Message);
        }
        finally { _reapplying = false; }
    }

    void SetState(bool on)
    {
        _wantConnected = on;
        ToggleBtn.Content = on ? "Отключить" : "Подключить";
        ToggleBtn.Style = (Style)FindResource(on ? "GhostButton" : "PrimaryButton");

        StatusText.Text = on ? "Подключено" : "Отключено";
        StatusDot.Fill = (Brush)FindResource(on ? "AccentBrush" : "IdleBrush");
        SubText.Foreground = (Brush)FindResource("MutedBrush");
        if (on) UpdateSubText(); else SubText.Text = "Трафик идёт напрямую";
        _tray.SetState(on);

        // Параметры сервера на ходу не меняем (но между серверами переключаться можно)
        UpdateEditorEnabled();
        AddServerBtn.IsEnabled = DelServerBtn.IsEnabled = !on;
        PlKeyBox.IsEnabled = PlRefreshBtn.IsEnabled = PlRefreshBtn2.IsEnabled = PlAuto.IsEnabled = !on;

        if (on)
        {
            _since = DateTime.Now;
            TimerText.Text = "00:00:00";
            _tick.Start();
            StatusDot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(1.2))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase()
            });
        }
        else
        {
            _tick.Stop();
            TimerText.Text = "";
            StatusDot.BeginAnimation(OpacityProperty, null);
            StatusDot.Opacity = 1;
        }
    }
}
