using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace VpnMerkezi.Models;

public enum VpnKind { WireGuard, Sophos, FortiClient, GlobalProtect, BigIp, WindowsBuiltIn, Custom, OpenVpn }

public enum VpnState { Unknown, Disconnected, Connecting, Connected }

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>Bir VPN bağlantısı. Şifre burada DEĞİL, Windows Kimlik Bilgisi Yöneticisi'nde tutulur.</summary>
public sealed class VpnProfile : Observable
{
    string _name = "", _target = "", _username = "";
    VpnKind _kind;
    VpnState _state = VpnState.Unknown;
    bool _busy, _hasPassword;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get => _name; set { if (Set(ref _name, value)) { Raise(nameof(DisplayName)); Raise(nameof(Detail)); } } }

    /// <summary>Grup içinde gösterilen ad: grup başlığı türü zaten söylediği için "Forti · " gibi önekler atılır.</summary>
    [JsonIgnore]
    public string DisplayName
    {
        get
        {
            int i = _name.IndexOf(" · ", StringComparison.Ordinal);
            return i > 0 && i < _name.Length - 3 ? _name[(i + 3)..] : _name;
        }
    }

    public VpnKind Kind
    {
        get => _kind;
        set { if (Set(ref _kind, value)) { Raise(nameof(KindLabel)); Raise(nameof(Subtitle)); } }
    }

    /// <summary>Türe göre: tünel adı / .conf yolu, Sophos bağlantı adı, portal adresi, Windows VPN adı ya da bağdaştırıcı adı.</summary>
    public string Target
    {
        get => _target;
        set { if (Set(ref _target, value)) { Raise(nameof(Subtitle)); Raise(nameof(Detail)); } }
    }

    public string Username { get => _username; set { if (Set(ref _username, value)) Raise(nameof(Detail)); } }
    public string ExePath { get; set; } = "";
    public string Arguments { get; set; } = "";
    public bool AutoFill { get; set; } = true;

    bool _favorite;
    /// <summary>Favoriler sekmesinde gösterilir.</summary>
    public bool IsFavorite { get => _favorite; set { if (Set(ref _favorite, value)) Raise(nameof(FavoriteGlyph)); } }
    /// <summary>Dolu / boş yıldız simgesi</summary>
    [JsonIgnore] public string FavoriteGlyph => _favorite ? "" : "";
    public bool AutoSubmit { get; set; }

    /// <summary>Forti bağlantı yöntemi: "OpenConnect" (varsayılan, FortiClient olmadan) ya da "" (FortiClient ile).</summary>
    public string FortiMethod { get; set; } = "OpenConnect";
    [JsonIgnore] public bool UsesOpenConnect => Kind == VpnKind.FortiClient && FortiMethod == "OpenConnect";
    /// <summary>OpenConnect için sunucu adresi (host:port). Boşsa FortiClient'taki aynı adlı bağlantıdan okunur.</summary>
    public string Gateway { get; set; } = "";
    /// <summary>İlk bağlantıda görülen sunucu sertifikasının izi; sonraki bağlantılarda yalnızca bu kabul edilir.</summary>
    public string ServerCert { get; set; } = "";

    string _note = "";
    /// <summary>Serbest not (ör. token hangi uygulamadan alınır). Şifre yazılmamalı: diske düz metin kaydedilir.</summary>
    public string Note { get => _note; set { if (Set(ref _note, value ?? "")) Raise(nameof(HasNote)); } }
    [JsonIgnore] public bool HasNote => _note.Trim().Length > 0;

    // ---- Çalışma anı durumu (diske yazılmaz) ----

    [JsonIgnore]
    public VpnState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                Raise(nameof(StateText));
                Raise(nameof(ActionText));
                Raise(nameof(IsConnected));
            }
        }
    }

    [JsonIgnore]
    public bool IsBusy
    {
        get => _busy;
        set { if (Set(ref _busy, value)) { Raise(nameof(IsIdle)); Raise(nameof(StateText)); Raise(nameof(ActionText)); } }
    }

    [JsonIgnore] public bool IsIdle => !_busy;
    [JsonIgnore] public bool IsConnected => _state == VpnState.Connected;
    [JsonIgnore] public bool HasPassword { get => _hasPassword; set => Set(ref _hasPassword, value); }

    [JsonIgnore] public string KindLabel => LabelOf(Kind);

    /// <summary>Grup içindeki satırın ikinci satırı: kullanıcı adı, yoksa addan farklıysa hedef (boşsa gizlenir).</summary>
    [JsonIgnore]
    public string Detail => _username.Length > 0 ? _username
        : _target.Length > 0 && !string.Equals(_target, DisplayName, StringComparison.OrdinalIgnoreCase) ? _target : "";

    [JsonIgnore]
    public string Subtitle => string.IsNullOrWhiteSpace(Target) ? KindLabel : $"{KindLabel}  ·  {Target}";

    [JsonIgnore]
    public string StateText => _busy ? "İşlem yapılıyor…" : _state switch
    {
        VpnState.Connected => "Bağlı",
        VpnState.Connecting => "Bağlanıyor…",
        VpnState.Disconnected => "Bağlı değil",
        _ => "Durum bilinmiyor",
    };

    /// <summary>İşlem sürerken "İptal" (bağlanmayı durdurur), değilse Kes / Bağlan.</summary>
    [JsonIgnore] public string ActionText => _busy ? "İptal" : _state == VpnState.Connected ? "Kes" : "Bağlan";

    public static string LabelOf(VpnKind k) => k switch
    {
        VpnKind.WireGuard => "WireGuard",
        VpnKind.Sophos => "Sophos Connect",
        VpnKind.FortiClient => "FortiClient VPN",
        VpnKind.GlobalProtect => "GlobalProtect",
        VpnKind.BigIp => "BIG-IP Edge (F5)",
        VpnKind.WindowsBuiltIn => "Windows VPN",
        VpnKind.OpenVpn => "OpenVPN",
        _ => "Diğer program",
    };

    public void CopyFrom(VpnProfile o)
    {
        Name = o.Name; Kind = o.Kind; Target = o.Target; Username = o.Username;
        ExePath = o.ExePath; Arguments = o.Arguments; AutoFill = o.AutoFill; AutoSubmit = o.AutoSubmit;
        IsFavorite = o.IsFavorite; Note = o.Note;
        FortiMethod = o.FortiMethod; Gateway = o.Gateway; ServerCert = o.ServerCert;
    }

    public VpnProfile Clone()
    {
        var c = new VpnProfile { Id = Id };
        c.CopyFrom(this);
        return c;
    }
}

public sealed class AppSettings
{
    public bool RequireHello { get; set; }
    public bool ExclusiveConnect { get; set; } = true;
    public bool Notifications { get; set; } = true;
    public int ClipboardSeconds { get; set; } = 30;
    /// <summary>"System", "Light" ya da "Dark"</summary>
    public string Theme { get; set; } = "System";
    /// <summary>Var olan Forti bağlantıları bir kez OpenConnect yöntemine geçirildi mi (sonra kullanıcının seçimine dokunulmaz)</summary>
    public bool FortiOpenConnectMigrated { get; set; }
    /// <summary>Ana ekranda kullanıcının açtığı/kapattığı gruplar (tür adı → açık mı)</summary>
    public System.Collections.Generic.Dictionary<string, bool> Groups { get; set; } = new();
}
