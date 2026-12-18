using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

        GroupList.ItemsSource = _groups;
        RebuildGroups();
        _m.Profiles.CollectionChanged += (_, _) => { RebuildGroups(); UpdateSummary(); };
        _m.Refreshed += () => { RebuildGroups(); UpdateSummary(); };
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

    // ---------- Türe göre açılıp kapanan gruplar ----------

    readonly ObservableCollection<ProfileGroup> _groups = new();

    enum Tab { All, Favorites, Connected }
    Tab _tab = Tab.All;

    static bool On(VpnProfile p) => p.State == VpnState.Connected;

    /// <summary>
    /// Seçili sekmeye göre kartları kurar.
    /// Tümü: VPN türüne göre kartlar; bağlı VPN'in kartı ve satırı en üstte. Kartın açık/kapalı durumu hatırlanır;
    /// ilk kez görülen kart az bağlantısı varsa (≤ 4) açık, kalabalıksa kapalı başlar.
    /// Favoriler / Bağlı: tek kart.
    /// </summary>
    void RebuildGroups()
    {
        var byName = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<VpnProfile> Sort(IEnumerable<VpnProfile> ps) =>
            ps.OrderByDescending(On).ThenBy(p => p.DisplayName, byName);

        var want = new List<(string Key, Func<ProfileGroup> Make, List<VpnProfile> Items)>();
        switch (_tab)
        {
            case Tab.All:
                foreach (var kind in _m.Profiles.Select(p => p.Kind).Distinct()
                             .OrderByDescending(k => _m.Profiles.Any(p => p.Kind == k && On(p))).ThenBy(k => (int)k))
                {
                    var items = Sort(_m.Profiles.Where(p => p.Kind == kind)).ToList();
                    want.Add((kind.ToString(), () =>
                    {
                        bool open = _m.Settings.Groups.TryGetValue(kind.ToString(), out var saved) ? saved : items.Count <= 4;
                        return new ProfileGroup(kind, open);
                    }, items));
                }
                break;
            case Tab.Favorites:
                want.Add(("★", () => new ProfileGroup("★", "Favoriler", "★", "#D97706"),
                          Sort(_m.Profiles.Where(p => p.IsFavorite)).ToList()));
                break;
            case Tab.Connected:
                want.Add(("●", () => new ProfileGroup("●", "Şu an bağlı", "✓", "#16A34A"),
                          Sort(_m.Profiles.Where(On)).ToList()));
                break;
        }
        want.RemoveAll(w => w.Items.Count == 0);

        foreach (var g in _groups.Where(g => want.All(w => w.Key != g.Key)).ToList()) _groups.Remove(g);
        for (int i = 0; i < want.Count; i++)
        {
            var (key, make, items) = want[i];
            var g = _groups.FirstOrDefault(x => x.Key == key);
            if (g == null) _groups.Insert(i, g = make());
            else if (_groups.IndexOf(g) != i) _groups.Move(_groups.IndexOf(g), i);
            if (!g.Items.SequenceEqual(items))
            {
                g.Items.Clear();
                foreach (var p in items) g.Items.Add(p);
            }
        }

        // Sekme başlıkları ve boş sekme açıklaması
        int favs = _m.Profiles.Count(p => p.IsFavorite), on = _m.Profiles.Count(On);
        TabFavorites.Content = favs > 0 ? $"★  Favoriler ({favs})" : "★  Favoriler";
        TabConnected.Content = on > 0 ? $"●  Bağlı ({on})" : "●  Bağlı";
        TabEmptyText.Text = _tab switch
        {
            Tab.Favorites when favs == 0 => "Henüz favori yok. Sık kullandığınız bağlantının satırındaki ☆ yıldıza basın.",
            Tab.Connected when on == 0 => "Şu an bağlı bir VPN yok.",
            _ => "",
        };
        TabEmptyText.Visibility = TabEmptyText.Text.Length > 0 && _m.Profiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (GroupList == null) return; // pencere kurulurken
        _tab = sender == TabFavorites ? Tab.Favorites : sender == TabConnected ? Tab.Connected : Tab.All;
        _groups.Clear(); // sekme değişince kartlar baştan kurulsun
        RebuildGroups();
    }

    void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is not { } p) return;
        p.IsFavorite = !p.IsFavorite;
        _m.Save();
        RebuildGroups();
    }

    void GroupHeader_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ProfileGroup g) return;
        g.IsExpanded = !g.IsExpanded;
        if (_tab != Tab.All) return; // tek kartlı sekmelerde hatırlamaya gerek yok
        _m.Settings.Groups[g.Key] = g.IsExpanded;
        _m.SaveSettings();
    }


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

    void RestartUpdate_Click(object sender, RoutedEventArgs e) => ShowUpdateNotes();

    /// <summary>Güncelleme notlarını açılır pencerede gösterir; "Yeniden başlat ve kur" seçilirse kurar.</summary>
    public void ShowUpdateNotes()
    {
        var app = (App)Application.Current;
        if (app.Updates.PendingVersion == null) return;
        if (OwnedWindows.OfType<UpdateNotesWindow>().Any()) return; // zaten açık
        var w = new UpdateNotesWindow(app.Updates.PendingVersion, app.Updates.PendingNotes);
        if (IsVisible) w.Owner = this; else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        if (w.InstallNow) app.RestartToUpdate();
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

    void CopyNote_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is not { HasNote: true } p) return;
        Clipboard.SetText(p.Note);
        SetStatus($"{p.DisplayName}: not kopyalandı.");
    }

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileOf(sender) is not { } p) return;
        var copy = p.Clone();
        if (new ProfileEditorWindow(copy, isNew: false) { Owner = this }.ShowDialog() != true) return;
        p.CopyFrom(copy);
        RebuildGroups(); // tür ya da ad değişmiş olabilir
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
        if (app.Updates.PendingVersion != null) { ShowUpdateBanner(app.Updates.PendingVersion, app.Updates.PendingNotes); ShowUpdateNotes(); return; }
        SetStatus("Güncellemeler denetleniyor…");
        string msg = await app.Updates.CheckAsync();
        // Güncel ise alt satırdaki "Güncel" yeterli; diğer durumlarda açıklamayı göster
        SetStatus(msg);
    }

    /// <summary>Durum yazısına tıklama: güncelleme hazırsa kurma bandını aç, değilse yeniden denetle.</summary>
    void UpdateState_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => CheckUpdate_Click(sender, e);

    /// <summary>Alt satırda sürümün yanındaki kısa durum: Güncel / Yeni sürüm / denetleniyor…</summary>
    void ShowUpdateState()
    {
        var u = ((App)Application.Current).Updates;
        var green = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        var amber = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
        (string text, Brush? brush, string tip) = u.State switch
        {
            UpdateState.UpToDate => ("✓ Güncel", green, "Uygulamanız güncel"),
            UpdateState.Ready => ("↑ Güncelleme mevcut", amber, $"Sürüm {u.PendingVersion} indirildi. Kurmak için tıklayın."),
            UpdateState.Failed => ("Denetlenemedi", null, "İnternet bağlantınızı kontrol edip yenile simgesine basın"),
            UpdateState.NotInstalled => ("Test kopyası", null, "Bu kopya kurulum dosyasıyla kurulmadığı için kendini güncelleyemez"),
            _ => ("Denetleniyor…", null, "Güncellemeler denetleniyor"),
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
