using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using VpnMerkezi.Models;

namespace VpnMerkezi.Connectors;

public interface IVpnConnector
{
    /// <summary>Bu uygulama bağlantıyı kendisi kesebiliyor mu?</summary>
    bool CanDisconnect { get; }
    Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics);
    /// <summary>Bağlanır; kullanıcıya gösterilecek bir bilgi mesajı döndürebilir.</summary>
    Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings settings);
    Task DisconnectAsync(VpnProfile p);
}

public sealed record NicInfo(string Name, string Description, bool Up, bool HasIPv4);

public static class Net
{
    public static List<NicInfo> Snapshot()
    {
        var list = new List<NicInfo>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            bool ip = false;
            try
            {
                ip = n.GetIPProperties().UnicastAddresses.Any(a =>
                    a.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal));
            }
            catch { }
            list.Add(new NicInfo(n.Name, n.Description, n.OperationalStatus == OperationalStatus.Up, ip));
        }
        return list;
    }
}

public static class KnownPaths
{
    static string PF => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static string PF86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    public static string WireGuardExe => Path.Combine(PF, "WireGuard", "wireguard.exe");
    public static string WireGuardConfigDir => Path.Combine(PF, "WireGuard", "Data", "Configurations");
    /// <summary>Kurulu FortiClient (sürüm ne olursa olsun): kurulum klasörü kayıt defterinden okunur.</summary>
    public static string FortiExe
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Fortinet\FortiClient");
                if (k?.GetValue("INSTALLDIR") is string dir && File.Exists(Path.Combine(dir, "FortiClient.exe")))
                    return Path.Combine(dir, "FortiClient.exe");
            }
            catch { }
            return Path.Combine(PF, "Fortinet", "FortiClient", "FortiClient.exe");
        }
    }
    public static string GlobalProtectExe => Path.Combine(PF, "Palo Alto Networks", "GlobalProtect", "PanGPA.exe");
    public static string F5Cli => Path.Combine(PF86, "F5 VPN", "f5fpc.exe");
    public static string OpenVpnGui => Path.Combine(PF, "OpenVPN", "bin", "openvpn-gui.exe");
    public static string OpenVpnConfigDir => Path.Combine(PF, "OpenVPN", "config");
    public static string RasDial => Path.Combine(Environment.SystemDirectory, "rasdial.exe");

    public static string SophosCli
    {
        get
        {
            string a = Path.Combine(PF86, "Sophos", "Connect", "sccli.exe");
            return File.Exists(a) ? a : Path.Combine(PF, "Sophos", "Connect", "sccli.exe");
        }
    }
}

public static class ProcessRunner
{
    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static async Task<(int Code, string Output)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} başlatılamadı.");
        p.StandardInput.Close(); // şifre sorarsa takılı kalmasın
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();

        using var cts = new CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException($"{Path.GetFileName(exe)} {timeout.TotalSeconds:0} saniye içinde yanıt vermedi.");
        }
        return (p.ExitCode, ((await outTask) + "\n" + (await errTask)).Trim());
    }

    /// <summary>Yönetici olarak çalıştırır (gerekirse UAC sorar). Çıkış kodunu döndürür.</summary>
    public static async Task<int> RunElevatedAsync(string exe, IReadOnlyList<string> args)
    {
        if (IsElevated)
        {
            var r = await RunAsync(exe, args, TimeSpan.FromSeconds(60));
            return r.Code;
        }

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = string.Join(" ", args.Select(Quote)),
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        Process? p;
        try { p = Process.Start(psi); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Yönetici izni verilmedi.");
        }
        if (p is null) return -1;
        using (p)
        {
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
    }

    static string Quote(string a) =>
        a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? a : "\"" + a.Replace("\"", "\\\"") + "\"";
}
