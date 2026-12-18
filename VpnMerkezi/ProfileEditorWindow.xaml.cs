using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using VpnMerkezi.Connectors;
using VpnMerkezi.Models;
using VpnMerkezi.Services;

namespace VpnMerkezi;

public partial class ProfileEditorWindow : Window
{
    readonly VpnProfile _p;
    readonly bool _hadPassword;
    bool _ready;

    public ProfileEditorWindow(VpnProfile profile, bool isNew)
    {
        InitializeComponent();
        _p = profile;
        _hadPassword = !isNew && CredentialStore.Has(profile.Id);

        HeaderText.Text = isNew ? "Yeni bağlantı" : "Bağlantıyı düzenle";
        Title = HeaderText.Text;

        KindBox.ItemsSource = Enum.GetValues<VpnKind>()
            .OrderBy(k => k == VpnKind.Custom) // "Diğer program" en sonda
            .Select(k => new KeyValuePair<VpnKind, string>(k, VpnProfile.LabelOf(k))).ToList();
        KindBox.SelectedValue = profile.Kind;

        NameBox.Text = profile.Name;
        TargetBox.Text = profile.Target;
        ExeBox.Text = profile.ExePath;
        ArgsBox.Text = profile.Arguments;
        UserBox.Text = profile.Username;
        AutoFillBox.IsChecked = profile.AutoFill;
        AutoSubmitBox.IsChecked = profile.AutoSubmit;
        NoteBox.Text = profile.Note;

        PwdHint.Text = _hadPassword
            ? "Şifre kayıtlı. Değiştirmek istemiyorsanız boş bırakın."
            : "Şifre, Windows Kimlik Bilgisi Yöneticisi'nde şifrelenmiş olarak saklanır.";
        DeletePwdBox.Visibility = _hadPassword ? Visibility.Visible : Visibility.Collapsed;

        _ready = true;
        ApplyKind();
        Loaded += (_, _) => NameBox.Focus();
    }

    VpnKind Kind => KindBox.SelectedValue is VpnKind k ? k : VpnKind.Custom;

    void Kind_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_ready) ApplyKind();
    }

    async void ApplyKind()
    {
        var k = Kind;
        static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;

        CredPanel.Visibility = V(k is not (VpnKind.WireGuard or VpnKind.OpenVpn));
        FillPanel.Visibility = V(k is VpnKind.FortiClient or VpnKind.GlobalProtect or VpnKind.Custom);
        ExePanel.Visibility = V(k == VpnKind.Custom);
        BrowseTargetBtn.Visibility = V(k == VpnKind.WireGuard);

        (TargetLabel.Text, TargetHint.Text) = k switch
        {
            VpnKind.WireGuard => ("Tünel adı veya .conf dosyası",
                "WireGuard uygulamasında görünen tünel adını yazın ya da bir .conf dosyası seçin. " +
                "Bağlanırken Windows yönetici izni (UAC) ister."),
            VpnKind.Sophos => ("Sophos Connect bağlantısı",
                "Listeden seçin. Kullanıcı adı ve şifre kaydedilirse bağlantı tamamen otomatik kurulur."),
            VpnKind.FortiClient => ("Bağlantı adı (not amaçlı)",
                "FortiClient komut satırından yönetilemiyor: program açılır, bilgiler otomatik doldurulur ya da şifre panoya kopyalanır."),
            VpnKind.GlobalProtect => ("Portal adresi (not amaçlı)",
                "GlobalProtect açılır, bilgiler otomatik doldurulur ya da şifre panoya kopyalanır. SSO/MFA onayını yine siz verirsiniz."),
            VpnKind.BigIp => ("Sunucu adresi",
                "Örn. vpn.ornek.com. Kullanıcı adı ve şifre kaydedilirse F5'in kendi aracıyla otomatik bağlanılır; " +
                "ek doğrulama (MFA) istenirse F5 penceresi açılır."),
            VpnKind.OpenVpn => ("OpenVPN profili",
                "OpenVPN GUI'deki profil adı (.ovpn dosyasının adı). Kullanıcı adı / şifreyi OpenVPN kendi penceresinde sorar; " +
                "orada \"şifreyi kaydet\" seçerseniz sonraki bağlantılar tek tıkla olur."),
            VpnKind.WindowsBuiltIn => ("Windows VPN bağlantısının adı",
                "Ayarlar > Ağ ve İnternet > VPN'deki adı. Kullanıcı adı boşsa Windows'un kayıtlı bilgileri kullanılır."),
            _ => ("Durum için ağ bağdaştırıcısı (isteğe bağlı)",
                "Bağlıyken görünen ağ bağdaştırıcısının adı ya da açıklamasından bir parça. Boş bırakılırsa durum gösterilmez."),
        };

        string current = TargetBox.Text;
        List<string> suggestions = k switch
        {
            VpnKind.Sophos => await SophosConnector.ListConnectionsAsync(),
            VpnKind.WireGuard => Discovery.WireGuardTunnels(),
            VpnKind.BigIp => BigIpConnector.ListHosts(),
            VpnKind.WindowsBuiltIn => WindowsVpnConnector.ListEntries(),
            VpnKind.OpenVpn => OpenVpnConnector.ListConfigs(),
            _ => new List<string>(),
        };
        if (k != Kind) return; // bu arada tür değişti
        TargetBox.ItemsSource = suggestions;
        TargetBox.Text = current;
    }

    void BrowseTarget_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "WireGuard yapılandırması (*.conf)|*.conf|Tüm dosyalar|*.*" };
        if (dlg.ShowDialog(this) == true) TargetBox.Text = dlg.FileName;
    }

    void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Programlar (*.exe)|*.exe|Tüm dosyalar|*.*" };
        if (dlg.ShowDialog(this) == true) ExeBox.Text = dlg.FileName;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var k = Kind;
        string target = TargetBox.Text.Trim();

        if (k is VpnKind.WireGuard or VpnKind.Sophos or VpnKind.BigIp or VpnKind.WindowsBuiltIn or VpnKind.OpenVpn && target.Length == 0)
        {
            MessageBox.Show(this, $"Lütfen '{TargetLabel.Text}' alanını doldurun.", Title);
            return;
        }
        if (k == VpnKind.Custom && ExeBox.Text.Trim().Length == 0)
        {
            MessageBox.Show(this, "Lütfen açılacak programı seçin.", Title);
            return;
        }

        string name = NameBox.Text.Trim();
        if (name.Length == 0) name = target.Length > 0 ? target : VpnProfile.LabelOf(k);

        _p.Name = name;
        _p.Kind = k;
        _p.Target = target;
        _p.ExePath = ExeBox.Text.Trim();
        _p.Arguments = ArgsBox.Text.Trim();
        _p.Username = k == VpnKind.WireGuard ? "" : UserBox.Text.Trim();
        _p.AutoFill = AutoFillBox.IsChecked == true;
        _p.AutoSubmit = AutoSubmitBox.IsChecked == true;
        _p.Note = NoteBox.Text.Trim();

        try
        {
            if (k == VpnKind.WireGuard || DeletePwdBox.IsChecked == true)
                CredentialStore.Delete(_p.Id);
            else if (PwdBox.Password.Length > 0)
                CredentialStore.Save(_p.Id, _p.Username, PwdBox.Password);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally { PwdBox.Clear(); }

        DialogResult = true;
    }
}
