using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ShotBox.Services;

public sealed class TrayService : ITrayIcon, IDisposable
{
    readonly NotifyIcon icon;
    readonly ToolStripMenuItem toggleItem;
    readonly Icon idle;
    readonly Icon active;

    public event Action? ShowRequested;
    public event Action? ToggleRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        idle = MakeIcon(Color.FromArgb(0x85, 0x8B, 0x92));
        active = MakeIcon(Color.FromArgb(0x86, 0xB9, 0x8F));

        var open = new ToolStripMenuItem("Открыть");
        open.Click += (_, _) => ShowRequested?.Invoke();
        toggleItem = new ToolStripMenuItem("Подключить");
        toggleItem.Click += (_, _) => ToggleRequested?.Invoke();
        var exit = new ToolStripMenuItem("Выход");
        exit.Click += (_, _) => ExitRequested?.Invoke();

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[] { open, toggleItem, new ToolStripSeparator(), exit });

        icon = new NotifyIcon { Icon = idle, Text = "ShotBox", ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowRequested?.Invoke(); };
    }

    public void SetState(bool connected)
    {
        icon.Icon = connected ? active : idle;
        icon.Text = connected ? "ShotBox — подключено" : "ShotBox — отключено";
        toggleItem.Text = connected ? "Отключить" : "Подключить";
    }

    public void Balloon(string text) => icon.ShowBalloonTip(3000, "ShotBox", text, ToolTipIcon.Info);

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        idle.Dispose();
        active.Dispose();
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    static Icon MakeIcon(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(color);
            using var hole = new SolidBrush(Color.FromArgb(0x14, 0x16, 0x18));
            g.FillRectangle(fill, 3, 3, 26, 26);
            g.FillRectangle(hole, 11, 11, 10, 10);
        }
        var handle = bitmap.GetHicon();
        var result = (Icon)Icon.FromHandle(handle).Clone();
        DestroyIcon(handle);
        return result;
    }
}
