using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using VpnMerkezi.Services;

namespace VpnMerkezi;

public static class AppInfo
{
    public const string Author = "Emek Kişin";
    public const int CopyrightYear = 2026;
    /// <summary>Güncellemelerin yayınlandığı herkese açık GitHub deposu.</summary>
    public const string RepoUrl = "https://github.com/emekksn/vpn-merkezi";
}

public partial class SettingsWindow : Window
{
    readonly VpnManager _m;
    bool _loading;

    public SettingsWindow(VpnManager manager)
    {
        InitializeComponent();
        _m = manager;

        _loading = true;
        var s = _m.Settings;
        HelloBox.IsChecked = s.RequireHello;
        ExclusiveBox.IsChecked = s.ExclusiveConnect;
        NotifyBox.IsChecked = s.Notifications;
        AutoStartBox.IsChecked = AutoStart.IsEnabled;
        ClipBox.SelectedItem = ClipBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == s.ClipboardSeconds.ToString()) ?? ClipBox.Items[1];
        var themeButtons = ThemePanel.Children.OfType<RadioButton>().ToList();
        (themeButtons.FirstOrDefault(b => (string)b.Tag == s.Theme) ?? themeButtons[0]).IsChecked = true;
        _loading = false;

        var updates = ((App)Application.Current).Updates;
        AboutTitle.Text = $"VPN Merkezi {updates.CurrentVersion}";
        if (updates.PendingVersion != null)
        {
            UpdateStatus.Text = $"Sürüm {updates.PendingVersion} indirildi.";
            UpdateBtn.Content = "Yeniden başlat ve kur";
        }
        AboutText.Text = $"© {AppInfo.CopyrightYear} {AppInfo.Author}. Tüm hakları saklıdır.";
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        if (app.Updates.PendingVersion != null)
        {
            Close();
            app.RestartToUpdate();
            return;
        }
        UpdateBtn.IsEnabled = false;
        UpdateStatus.Text = "Denetleniyor…";
        UpdateStatus.Text = await app.Updates.CheckAsync();
        if (app.Updates.PendingVersion != null) UpdateBtn.Content = "Yeniden başlat ve kur";
        UpdateBtn.IsEnabled = true;
    }

    async void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = _m.Settings;

        if (sender == HelloBox && HelloBox.IsChecked == true && !s.RequireHello && !await HelloGate.IsAvailableAsync())
        {
            HelloBox.IsChecked = false;
            MessageBox.Show(this, "Bu bilgisayarda Windows Hello (PIN / parmak izi / yüz) kurulu değil.\n" +
                                  "Ayarlar > Hesaplar > Oturum açma seçenekleri'nden kurabilirsiniz.",
                "Windows Hello", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (sender == AutoStartBox)
        {
            try { AutoStart.Set(AutoStartBox.IsChecked == true); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Otomatik başlatma"); }
        }

        s.RequireHello = HelloBox.IsChecked == true;
        s.ExclusiveConnect = ExclusiveBox.IsChecked == true;
        s.Notifications = NotifyBox.IsChecked == true;
        if (ClipBox.SelectedItem is ComboBoxItem { Tag: string t } && int.TryParse(t, out int sec)) s.ClipboardSeconds = sec;
        if (ThemePanel.Children.OfType<RadioButton>().FirstOrDefault(b => b.IsChecked == true) is { Tag: string theme }
            && theme != s.Theme)
        {
            s.Theme = theme;
            ThemeManager.Apply(theme);
        }
        _m.SaveSettings();
    }
}
