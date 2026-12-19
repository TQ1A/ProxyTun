using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ProxyTun;

/// Значок в области уведомлений. Иконки рисуются кодом, отдельные файлы не нужны.
public sealed class TrayController : IDisposable
{
    readonly NotifyIcon _icon;
    readonly ToolStripMenuItem _toggleItem;
    readonly Icon _idle, _on;

    public event Action? ShowRequested;
    public event Action? ToggleRequested;
    public event Action? ExitRequested;

    public TrayController()
    {
        _idle = MakeIcon(Color.FromArgb(0x85, 0x8B, 0x92));
        _on = MakeIcon(Color.FromArgb(0x86, 0xB9, 0x8F));

        var open = new ToolStripMenuItem("Открыть");
        open.Click += (_, _) => ShowRequested?.Invoke();
        _toggleItem = new ToolStripMenuItem("Подключить");
        _toggleItem.Click += (_, _) => ToggleRequested?.Invoke();
        var exit = new ToolStripMenuItem("Выход");
        exit.Click += (_, _) => ExitRequested?.Invoke();

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[] { open, _toggleItem, new ToolStripSeparator(), exit });

        _icon = new NotifyIcon { Icon = _idle, Text = "ProxyTun — отключено", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowRequested?.Invoke(); };
    }

    public void SetState(bool on)
    {
        _icon.Icon = on ? _on : _idle;
        _icon.Text = on ? "ProxyTun — подключено" : "ProxyTun — отключено";
        _toggleItem.Text = on ? "Отключить" : "Подключить";
    }

    public void Balloon(string title, string text) => _icon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;   // иначе в трее остаётся «призрак» значка
        _icon.Dispose();
        _idle.Dispose();
        _on.Dispose();
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    static Icon MakeIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(color);
            using var hole = new SolidBrush(Color.FromArgb(0x14, 0x16, 0x18));
            g.FillEllipse(fill, 2, 2, 28, 28);
            g.FillEllipse(hole, 11, 11, 10, 10);
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }
}
