using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShotBox.Services;

public sealed class WpfPlatform : IPlatform
{
    static Window? Owner => Application.Current.MainWindow is { IsVisible: true } w ? w : null;

    static T Resource<T>(string key) => (T)Application.Current.FindResource(key);

    public string? Prompt(string title, string initial)
    {
        var box = new TextBox
        {
            Text = initial,
            Style = Resource<Style>("Field"),
            Margin = new Thickness(0, 0, 0, 14)
        };
        var ok = new Button
        {
            Content = "OK", Style = Resource<Style>("PrimaryButton"), Width = 96, Height = 34, IsDefault = true
        };
        var cancel = new Button
        {
            Content = "Отмена", Style = Resource<Style>("GhostButton"), Width = 96, Height = 34,
            IsCancel = true, Margin = new Thickness(8, 0, 0, 0)
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var owner = Owner;
        var window = new Window
        {
            Title = title,
            Owner = owner,
            Content = panel,
            Width = 340,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Background = Resource<Brush>("BgBrush"),
            ShowInTaskbar = false
        };
        WindowCorners.Square(window);
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };

        if (window.ShowDialog() != true) return null;
        var text = box.Text.Trim();
        return text.Length > 0 ? text : null;
    }

    public bool Confirm(string text) =>
        MessageBox.Show(text, "ShotBox", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public string[] PickFiles(string filter, bool multiple)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, Multiselect = multiple };
        var owner = Owner;
        var accepted = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return accepted == true ? dialog.FileNames : Array.Empty<string>();
    }

    public string? PickSaveFile(string filter, string fileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = fileName };
        var owner = Owner;
        var accepted = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return accepted == true ? dialog.FileName : null;
    }

    public void SetClipboard(string text) => Clipboard.SetText(text);
}
