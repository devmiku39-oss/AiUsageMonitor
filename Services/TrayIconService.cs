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

    public event Action? TogglePopupRequested;
    public event Action? OpenSettingsRequested;
    public event Action? RefreshRequested;
    public event Action? CheckUpdatesRequested;
    public event Action? ToggleWidgetRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _trayIcon = CreateAppIcon();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("詳細パネルを表示", null, (_, _) => TogglePopupRequested?.Invoke());
        menu.Items.Add("今すぐ更新", null, (_, _) => RefreshRequested?.Invoke());
        menu.Items.Add("アップデートを確認", null, (_, _) => CheckUpdatesRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("タスクバー表示の切替", null, (_, _) => ToggleWidgetRequested?.Invoke());
        menu.Items.Add("設定", null, (_, _) => OpenSettingsRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "AI 使用量モニター (Claude / Antigravity)",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                TogglePopupRequested?.Invoke();
            }
        };
    }

    public void UpdateTooltip(string text)
    {
        if (text.Length > 63) text = text[..63];
        _notifyIcon.Text = text;
    }

    private static Icon CreateAppIcon()
    {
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
