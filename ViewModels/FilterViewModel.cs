using System.Collections.ObjectModel;
using System.Windows.Input;
using ShotBox.Core;
using ShotBox.Services;

namespace ShotBox.ViewModels;

public sealed class FilterViewModel : ObservableObject
{
    readonly SettingsStore store;
    readonly IPlatform platform;
    ListGroup? selected;

    public FilterViewModel(SettingsStore store, IPlatform platform)
    {
        this.store = store;
        this.platform = platform;
        selected = store.Groups.FirstOrDefault();

        SetModeCommand = new RelayCommand(p => store.Settings.WhitelistMode = p as string == "white");
        AddCommand = new RelayCommand(Add);
        RenameCommand = new RelayCommand(Rename);
        DeleteCommand = new RelayCommand(Delete);
        BrowseCommand = new RelayCommand(Browse);

        store.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(AppSettings.WhitelistMode)) return;
            Raise(nameof(IsWhitelist));
            Raise(nameof(IsBlacklist));
        };
    }

    public ObservableCollection<ListGroup> Groups => store.Groups;

    public ICommand SetModeCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand BrowseCommand { get; }

    public bool IsWhitelist => store.Settings.WhitelistMode;
    public bool IsBlacklist => !store.Settings.WhitelistMode;
    public bool HasGroup => selected != null;

    public ListGroup? SelectedGroup
    {
        get => selected;
        set
        {
            if (value == null) return;
            if (Set(ref selected, value)) Raise(nameof(HasGroup));
        }
    }

    void Add()
    {
        var name = platform.Prompt("Новая группа", $"Группа {Groups.Count + 1}");
        if (name == null) return;
        var g = new ListGroup { Name = name };
        Groups.Add(g);
        SelectedGroup = g;
    }

    void Rename()
    {
        if (selected == null) return;
        var name = platform.Prompt("Переименовать группу", selected.Name);
        if (name != null) selected.Name = name;
    }

    void Delete()
    {
        if (selected == null) return;
        var hasData = selected.Domains.Trim().Length > 0 || selected.Apps.Trim().Length > 0;
        if (hasData && !platform.Confirm($"Удалить группу «{selected.Name}»?")) return;

        var index = Groups.IndexOf(selected);
        Groups.Remove(selected);
        selected = Groups.Count == 0 ? null : Groups[Math.Min(index, Groups.Count - 1)];
        Raise(nameof(SelectedGroup));
        Raise(nameof(HasGroup));
    }

    void Browse()
    {
        if (selected == null) return;
        var files = platform.PickFiles("Программы (*.exe)|*.exe", true);
        if (files.Length == 0) return;

        var current = ConfigBuilder.ParseApps(selected.Apps);
        foreach (var f in files)
            if (!current.Contains(f, StringComparer.OrdinalIgnoreCase)) current.Add(f);
        selected.Apps = string.Join("\n", current);
    }
}
