using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VpnMerkezi.Connectors;
using VpnMerkezi.Models;

namespace VpnMerkezi.Services;

/// <summary>
/// VPN programlarının gerçek simgeleri: bilgisayarda kurulu programın kendi exe'sinden okunur
/// (dağıtmıyoruz, yalnızca yerelde gösteriyoruz). Program kurulu değilse null döner; o zaman harf rozeti gösterilir.
/// </summary>
public static class AppIcons
{
    static readonly Dictionary<VpnKind, ImageSource?> Cache = new();

    static string PF => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static string PF86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    static string? ExeOf(VpnKind k) => k switch
    {
        VpnKind.WireGuard => KnownPaths.WireGuardExe,
        VpnKind.Sophos => FirstExisting(Path.Combine(PF86, "Sophos", "Connect", "GUI", "scgui.exe"),
                                        Path.Combine(PF, "Sophos", "Connect", "GUI", "scgui.exe")),
        VpnKind.FortiClient => KnownPaths.FortiExe,
        VpnKind.GlobalProtect => KnownPaths.GlobalProtectExe,
        VpnKind.BigIp => FirstExisting(Path.Combine(PF86, "F5 VPN", "f5fpclientW.exe"), Path.Combine(PF, "F5 VPN", "f5fpclientW.exe")),
        VpnKind.OpenVpn => KnownPaths.OpenVpnGui,
        VpnKind.WindowsBuiltIn => Path.Combine(Environment.SystemDirectory, "rasphone.exe"),
        _ => null,
    };

    static string? FirstExisting(params string[] paths)
    {
        foreach (var p in paths) if (File.Exists(p)) return p;
        return null;
    }

    public static ImageSource? For(VpnKind k)
    {
        if (Cache.TryGetValue(k, out var img)) return img;
        img = null;
        try
        {
            string? exe = ExeOf(k);
            if (exe != null && File.Exists(exe))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (icon != null)
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    img = src;
                }
            }
        }
        catch { img = null; }
        Cache[k] = img;
        return img;
    }
}
