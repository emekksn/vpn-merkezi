using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VpnMerkezi.Models;
using VpnMerkezi.Services;

namespace VpnMerkezi;

public partial class MainWindow : Window
{
    readonly VpnManager _m;
    bool _trayHintShown;

    public bool AllowClose { get; set; }

    public MainWindow(VpnManager manager)
    {
        InitializeComponent();
        _m = manager;
        Icon = IconFactory.ToImageSource(IconFactory.Get(true));

        ProfileList.ItemsSource = _m.Profiles;
        _m.Profiles.CollectionChanged += (_, _) => UpdateSummary();
        _m.Refreshed += UpdateSummary;
        _m.Info += (p, msg) => SetStatus($"{p.Name}: {msg}");
        _m.Error += (p, msg) =>
        {
            SetStatus($"{p.Name}: hata");
            MessageBox.Show(IsVisible ? this : null!, msg, p.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        var updates = ((App)Application.Current).Updates;
        VersionText.Text = $"v{updates.CurrentVersion}";
        CreditText.Text = $"·  © {AppInfo.CopyrightYear} {AppInfo.Author}";
        updates.StateChanged += () => Dispatcher.Invoke(ShowUpdateState);
        ShowUpdateState();
        UpdateSummary();
    }

    IntPtr Hwnd => IsVisible ? new WindowInteropHelper(this).Handle : IntPtr.Zero;

    static VpnProfile? ProfileOf(object sender) => (sender as FrameworkElement)?.DataContext as VpnProfile;

    System.Windows.Threading.DispatcherTimer? _statusTimer;

    /// <summary>Alttaki mesaj şeridini gösterir: bilgi (mavi), başarı (yeşil) ya da uyarı (turuncu).</summary>
    void SetStatus(string text)
    {
        string t = text.ToLowerInvariant();
        bool working = text.EndsWith("…");
        bool warn = t.Contains("hata") || t.Contains("denetlenemedi") || t.Contains("güncelleyemiyor") || t.Contains("başarısız");
        bool ok = !warn && (t.Contains("eklendi") || t.Contains("güncel") || t.Contains("hazır") || t.Contains("bağlandı"));
        (Color c, string icon) = warn ? (Color.FromRgb(0xEA, 0x58, 0x0C), "")
                                : ok ? (Color.FromRgb(0x16, 0xA3, 0x4A), "")
                                : working ? (Color.FromRgb(0x0E, 0xA5, 0xE9), "")
                                : (Color.FromRgb(0x0E, 0xA5, 0xE9), "");
        StatusBar.Background = new SolidColorBrush(Color.FromArgb(0x18, c.R, c.G, c.B));
        StatusBar.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, c.R, c.G, c.B));
        StatusIcon.Foreground = new SolidColorBrush(c);
        StatusIcon.Text = icon;
        StatusText.Text = text;
        StatusBar.Visibility = Visibility.Visible;

        // Süren işlemler açık kalır; sonuç mesajları okunacak kadar kalıp kaybolur (uyarılar daha uzun)
        _statusTimer?.Stop();
        if (working) return;
        _statusTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(warn ? 15 : 8) };
        _statusTimer.Tick += (_, _) => { _statusTimer!.Stop(); StatusBar.Visibility = Visibility.Collapsed; };
        _statusTimer.Start();
    }

    void StatusClose_Click(object sender, RoutedEventArgs e)
    {
        _statusTimer?.Stop();
        StatusBar.Visibility = Visibility.Collapsed;
    }

    void Settings_Click(object sender, RoutedEventArgs e) =>
        new SettingsWindow(_m) { Owner = this }.ShowDialog();

    /// <summary>Yeni sürüm indirildiğinde başlığın altında yeşil şerit gösterir.</summary>
    public void ShowUpdateBanner(string version, string? notes)
    {
        UpdateTitle.Text = $"Yeni sürüm hazır: {version}";
        string firstLine = (notes ?? "").Split('\n').Select(l => l.Trim().TrimStart('#', '-', '*', ' '))
            .FirstOrDefault(l => l.Length > 0) ?? "";
        UpdateNotes.Text = firstLine.Length > 0 ? firstLine : "Kurmak için uygulamayı yeniden başlatın.";
        UpdateBanner.ToolTip = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        UpdateBanner.Visibility = Visibility.Visible;
    }

    void RestartUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_m.Profiles.Any(p => p.State == VpnState.Connected) &&
            MessageBox.Show(this, "Uygulama birkaç saniyeliğine kapanıp açılacak. VPN bağlantılarınız bundan etkilenmez.\n\nŞimdi güncellensin mi?",
                "Güncelleme", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        ((App)Application.Current).RestartToUpdate();
    }

    void UpdateSummary()
    {
        EmptyPanel.Visibility = _m.Profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var on = _m.Profiles.Where(p => p.State == VpnState.Connected).Select(p => p.Name).ToList();
        SummaryText.Text = on.Count switch
        {
            0 => $"{_m.Profiles.Count} bağlantı  ·  şu an bağlı değilsiniz",
            _ => $"{_m.Profiles.Count} bağlantı  ·  bağlı: {string.Join(", ", on)}",
        };
        bool connected = on.Count > 0;
        var logo = new SolidColorBrush(connected ? Color.FromRgb(22, 163, 74) : Color.FromRgb(100, 116, 139));
        LogoShield.Fill = logo;
        LogoCore.Fill = logo;
    }

    // ---------- Kart işlemleri ----------

    async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is { } p) await _m.ToggleAsync(p, Hwnd);
    }

    async void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && ProfileOf(sender) is { } p) await _m.ToggleAsync(p, Hwnd);
    }

    void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } b)
        {
            menu.PlacementTarget = b;
            menu.DataContext = b.DataContext;
            menu.IsOpen = true;
        }
    }

    async void CopyPassword_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is not { } p) return;
        var (ok, pwd) = await _m.GetPasswordAsync(p, Hwnd);
        if (!ok || string.IsNullOrEmpty(pwd)) return;
        SecureClipboard.Copy(pwd, _m.Settings.ClipboardSeconds);
        SetStatus($"{p.Name}: şifre panoya kopyalandı, {_m.Settings.ClipboardSeconds} sn sonra silinecek.");
    }

    void CopyUser_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is not { } p) return;
        if (string.IsNullOrEmpty(p.Username)) { SetStatus($"{p.Name}: kullanıcı adı kayıtlı değil."); return; }
        Clipboard.SetText(p.Username);
        SetStatus($"{p.Name}: kullanıcı adı kopyalandı.");
    }

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is not { } p) return;
        var copy = p.Clone();
        if (new ProfileEditorWindow(copy, isNew: false) { Owner = this }.ShowDialog() != true) return;
        p.CopyFrom(copy);
        p.HasPassword = CredentialStore.Has(p.Id);
        p.State = VpnState.Unknown;
        _m.Save();
        _ = _m.RefreshAsync();
        SetStatus($"{p.Name} kaydedildi.");
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is not { } p) return;
        if (MessageBox.Show(this, $"\"{p.Name}\" listeden silinsin mi?\n\nKayıtlı şifresi de silinir. VPN programının kendisine dokunulmaz.",
                "Bağlantıyı sil", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        CredentialStore.Delete(p.Id);
        _m.Profiles.Remove(p);
        _m.Save();
        SetStatus($"{p.Name} silindi.");
    }

    // ---------- Üst düğmeler ----------

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var p = new VpnProfile { Kind = VpnKind.Sophos };
        if (new ProfileEditorWindow(p, isNew: true) { Owner = this }.ShowDialog() != true) return;
        p.HasPassword = CredentialStore.Has(p.Id);
        _m.Profiles.Add(p);
        _m.Save();
        _ = _m.RefreshAsync();
        SetStatus($"{p.Name} eklendi.");
    }

    async void Discover_Click(object sender, RoutedEventArgs e)
    {
        SetStatus("Bilgisayardaki VPN programları aranıyor…");
        var found = await Discovery.FindNewAsync(_m.Profiles.ToList(), () =>
            MessageBox.Show(this,
                "WireGuard kurulu, ancak tünellerinizin listesini yalnızca yönetici görebiliyor.\n\n" +
                "Tünel adlarını okumak için bir kez yönetici izni istenecek. Tünellerinizin içeriğine dokunulmaz.\n\nDevam edilsin mi?",
                "WireGuard tünelleri", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
        foreach (var p in found) _m.Profiles.Add(p);
        // Müşteri müşteri FortiClient satırları geldiyse, bilgi girilmemiş eski genel "FortiClient VPN" satırı gereksiz
        if (_m.Profiles.Any(p => p.Kind == VpnKind.FortiClient && p.Target.Length > 0))
            foreach (var g in _m.Profiles.Where(p => p.Kind == VpnKind.FortiClient && p.Target.Length == 0 &&
                                                     p.Username.Length == 0 && !p.IsBusy).ToList())
                _m.Profiles.Remove(g);
        if (found.Count > 0) _m.Save();
        await _m.RefreshAsync();
        SetStatus(found.Count == 0
            ? "Yeni VPN bulunamadı, listeniz güncel."
            : $"{found.Count} bağlantı eklendi: {string.Join(", ", found.Select(f => f.Name))}. " +
              "Şifre eklemek için satırdaki ⋯ düğmesinden Düzenle'yi seçin.");
    }

    async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        if (app.Updates.PendingVersion != null) { ShowUpdateBanner(app.Updates.PendingVersion, app.Updates.PendingNotes); return; }
        SetStatus("Güncellemeler denetleniyor…");
        string msg = await app.Updates.CheckAsync();
        // Güncel ise alt satırdaki "Güncel" yeterli; diğer durumlarda açıklamayı göster
        SetStatus(msg);
    }

    /// <summary>Alt satırda sürümün yanındaki kısa durum: Güncel / Yeni sürüm / denetleniyor…</summary>
    void ShowUpdateState()
    {
        var u = ((App)Application.Current).Updates;
        var green = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        (string text, Brush? brush, string tip) = u.State switch
        {
            UpdateState.Checking => ("denetleniyor…", null, "Güncellemeler denetleniyor"),
            UpdateState.UpToDate => ("✓ Güncel", green, "Uygulamanız güncel"),
            UpdateState.Ready => ($"↑ {u.PendingVersion} hazır", green, "Yeni sürüm indirildi"),
            UpdateState.Failed => ("denetlenemedi", null, "İnternet bağlantınızı kontrol edip tekrar deneyin"),
            _ => ("", null, "Güncellemeleri denetle"),
        };
        UpdateStateText.Text = text;
        UpdateStateText.ToolTip = tip;
        if (brush != null) UpdateStateText.Foreground = brush; else UpdateStateText.ClearValue(TextBlock.ForegroundProperty);
        UpdateStateText.Opacity = brush != null ? 1 : 0.55;
        UpdateCheckBtn.IsEnabled = u.State != UpdateState.Checking;
    }

    // ---------- Pencere kapanınca tepsiye ----------

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                ((App)Application.Current).TrayNotify("VPN Merkezi arka planda çalışıyor",
                    "Bağlantılarınıza sağ alttaki tepsi simgesinden ulaşabilirsiniz.");
            }
        }
        base.OnClosing(e);
    }
}
