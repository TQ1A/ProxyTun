using ShotBox.Core;
using ShotBox.Providers;

namespace ShotBox.ViewModels;

public sealed record ProviderItem(string Id, string Name);

public sealed class ProviderViewModel : ObservableObject
{
    readonly SettingsStore store;
    readonly ProviderService providers;
    readonly Debouncer refresh;
    ProviderItem selected;

    public ProviderViewModel(SettingsStore store, ProviderService providers)
    {
        this.store = store;
        this.providers = providers;
        Items = ProviderCatalog.All.Select(p => new ProviderItem(p.Id, p.Name)).ToList();
        selected = Items[0];
        refresh = new Debouncer(800, async () => await providers.RefreshAsync(selected.Id, true));
        providers.Updated += () => { Raise(nameof(ErrorText)); Raise(nameof(HasError)); };
    }

    public IReadOnlyList<ProviderItem> Items { get; }

    public ProviderItem SelectedProvider
    {
        get => selected;
        set
        {
            if (value == null || !Set(ref selected, value)) return;
            Raise(nameof(ApiKey));
            Raise(nameof(ErrorText));
            Raise(nameof(HasError));
        }
    }

    public string ApiKey
    {
        get => store.GetKey(selected.Id);
        set
        {
            if (store.GetKey(selected.Id) == value.Trim()) return;
            store.SetKey(selected.Id, value);
            refresh.Trigger();
        }
    }

    public bool AutoNewest
    {
        get => store.Settings.ProviderAuto;
        set { store.Settings.ProviderAuto = value; Raise(); }
    }

    public string ErrorText => providers.Error(selected.Id);
    public bool HasError => ErrorText.Length > 0;
}
