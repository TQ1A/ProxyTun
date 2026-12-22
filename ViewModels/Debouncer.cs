namespace ShotBox.ViewModels;

public sealed class Debouncer
{
    readonly SynchronizationContext? ui = SynchronizationContext.Current;
    readonly Timer timer;
    readonly int delayMs;

    public Debouncer(int delayMs, Action action)
    {
        this.delayMs = delayMs;
        timer = new Timer(_ =>
        {
            if (ui != null) ui.Post(_ => action(), null);
            else action();
        }, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Trigger() => timer.Change(delayMs, Timeout.Infinite);
}
