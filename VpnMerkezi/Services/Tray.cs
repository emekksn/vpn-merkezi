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
    /// Merkez logosu (32x32 ızgara): yuvarlak kare zemin, ortada büyük merkez düğüm,
    /// köşelerde ona bağlanan dört VPN düğümü. MainWindow/SettingsWindow'daki XAML ile aynı geometri.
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

            // Üçgen ağ: merkeze bağlanan üç VPN düğümü
            var nodes = new[] { new PointF(16, 8.2f), new PointF(9.6f, 20.6f), new PointF(22.4f, 20.6f) };
            using var thin = new Pen(Color.FromArgb(140, Color.White), 1.1f) { LineJoin = LineJoin.Round };
            g.DrawPolygon(thin, nodes);
            using var pen = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            foreach (var n in nodes) g.DrawLine(pen, 16, 16, n.X, n.Y);
            foreach (var n in nodes) g.FillEllipse(Brushes.White, n.X - 2.6f, n.Y - 2.6f, 5.2f, 5.2f);
            g.FillEllipse(Brushes.White, 11.8f, 11.8f, 8.4f, 8.4f);
            g.FillEllipse(fill, 14, 14, 4, 4);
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
                Enabled = p.IsIdle,
                ToolTipText = p.State == VpnState.Connected ? "Tıklayınca bağlantıyı keser" : "Tıklayınca bağlanır",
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
