using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VpnMerkezi.Models;

namespace VpnMerkezi.Connectors;

/// <summary>
/// OpenVPN (topluluk sürümü, OpenVPN GUI): profiller .ovpn dosyalarıdır.
/// Bağlan/Kes OpenVPN GUI'nin kendi komut satırıyla yapılır (--command connect/disconnect);
/// kullanıcı adı/şifre OpenVPN GUI'nin kendi penceresinde sorulur (orada "şifreyi kaydet" seçilebilir).
/// Durum, OpenVPN'in o profil için tuttuğu günlükten okunur.
/// </summary>
public sealed class OpenVpnConnector : IVpnConnector
{
    public bool CanDisconnect => true;

    static string UserDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenVPN");

    /// <summary>OpenVPN GUI'nin tanıdığı profil adları (dosya adı, uzantısız).</summary>
    public static List<string> ListConfigs()
    {
        var names = new List<string>();
        foreach (var dir in new[] { Path.Combine(UserDir, "config"), KnownPaths.OpenVpnConfigDir })
        {
            try
            {
                if (Directory.Exists(dir))
                    names.AddRange(Directory.GetFiles(dir, "*.ovpn", SearchOption.AllDirectories)
                        .Select(Path.GetFileNameWithoutExtension).OfType<string>());
            }
            catch { }
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string Name(VpnProfile p) => Path.GetFileNameWithoutExtension(p.Target.Trim());

    public Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics)
    {
        // OpenVPN bağdaştırıcısı (TAP / Wintun / DCO) açık mı — Sophos'un kendi TAP'ı sayılmaz
        bool anyUp = nics.Any(n => n.Up && n.HasIPv4 &&
            !n.Description.Contains("Sophos", StringComparison.OrdinalIgnoreCase) &&
            (n.Description.Contains("TAP-Windows", StringComparison.OrdinalIgnoreCase) ||
             n.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
             n.Description.Contains("OpenVPN", StringComparison.OrdinalIgnoreCase)));
        if (!anyUp) return Task.FromResult(VpnState.Disconnected);
        return Task.FromResult(LogSaysConnected(Name(p)) ? VpnState.Connected : VpnState.Disconnected);
    }

    /// <summary>Bu profilin günlüğünde son "bağlandı" satırı, son "kapandı" satırından sonra mı.</summary>
    static bool LogSaysConnected(string name)
    {
        try
        {
            string log = Path.Combine(UserDir, "log", name + ".log");
            if (!File.Exists(log)) return false;
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(Math.Max(0, fs.Length - 64 * 1024), SeekOrigin.Begin);
            string text = new StreamReader(fs).ReadToEnd();
            int up = text.LastIndexOf("Initialization Sequence Completed", StringComparison.Ordinal);
            int down = Math.Max(text.LastIndexOf("process exiting", StringComparison.OrdinalIgnoreCase),
                                text.LastIndexOf("SIGTERM", StringComparison.Ordinal));
            return up >= 0 && up > down;
        }
        catch { return false; }
    }

    static void Gui(string args)
    {
        string exe = KnownPaths.OpenVpnGui;
        if (!File.Exists(exe)) throw new FileNotFoundException("OpenVPN GUI kurulu değil (openvpn.net / OpenVPN topluluk sürümü).");
        Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
        })?.Dispose();
    }

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings settings)
    {
        string name = Name(p);
        bool running = Process.GetProcessesByName("openvpn-gui").Length > 0;
        // Çalışmıyorsa --connect ile başlat; çalışıyorsa var olan OpenVPN GUI'ye komut gönder
        Gui(running ? $"--command connect \"{name}\"" : $"--connect \"{name}.ovpn\"");
        await Task.Delay(300);
        return $"OpenVPN: {name} bağlanıyor. Kullanıcı adı / şifre sorulursa OpenVPN penceresinden girin (orada kaydedebilirsiniz).";
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        Gui($"--command disconnect \"{Name(p)}\"");
        await Task.Delay(300);
    }
}
