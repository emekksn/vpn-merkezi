using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using VpnMerkezi.Mac.Connectors;
using VpnMerkezi.Mac.Platform;
using VpnMerkezi.Models;

namespace VpnMerkezi.Mac.Views;

/// <summary>Bağlantı ekle / düzenle. Alanlar kayar, Kaydet / İptal hep altta görünür.</summary>
public sealed class ProfileEditorWindow : Window
{
    /// <summary>Password: null → şifreye dokunma; "" → sil; diğer → kaydet.</summary>
    public sealed record Result(string? Password);

    static readonly VpnKind[] Kinds = { VpnKind.FortiClient, VpnKind.WindowsBuiltIn, VpnKind.WireGuard };

    readonly VpnProfile _p;
    readonly ComboBox _kind = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox _name = new();
    readonly TextBox _gateway = new() { Watermark = "vpn.sirket.com:443" };
    readonly ComboBox _service = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox _user = new();
    readonly TextBox _pass = new() { PasswordChar = '•' };
    readonly CheckBox _showPass = new() { Content = "Göster", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    readonly StackPanel _forti = new();
    readonly StackPanel _system = new();
    readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 10, 0, 0) };
    readonly string _origGateway;
    string? _loadedPassword;
    bool _passwordTouched;

    public ProfileEditorWindow(VpnProfile p, bool isNew)
    {
        _p = p;
        _origGateway = p.Gateway;
        Title = isNew ? "Bağlantı ekle" : "Bağlantıyı düzenle";
        Width = 460;
        Height = 600;
        MinWidth = 380;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _kind.ItemsSource = Kinds.Select(MacVpnManager.LabelOf).ToList();
        _kind.SelectedIndex = Math.Max(0, Array.IndexOf(Kinds, p.Kind));
        _kind.SelectionChanged += (_, _) => UpdateKind();

        _name.Text = p.Name;
        _gateway.Text = p.Gateway;
        _user.Text = p.Username;
        _note.Text = p.Note;
        _showPass.IsCheckedChanged += (_, _) => _pass.PasswordChar = _showPass.IsChecked == true ? '\0' : '•';
        _pass.TextChanged += (_, _) => { if (_pass.Text != _loadedPassword) _passwordTouched = true; };

        _forti.Children.Add(Ui.Label("Sunucu adresi"));
        _forti.Children.Add(_gateway);
        _forti.Children.Add(Ui.Hint("FortiClient'taki \"Uzak Ağ Geçidi\" (ve varsa bağlantı noktası). Bağlantı OpenConnect ile kurulur; " +
            (OpenConnectConnector.Exe == null ? "OpenConnect bu Mac'te kurulu değil — Terminal'de:  brew install openconnect" : "OpenConnect kurulu.")));

        _system.Children.Add(Ui.Label("macOS'taki VPN"));
        _system.Children.Add(_service);
        _system.Children.Add(Ui.Hint("Sistem Ayarları › VPN'de tanımlı bağlantı. Kullanıcı adı ve şifre macOS'un kendi VPN ayarlarında saklanır."));

        var passRow = new DockPanel();
        DockPanel.SetDock(_showPass, Dock.Right);
        passRow.Children.Add(_showPass);
        passRow.Children.Add(_pass);

        var fields = new StackPanel { Margin = new Thickness(22, 14, 22, 8) };
        fields.Children.Add(Ui.Label("Tür"));
        fields.Children.Add(_kind);
        fields.Children.Add(Ui.Label("Ad"));
        fields.Children.Add(_name);
        fields.Children.Add(_forti);
        fields.Children.Add(_system);
        var cred = new StackPanel();
        cred.Children.Add(Ui.Label("Kullanıcı adı"));
        cred.Children.Add(_user);
        cred.Children.Add(Ui.Label("Şifre"));
        cred.Children.Add(passRow);
        cred.Children.Add(Ui.Hint("Şifre Mac'in Anahtar Zinciri'nde saklanır."));
        fields.Children.Add(cred);
        fields.Children.Add(Ui.Label("Not"));
        fields.Children.Add(_note);
        fields.Children.Add(_error);
        _credPanel = cred;

        var save = Ui.Accent("Kaydet");
        save.IsDefault = true;
        save.Click += async (_, _) => await SaveAsync();
        var cancel = Ui.Plain("İptal");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close(null);
        var bar = Ui.Buttons(save, cancel);
        bar.Margin = new Thickness(22, 10, 22, 16);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(new ScrollViewer { Content = fields });
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);
        Content = root;

        Opened += async (_, _) =>
        {
            // Ekrana sığdır
            var screen = Screens.ScreenFromWindow(this);
            if (screen != null)
            {
                double max = screen.WorkingArea.Height / screen.Scaling - 40;
                if (Height > max) Height = max;
            }
            await LoadAsync();
        };
        UpdateKind();
    }

    readonly StackPanel _credPanel;

    VpnKind SelectedKind => Kinds[Math.Max(0, _kind.SelectedIndex)];

    void UpdateKind()
    {
        bool forti = SelectedKind == VpnKind.FortiClient;
        _forti.IsVisible = forti;
        _system.IsVisible = !forti;
        _credPanel.IsVisible = forti;
    }

    async Task LoadAsync()
    {
        var services = await SystemVpnConnector.ListAsync(fresh: true);
        var names = services.Select(s => s.Name).ToList();
        if (_p.Target.Length > 0 && !names.Contains(_p.Target)) names.Insert(0, _p.Target);
        _service.ItemsSource = names;
        _service.SelectedItem = _p.Target.Length > 0 ? _p.Target : names.FirstOrDefault();
        if (names.Count == 0) _service.PlaceholderText = "macOS'ta tanımlı VPN bulunamadı";

        if (_p.HasPassword)
        {
            try
            {
                _loadedPassword = await Keychain.ReadAsync(_p.Id);
                _pass.Text = _loadedPassword;
            }
            catch { }
        }
        _passwordTouched = false;
    }

    async Task SaveAsync()
    {
        var kind = SelectedKind;
        string name = (_name.Text ?? "").Trim();
        string gw = (_gateway.Text ?? "").Trim();
        string target = _service.SelectedItem as string ?? "";

        string? err = null;
        if (kind == VpnKind.FortiClient && gw.Length == 0) err = "Sunucu adresini yazın.";
        else if (kind != VpnKind.FortiClient && target.Length == 0) err = "macOS'taki VPN'i seçin.";
        if (err != null) { _error.Text = err; _error.IsVisible = true; return; }

        _p.Kind = kind;
        _p.FortiMethod = "OpenConnect";
        if (kind == VpnKind.FortiClient)
        {
            _p.Gateway = gw;
            if (!string.Equals(gw, _origGateway, StringComparison.OrdinalIgnoreCase)) _p.ServerCert = "";
            _p.Username = (_user.Text ?? "").Trim();
            if (string.IsNullOrEmpty(_p.Target)) _p.Target = gw;
        }
        else _p.Target = target;
        _p.Name = name.Length > 0 ? name : (kind == VpnKind.FortiClient ? gw : target);
        _p.Note = _note.Text ?? "";

        string? pwd = kind == VpnKind.FortiClient && _passwordTouched ? (_pass.Text ?? "") : null;
        await Task.CompletedTask;
        Close(new Result(pwd));
    }
}
