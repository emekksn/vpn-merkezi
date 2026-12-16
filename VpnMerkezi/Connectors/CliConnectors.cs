using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using VpnMerkezi.Models;

namespace VpnMerkezi.Connectors;

/// <summary>WireGuard: tüneli Windows servisi olarak kurar/kaldırır (yönetici izni ister).</summary>
public sealed class WireGuardConnector : IVpnConnector
{
    public bool CanDisconnect => true;

    public static string TunnelName(VpnProfile p)
    {
        string t = Path.GetFileName(p.Target.Trim());
        if (t.EndsWith(".conf.dpapi", StringComparison.OrdinalIgnoreCase)) t = t[..^".conf.dpapi".Length];
        else if (t.EndsWith(".conf", StringComparison.OrdinalIgnoreCase)) t = t[..^".conf".Length];
        return t;
    }

    static string ConfigPath(VpnProfile p)
    {
        string t = p.Target.Trim();
        if (t.Contains('\\') || t.Contains('/')) return t; // tam dosya yolu verilmiş
        return Path.Combine(KnownPaths.WireGuardConfigDir, t + ".conf.dpapi"); // WireGuard uygulamasına eklenmiş tünel
    }

    public Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics)
    {
        string name = TunnelName(p);
        bool up = nics.Any(n => n.Up && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(up ? VpnState.Connected : VpnState.Disconnected);
    }

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings s)
    {
        if (!File.Exists(KnownPaths.WireGuardExe)) throw new FileNotFoundException("WireGuard kurulu değil.");
        int code = await ProcessRunner.RunElevatedAsync(KnownPaths.WireGuardExe, new[] { "/installtunnelservice", ConfigPath(p) });
        if (code != 0)
            throw new InvalidOperationException(
                $"WireGuard tüneli başlatılamadı (kod {code}). Tünel adının WireGuard uygulamasındakiyle aynı olduğundan " +
                "ya da .conf dosya yolunun doğru olduğundan emin olun.");
        return null;
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        int code = await ProcessRunner.RunElevatedAsync(KnownPaths.WireGuardExe, new[] { "/uninstalltunnelservice", TunnelName(p) });
        if (code != 0) throw new InvalidOperationException($"WireGuard tüneli kapatılamadı (kod {code}).");
    }
}

/// <summary>Sophos Connect: resmi sccli.exe ile tamamen otomatik.</summary>
public sealed class SophosConnector : IVpnConnector
{
    static readonly Regex StateRx = new(@"VPN State:\s*(\d+)\s*\(([^)]*)\)", RegexOptions.IgnoreCase);

    public bool CanDisconnect => true;

    public async Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics)
    {
        var (_, output) = await ProcessRunner.RunAsync(KnownPaths.SophosCli,
            new[] { "get", "-n", p.Target, "-t", "dynamic" }, TimeSpan.FromSeconds(10));
        var m = StateRx.Match(output);
        if (!m.Success) return VpnState.Unknown;
        string text = m.Groups[2].Value.Trim().ToLowerInvariant();
        if (m.Groups[1].Value == "0" || text.Contains("disconnected")) return VpnState.Disconnected;
        if (text == "connected") return VpnState.Connected;
        return VpnState.Connecting;
    }

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings s)
    {
        if (!File.Exists(KnownPaths.SophosCli)) throw new FileNotFoundException("Sophos Connect kurulu değil.");
        var args = new List<string> { "enable", "-n", p.Target };
        if (!string.IsNullOrEmpty(p.Username)) { args.Add("-u"); args.Add(p.Username); }
        if (!string.IsNullOrEmpty(password)) { args.Add("-p"); args.Add(password); }

        var (code, output) = await ProcessRunner.RunAsync(KnownPaths.SophosCli, args, TimeSpan.FromSeconds(90));
        if (code != 0)
            throw new InvalidOperationException("Sophos bağlantısı kurulamadı:\n" + Clean(output));
        return null;
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        var (code, output) = await ProcessRunner.RunAsync(KnownPaths.SophosCli,
            new[] { "disable", "-n", p.Target }, TimeSpan.FromSeconds(30));
        if (code != 0) throw new InvalidOperationException("Sophos bağlantısı kesilemedi:\n" + Clean(output));
    }

    public static async Task<List<string>> ListConnectionsAsync()
    {
        if (!File.Exists(KnownPaths.SophosCli)) return new();
        try
        {
            var (_, output) = await ProcessRunner.RunAsync(KnownPaths.SophosCli, new[] { "list" }, TimeSpan.FromSeconds(10));
            return output.Split('\n')
                .Select(l => l.TrimEnd('\r'))
                .SkipWhile(l => !l.TrimStart().StartsWith("Connections", StringComparison.OrdinalIgnoreCase))
                .Skip(1)
                .Where(l => l.StartsWith(" ") && l.Trim().Length > 0)
                .Select(l => l.Trim())
                .ToList();
        }
        catch { return new(); }
    }

    static string Clean(string s) => string.IsNullOrWhiteSpace(s) ? "(ayrıntı yok)" : s.Length > 600 ? s[..600] : s;
}

/// <summary>Windows'un kendi VPN bağlantıları (Ayarlar > Ağ > VPN): rasdial ile.</summary>
public sealed class WindowsVpnConnector : IVpnConnector
{
    public bool CanDisconnect => true;

    public Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics)
    {
        bool up = nics.Any(n => n.Up && string.Equals(n.Name, p.Target, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(up ? VpnState.Connected : VpnState.Disconnected);
    }

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings s)
    {
        var args = new List<string> { p.Target };
        if (!string.IsNullOrEmpty(p.Username))
        {
            args.Add(p.Username);
            args.Add(password ?? "");
        }
        var (code, output) = await ProcessRunner.RunAsync(KnownPaths.RasDial, args, TimeSpan.FromSeconds(90));
        if (code != 0) throw new InvalidOperationException($"Windows VPN bağlanamadı (kod {code}):\n{output}");
        return null;
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        await ProcessRunner.RunAsync(KnownPaths.RasDial, new[] { p.Target, "/disconnect" }, TimeSpan.FromSeconds(30));
    }

    /// <summary>Gerçek Windows VPN girişleri (F5 gibi başka istemcilerin oluşturdukları hariç).</summary>
    public static List<string> ListEntries() =>
        ReadPhonebook().Where(e => !IsForeignDevice(e.Device)).Select(e => e.Name).ToList();

    /// <summary>Bu girişi başka bir VPN programı mı oluşturmuş? (rasdial onlarla çalışmaz, hata 651)</summary>
    public static bool IsForeignDevice(string device) =>
        device.Contains("F5 Networks", StringComparison.OrdinalIgnoreCase);

    public static List<(string Name, string Device)> ReadPhonebook()
    {
        var entries = new List<(string Name, string Device)>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                 })
        {
            string pbk = Path.Combine(root, "Microsoft", "Network", "Connections", "Pbk", "rasphone.pbk");
            try
            {
                if (!File.Exists(pbk)) continue;
                string? name = null;
                string device = "";
                foreach (var line in File.ReadLines(pbk))
                {
                    var t = line.Trim();
                    if (t.StartsWith('[') && t.EndsWith(']') && t.Length > 2)
                    {
                        if (name != null) entries.Add((name, device));
                        name = t[1..^1];
                        device = "";
                    }
                    else if (t.StartsWith("Device=", StringComparison.OrdinalIgnoreCase) && device.Length == 0)
                        device = t["Device=".Length..];
                }
                if (name != null) entries.Add((name, device));
            }
            catch { }
        }
        return entries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }
}

/// <summary>BIG-IP Edge Client (F5): resmi f5fpc.exe ile tamamen otomatik.</summary>
public sealed class BigIpConnector : IVpnConnector
{
    // f5fpc -info çıktısı tablo biçiminde:
    //   session:   code:   status:
    //   4330988            1       session established
    static readonly Regex SessionRowRx = new(@"^\s*(\d+)\s+(?:\d+\s+)?(.*)$", RegexOptions.Multiline);

    static string? FindSessionId(string info)
    {
        var rows = SessionRowRx.Matches(info).Cast<Match>().ToList();
        var row = rows.FirstOrDefault(m => m.Groups[2].Value.Contains("established", StringComparison.OrdinalIgnoreCase))
                  ?? rows.FirstOrDefault();
        return row?.Groups[1].Value;
    }

    /// <summary>"https://vpn.ornek.com:443/x" → "vpn.ornek.com"</summary>
    static string BareHost(string target)
    {
        string h = HostOf(target);
        h = h[(h.IndexOf("://", StringComparison.Ordinal) + 3)..];
        int cut = h.IndexOfAny(new[] { ':', '/' });
        return cut > 0 ? h[..cut] : h;
    }

    public bool CanDisconnect => true;

    /// <summary>"_Common_APM_..._na - vpn.ornek.com" ya da "vpn.ornek.com" → "https://vpn.ornek.com"</summary>
    public static string HostOf(string target)
    {
        string t = target.Trim();
        int i = t.LastIndexOf(" - ", StringComparison.Ordinal);
        if (i >= 0) t = t[(i + 3)..].Trim();
        if (!t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            t = "https://" + t;
        return t;
    }

    // F5 bağlantısı, adı "..._na - <sunucu>" olan bir PPP arayüzü olarak görünür (bazı sürümlerde F5 sürücüsü olarak)
    static bool AdapterUp(IReadOnlyList<NicInfo> nics, string target)
    {
        string host = BareHost(target);
        return nics.Any(n => n.Up && n.HasIPv4 &&
            (n.Description.Contains("F5 Networks VPN", StringComparison.OrdinalIgnoreCase) ||
             (host.Length > 0 && n.Name.EndsWith(host, StringComparison.OrdinalIgnoreCase))));
    }

    public Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics) =>
        Task.FromResult(AdapterUp(nics, p.Target) ? VpnState.Connected : VpnState.Disconnected);

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings s)
    {
        if (!File.Exists(KnownPaths.F5Cli)) throw new FileNotFoundException("BIG-IP Edge Client (f5fpc.exe) bulunamadı.");

        var args = new List<string> { "-start", "/h", HostOf(p.Target), "/nb" };
        if (!string.IsNullOrEmpty(p.Username)) { args.Add("/u"); args.Add(p.Username); }
        if (!string.IsNullOrEmpty(password)) { args.Add("/p"); args.Add(password); }

        var (_, output) = await ProcessRunner.RunAsync(KnownPaths.F5Cli, args, TimeSpan.FromSeconds(60));
        if (Regex.IsMatch(output, @"error|fail|invalid|denied", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("F5 bağlantısı başlatılamadı:\n" + Trim(output));

        // Bağlantının kurulmasını bekle (giriş/MFA penceresi çıkarsa kullanıcı tamamlar)
        for (int i = 0; i < 45; i++)
        {
            await Task.Delay(1000);
            if (AdapterUp(Net.Snapshot(), p.Target)) return null;
        }
        return "F5 bağlantısı başlatıldı. Ek doğrulama isteniyorsa F5 penceresinden tamamlayın.";
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        var (_, info) = await ProcessRunner.RunAsync(KnownPaths.F5Cli, new[] { "-info" }, TimeSpan.FromSeconds(20));
        string? session = FindSessionId(info);
        if (session is null)
            throw new InvalidOperationException("Etkin F5 oturumu bulunamadı:\n" + Trim(info));
        var (_, output) = await ProcessRunner.RunAsync(KnownPaths.F5Cli,
            new[] { "-stop", "/s", session }, TimeSpan.FromSeconds(30));
        if (Regex.IsMatch(output, @"error|fail", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("F5 bağlantısı kesilemedi:\n" + Trim(output));
    }

    /// <summary>F5'in Windows telefon defterine eklediği sunucular.</summary>
    public static List<string> ListHosts() =>
        WindowsVpnConnector.ReadPhonebook()
            .Where(e => WindowsVpnConnector.IsForeignDevice(e.Device))
            .Select(e => HostOf(e.Name)[("https://".Length)..])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    static string Trim(string s) => string.IsNullOrWhiteSpace(s) ? "(ayrıntı yok)" : s.Trim().Length > 600 ? s.Trim()[..600] : s.Trim();
}
