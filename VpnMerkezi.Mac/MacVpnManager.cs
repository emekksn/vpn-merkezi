using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VpnMerkezi.Mac.Connectors;
using VpnMerkezi.Mac.Platform;
using VpnMerkezi.Models;

namespace VpnMerkezi.Mac;

/// <summary>Mac sürümünün bağlantı yöneticisi (Windows'taki VpnManager'ın sade karşılığı).</summary>
public sealed class MacVpnManager
{
    readonly SystemVpnConnector _system = new();
    readonly OpenConnectConnector _openConnect = new();
    readonly Dictionary<string, CancellationTokenSource> _ops = new();
    bool _refreshing;

    public ObservableCollection<VpnProfile> Profiles { get; } = new();

    public event Action<VpnProfile, string>? Info;
    public event Action<VpnProfile, string>? Error;
    public event Action? Refreshed;

    /// <summary>Mac'te desteklenen türler</summary>
    public static bool Supported(VpnKind k) => k is VpnKind.FortiClient or VpnKind.WindowsBuiltIn or VpnKind.WireGuard;

    public static string LabelOf(VpnKind k) => k switch
    {
        VpnKind.FortiClient => "Forti (OpenConnect)",
        VpnKind.WireGuard => "WireGuard",
        VpnKind.WindowsBuiltIn => "macOS VPN",
        _ => VpnProfile.LabelOf(k) + " (Mac'te desteklenmiyor)",
    };

    IMacConnector? For(VpnProfile p) => p.Kind switch
    {
        VpnKind.FortiClient => _openConnect,
        VpnKind.WindowsBuiltIn or VpnKind.WireGuard => _system,
        _ => null,
    };

    public void Load()
    {
        Profiles.Clear();
        foreach (var p in MacStorage.Load())
        {
            p.HasPassword = Keychain.Has(p.Id);
            Profiles.Add(p);
        }
    }

    public void Save() => MacStorage.Save(Profiles);

    public async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            foreach (var p in Profiles.ToList())
            {
                if (p.IsBusy) continue;
                var c = For(p);
                VpnState s;
                try { s = c == null ? VpnState.Unknown : await c.GetStateAsync(p); }
                catch { s = VpnState.Unknown; }
                if (!p.IsBusy) p.State = s;
            }
        }
        finally
        {
            _refreshing = false;
            Refreshed?.Invoke();
        }
    }

    public Task ToggleAsync(VpnProfile p) =>
        p.IsBusy ? CancelAsync(p) : p.State == VpnState.Connected ? DisconnectAsync(p) : ConnectAsync(p);

    public async Task CancelAsync(VpnProfile p)
    {
        if (_ops.TryGetValue(p.Id, out var cts)) cts.Cancel();
        var c = For(p);
        if (c != null) { try { await c.DisconnectAsync(p); } catch { } }
        Info?.Invoke(p, $"{p.DisplayName}: bağlanma iptal edildi.");
    }

    public async Task ConnectAsync(VpnProfile p)
    {
        if (p.IsBusy) return;
        var c = For(p);
        if (c == null) { Error?.Invoke(p, $"{p.KindLabel} Mac sürümünde henüz desteklenmiyor."); return; }

        // Aynı anda tek VPN: açık olanları kapat
        foreach (var o in Profiles.Where(o => o != p && o.State == VpnState.Connected).ToList())
            await DisconnectAsync(o);

        string? password = null;
        if (p.HasPassword) { try { password = await Keychain.ReadAsync(p.Id); } catch { } }

        p.IsBusy = true;
        p.State = VpnState.Connecting;
        using var cts = new CancellationTokenSource();
        _ops[p.Id] = cts;
        try
        {
            string? msg = await c.ConnectAsync(p, password, cts.Token);
            if (!string.IsNullOrEmpty(msg)) Info?.Invoke(p, msg);
            Save(); // ilk bağlantıda öğrenilen sertifika izi kalıcı olsun
        }
        catch (OperationCanceledException ex) { Info?.Invoke(p, ex.Message); }
        catch (Exception ex) { Error?.Invoke(p, ex.Message); }
        finally
        {
            password = null;
            _ops.Remove(p.Id);
            p.IsBusy = false;
        }
        await RefreshAsync();
    }

    public async Task DisconnectAsync(VpnProfile p)
    {
        var c = For(p);
        if (c == null || p.IsBusy) return;
        p.IsBusy = true;
        try { await c.DisconnectAsync(p); }
        catch (Exception ex) { Error?.Invoke(p, ex.Message); }
        finally { p.IsBusy = false; }
        await RefreshAsync();
    }

    /// <summary>macOS'ta tanımlı ama listede olmayan sistem VPN'leri (WireGuard tünelleri dahil).</summary>
    public async Task<List<VpnProfile>> DiscoverAsync()
    {
        var found = new List<VpnProfile>();
        foreach (var s in await SystemVpnConnector.ListAsync(fresh: true))
        {
            if (Profiles.Any(p => p.Target == s.Name && p.Kind is VpnKind.WindowsBuiltIn or VpnKind.WireGuard)) continue;
            bool wg = SystemVpnConnector.IsWireGuard(s);
            found.Add(new VpnProfile
            {
                Kind = wg ? VpnKind.WireGuard : VpnKind.WindowsBuiltIn,
                Target = s.Name,
                Name = (wg ? "WireGuard · " : "") + s.Name,
            });
        }
        return found;
    }
}
