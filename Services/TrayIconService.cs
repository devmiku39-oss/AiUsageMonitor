using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace AiUsageMonitor.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly WinForms.ToolStripMenuItem _openItem;
    private readonly WinForms.ToolStripMenuItem _refreshItem;
    private readonly WinForms.ToolStripMenuItem _checkUpdateItem;
    private readonly WinForms.ToolStripMenuItem _toggleWidgetItem;
    private readonly WinForms.ToolStripMenuItem _settingsItem;
    private readonly WinForms.ToolStripMenuItem _exitItem;

    public event Action? TogglePopupRequested;
    public event Action? OpenSettingsRequested;
    public event Action? RefreshRequested;
    public event Action? CheckUpdatesRequested;
    public event Action? ToggleWidgetRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _trayIcon = CreateAppIcon();

        _openItem = new WinForms.ToolStripMenuItem("", null, (_, _) => TogglePopupRequested?.Invoke());
        _refreshItem = new WinForms.ToolStripMenuItem("", null, (_, _) => RefreshRequested?.Invoke());
        _checkUpdateItem = new WinForms.ToolStripMenuItem("", null, (_, _) => CheckUpdatesRequested?.Invoke());
        _toggleWidgetItem = new WinForms.ToolStripMenuItem("", null, (_, _) => ToggleWidgetRequested?.Invoke());
        _settingsItem = new WinForms.ToolStripMenuItem("", null, (_, _) => OpenSettingsRequested?.Invoke());
        _exitItem = new WinForms.ToolStripMenuItem("", null, (_, _) => ExitRequested?.Invoke());

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(_openItem);
        menu.Items.Add(_refreshItem);
        menu.Items.Add(_checkUpdateItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_toggleWidgetItem);
        menu.Items.Add(_settingsItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = Loc.AppTitle,
            Visible = true,
            ContextMenuStrip = menu
        };

        ApplyLocalization();

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                TogglePopupRequested?.Invoke();
            }
        };
    }

    public void ApplyLocalization()
    {
        _openItem.Text = Loc.T("詳細パネルを表示", "Open Details");
        _refreshItem.Text = Loc.T("今すぐ更新", "Refresh Now");
        _checkUpdateItem.Text = Loc.T("アップデートを確認", "Check for Updates");
        _toggleWidgetItem.Text = Loc.T("タスクバー表示の切替", "Toggle Taskbar Widget");
        _settingsItem.Text = Loc.T("設定", "Settings");
        _exitItem.Text = Loc.T("終了", "Exit");
    }

    public void UpdateTooltip(string text)
    {
        if (text.Length > 63) text = text[..63];
        _notifyIcon.Text = text;
    }

    private static Icon CreateAppIcon()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("AiUsageMonitor.Assets.AppIcon.ico");
            if (stream != null)
            {
                return new Icon(stream, new Size(32, 32));
            }
        }
        catch
        {
            // Fallback to procedural icon if resource load fails
        }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Outer coral ring (5h)
        using (var bgPen = new Pen(Color.FromArgb(80, 255, 255, 255), 3.2f))
            g.DrawEllipse(bgPen, 3, 3, 26, 26);

        using (var outerPen = new Pen(Color.FromArgb(255, 242, 139, 102), 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(outerPen, 3, 3, 26, 26, -90, 235);

        // Inner indigo-cyan ring (7d)
        using (var innerPen = new Pen(Color.FromArgb(255, 96, 165, 250), 2.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(innerPen, 8.5f, 8.5f, 15, 15, -90, 170);

        // Center spark dot
        using (var brush = new SolidBrush(Color.FromArgb(255, 255, 255, 255)))
            g.FillEllipse(brush, 13.5f, 13.5f, 5, 5);

        var hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
