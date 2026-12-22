namespace ShotBox.Services;

public interface ITrayIcon
{
    event Action? ShowRequested;
    event Action? ToggleRequested;
    event Action? ExitRequested;
    void SetState(bool connected);
    void Balloon(string text);
}
