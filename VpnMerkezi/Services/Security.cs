using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Windows.Security.Credentials.UI;

namespace VpnMerkezi.Services;

/// <summary>İsteğe bağlı: şifre kullanılmadan önce Windows Hello (PIN / parmak izi / yüz) onayı.</summary>
public static class HelloGate
{
    static DateTime _okUntil = DateTime.MinValue;

    /// <summary>Bir doğrulamadan sonra bu süre boyunca tekrar sorulmaz.</summary>
    public static TimeSpan Grace { get; set; } = TimeSpan.FromMinutes(5);

    public static async Task<bool> IsAvailableAsync()
    {
        try { return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch { return false; }
    }

    public static async Task<bool> VerifyAsync(IntPtr ownerHwnd, string message)
    {
        if (DateTime.UtcNow < _okUntil) return true;
        if (!await IsAvailableAsync()) return true; // Hello kurulu değilse engelleme

        UserConsentVerificationResult r = ownerHwnd != IntPtr.Zero
            ? await UserConsentVerifierInterop.RequestVerificationForWindowAsync(ownerHwnd, message)
            : await UserConsentVerifier.RequestVerificationAsync(message);

        if (r != UserConsentVerificationResult.Verified) return false;
        _okUntil = DateTime.UtcNow + Grace;
        return true;
    }
}

/// <summary>Şifreyi panoya koyar; pano geçmişine/buluta gitmez ve süre dolunca silinir.</summary>
public static class SecureClipboard
{
    static DispatcherTimer? _timer;
    static string? _value;

    public static void Copy(string text, int seconds)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(BitConverter.GetBytes(1)));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));

        for (int i = 0; ; i++)
        {
            try { Clipboard.SetDataObject(data, true); break; }
            catch when (i < 5) { System.Threading.Thread.Sleep(60); }
        }

        _value = text;
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(5, seconds)) };
        _timer.Tick += (_, _) =>
        {
            _timer!.Stop();
            try { if (Clipboard.ContainsText() && Clipboard.GetText() == _value) Clipboard.Clear(); } catch { }
            _value = null;
        };
        _timer.Start();
    }
}

public static class ThemeManager
{
    /// <summary>Uygulamanın tamamına Sistem / Açık / Koyu temayı uygular.</summary>
    public static void Apply(string? theme)
    {
        Application.Current.ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }
}
