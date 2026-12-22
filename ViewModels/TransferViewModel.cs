using System.IO;
using System.Windows.Input;
using ShotBox.Core;
using ShotBox.Services;

namespace ShotBox.ViewModels;

public sealed class TransferViewModel : ObservableObject
{
    const string FileFilter = "Текстовый файл (*.txt)|*.txt|Все файлы (*.*)|*.*";

    readonly SettingsStore store;
    readonly IPlatform platform;
    string dataText = "";
    string status = "";
    bool statusIsError;

    public TransferViewModel(SettingsStore store, IPlatform platform)
    {
        this.store = store;
        this.platform = platform;
        ExportCommand = new RelayCommand(Export);
        ImportCommand = new RelayCommand(Import);
        CopyCommand = new RelayCommand(Copy);
        SaveCommand = new RelayCommand(Save);
        LoadCommand = new RelayCommand(Load);
    }

    public bool ExportServers { get; set; } = true;
    public bool ExportFilters { get; set; } = true;
    public bool ExportKeys { get; set; }

    public ICommand ExportCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand LoadCommand { get; }

    public string DataText { get => dataText; set => Set(ref dataText, value); }
    public string Status { get => status; private set { if (Set(ref status, value)) Raise(nameof(HasStatus)); } }
    public bool StatusIsError { get => statusIsError; private set => Set(ref statusIsError, value); }
    public bool HasStatus => status.Length > 0;

    TransferOptions Options => new(ExportServers, ExportFilters, ExportKeys);

    void Report(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }

    bool NothingSelected()
    {
        if (ExportServers || ExportFilters || ExportKeys) return false;
        Report("Ничего не выбрано", true);
        return true;
    }

    void Export()
    {
        if (NothingSelected()) return;
        DataText = DataTransfer.Export(store, Options);
        try
        {
            platform.SetClipboard(DataText);
            Report("Скопировано в буфер обмена");
        }
        catch { Report("Готово"); }
    }

    void Import()
    {
        if (NothingSelected()) return;
        try
        {
            var r = DataTransfer.Import(store, DataText, Options);
            if (r.Empty) { Report("Нет данных для импорта", true); return; }

            var parts = new List<string>();
            if (r.Servers > 0) parts.Add($"серверов: {r.Servers}");
            if (r.Groups > 0) parts.Add($"групп: {r.Groups}");
            if (r.Keys > 0) parts.Add($"ключей: {r.Keys}");
            Report("Импортировано — " + string.Join(", ", parts));
        }
        catch (Exception ex) { Report(ex.Message, true); }
    }

    void Copy()
    {
        if (DataText.Length == 0) return;
        try { platform.SetClipboard(DataText); Report("Скопировано"); }
        catch { Report("Не удалось скопировать", true); }
    }

    void Save()
    {
        if (DataText.Length == 0) return;
        var path = platform.PickSaveFile(FileFilter, "shotbox-export.txt");
        if (path == null) return;
        try { File.WriteAllText(path, DataText); Report("Сохранено"); }
        catch (Exception ex) { Report(ex.Message, true); }
    }

    void Load()
    {
        var path = platform.PickFiles(FileFilter, false).FirstOrDefault();
        if (path == null) return;
        try { DataText = File.ReadAllText(path); Report("Файл загружен"); }
        catch (Exception ex) { Report(ex.Message, true); }
    }
}
