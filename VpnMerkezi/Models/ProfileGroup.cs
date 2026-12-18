using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;

namespace VpnMerkezi.Models;

/// <summary>
/// Ana ekranda açılıp kapanan kart: bir VPN türü (ör. "FortiClient VPN · 26") ya da
/// sekmelerdeki tek kart (Favoriler, Bağlı).
/// </summary>
public sealed class ProfileGroup : Observable
{
    bool _expanded;
    readonly string? _title, _badge, _color;

    public ProfileGroup(VpnKind kind, bool expanded) : this(kind.ToString(), expanded)
    {
        Kind = kind;
    }

    /// <summary>Türden bağımsız kart (Favoriler / Bağlı).</summary>
    public ProfileGroup(string key, string title, string badge, string color) : this(key, true)
    {
        Kind = VpnKind.Custom;
        _title = title; _badge = badge; _color = color;
    }

    ProfileGroup(string key, bool expanded)
    {
        Key = key;
        _expanded = expanded;
        Items.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (VpnProfile p in e.NewItems) p.PropertyChanged += OnItemChanged;
            if (e.OldItems != null) foreach (VpnProfile p in e.OldItems) p.PropertyChanged -= OnItemChanged;
            RaiseCounts();
        };
    }

    /// <summary>Açık/kapalı durumunun ayarlarda saklandığı ad.</summary>
    public string Key { get; }
    public VpnKind Kind { get; }
    public string Title => _title ?? VpnProfile.LabelOf(Kind);
    public ObservableCollection<VpnProfile> Items { get; } = new();

    /// <summary>Başlıktaki renkli rozetin harfi ve rengi: türler bir bakışta ayırt edilsin.</summary>
    public string Badge => _badge ?? Kind switch
    {
        VpnKind.WireGuard => "W",
        VpnKind.Sophos => "S",
        VpnKind.FortiClient => "F",
        VpnKind.GlobalProtect => "G",
        VpnKind.BigIp => "F5",
        VpnKind.OpenVpn => "O",
        VpnKind.WindowsBuiltIn => "Win",
        _ => "•",
    };

    /// <summary>Programın gerçek simgesi (kuruluysa). Yoksa renkli harf rozeti gösterilir.</summary>
    public System.Windows.Media.ImageSource? Logo => _badge == null ? Services.AppIcons.For(Kind) : null;
    public bool HasLogo => Logo != null;

    public string BadgeColor => _color ?? Kind switch
    {
        VpnKind.WireGuard => "#B91C1C",
        VpnKind.Sophos => "#1D4ED8",
        VpnKind.FortiClient => "#EA580C",
        VpnKind.GlobalProtect => "#0891B2",
        VpnKind.BigIp => "#7C3AED",
        VpnKind.OpenVpn => "#EA7E20",
        VpnKind.WindowsBuiltIn => "#0369A1",
        _ => "#64748B",
    };

    public bool IsExpanded
    {
        get => _expanded;
        set { if (Set(ref _expanded, value)) Raise(nameof(Chevron)); }
    }

    /// <summary>Segoe Fluent ok simgesi: açıkken aşağı, kapalıyken sağa.</summary>
    public string Chevron => _expanded ? "" : "";

    public int ConnectedCount => Items.Count(p => p.State == VpnState.Connected);
    public bool AnyConnected => ConnectedCount > 0;

    /// <summary>Başlıktaki sağ bilgi: kaç bağlantı, varsa hangisi bağlı.</summary>
    public string Summary
    {
        get
        {
            var on = Items.Where(p => p.State == VpnState.Connected).Select(p => p.DisplayName).ToList();
            return on.Count > 0 && _title == null ? "Bağlı: " + string.Join(", ", on) : $"{Items.Count}";
        }
    }

    void OnItemChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VpnProfile.State) or nameof(VpnProfile.Name)) RaiseCounts();
    }

    void RaiseCounts()
    {
        Raise(nameof(ConnectedCount));
        Raise(nameof(AnyConnected));
        Raise(nameof(Summary));
    }
}
