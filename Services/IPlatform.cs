namespace ShotBox.Services;

public interface IPlatform
{
    string? Prompt(string title, string initial);
    bool Confirm(string text);
    string[] PickFiles(string filter, bool multiple);
    string? PickSaveFile(string filter, string fileName);
    void SetClipboard(string text);
}
