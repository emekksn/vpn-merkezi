using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VpnMerkezi.Mac.Platform;
using VpnMerkezi.Models;

namespace VpnMerkezi.Mac.Connectors;

public interface IMacConnector
{
    Task<VpnState> GetStateAsync(VpnProfile p);
    /// <summary>Bağlanır; gösterilecek bilgi mesajı döner.</summary>
    Task<string?> ConnectAsync(VpnProfile p, string? password, CancellationToken ct);
    Task DisconnectAsync(VpnProfile p);
}

/// <summary>
/// macOS'un sistem VPN'leri ("scutil --nc"): Ayarlar'daki IKEv2 / IPsec / L2TP bağlantıları ve
/// sistem VPN'i olarak görünen uygulamalar (ör. WireGuard uygulamasının tünelleri).
/// Kullanıcı adı / şifre macOS'un kendi VPN ayarlarında kayıtlı olmalı.
/// </summary>
public sealed class SystemVpnConnector : IMacConnector
{
    public sealed record Service(string Name, string Status, string Type);

    const string Scutil = "/usr/sbin/scutil";
    static readonly Regex Line = new(@"^\*?\s*\((?<st>[^)]+)\)\s+(?<id>[0-9A-Fa-f-]{36})\s+(?<type>.*?)\s+""(?<name>[^""]+)""\s*\[(?<kind>[^\]]*)\]");

    static List<Service> _cache = new();
    static DateTime _cacheAt;
    static readonly SemaphoreSlim _lock = new(1, 1);

    public static async Task<List<Service>> ListAsync(bool fresh = false)
    {
        await _lock.WaitAsync();
        try
        {
            if (!fresh && DateTime.Now - _cacheAt < TimeSpan.FromMilliseconds(800)) return _cache;
            var r = await Shell.RunAsync(Scutil, new[] { "--nc", "list" });
            _cache = r.Out.Split('\n').Select(l => Line.Match(l.Trim())).Where(m => m.Success)
                .Select(m => new Service(m.Groups["name"].Value, m.Groups["st"].Value, m.Groups["kind"].Value)).ToList();
            _cacheAt = DateTime.Now;
            return _cache;
        }
        catch { return _cache; }
        finally { _lock.Release(); }
    }

    public static bool IsWireGuard(Service s) => s.Type.Contains("wireguard", StringComparison.OrdinalIgnoreCase);

    public async Task<VpnState> GetStateAsync(VpnProfile p)
    {
        var s = (await ListAsync()).FirstOrDefault(x => x.Name == p.Target);
        return s?.Status switch
        {
            "Connected" => VpnState.Connected,
            "Connecting" or "Disconnecting" => VpnState.Connecting,
            null => VpnState.Unknown,
            _ => VpnState.Disconnected,
        };
    }

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, CancellationToken ct)
    {
        var r = await Shell.RunAsync(Scutil, new[] { "--nc", "start", p.Target });
        if (r.Code != 0) throw new InvalidOperationException($"{p.Target} başlatılamadı. {r.Err.Trim()} {r.Out.Trim()}".Trim());
        // Bağlanana ya da vazgeçilene dek bekle (en çok 45 sn)
        for (int i = 0; i < 90 && !ct.IsCancellationRequested; i++)
        {
            await Task.Delay(500, ct);
            switch (await GetStateAsync(p))
            {
                case VpnState.Connected: return $"{p.DisplayName} bağlandı.";
                case VpnState.Disconnected when i > 6:
                    throw new InvalidOperationException($"{p.DisplayName} bağlanamadı. Kullanıcı adı / şifrenin macOS VPN ayarlarında kayıtlı olduğundan emin olun.");
            }
        }
        ct.ThrowIfCancellationRequested();
        throw new InvalidOperationException($"{p.DisplayName}: 45 saniyede bağlanılamadı.");
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        await Shell.RunAsync(Scutil, new[] { "--nc", "stop", p.Target });
        _cacheAt = DateTime.MinValue;
    }
}

/// <summary>
/// Forti (Fortinet SSL VPN) bağlantısı OpenConnect ile (Homebrew: brew install openconnect).
/// 1) Kimlik doğrulama kullanıcı yetkisiyle yapılır ("--authenticate"): şifre stdin'den, token sorulursa pencerede istenir.
/// 2) Tünel yönetici yetkisi ister: macOS şifre penceresi bir kez çıkar; oturum çerezi isimli kanaldan (FIFO) verilir,
///    diske yazılmaz. Kesmek için şifre gerekmez: bağlantıyla birlikte başlayan bekçi, işaret dosyası silinince tüneli kapatır.
/// </summary>
public sealed class OpenConnectConnector : IMacConnector
{
    /// <summary>Token kodunu soran pencere (arayüz atar). null → iptal.</summary>
    public static Func<VpnProfile, string, Task<string?>>? AskToken { get; set; }

    public static string? Exe => new[] { "/opt/homebrew/bin/openconnect", "/usr/local/bin/openconnect" }.FirstOrDefault(File.Exists);

    static string RunDir => Path.Combine(Path.GetTempPath(), "vpnmerkezi");
    static string PidFile(VpnProfile p) => Path.Combine(RunDir, p.Id + ".pid");
    static string FlagFile(VpnProfile p) => Path.Combine(RunDir, p.Id + ".run");

    public static string GatewayOf(VpnProfile p) => p.Gateway.Trim();

    public async Task<VpnState> GetStateAsync(VpnProfile p)
    {
        try
        {
            string pf = PidFile(p);
            if (!File.Exists(pf) || !File.Exists(FlagFile(p))) return VpnState.Disconnected;
            if (!int.TryParse((await File.ReadAllTextAsync(pf)).Trim(), out int pid)) return VpnState.Disconnected;
            var r = await Shell.RunAsync("/bin/ps", new[] { "-p", pid.ToString(), "-o", "comm=" });
            return r.Out.Contains("openconnect") ? VpnState.Connected : VpnState.Disconnected;
        }
        catch { return VpnState.Unknown; }
    }

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, CancellationToken ct)
    {
        string exe = Exe ?? throw new InvalidOperationException(
            "OpenConnect kurulu değil. Terminal'de şunu çalıştırın:  brew install openconnect");
        string gw = GatewayOf(p);
        if (gw.Length == 0) throw new InvalidOperationException("Sunucu adresi boş. Düzenle'den sunucu adresini yazın.");
        if (string.IsNullOrEmpty(p.Username) || string.IsNullOrEmpty(password))
            throw new InvalidOperationException("Kullanıcı adı ve şifre kayıtlı olmalı (Düzenle).");

        Directory.CreateDirectory(RunDir);
        Directory.CreateDirectory(MacStorage.LogDir);

        // ---- 1) Kimlik doğrulama (kullanıcı yetkisiyle) ----
        var auth = await AuthenticateAsync(exe, p, gw, password, ct);
        if (!string.IsNullOrEmpty(auth.NewCert)) p.ServerCert = auth.NewCert;

        // ---- 2) Tünel (yönetici yetkisiyle) ----
        string fifo = Path.Combine(RunDir, p.Id + ".fifo");
        try { File.Delete(fifo); } catch { }
        var mk = await Shell.RunAsync("/usr/bin/mkfifo", new[] { "-m", "600", fifo });
        if (mk.Code != 0) throw new InvalidOperationException("Geçici kanal oluşturulamadı.");
        File.WriteAllText(FlagFile(p), "");
        string pid = PidFile(p), flag = FlagFile(p), log = Path.Combine(MacStorage.LogDir, "openconnect.log");

        string tunnel =
            $"{Shell.Q(exe)} --protocol=fortinet --no-dtls --cookie-on-stdin --servercert {Shell.Q(auth.Fingerprint)} " +
            $"--background --pid-file {Shell.Q(pid)} {Shell.Q(auth.ConnectUrl)} < {Shell.Q(fifo)} >> {Shell.Q(log)} 2>&1";
        // Bekçi: işaret dosyası silinince (Kes) ya da tünel kendi kapanınca temizler
        string watcher =
            $"nohup /bin/sh -c {Shell.Q($"while [ -e {Shell.Q(flag)} ] && kill -0 $(cat {Shell.Q(pid)}) 2>/dev/null; do sleep 2; done; " +
                                        $"kill -INT $(cat {Shell.Q(pid)}) 2>/dev/null; rm -f {Shell.Q(pid)} {Shell.Q(flag)}")} >/dev/null 2>&1 &";
        string cmd = $"{tunnel} && {watcher}";

        // Çerezi kanala yaz (okuyucu açılana dek bekler)
        var feed = Task.Run(async () =>
        {
            await using var fs = new FileStream(fifo, FileMode.Open, FileAccess.Write);
            await fs.WriteAsync(Encoding.UTF8.GetBytes(auth.Cookie + "\n"), ct);
        }, ct);

        try
        {
            var r = await Shell.RunAsAdminAsync(cmd, $"VPN Merkezi, \"{p.DisplayName}\" bağlantısını kurmak için yönetici izni istiyor.",
                TimeSpan.FromSeconds(90));
            if (r.Code != 0)
            {
                try { File.Delete(flag); } catch { }
                throw new InvalidOperationException("Tünel kurulamadı. Ayrıntılar: ~/Library/Logs/VpnMerkezi/openconnect.log");
            }
        }
        catch
        {
            try { File.Delete(flag); } catch { }
            throw;
        }
        finally
        {
            // Tünel hiç başlamadıysa (izin verilmedi vb.) kanala yazan görevi serbest bırak
            if (!feed.IsCompleted)
                try { using var r = new FileStream(fifo, FileMode.Open, FileAccess.Read); } catch { }
            try { File.Delete(fifo); } catch { }
            _ = feed.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        }
        return $"{p.DisplayName}: OpenConnect ile bağlandı.";
    }

    public Task DisconnectAsync(VpnProfile p)
    {
        try { File.Delete(FlagFile(p)); } catch { }
        return Task.Delay(2500); // bekçi 2 sn'de bir bakar
    }

    sealed record AuthResult(string Cookie, string ConnectUrl, string Fingerprint, string? NewCert);

    /// <summary>"openconnect --authenticate": şifreyi stdin'den verir, sertifika / token sorularını yanıtlar.</summary>
    static async Task<AuthResult> AuthenticateAsync(string exe, VpnProfile p, string gw, string password, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "--protocol=fortinet", "--authenticate", "--passwd-on-stdin", "--user=" + p.Username })
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(p.ServerCert)) { psi.ArgumentList.Add("--servercert"); psi.ArgumentList.Add(p.ServerCert); }
        psi.ArgumentList.Add(gw);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("OpenConnect başlatılamadı.");
        using var reg = ct.Register(() => { try { proc.Kill(true); } catch { } });
        await proc.StandardInput.WriteLineAsync(password);
        await proc.StandardInput.FlushAsync();

        var outTask = proc.StandardOutput.ReadToEndAsync();
        var err = new StringBuilder();
        string? newCert = null;
        bool tokenAsked = false;
        var buf = new char[512];
        var pending = new StringBuilder();
        int n;
        while ((n = await proc.StandardError.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            string chunk = new(buf, 0, n);
            err.Append(chunk);
            pending.Append(chunk);
            string all = pending.ToString();
            var m = Regex.Match(err.ToString(), @"--servercert\s+(pin-sha256:\S+)");
            if (m.Success) newCert = m.Groups[1].Value;

            // Satır sonu olmadan biten metin = soru
            int nl = all.LastIndexOf('\n');
            string tail = (nl >= 0 ? all[(nl + 1)..] : all).TrimEnd();
            if (nl >= 0) { pending.Clear(); pending.Append(all[(nl + 1)..]); }
            if (tail.Length == 0 || !(tail.EndsWith(':') || tail.EndsWith('?'))) continue;


            if (tail.Contains("'yes'", StringComparison.OrdinalIgnoreCase))
            {
                // İlk bağlantı: sunucu sertifikasını kabul et, izi profile kaydedilir. Kayıtlı iz varsa buraya gelinmez.
                if (!string.IsNullOrEmpty(p.ServerCert))
                    throw new InvalidOperationException("Sunucunun sertifikası değişmiş. Güvenlik için bağlanılmadı.");
                await proc.StandardInput.WriteLineAsync("yes");
            }
            else
            {
                // Token / doğrulama kodu (ikinci kez sorulursa önceki kod reddedilmiştir)
                if (tokenAsked) { try { proc.Kill(true); } catch { } throw new InvalidOperationException("Token kodu kabul edilmedi."); }
                tokenAsked = true;
                string? token = AskToken == null ? null : await AskToken(p, tail.TrimEnd(':', ' '));
                if (string.IsNullOrEmpty(token)) { try { proc.Kill(true); } catch { } throw new OperationCanceledException("Bağlanma iptal edildi."); }
                await proc.StandardInput.WriteLineAsync(token);
            }
            await proc.StandardInput.FlushAsync();
            pending.Clear();
        }
        await proc.WaitForExitAsync(ct);
        string stdout = await outTask;
        File.AppendAllText(Path.Combine(MacStorage.LogDir, "openconnect.log"),
            $"\n--- {DateTime.Now:yyyy-MM-dd HH:mm:ss} {p.Name} kimlik doğrulama ---\n{err}");

        string Val(string key) => Regex.Match(stdout, key + @"='([^']*)'").Groups[1].Value;
        string cookie = Val("COOKIE"), url = Val("CONNECT_URL"), fp = Val("FINGERPRINT");
        if (proc.ExitCode != 0 || cookie.Length == 0)
        {
            string e = err.ToString();
            string msg = Regex.IsMatch(e, "(?i)(denied|failed to authenticate|invalid|incorrect|permission)")
                ? "Kullanıcı adı, şifre ya da token kabul edilmedi."
                : "Sunucuya bağlanılamadı. Ayrıntılar: ~/Library/Logs/VpnMerkezi/openconnect.log";
            throw new InvalidOperationException(msg);
        }
        if (url.Length == 0) url = gw.Contains("://") ? gw : "https://" + gw;
        if (fp.Length == 0) fp = newCert ?? p.ServerCert;
        return new AuthResult(cookie, url, fp, newCert);
    }
}
