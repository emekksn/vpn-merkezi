using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using VpnMerkezi.Models;

namespace VpnMerkezi.Services;

/// <summary>Kalkan simgesi: bağlıyken yeşil + onay işareti, değilken gri.</summary>
public static class IconFactory
{
    static Icon? _on, _off;

    public static Icon Get(bool connected) =>
        connected ? (_on ??= Make(Color.FromArgb(22, 163, 74), true))
                  : (_off ??= Make(Color.FromArgb(100, 116, 139), false));

    /// <summary>
    /// Logo (32x32 ızgara): kalkan + merkeze akan dört çizgi; bağlıyken yeşil, değilken gri.
    /// MainWindow/SettingsWindow'daki XAML ve app.ico ile aynı geometri.
    /// </summary>
    static Icon Make(Color color, bool _)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            // Kalkan zemin
            using var bg = new GraphicsPath();
            bg.AddLine(16, 2, 28, 7);
            bg.AddLine(28, 7, 28, 15);
            bg.AddBezier(28, 15, 28, 23, 22, 28, 16, 30);
            bg.AddBezier(16, 30, 10, 28, 4, 23, 4, 15);
            bg.AddLine(4, 15, 4, 7);
            bg.CloseFigure();
            using var fill = new SolidBrush(color);
            g.FillPath(fill, bg);

            // Merkez: dört köşeden ortaya akan çizgiler (küçük boyutta ok uçsuz sade hâli)
            using var pen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, 9, 10, 13.4f, 14.4f);
            g.DrawLine(pen, 23, 10, 18.6f, 14.4f);
            g.DrawLine(pen, 9, 22, 13.4f, 17.6f);
            g.DrawLine(pen, 23, 22, 18.6f, 17.6f);
            g.FillEllipse(Brushes.White, 13.2f, 13.2f, 5.6f, 5.6f);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public static System.Windows.Media.ImageSource ToImageSource(Icon icon) =>
        System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle, System.Windows.Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
}

public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon _icon;
    readonly VpnManager _m;
    readonly Action _show;
    readonly Action _exit;

    public TrayIcon(VpnManager manager, Action show, Action exit)
    {
        _m = manager; _show = show; _exit = exit;
        _icon = new NotifyIcon
        {
            Icon = IconFactory.Get(false),
            Text = "VPN Merkezi",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip(),
        };
        _icon.ContextMenuStrip.Opening += (_, e) => { BuildMenu(); e.Cancel = false; };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _show(); };
        _icon.BalloonTipClicked += (_, _) => _show();
        BuildMenu();
    }

    void BuildMenu()
    {
        var items = _icon.ContextMenuStrip!.Items;
        items.Clear();

        var title = new ToolStripMenuItem("VPN Merkezi") { Enabled = false };
        items.Add(title);
        items.Add(new ToolStripSeparator());

        if (_m.Profiles.Count == 0)
            items.Add(new ToolStripMenuItem("(henüz bağlantı yok)") { Enabled = false });

        foreach (var p in _m.Profiles)
        {
            var item = new ToolStripMenuItem($"{p.Name}   —   {p.StateText}")
            {
                Checked = p.State == VpnState.Connected,
                ToolTipText = p.IsBusy ? "Tıklayınca işlemi iptal eder"
                    : p.State == VpnState.Connected ? "Tıklayınca bağlantıyı keser" : "Tıklayınca bağlanır",
            };
            item.Click += async (_, _) => await _m.ToggleAsync(p, IntPtr.Zero);
            items.Add(item);
        }

        items.Add(new ToolStripSeparator());
        items.Add("Pencereyi aç", null, (_, _) => _show());
        items.Add("Çıkış", null, (_, _) => _exit());
    }

    public void UpdateIcon()
    {
        var connected = _m.Profiles.Where(p => p.State == VpnState.Connected).Select(p => p.Name).ToList();
        _icon.Icon = IconFactory.Get(connected.Count > 0);
        string text = connected.Count > 0 ? "Bağlı: " + string.Join(", ", connected) : "VPN Merkezi — bağlı değil";
        _icon.Text = text.Length > 63 ? text[..60] + "…" : text;
    }

    public void Notify(string title, string text, ToolTipIcon icon = ToolTipIcon.Info) =>
        _icon.ShowBalloonTip(3000, title, text, icon);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
