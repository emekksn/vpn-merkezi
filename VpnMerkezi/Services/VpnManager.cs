using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VpnMerkezi.Connectors;
using VpnMerkezi.Models;

namespace VpnMerkezi.Services;

public sealed class VpnManager
{
    readonly Dictionary<VpnKind, IVpnConnector> _connectors = new()
    {
        [VpnKind.WireGuard] = new WireGuardConnector(),
        [VpnKind.Sophos] = new SophosConnector(),
        [VpnKind.BigIp] = new BigIpConnector(),
        [VpnKind.WindowsBuiltIn] = new WindowsVpnConnector(),
        [VpnKind.FortiClient] = new GuiConnector(VpnKind.FortiClient),
        [VpnKind.GlobalProtect] = new GuiConnector(VpnKind.GlobalProtect),
        [VpnKind.Custom] = new GuiConnector(VpnKind.Custom),
        [VpnKind.OpenVpn] = new OpenVpnConnector(),
    };

    bool _refreshing;

    public ObservableCollection<VpnProfile> Profiles { get; } = new();
    public AppSettings Settings { get; private set; } = new();

    /// <summary>Bağlantı kuruldu / koptu bildirimleri.</summary>
    public event Action<VpnProfile, VpnState>? StateChanged;
    public event Action? Refreshed;
    public event Action<VpnProfile, string>? Info;
    public event Action<VpnProfile, string>? Error;

    /// <summary>Kullanıcıya evet/hayır sorusu (arayüz tarafından atanır).</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;

    readonly IVpnConnector _openConnect = new OpenConnect.OpenConnectConnector();

    public IVpnConnector For(VpnProfile p) => p.UsesOpenConnect ? _openConnect : _connectors[p.Kind];

    public void Load()
    {
        Settings = Storage.LoadSettings();
        Profiles.Clear();
        var foreign = WindowsVpnConnector.ReadPhonebook()
            .Where(e => WindowsVpnConnector.IsForeignDevice(e.Device))
            .Select(e => e.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool migrated = false;

        foreach (var p in Storage.LoadProfiles())
        {
            // Eski sürümde "Windows VPN" olarak eklenmiş F5 girişlerini BIG-IP türüne taşı (şifre korunur)
            if (p.Kind == VpnKind.WindowsBuiltIn && foreign.Contains(p.Target))
            {
                string host = BigIpConnector.HostOf(p.Target)["https://".Length..];
                if (p.Name == p.Target) p.Name = "BIG-IP · " + host;
                p.Kind = VpnKind.BigIp;
                p.Target = host;
                migrated = true;
            }
            p.HasPassword = CredentialStore.Has(p.Id);
            Profiles.Add(p);
        }
        // Bir kerelik: var olan Forti bağlantılarını OpenConnect yöntemine geçir
        if (!Settings.FortiOpenConnectMigrated)
        {
            foreach (var p in Profiles.Where(p => p.Kind == VpnKind.FortiClient && p.FortiMethod != "OpenConnect"))
            {
                p.FortiMethod = "OpenConnect";
                migrated = true;
            }
            Settings.FortiOpenConnectMigrated = true;
            SaveSettings();
        }
        if (migrated) Save();
    }

    public void Save() => Storage.SaveProfiles(Profiles);
    public void SaveSettings() => Storage.SaveSettings(Settings);

    public async Task RefreshAsync()
    {
        if (_refreshing) { _again = true; return; } // bitince bir kez daha çalışsın (sonucu kaçırma)
        _refreshing = true;
        try
        {
            var list = Profiles.ToList();
            var results = await Task.Run(async () =>
            {
                var nics = Net.Snapshot();
                var tasks = list.Where(p => !p.IsBusy).Select(async p =>
                {
                    try { return (p, await For(p).GetStateAsync(p, nics)); }
                    catch { return (p, VpnState.Unknown); }
                });
                return await Task.WhenAll(tasks);
            });

            foreach (var (p, s) in results)
            {
                if (p.IsBusy) continue;
                var old = p.State;
                if (old == s) continue;
                p.State = s;
                bool cameUp = s == VpnState.Connected && old != VpnState.Unknown;
                bool wentDown = old == VpnState.Connected && s == VpnState.Disconnected;
                if (cameUp || wentDown) StateChanged?.Invoke(p, s);
            }
        }
        finally
        {
            _refreshing = false;
            Refreshed?.Invoke();
        }
        if (_again) { _again = false; await RefreshAsync(); }
    }
    bool _again;

    /// <summary>Bağlan/Kes sonrası: durum değişene dek yarım saniyede bir yenile (en çok <paramref name="seconds"/> sn).</summary>
    async Task WatchAsync(VpnProfile p, VpnState from, int seconds)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            await RefreshAsync();
            if (p.State != from && p.State != VpnState.Connecting && p.State != VpnState.Unknown) return;
            await Task.Delay(500);
        }
    }

    public Task ToggleAsync(VpnProfile p, IntPtr ownerHwnd) =>
        p.IsBusy ? CancelAsync(p)
        : p.State == VpnState.Connected ? DisconnectAsync(p) : ConnectAsync(p, ownerHwnd);

    readonly Dictionary<string, CancellationTokenSource> _ops = new();

    /// <summary>Süren bağlanma işlemini durdurur (Forti'de FortiClient'a da iptal gönderilir).</summary>
    public async Task CancelAsync(VpnProfile p)
    {
        if (_ops.TryGetValue(p.Id, out var cts)) cts.Cancel();
        if (p.UsesOpenConnect)
        {
            try { await OpenConnect.OcClient.DisconnectAsync(p.Id); } catch { }
        }
        else if (p.Kind == VpnKind.FortiClient)
        {
            try { await Connectors.FortiDirect.CancelAsync(); } catch { }
        }
        Info?.Invoke(p, $"{p.DisplayName}: bağlanma iptal edildi.");
    }

    /// <summary>Kayıtlı şifreyi (gerekirse Windows Hello onayıyla) okur. Onay verilmezse null.</summary>
    public async Task<(bool Ok, string? Password)> GetPasswordAsync(VpnProfile p, IntPtr ownerHwnd)
    {
        if (!p.HasPassword) return (true, null);
        if (Settings.RequireHello &&
            !await HelloGate.VerifyAsync(ownerHwnd, $"\"{p.Name}\" şifresini kullanmak için kimliğinizi doğrulayın"))
            return (false, null);
        return (true, CredentialStore.ReadPassword(p.Id));
    }

    public async Task ConnectAsync(VpnProfile p, IntPtr ownerHwnd)
    {
        if (p.IsBusy) return;

        var (ok, password) = await GetPasswordAsync(p, ownerHwnd);
        if (!ok) return;

        if (Settings.ExclusiveConnect)
        {
            var others = Profiles.Where(o => o != p && o.State == VpnState.Connected).ToList();
            var manual = others.Where(o => !For(o).CanDisconnect).ToList();
            if (manual.Count > 0 && !Confirm(
                    "Şu VPN'ler hâlâ açık ve bu uygulama onları kendisi kapatamıyor:\n\n" +
                    string.Join("\n", manual.Select(o => "•  " + o.Name)) +
                    "\n\nAynı anda iki VPN açıkken bağlantı sorunları olabilir. Yine de bağlanılsın mı?"))
                return;

            foreach (var o in others.Where(o => For(o).CanDisconnect))
                await DisconnectAsync(o);
        }

        p.IsBusy = true;
        p.State = VpnState.Connecting;
        bool started = false;
        using var cts = new CancellationTokenSource();
        _ops[p.Id] = cts;
        try
        {
            // İptal'e basılırsa beklemeyi hemen bırak (arkadaki işlem kendi kendine sonlanır)
            var work = For(p).ConnectAsync(p, password, Settings);
            var done = await Task.WhenAny(work, Task.Delay(Timeout.Infinite, cts.Token));
            if (done != work)
            {
                _ = work.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // sonradan gelen hatayı yut
                p.State = VpnState.Disconnected;
            }
            else
            {
                string? msg = await work;
                if (cts.IsCancellationRequested) p.State = VpnState.Disconnected;
                else
                {
                    if (!string.IsNullOrEmpty(msg)) Info?.Invoke(p, msg);
                    started = true;
                    if (p.UsesOpenConnect) Save(); // ilk bağlantıda öğrenilen sertifika izi kalıcı olsun
                }
            }
        }
        catch (OperationCanceledException ex)
        {
            p.State = VpnState.Disconnected;
            Info?.Invoke(p, ex.Message);
        }
        catch (Exception ex)
        {
            p.State = VpnState.Disconnected;
            Error?.Invoke(p, ex.Message);
        }
        finally
        {
            password = null;
            _ops.Remove(p.Id);
            p.IsBusy = false;
        }
        // Bağlantı birkaç saniye sonra (ör. token girildikten sonra) kurulabilir: hemen yakalamak için sık denetle
        if (started) await WatchAsync(p, VpnState.Disconnected, 60);
        else await RefreshAsync();
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        if (p.IsBusy) return;
        var c = For(p);
        if (!c.CanDisconnect)
        {
            // Kesemiyoruz: istemcinin var olan penceresini öne getir (yeni kopya açmadan)
            var result = LaunchResult.RunningInTray;
            try
            {
                string exe = p.Kind switch
                {
                    VpnKind.FortiClient => string.IsNullOrWhiteSpace(p.ExePath) ? KnownPaths.FortiExe : p.ExePath,
                    VpnKind.GlobalProtect => string.IsNullOrWhiteSpace(p.ExePath) ? KnownPaths.GlobalProtectExe : p.ExePath,
                    _ => p.ExePath,
                };
                if (File.Exists(exe))
                    result = ClientLauncher.LaunchOrActivate(exe, p.Arguments, ClientLauncher.TitleHint(p.Kind));
            }
            catch { }
            Info?.Invoke(p, result == LaunchResult.RunningInTray
                ? $"{p.KindLabel} penceresi bulunamadı; tepsideki simgesinden açıp Disconnect'e basın."
                : $"{p.KindLabel} penceresi öne getirildi, oradan Disconnect'e basın.");
            return;
        }

        p.IsBusy = true;
        try { await c.DisconnectAsync(p); }
        catch (OperationCanceledException ex) { Info?.Invoke(p, ex.Message); }
        catch (Exception ex) { Error?.Invoke(p, ex.Message); }
        finally { p.IsBusy = false; }
        await WatchAsync(p, VpnState.Connected, 15);
    }
}

public static class Discovery
{
    /// <summary>Sistemde bulunan ama listede olmayan VPN'leri döndürür.</summary>
    /// <param name="askElevate">WireGuard tünelleri yalnızca yönetici izniyle okunabiliyorsa kullanıcıya sorar.</param>
    public static async Task<List<VpnProfile>> FindNewAsync(IReadOnlyCollection<VpnProfile> existing, Func<bool>? askElevate = null)
    {
        var found = new List<VpnProfile>();

        bool Exists(VpnKind k, string target) => existing.Concat(found).Any(e =>
            e.Kind == k && string.Equals(e.Target, target, StringComparison.OrdinalIgnoreCase));
        bool KindExists(VpnKind k) => existing.Concat(found).Any(e => e.Kind == k);

        foreach (var c in await SophosConnector.ListConnectionsAsync())
            if (!Exists(VpnKind.Sophos, c))
                found.Add(new VpnProfile { Kind = VpnKind.Sophos, Target = c, Name = "Sophos · " + c });

        var tunnels = WireGuardTunnels(out bool dirReadable);
        if (!dirReadable && File.Exists(KnownPaths.WireGuardExe) && !KindExists(VpnKind.WireGuard) && askElevate?.Invoke() == true)
            tunnels.AddRange(await ListWireGuardTunnelsElevatedAsync());

        foreach (var t in tunnels.Distinct(StringComparer.OrdinalIgnoreCase))
            if (!Exists(VpnKind.WireGuard, t))
                found.Add(new VpnProfile { Kind = VpnKind.WireGuard, Target = t, Name = "WireGuard · " + t });

        foreach (var h in BigIpConnector.ListHosts())
            if (!Exists(VpnKind.BigIp, h))
                found.Add(new VpnProfile { Kind = VpnKind.BigIp, Target = h, Name = "BIG-IP · " + h });

        foreach (var e in WindowsVpnConnector.ListEntries())
            if (!Exists(VpnKind.WindowsBuiltIn, e))
                found.Add(new VpnProfile { Kind = VpnKind.WindowsBuiltIn, Target = e, Name = e });

        // FortiClient: her tanımlı bağlantı (müşteri) ayrı satır; hiç yoksa tek genel satır
        var forti = File.Exists(KnownPaths.FortiExe) ? FortiTunnels.List() : new();
        foreach (var t in forti)
            if (!Exists(VpnKind.FortiClient, t.Name))
                found.Add(new VpnProfile { Kind = VpnKind.FortiClient, Target = t.Name, Name = "Forti · " + t.Name });
        if (File.Exists(KnownPaths.FortiExe) && forti.Count == 0 && !KindExists(VpnKind.FortiClient))
            found.Add(new VpnProfile { Kind = VpnKind.FortiClient, Name = "FortiClient VPN" });

        // OpenVPN GUI: her .ovpn profili ayrı satır
        if (File.Exists(KnownPaths.OpenVpnGui))
            foreach (var c in OpenVpnConnector.ListConfigs())
                if (!Exists(VpnKind.OpenVpn, c))
                    found.Add(new VpnProfile { Kind = VpnKind.OpenVpn, Target = c, Name = "OpenVPN · " + c });

        if (File.Exists(KnownPaths.GlobalProtectExe) && !KindExists(VpnKind.GlobalProtect))
            found.Add(new VpnProfile { Kind = VpnKind.GlobalProtect, Name = "GlobalProtect" });

        return found;
    }

    /// <summary>Etkin WireGuard tünelleri + (yönetici olarak çalışıyorsa) WireGuard'a eklenmiş tüm tüneller.</summary>
    public static List<string> WireGuardTunnels() => WireGuardTunnels(out _);

    public static List<string> WireGuardTunnels(out bool dirReadable)
    {
        var names = new List<string>();
        dirReadable = false;
        try
        {
            names.AddRange(Net.Snapshot()
                .Where(n => n.Description.StartsWith("WireGuard Tunnel", StringComparison.OrdinalIgnoreCase))
                .Select(n => n.Name));
        }
        catch { }
        try
        {
            // Not: yönetici olmayan kullanıcıya bu klasör "yok" görünür (Directory.Exists = false),
            // bu yüzden yalnızca gerçekten listelenebildiğinde "okundu" sayılır.
            names.AddRange(Directory.GetFiles(KnownPaths.WireGuardConfigDir, "*.conf.dpapi")
                .Select(f => Path.GetFileName(f)[..^".conf.dpapi".Length]));
            dirReadable = true;
        }
        catch { /* yönetici değilse klasör okunamaz */ }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// WireGuard tünel klasörü yalnızca yöneticiye açık. Tek seferlik yönetici izniyle yalnızca
    /// dosya adlarını (tünel adlarını) geçici bir dosyaya yazdırıp okur; tünel içeriğine dokunmaz.
    /// </summary>
    static async Task<List<string>> ListWireGuardTunnelsElevatedAsync()
    {
        string outFile = Path.Combine(Path.GetTempPath(), $"vpnmerkezi-wg-{Guid.NewGuid():N}.txt");
        try
        {
            string script = $"Get-ChildItem -LiteralPath '{KnownPaths.WireGuardConfigDir}' -Filter *.conf.dpapi | " +
                            $"ForEach-Object {{ $_.Name -replace '\\.conf\\.dpapi$','' }} | Set-Content -LiteralPath '{outFile}' -Encoding UTF8";
            int code = await ProcessRunner.RunElevatedAsync("powershell.exe",
                new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", script });
            if (code != 0 || !File.Exists(outFile)) return new();
            return File.ReadAllLines(outFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        }
        catch (OperationCanceledException) { return new(); } // kullanıcı izin vermedi
        finally { try { File.Delete(outFile); } catch { } }
    }
}
