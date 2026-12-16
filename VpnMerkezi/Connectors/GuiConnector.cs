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

    public bool CanDisconnect => false;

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
        return Task.FromResult(up ? VpnState.Connected : VpnState.Disconnected);
    }

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings s)
    {
        string exe = ResolveExe(p);
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            throw new FileNotFoundException($"Program bulunamadı: {exe}");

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

    public Task DisconnectAsync(VpnProfile p) =>
        throw new NotSupportedException($"{p.KindLabel} bağlantısını kendi penceresinden kesin.");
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
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Arguments = args ?? "" })?.Dispose();
            return LaunchResult.Started;
        }

        IntPtr h = FindMainWindow(pids, titleHint);
        if (h == IntPtr.Zero) return LaunchResult.RunningInTray;

        ShowWindow(h, IsIconic(h) ? SW_RESTORE : SW_SHOW);
        SetForegroundWindow(h);
        return LaunchResult.Activated;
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
