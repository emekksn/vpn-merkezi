using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using VpnMerkezi.Mac.Connectors;
using VpnMerkezi.Mac.Platform;
using VpnMerkezi.Models;

namespace VpnMerkezi.Mac.Views;

/// <summary>Ana pencere: baÄŸlantÄ± listesi, arama, ekle / bul.</summary>
public sealed class MainWindow : Window
{
    readonly MacVpnManager _m;
    readonly StackPanel _list = new() { Spacing = 8 };
    readonly TextBox _search = new() { Watermark = "Araâ€¦", Margin = new Thickness(0, 12, 0, 8) };
    readonly TextBlock _empty = new()
    {
        Text = "HenÃ¼z baÄŸlantÄ± yok. \"Ekle\" ile yeni bir baÄŸlantÄ± ekleyin ya da \"Mac'teki VPN'leri bul\" deyin.",
        TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(4, 24),
    };
    readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    readonly Dictionary<VpnProfile, Row> _rows = new();

    public MainWindow(MacVpnManager m)
    {
        _m = m;
        Title = "VPN Merkezi";
        Width = 560;
        Height = 640;
        MinWidth = 420;
        MinHeight = 360;
        Icon = new WindowIcon(App.Logo);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var add = Ui.Accent("Ekle");
        add.Click += async (_, _) => await EditAsync(null);
        var find = Ui.Plain("Mac'teki VPN'leri bul");
        find.Click += async (_, _) => await DiscoverAsync();

        var header = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(find);
        buttons.Children.Add(add);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Image { Source = App.Logo, Width = 30, Height = 30 },
                new TextBlock { Text = "VPN Merkezi", FontSize = 20, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            },
        });

        _search.TextChanged += (_, _) => Rebuild();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(18, 16) };
        root.Children.Add(header);
        Grid.SetRow(_search, 1);
        root.Children.Add(_search);
        var scroll = new ScrollViewer { Content = new StackPanel { Children = { _empty, _list } } };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        _status.Margin = new Thickness(2, 8, 0, 0);
        Grid.SetRow(_status, 3);
        root.Children.Add(_status);
        Content = root;

        _m.Profiles.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(Rebuild);
        _m.Info += (p, msg) => Dispatcher.UIThread.Post(() => _status.Text = msg);
        _m.Error += (p, msg) => Dispatcher.UIThread.Post(async () =>
        {
            _status.Text = msg;
            await MessageWindow.ShowAsync(this, p.DisplayName, msg);
        });

        // KapatÄ±nca gizlen: uygulama menÃ¼ Ã§ubuÄŸunda Ã§alÄ±ÅŸmaya devam eder
        Closing += (_, e) => { e.Cancel = true; Hide(); };

        Rebuild();
        if (OpenConnectConnector.Exe == null && _m.Profiles.Any(p => p.Kind == VpnKind.FortiClient))
            _status.Text = "Forti baÄŸlantÄ±larÄ± iÃ§in OpenConnect gerekli: Terminal'de  brew install openconnect";
    }

    void Rebuild()
    {
        string q = (_search.Text ?? "").Trim();
        var items = _m.Profiles
            .Where(p => q.Length == 0
                || p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.Target.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.Note.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.IsFavorite).ThenBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var gone in _rows.Keys.Where(p => !_m.Profiles.Contains(p)).ToList())
        {
            _rows[gone].Detach();
            _rows.Remove(gone);
        }
        _list.Children.Clear();
        foreach (var p in items)
        {
            if (!_rows.TryGetValue(p, out var row)) _rows[p] = row = new Row(this, p);
            _list.Children.Add(row.View);
        }
        _empty.IsVisible = _m.Profiles.Count == 0;
    }

    async Task EditAsync(VpnProfile? p)
    {
        var copy = new VpnProfile();
        if (p != null) copy.CopyFrom(p);
        else copy.Kind = VpnKind.FortiClient;

        var dlg = new ProfileEditorWindow(copy, p == null);
        var res = await dlg.ShowDialog<ProfileEditorWindow.Result?>(this);
        if (res == null) return;

        if (p == null) { _m.Profiles.Add(copy); p = copy; }
        else p.CopyFrom(copy);

        try
        {
            if (res.Password != null)
            {
                if (res.Password.Length == 0) await Keychain.DeleteAsync(p.Id);
                else await Keychain.SaveAsync(p.Id, res.Password);
                p.HasPassword = res.Password.Length > 0;
            }
        }
        catch (Exception ex) { await MessageWindow.ShowAsync(this, "Åifre", ex.Message); }
        _m.Save();
        Rebuild();
        await _m.RefreshAsync();
    }

    async Task DeleteAsync(VpnProfile p)
    {
        if (!await ConfirmWindow.AskAsync(this, "BaÄŸlantÄ±yÄ± sil", $"\"{p.DisplayName}\" silinsin mi? KayÄ±tlÄ± ÅŸifresi de silinir.", "Sil"))
            return;
        if (p.IsConnected) await _m.DisconnectAsync(p);
        try { await Keychain.DeleteAsync(p.Id); } catch { }
        _m.Profiles.Remove(p);
        _m.Save();
    }

    async Task DiscoverAsync()
    {
        var found = await _m.DiscoverAsync();
        if (found.Count == 0)
        {
            await MessageWindow.ShowAsync(this, "Mac'teki VPN'ler",
                "Listede olmayan bir VPN bulunamadÄ±.\n\nmacOS'un kendi VPN'leri Sistem AyarlarÄ± â€º VPN'de, WireGuard tÃ¼nelleri WireGuard uygulamasÄ±nda tanÄ±mlÄ± olmalÄ±.");
            return;
        }
        foreach (var p in found) _m.Profiles.Add(p);
        _m.Save();
        _status.Text = $"{found.Count} VPN eklendi: " + string.Join(", ", found.Select(f => f.Target));
        await _m.RefreshAsync();
    }

    /// <summary>Listedeki bir satÄ±r (profilin deÄŸiÅŸikliklerini izler).</summary>
    sealed class Row
    {
        readonly MainWindow _w;
        readonly VpnProfile _p;
        readonly TextBlock _name = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock _sub = new() { FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock _state = new() { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        readonly Ellipse _dot = new() { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
        readonly Button _action = new() { MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public Border View { get; }

        public Row(MainWindow w, VpnProfile p)
        {
            _w = w;
            _p = p;
            _action.Click += async (_, _) => await _w._m.ToggleAsync(_p);

            var more = new Button { Content = "â‹¯", Width = 36, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
            more.Click += (_, _) => Menu().Open(more);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _sub, _state } };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 12 };
            grid.Children.Add(_dot);
            Grid.SetColumn(text, 1); grid.Children.Add(text);
            Grid.SetColumn(_action, 2); grid.Children.Add(_action);
            Grid.SetColumn(more, 3); grid.Children.Add(more);

            View = new Border
            {
                Child = grid,
                Padding = new Thickness(14, 10),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                Background = new SolidColorBrush(Color.FromArgb(14, 128, 128, 128)),
            };
            _p.PropertyChanged += OnChanged;
            Update();
        }

        public void Detach() => _p.PropertyChanged -= OnChanged;

        void OnChanged(object? s, PropertyChangedEventArgs e) => Dispatcher.UIThread.Post(Update);

        void Update()
        {
            _name.Text = (_p.IsFavorite ? "â˜… " : "") + _p.DisplayName;
            _sub.Text = MacVpnManager.LabelOf(_p.Kind) + (_p.Kind == VpnKind.FortiClient
                ? (_p.Gateway.Length > 0 ? "  Â·  " + _p.Gateway : "")
                : (_p.Target.Length > 0 ? "  Â·  " + _p.Target : ""));
            _state.Text = _p.StateText;
            _dot.Fill = _p.IsBusy ? Brushes.Orange
                : _p.IsConnected ? new SolidColorBrush(Color.FromRgb(46, 160, 67))
                : new SolidColorBrush(Color.FromArgb(110, 128, 128, 128));
            _action.Content = _p.ActionText;
            _action.Classes.Set("accent", !_p.IsConnected && !_p.IsBusy);
            _action.IsEnabled = MacVpnManager.Supported(_p.Kind);
        }

        ContextMenu Menu()
        {
            var edit = new MenuItem { Header = "DÃ¼zenle" };
            edit.Click += async (_, _) => await _w.EditAsync(_p);
            var fav = new MenuItem { Header = _p.IsFavorite ? "Favorilerden Ã§Ä±kar" : "Favorilere ekle" };
            fav.Click += (_, _) => { _p.IsFavorite = !_p.IsFavorite; _w._m.Save(); _w.Rebuild(); };
            var del = new MenuItem { Header = "Sil" };
            del.Click += async (_, _) => await _w.DeleteAsync(_p);
            var items = new List<object> { edit, fav, new Separator(), del };
            if (_p.HasNote) items.Insert(0, new MenuItem { Header = "Not: " + _p.Note.Trim().Split('\n')[0], IsEnabled = false });
            return new ContextMenu { ItemsSource = items };
        }
    }
}

/// <summary>Evet / hayÄ±r sorusu</summary>
public sealed class ConfirmWindow : Window
{
    bool _ok;

    ConfirmWindow(string title, string text, string yes)
    {
        Title = title;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var ok = Ui.Accent(yes);
        ok.Click += (_, _) => { _ok = true; Close(); };
        var cancel = Ui.Plain("VazgeÃ§");
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        cancel.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(22, 18),
            Children =
            {
                new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) },
                Ui.Buttons(ok, cancel),
            },
        };
    }

    public static async Task<bool> AskAsync(Window owner, string title, string text, string yes)
    {
        var w = new ConfirmWindow(title, text, yes);
        await w.ShowDialog(owner);
        return w._ok;
    }
}
