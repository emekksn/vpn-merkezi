using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using VpnMerkezi.Models;
using VpnMerkezi.Services;

namespace VpnMerkezi.Connectors;

/// <summary>
/// Komut satırından yönetilemeyen istemciler (FortiClient, GlobalProtect, diğer):
/// programı açar, şifreyi güvenli panoya koyar ve alanları otomatik doldurmayı dener.
/// </summary>
public sealed class GuiConnector : IVpnConnector
{
    readonly VpnKind _kind;
    public GuiConnector(VpnKind kind) => _kind = kind;

    public bool CanDisconnect => _kind == VpnKind.FortiClient;

    string ResolveExe(VpnProfile p) => _kind switch
    {
        VpnKind.FortiClient => string.IsNullOrWhiteSpace(p.ExePath) ? KnownPaths.FortiExe : p.ExePath,
        VpnKind.GlobalProtect => string.IsNullOrWhiteSpace(p.ExePath) ? KnownPaths.GlobalProtectExe : p.ExePath,
        _ => p.ExePath,
    };

    public Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics)
    {
        Func<NicInfo, bool> match = _kind switch
        {
            VpnKind.FortiClient => n => n.Description.Contains("Fortinet", StringComparison.OrdinalIgnoreCase),
            VpnKind.GlobalProtect => n => n.Description.Contains("PANGP", StringComparison.OrdinalIgnoreCase),
            _ => n => !string.IsNullOrWhiteSpace(p.Target) &&
                      (string.Equals(n.Name, p.Target, StringComparison.OrdinalIgnoreCase) ||
                       n.Description.Contains(p.Target, StringComparison.OrdinalIgnoreCase)),
        };
        if (_kind == VpnKind.Custom && string.IsNullOrWhiteSpace(p.Target)) return Task.FromResult(VpnState.Unknown);
        bool up = nics.Any(n => match(n) && n.Up && n.HasIPv4);
        // FortiClient müşteri satırları: tünel açıkken yalnızca bağlanılan müşteri yeşil olur
        if (_kind == VpnKind.FortiClient && !string.IsNullOrWhiteSpace(p.Target))
        {
            // Bağlanma 90 sn içinde sürerken tünel henüz kalkmamış olabilir; o arada müşteri bilgisini silme
            if (!up) { if (string.Equals(_activeForti, p.Target, StringComparison.OrdinalIgnoreCase) && DateTime.UtcNow - _activeSince > TimeSpan.FromSeconds(90)) _activeForti = null; }
            else up = string.Equals(ActiveFortiTunnel, p.Target, StringComparison.OrdinalIgnoreCase);
        }
        return Task.FromResult(up ? VpnState.Connected : VpnState.Disconnected);
    }

    /// <summary>Son bağlanılan FortiClient müşterisi: Fortinet bağdaştırıcısı açıkken hangi satırın yeşil olacağını belirler.</summary>
    public static string? ActiveFortiTunnel { get => _activeForti; set { _activeForti = value; _activeSince = DateTime.UtcNow; } }
    static string? _activeForti;
    static DateTime _activeSince;

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings s)
    {
        string exe = ResolveExe(p);
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            throw new FileNotFoundException($"Program bulunamadı: {exe}");

        if (_kind == VpnKind.FortiClient && !string.IsNullOrWhiteSpace(p.Target))
            return await ConnectFortiTunnelAsync(p, exe, password);

        var launch = ClientLauncher.LaunchOrActivate(exe, p.Arguments, ClientLauncher.TitleHint(_kind));
        string opened = launch == LaunchResult.RunningInTray
            ? $"{p.KindLabel} zaten açık ama penceresi bulunamadı; tepsideki simgesinden açın."
            : $"{p.KindLabel} açıldı.";

        bool hasPwd = !string.IsNullOrEmpty(password);
        if (!hasPwd && string.IsNullOrEmpty(p.Username))
            return $"{opened} Bağlantıyı orada başlatın.";

        if (hasPwd) SecureClipboard.Copy(password!, s.ClipboardSeconds);
        string clip = hasPwd ? $" Şifre panoda ({s.ClipboardSeconds} sn), gerekirse Ctrl+V ile yapıştırın." : "";

        if (!p.AutoFill) return $"{opened}{clip}";

        string procName = Path.GetFileNameWithoutExtension(exe);
        var result = await Task.Run(() => UiaFiller.TryFill(procName, p.Username, password, p.AutoSubmit, TimeSpan.FromSeconds(20)));
        return result switch
        {
            FillResult.Submitted => $"{p.KindLabel}: bilgiler dolduruldu ve Bağlan'a basıldı.",
            FillResult.Filled => $"{p.KindLabel}: bilgiler dolduruldu, Bağlan'a basmanız yeterli.",
            _ => $"{opened} Giriş alanları bulunamadı (zaten bağlı olabilirsiniz).{clip}",
        };
    }

    async Task<string?> ConnectFortiTunnelAsync(VpnProfile p, string exe, string? password)
    {
        if (Net.Snapshot().Any(n => n.Description.Contains("Fortinet", StringComparison.OrdinalIgnoreCase) && n.Up && n.HasIPv4))
            // Çözüm 3: FortiClient penceresi öne getirilmez, yalnızca uyarı
            throw new InvalidOperationException(
                "FortiClient şu an başka bir müşteriye bağlı. Önce o bağlantıda Kes'e basın, sonra tekrar deneyin.");

        // Arka planda bağlan: FortiClient'ın kendi modülüyle, şifre yazmadan, tıklamadan (ilk çalışan sürümle aynı).
        if (!string.IsNullOrEmpty(password) && FortiDirect.Available)
        {
            try
            {
                // FortiClient kapalıysa ilk istek servisleri başlatır ama yeni kalkan FortiVPN o isteği "hazır değilim" deyip
                // şifreyi almadan bırakıyor. Servisler kalktıktan sonra aynı arka plan komutunu bir kez daha gönder.
                bool wasRunning = FortiServicesUp();
                // Çözüm 2 (kapalıyken): bağlanma isteği göndermeden yalnızca durum sorarak servisleri uyandır
                if (!wasRunning)
                {
                    try { await FortiDirect.PingAsync(); } catch { }
                    for (int i = 0; i < 60 && !FortiServicesUp(); i++) await Task.Delay(250);
                    wasRunning = FortiServicesUp(); // uyandıysa artık tek istek yeterli
                }
                // Çözüm 1: FortiVPN 13 sn'den yeni açıldıysa şifre kaybolup pencere açılıyor; süre dolana dek bekle
                if (FortiVpnStartedAt() is DateTime started)
                {
                    var wait = started.AddSeconds(13) - DateTime.Now;
                    if (wait > TimeSpan.Zero && wait < TimeSpan.FromSeconds(20)) await Task.Delay(wait);
                }
                var (res, _) = await FortiDirect.ConnectAsync(p.Target, p.Username, password, FortiAdapterUp,
                    TimeSpan.FromSeconds(wasRunning ? 25 : 12));
                if (res != FortiDirect.Result.Connected && !FortiAdapterUp() && !FortiDirect.Cancelled)
                {
                    for (int i = 0; i < 40 && !FortiServicesUp(); i++) await Task.Delay(250);
                    await Task.Delay(2000);
                    if (!FortiDirect.Cancelled)
                        (res, _) = await FortiDirect.ConnectAsync(p.Target, p.Username, password, FortiAdapterUp, TimeSpan.FromSeconds(25));
                }
                if (res == FortiDirect.Result.Connected)
                {
                    ActiveFortiTunnel = p.Target;
                    return $"FortiClient: {p.Target} bağlandı.";
                }
                if (FortiDirect.Cancelled) return null; // kullanıcı İptal'e bastı
                // Hiçbir pencere açılmaz: kullanıcı ekranda bir şey görmeden bağlanmak istiyor
                throw new InvalidOperationException(
                    $"FortiClient: {p.Target} arka planda bağlanamadı. Şifreyi (⋯ → Düzenle) kontrol edip tekrar deneyin; " +
                    "bu bağlantı ek doğrulama (token) istiyorsa FortiClient'tan elle bağlanın.");
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex)
            {
                if (FortiDirect.Cancelled) return null;
                throw new InvalidOperationException($"FortiClient: arka planda bağlanılamadı ({ex.Message}).");
            }
        }

        var (h, fresh) = await OpenFortiWindowAsync(exe);
        if (h == IntPtr.Zero)
            return "FortiClient penceresi açılamadı. Tepsideki FortiClient simgesine çift tıklayıp pencereyi açın, sonra tekrar Bağlan'a basın.";
        // Yeni açılan pencerede web arayüzü pencereden sonra yükleniyor; erken yazılanlar kayboluyor
        if (fresh && !await Task.Run(() => FortiAutomation.WaitUntilReady(h, TimeSpan.FromSeconds(40))))
            return "FortiClient penceresi açıldı ama ekranı yüklenmedi; müşteriyi elle seçip bağlanın.";

        bool submit = !string.IsNullOrEmpty(password);
        bool ok = await Task.Run(() => FortiAutomation.SelectAndConnect(h, p.Target, p.Username, password, submit, fresh));
        if (!ok) return "FortiClient penceresi öne getirilemedi; müşteriyi elle seçin.";

        ActiveFortiTunnel = p.Target;
        // Bu yavaş yola yalnızca FortiClient çalışmıyorken düşülür: açık bırakılırsa sonraki bağlantılar pencere açmadan, anında olur
        string tip = fresh ? " İpucu: FortiClient'ı kapatmayın, tepside açık kalsın; sonraki bağlantılar pencere açılmadan anında kurulur." : "";
        return (submit
            ? $"FortiClient: {p.Target} seçildi, şifre girildi ve Connect'e basıldı. Ek doğrulama istenirse FortiClient penceresinden onaylayın."
            : $"FortiClient: {p.Target} seçildi. Şifreyi yazıp Connect'e basın (şifreyi kaydetmek için ⋯ → Düzenle).") + tip;
    }

    /// <summary>
    /// FortiClient penceresini bulur ya da açar. Pencere yalnızca tepsi simgesinden açılabiliyor:
    /// FortiClient.exe'yi doğrudan başlatmak pencere açmıyor (penceresiz kopya kalıyor).
    /// FortiClient hiç çalışmıyorsa önce tepsi programı (FortiTray.exe) başlatılır.
    /// </summary>
    static async Task<(IntPtr Hwnd, bool Fresh)> OpenFortiWindowAsync(string exe)
    {
        string hint = ClientLauncher.TitleHint(VpnKind.FortiClient)!;
        IntPtr h = ClientLauncher.FindVisibleWindow(exe, hint);
        if (h != IntPtr.Zero)
        {
            ClientLauncher.LaunchOrActivate(exe, null, hint); // simge durumundaysa geri getirir
            return (h, false);
        }

        // Tepsi simgesi varsa (FortiClient çalışıyor, penceresi kapalı) ona çift tıkla.
        // Yoksa FortiClient'ı Başlat menüsündeki kısayolun yaptığı gibi aç: FortiClient kendi servisiyle
        // doğru tepsi programını başlatır ve penceresini açar. (Tepsi programını elle başlatmak yanlış kopya açıyor.)
        bool trayClicked = await Task.Run(FortiAutomation.OpenFromTray);
        if (!trayClicked)
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" })?.Dispose();

        // Soğuk açılış 20 sn'yi bulabiliyor; pencere gelmezse belirli aralıklarla tepsi simgesine çift tıkla
        for (int i = 1; i <= 180; i++) // en çok 90 sn: FortiClient servisleri yeni kalkıyorsa açılış uzun sürüyor
        {
            await Task.Delay(500);
            h = ClientLauncher.FindVisibleWindow(exe, hint);
            if (h != IntPtr.Zero) return (h, true);
            if (i % 24 == 0) await Task.Run(FortiAutomation.OpenFromTray);
        }
        return (IntPtr.Zero, false);
    }

    /// <summary>
    /// FortiClient arayüz programı çalışıyor mu (penceresi ekranda ya da tepsiye gizli olabilir).
    /// Hızlı yol yalnızca bu durumda şifreyi bizden alıyor; FortiClient hiç çalışmıyorsa şifreyi pencereden istiyor.
    /// </summary>
    static bool FortiGuiRunning()
    {
        var ps = Process.GetProcessesByName("FortiClient");
        foreach (var x in ps) x.Dispose();
        return ps.Length > 0;
    }

    /// <summary>
    /// FortiClient'ı açar, arayüzü tamamen yüklenene dek bekler (ekrandaki mavi başlık/küre), sonra pencereyi küçültür.
    /// FortiClient açık kalır (kapatılırsa servisleri de kapanıyor).
    /// </summary>
    static async Task<bool> StartFortiAndWaitReadyAsync(string exe)
    {
        string hint = ClientLauncher.TitleHint(VpnKind.FortiClient)!;
        IntPtr userWindow = GetForegroundWindow(); // iş bitince odağı buraya geri ver
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" })?.Dispose();

        // Pencere görünür görünmez ekran dışına taşı: FortiClient arkada yüklenmeye devam eder, öne çıkmaz
        IntPtr h = IntPtr.Zero;
        var place = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        for (int i = 0; i < 600; i++) // en çok 60 sn
        {
            h = ClientLauncher.FindVisibleWindow(exe, hint);
            if (h != IntPtr.Zero)
            {
                GetWindowPlacement(h, ref place);
                SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                break;
            }
            await Task.Delay(100);
        }
        if (h == IntPtr.Zero) return false;
        if (userWindow != IntPtr.Zero) SetForegroundWindow(userWindow);

        try
        {
            // Arayüz yüklendi mi: pencerenin içeriğini bellekte çiz, mavi başlık ve küre görünüyor mu bak
            bool ready = false;
            for (int i = 0; i < 150 && !ready; i++) // en çok ~45 sn
            {
                await Task.Delay(300);
                ready = FortiAutomation.IsReadyOffscreen(h);
            }
            if (!ready) return false;
            for (int i = 0; i < 40 && !FortiServicesUp(); i++) await Task.Delay(250);
            await Task.Delay(1500); // arayüz servise kaydını tamamlasın
            return true;
        }
        finally
        {
            // Pencereyi eski yerine koyup simge durumunda bırak (kullanıcı açınca eski yerinde görünsün)
            place.showCmd = 7; // SW_SHOWMINNOACTIVE
            SetWindowPlacement(h, ref place);
            if (userWindow != IntPtr.Zero) SetForegroundWindow(userWindow);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECTW { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT ptMin, ptMax; public RECTW rcNormal; }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    static bool FortiServicesUp() =>
        new[] { "FortiVPN", "FortiSSLVPNdaemon", "FortiTray" }.All(n =>
        {
            var ps = Process.GetProcessesByName(n);
            foreach (var x in ps) x.Dispose();
            return ps.Length > 0;
        });

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

    /// <summary>
    /// FortiClient tamamen kapalıyken bağlantıyı yürüten servisler (FortiVPN, SSLVPN, tepsi) çalışmıyor.
    /// FortiClient'ı bir kez başlatıp servisler kalkınca penceresini hemen simge durumuna küçültür.
    /// </summary>
    /// <returns>Servisler bu çağrıda başlatıldıysa true.</returns>
    static async Task<bool> EnsureFortiServicesAsync(string exe)
    {
        if (FortiServicesUp()) return false;
        var started = DateTime.Now;
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" })?.Dispose();
        string hint = ClientLauncher.TitleHint(VpnKind.FortiClient)!;
        bool minimized = false;
        for (int i = 0; i < 120; i++) // en çok 60 sn
        {
            await Task.Delay(500);
            if (!minimized)
            {
                IntPtr h = ClientLauncher.FindVisibleWindow(exe, hint);
                if (h != IntPtr.Zero) { ShowWindow(h, 6 /* SW_MINIMIZE */); minimized = true; }
            }
            if (FortiServicesUp()) break;
        }
        // Servis süreçleri görünse de FortiVPN birkaç saniye "hazır değil" diyor; o sırada gelen istek bekletiliyor ve
        // sonra şifreyi pencereden istiyor. FortiVPN'in SSL servisine bağlandığı anı kendi günlüğünden bekle.
        // FortiVPN, FortiClient penceresi (servislerin yaşam süresi ona bağlı) tamamen yüklenmeden gelen isteği
        // "uygulama hazır değil" diye bekletip şifreyi pencereden istiyor. Pencere açık kalsın (simge durumunda);
        // pencerenin SSL katmanı yüklendiğini kendi günlüğüne yazana dek bekle, sonra kısa bir pay bırak.
        for (int i = 0; i < 75 && !LogHasSince("FortiSslvpn has been initialized", started); i++) await Task.Delay(400); // en çok 30 sn
        await Task.Delay(3000);
        return true;
    }

    static bool LogHasSince(string text, DateTime since) => FortiLogHas(text, since);

    /// <summary>FortiVPN günlüğünde, verilen andan sonra "Connected to SslvpnDaemon" satırı var mı.</summary>
    /// <summary>FortiVPN'in en son ne zaman başladığı (kendi günlüğündeki "Starting FortiVPN" satırından).</summary>
    static DateTime? FortiVpnStartedAt()
    {
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(KnownPaths.FortiExe) ?? "", "logs", "trace");
            DateTime? last = null;
            foreach (var f in Directory.GetFiles(dir, "FortiVPN_*.log"))
            {
                if (f.Contains("error", StringComparison.OrdinalIgnoreCase)) continue;
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(Math.Max(0, fs.Length - 256 * 1024), SeekOrigin.Begin);
                using var sr = new StreamReader(fs);
                foreach (var line in sr.ReadToEnd().Split('\n'))
                    if (line.Contains("Starting FortiVPN") && line.Length > 25 &&
                        DateTime.TryParse(line.Substring(1, 23), out var t) && (last == null || t > last))
                        last = t;
            }
            return last;
        }
        catch { return null; }
    }

    static bool FortiVpnReady(DateTime since) => FortiLogHas("Connected to SslvpnDaemon", since);

    static bool FortiLogHas(string text, DateTime since)
    {
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(KnownPaths.FortiExe) ?? "", "logs", "trace");
            foreach (var f in Directory.GetFiles(dir, "fortivpn.exe_sslvpnlib_*.log"))
            {
                if (File.GetLastWriteTime(f) < since) continue;
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(Math.Max(0, fs.Length - 64 * 1024), SeekOrigin.Begin);
                using var sr = new StreamReader(fs);
                foreach (var line in sr.ReadToEnd().Split('\n'))
                {
                    if (!line.Contains(text)) continue;
                    // [2026-12-18 12:36:37.4893481 UTC+03:00]
                    if (line.Length > 25 && DateTime.TryParse(line.Substring(1, 23), out var t) && t >= since.AddSeconds(-1))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    static bool FortiAdapterUp() =>
        Net.Snapshot().Any(n => n.Description.Contains("Fortinet", StringComparison.OrdinalIgnoreCase) && n.Up && n.HasIPv4);

    public async Task DisconnectAsync(VpnProfile p)
    {
        if (_kind != VpnKind.FortiClient)
            throw new NotSupportedException($"{p.KindLabel} bağlantısını kendi penceresinden kesin.");

        string exe = ResolveExe(p);

        // Hızlı yol: pencere açmadan kes
        if (FortiDirect.Available)
        {
            try
            {
                await FortiDirect.DisconnectAsync();
                for (int i = 0; i < 20; i++)
                {
                    if (!FortiAdapterUp()) { _activeForti = null; return; }
                    await Task.Delay(400);
                }
            }
            catch { /* pencere yöntemine dön */ }
        }

        var (h, fresh) = await OpenFortiWindowAsync(exe);
        if (h == IntPtr.Zero)
            throw new InvalidOperationException("FortiClient penceresi açılamadı. Tepsideki simgesinden açıp Disconnect'e basın.");
        if (fresh) await Task.Delay(3000);

        if (!await Task.Run(() => FortiAutomation.ClickDisconnect(h)))
            throw new InvalidOperationException("FortiClient penceresi öne getirilemedi; oradan Disconnect'e basın.");

        // Tünelin kapanmasını bekle
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(500);
            if (!Net.Snapshot().Any(n => n.Description.Contains("Fortinet", StringComparison.OrdinalIgnoreCase) && n.Up && n.HasIPv4))
            {
                _activeForti = null;
                return;
            }
        }
        throw new InvalidOperationException("FortiClient'ta Disconnect'e basıldı ama bağlantı hâlâ açık görünüyor; FortiClient penceresinden kontrol edin.");
    }
}

/// <summary>FortiClient'ta tanımlı SSL-VPN bağlantıları (müşteriler): ad + sunucu, kayıt defterinden.</summary>
public static class FortiTunnels
{
    const string Key = @"SOFTWARE\Fortinet\FortiClient\Sslvpn\Tunnels";

    public static List<(string Name, string Server)> List()
    {
        var list = new List<(string, string)>();
        try
        {
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key);
            if (root == null) return list;
            foreach (var name in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(name);
                list.Add((name, k?.GetValue("Server") as string ?? ""));
            }
        }
        catch { }
        return list.OrderBy(t => t.Item1, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string ServerOf(string name) =>
        List().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)).Server ?? "";
}

/// <summary>
/// FortiClient VPN ekranını klavye/fare ile yönetir. FortiClient'ın arayüzü bir web görünümü olduğu için
/// alanları adlarıyla bulunamıyor; pencereye göre oranlarla tıklanır, metinler Unicode tuş vuruşlarıyla yazılır.
/// Ana ekranın yerleşimi sabit ve ortalı (VPN Name kutusu ≈ %49 / %58, Connect ≈ %49 / %76).
/// </summary>
public static class FortiAutomation
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);

    const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    const uint MOUSEEVENTF_LEFTDOWN = 2, MOUSEEVENTF_LEFTUP = 4;
    const uint KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4;
    const ushort VK_RETURN = 0x0D, VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_CONTROL = 0x11, VK_A = 0x41, VK_BACK = 0x08;

    const double X = 0.487, YName = 0.579, YUser = 0.623, YPassword = 0.671, YConnect = 0.758;
    // Bağlıyken görünen ekrandaki Disconnect düğmesi
    const double XDisconnect = 0.487, YDisconnect = 0.80;

    /// <summary>
    /// Müşteriyi seçer; şifre verildiyse yazar ve (submit ise) Connect'e basar.
    /// Kullanıcı adını FortiClient her bağlantı için kendisi doldurur; yalnızca boşsa yazılır.
    /// </summary>
    public static bool SelectAndConnect(IntPtr hwnd, string tunnel, string? user, string? password, bool submit, bool fresh = false)
    {
        if (!Focus(hwnd)) return false;
        // Yeni açılan pencere ilk tıklamada yalnızca odaklanabiliyor: boş bir yere bir kez tıkla
        if (fresh) { Click(hwnd, 0.5, 0.45); Thread.Sleep(400); }

        // 1) VPN Name listesini aç, adı yaz, Enter ile seç
        Click(hwnd, X, YName);
        Thread.Sleep(fresh ? 600 : 300);
        if (!Mine(hwnd)) return false;
        TypeText(tunnel);
        Thread.Sleep(150);
        Key(VK_RETURN);
        // FortiClient seçilen bağlantının formunu yüklesin. Kısa tutuldu: form şifreyi silerse
        // aşağıdaki doğrulama bunu görüp yeniden yazıyor.
        Thread.Sleep(fresh ? 1100 : 550);

        // 2) Alanlara Tab ile değil DOĞRUDAN tıklayarak geç: seçimden sonra odağın nerede kaldığı belirsiz,
        //    Tab bir alan kayınca şifre kullanıcı adı kutusuna yazılıyordu.
        //    Kullanıcı adı: profilde varsa yazılır, yoksa FortiClient'ın o bağlantı için kaydettiği kalır.
        if (!string.IsNullOrEmpty(user))
        {
            Click(hwnd, X, YUser);
            Thread.Sleep(150);
            if (!Mine(hwnd)) return false;
            Chord(VK_CONTROL, VK_A); Key(VK_BACK);
            TypeText(user);
        }
        Click(hwnd, X, YPassword);
        Thread.Sleep(200);
        if (string.IsNullOrEmpty(password)) return true; // şifre yok: imleç şifre alanında bırakılır

        // Yeni açılan FortiClient müşteri seçildikten sonra formu yeniden yüklüyor ve o arada yazılan şifre siliniyor.
        // Şifrenin kutuda göründüğünü (noktalar) ekrandan doğrula: görünür görünmez devam et,
        // kısa bir an sonra hâlâ duruyorsa (form silmediyse) gönder; silindiyse yeniden yaz.
        bool filled = false;
        for (int attempt = 0; attempt < 6 && !filled; attempt++)
        {
            if (attempt > 0) { Thread.Sleep(500); Focus(hwnd); Click(hwnd, X, YPassword); Thread.Sleep(200); }
            if (!Mine(hwnd)) return false; // şifre ASLA başka bir pencereye yazılmasın
            Chord(VK_CONTROL, VK_A); Key(VK_BACK);
            TypeText(password);
            filled = WaitFor(() => PasswordShown(hwnd), 800);
            if (filled) { Thread.Sleep(250); filled = PasswordShown(hwnd); } // yerinde kaldı mı
        }
        if (!submit || !filled) return true; // şifre kutuya girmediyse Connect'e basma (boş şifreyle denemesin)

        // Connect düğmesinin yeri değişebiliyor (yanında Cancel çıkınca sağa kayıyor): şifre kutusunda Enter, Connect ile aynı işi görür
        if (!Mine(hwnd)) return false;
        Key(VK_RETURN);
        return true;
    }

    /// <summary>Koşul doğru olana dek 80 ms aralıklarla bekler (en çok <paramref name="ms"/>).</summary>
    static bool WaitFor(Func<bool> cond, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        do { if (cond()) return true; Thread.Sleep(80); } while (DateTime.UtcNow < until);
        return cond();
    }

    /// <summary>Klavye girdisi yalnızca FortiClient penceresi öndeyken gönderilir; değilse bir kez öne getirmeyi dener.</summary>
    static bool Mine(IntPtr hwnd) => GetForegroundWindow() == hwnd || Focus(hwnd);

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);

    /// <summary>
    /// Yeni açılan pencerede web arayüzünün çizilmesini bekler: ekrandaki küre resmi mavi görünene kadar
    /// (pencere görünür olduktan sonra 20 sn'yi bulabiliyor). Hazırsa true.
    /// </summary>
    public static bool WaitUntilReady(IntPtr hwnd, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        int ready = 0;
        while (DateTime.UtcNow < until)
        {
            Focus(hwnd);
            ready = IsBlue(hwnd, 0.535, 0.40) && IsBlue(hwnd, 0.5, 0.11) ? ready + 1 : 0;
            if (ready >= 2) { Thread.Sleep(800); return true; } // art arda hazır görünsün, sonra liste de yüklensin
            Thread.Sleep(300);
        }
        return false;
    }

    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);

    /// <summary>
    /// Ekran dışındaki pencerede arayüz yüklendi mi: pencere içeriği bellekte çizilir (PrintWindow),
    /// başlık ve küre mavi görünüyorsa hazırdır.
    /// </summary>
    public static bool IsReadyOffscreen(IntPtr hwnd)
    {
        try
        {
            GetWindowRect(hwnd, out var r);
            int w = r.R - r.L, hgt = r.B - r.T;
            if (w < 200 || hgt < 200) return false;
            using var bmp = new System.Drawing.Bitmap(w, hgt);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                IntPtr dc = g.GetHdc();
                try { if (!PrintWindow(hwnd, dc, 2 /* PW_RENDERFULLCONTENT */)) return false; }
                finally { g.ReleaseHdc(dc); }
            }
            static bool Blue(System.Drawing.Color c) => c.B > 140 && c.B > c.R + 60 && c.B > c.G + 20;
            return Blue(bmp.GetPixel((int)(w * 0.535), (int)(hgt * 0.40)))
                && Blue(bmp.GetPixel((int)(w * 0.5), (int)(hgt * 0.11)));
        }
        catch { return false; }
    }

    /// <summary>Şifre kutusunun sol yanında koyu noktalar (•) var mı: yazılan şifre kutuya girmiş mi.</summary>
    static bool PasswordShown(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var r);
        int w = r.R - r.L, hgt = r.B - r.T;
        int y0 = r.T + (int)(hgt * 0.662), y1 = r.T + (int)(hgt * 0.680);
        int x0 = r.L + (int)(w * 0.405), x1 = r.L + (int)(w * 0.47); // imlecin durduğu en sol kısım hariç
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            int dark = 0;
            for (int y = y0; y <= y1; y += 2)
                for (int x = x0; x <= x1; x += 2)
                {
                    uint c = GetPixel(dc, x, y);
                    if ((c & 0xFF) < 110 && ((c >> 8) & 0xFF) < 110 && ((c >> 16) & 0xFF) < 110) dark++;
                }
            return dark >= 6;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    static bool IsBlue(IntPtr hwnd, double fx, double fy)
    {
        GetWindowRect(hwnd, out var r);
        IntPtr dc = GetDC(IntPtr.Zero);
        try
        {
            uint c = GetPixel(dc, r.L + (int)((r.R - r.L) * fx), r.T + (int)((r.B - r.T) * fy));
            int red = (int)(c & 0xFF), green = (int)((c >> 8) & 0xFF), blue = (int)((c >> 16) & 0xFF);
            return blue > 140 && blue > red + 60 && blue > green + 20;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    /// <summary>Bağlıyken görünen ekrandaki Disconnect düğmesine basar.</summary>
    public static bool ClickDisconnect(IntPtr hwnd)
    {
        if (!Focus(hwnd)) return false;
        Click(hwnd, XDisconnect, YDisconnect);
        return true;
    }

    static AutomationElement? FindTrayIcon()
    {
        var taskbar = AutomationElement.RootElement.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
        return taskbar?.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"))
            .Cast<AutomationElement>()
            .FirstOrDefault(e => e.Current.Name.StartsWith("FortiClient", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Görev çubuğu tepsisindeki FortiClient simgesine çift tıklar (kapalı pencereyi açmanın tek yolu). Simge yoksa false.</summary>
    public static bool OpenFromTray()
    {
        try
        {
            var icon = FindTrayIcon();
            if (icon == null) return false;

            var r = icon.Current.BoundingRectangle;
            if (r.IsEmpty || r.Width <= 0) return false;
            SetCursorPos((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
            Thread.Sleep(80);
            for (int i = 0; i < 2; i++)
            {
                Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { flags = MOUSEEVENTF_LEFTDOWN } } },
                     new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { flags = MOUSEEVENTF_LEFTUP } } });
                Thread.Sleep(70);
            }
            return true;
        }
        catch { return false; }
    }

    static bool Focus(IntPtr h)
    {
        for (int i = 0; i < 10; i++)
        {
            if (GetForegroundWindow() == h) return true; // zaten öndeyse beklemeden devam
            SetForegroundWindow(h);
            Thread.Sleep(100);
            if (GetForegroundWindow() == h) return true;
        }
        return false;
    }

    static void Click(IntPtr h, double fx, double fy)
    {
        GetWindowRect(h, out var r);
        SetCursorPos(r.L + (int)((r.R - r.L) * fx), r.T + (int)((r.B - r.T) * fy));
        Thread.Sleep(60);
        Send(new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { flags = MOUSEEVENTF_LEFTDOWN } } },
             new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { flags = MOUSEEVENTF_LEFTUP } } });
    }

    static void Key(ushort vk) =>
        Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { vk = vk } } },
             new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { vk = vk, flags = KEYEVENTF_KEYUP } } });

    static void Chord(ushort mod, ushort vk) =>
        Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { vk = mod } } },
             new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { vk = vk } } },
             new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { vk = vk, flags = KEYEVENTF_KEYUP } } },
             new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { vk = mod, flags = KEYEVENTF_KEYUP } } });

    /// <summary>Klavye düzeninden bağımsız: her karakter Unicode olarak gönderilir (Türkçe harfler dahil).</summary>
    static void TypeText(string s)
    {
        foreach (char c in s)
        {
            Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { scan = c, flags = KEYEVENTF_UNICODE } } },
                 new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { scan = c, flags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } });
            Thread.Sleep(6);
        }
    }

    static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
}

public enum LaunchResult { Started, Activated, RunningInTray }

/// <summary>
/// İstemciyi başlatır; zaten çalışıyorsa YENİ KOPYA AÇMAZ (FortiClient ikinci kopyada çöküyor),
/// var olan penceresini (tepsiye gizlenmiş olsa bile) öne getirir.
/// </summary>
public static class ClientLauncher
{
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    const int SW_SHOW = 5, SW_RESTORE = 9;
    const uint GW_OWNER = 4;
    static readonly string[] SystemTitles = { "Default IME", "MSCTFIME UI" };

    public static LaunchResult LaunchOrActivate(string exe, string? args, string? titleHint)
    {
        var pids = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe))
            .Select(p => { uint id = (uint)p.Id; p.Dispose(); return id; })
            .ToHashSet();

        if (pids.Count == 0)
        {
            // Program kendi klasöründe başlasın (VPN Merkezi'nin kurulum klasörünü kilitlemesin)
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true, Arguments = args ?? "", WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            })?.Dispose();
            return LaunchResult.Started;
        }

        IntPtr h = FindMainWindow(pids, titleHint);
        if (h == IntPtr.Zero) return LaunchResult.RunningInTray;

        ShowWindow(h, IsIconic(h) ? SW_RESTORE : SW_SHOW);
        SetForegroundWindow(h);
        return LaunchResult.Activated;
    }

    /// <summary>Çalışan istemcinin görünür ana penceresi (yoksa IntPtr.Zero).</summary>
    /// <summary>Yalnızca ekranda görünen pencere (tepsiye gizlenmiş pencereyi saymaz).</summary>
    public static IntPtr FindVisibleWindow(string exe, string? hint)
    {
        IntPtr h = FindWindow(exe, hint);
        return h != IntPtr.Zero && IsWindowVisible(h) ? h : IntPtr.Zero;
    }

    public static IntPtr FindWindow(string exe, string? hint)
    {
        var pids = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe))
            .Select(p => { uint id = (uint)p.Id; p.Dispose(); return id; }).ToHashSet();
        return pids.Count == 0 ? IntPtr.Zero : FindMainWindow(pids, hint);
    }

    static IntPtr FindMainWindow(HashSet<uint> pids, string? hint)
    {
        var found = new List<(IntPtr H, bool Visible, bool Hinted)>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (!pids.Contains(pid) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            string title = sb.ToString();
            if (title.Length == 0 || SystemTitles.Contains(title)) return true;
            bool visible = IsWindowVisible(h);
            bool hinted = hint != null && title.Contains(hint, StringComparison.OrdinalIgnoreCase);
            if (visible || hinted) found.Add((h, visible, hinted)); // gizli ve isimsiz yardımcı pencereleri asla açma
            return true;
        }, IntPtr.Zero);

        return found.OrderByDescending(f => f.Hinted).ThenByDescending(f => f.Visible)
            .Select(f => f.H).FirstOrDefault();
    }

    public static string? TitleHint(VpnKind kind) => kind switch
    {
        VpnKind.FortiClient => "FortiClient",
        VpnKind.GlobalProtect => "GlobalProtect",
        _ => null,
    };
}

public enum FillResult { NotFound, Filled, Submitted }

/// <summary>Windows UI Automation ile başka bir programın kullanıcı adı / şifre alanlarını doldurur.</summary>
public static class UiaFiller
{
    static readonly string[] SubmitNames =
        { "Connect", "Bağlan", "Sign In", "Sign in", "Login", "Log In", "Oturum Aç", "Giriş", "Giriş Yap" };

    public static FillResult TryFill(string processName, string user, string? password, bool submit, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            foreach (var proc in Process.GetProcessesByName(processName))
            {
                int pid = proc.Id;
                proc.Dispose();
                AutomationElementCollection wins;
                try
                {
                    wins = AutomationElement.RootElement.FindAll(TreeScope.Children,
                        new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
                }
                catch { continue; }

                foreach (AutomationElement w in wins)
                {
                    var r = TryWindow(w, user, password, submit);
                    if (r != FillResult.NotFound) return r;
                }
            }
            Thread.Sleep(800);
        }
        return FillResult.NotFound;
    }

    static FillResult TryWindow(AutomationElement w, string user, string? pwd, bool submit)
    {
        try
        {
            var edits = w.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))
                .Cast<AutomationElement>()
                .Where(e => e.Current.IsEnabled && !e.Current.IsOffscreen)
                .ToList();

            int pi = edits.FindIndex(e => e.Current.IsPassword);
            if (pi < 0) return FillResult.NotFound;

            if (!string.IsNullOrEmpty(user))
            {
                var ue = edits.Take(pi).LastOrDefault(e => !e.Current.IsPassword);
                if (ue != null) SetValue(ue, user);
            }
            if (!string.IsNullOrEmpty(pwd)) SetValue(edits[pi], pwd);

            if (submit)
            {
                var btn = w.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                    .Cast<AutomationElement>()
                    .FirstOrDefault(b => b.Current.IsEnabled &&
                                         SubmitNames.Any(n => string.Equals(b.Current.Name?.Trim(), n, StringComparison.OrdinalIgnoreCase)));
                if (btn != null && btn.TryGetCurrentPattern(InvokePattern.Pattern, out var ip))
                {
                    ((InvokePattern)ip).Invoke();
                    return FillResult.Submitted;
                }
            }
            return FillResult.Filled;
        }
        catch { return FillResult.NotFound; }
    }

    static void SetValue(AutomationElement e, string value)
    {
        if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) && !((ValuePattern)vp).Current.IsReadOnly)
        {
            ((ValuePattern)vp).SetValue(value);
            return;
        }
        e.SetFocus();
        System.Windows.Forms.SendKeys.SendWait("^a" + EscapeSendKeys(value));
    }

    static string EscapeSendKeys(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
            sb.Append("+^%~(){}[]".IndexOf(c) >= 0 ? "{" + c + "}" : c.ToString());
        return sb.ToString();
    }
}
