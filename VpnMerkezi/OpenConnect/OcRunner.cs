using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace VpnMerkezi.OpenConnect;

/// <summary>Kurulu OpenConnect-GUI'nin dosyaları (bağlantıyı asıl kuran kütüphane ve ağ betiği).</summary>
public static class OcPaths
{
    /// <summary>Uygulamayla birlikte gelen kopya</summary>
    public static string Bundled => Path.Combine(AppContext.BaseDirectory, "openconnect");
    static string Gui => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenConnect-GUI");
    /// <summary>Önce uygulamanın kendi kopyası, yoksa kurulu OpenConnect-GUI</summary>
    public static string Dir => File.Exists(Path.Combine(Bundled, "libopenconnect-5.dll")) ? Bundled : Gui;
    public static string Lib => Path.Combine(Dir, "libopenconnect-5.dll");
    public static string Script => Path.Combine(Dir, "vpnc-script.js");
    public static bool Installed => File.Exists(Lib) && File.Exists(Script);
}

/// <summary>
/// Tek bir bağlantıyı yürüten alt süreç ("--oc-run"). Yardımcı servis tarafından (yönetici yetkisiyle) başlatılır.
/// İstek stdin'den tek satır JSON olarak gelir (şifre dahil; diske/komut satırına yazılmaz). Olaylar stdout'a
/// satır satır JSON olarak yazılır. Sonraki stdin satırı "cancel" ise bağlantı kapatılır.
/// </summary>
public static unsafe class OcRunner
{
    sealed class Request
    {
        public string Gateway { get; set; } = "";
        public string User { get; set; } = "";
        public string Pass { get; set; } = "";
        public string Cert { get; set; } = "";
        public string IfName { get; set; } = "VpnMerkezi";
    }

    // ---- libopenconnect işlevleri (C, cdecl) ----
    static delegate* unmanaged[Cdecl]<void> _initSsl;
    static delegate* unmanaged[Cdecl]<byte*, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr> _vpninfoNew;
    static delegate* unmanaged[Cdecl]<IntPtr, int, void> _setLoglevel;
    static delegate* unmanaged[Cdecl]<IntPtr, byte*, int> _setProtocol;
    static delegate* unmanaged[Cdecl]<IntPtr, byte*, int> _parseUrl;
    static delegate* unmanaged[Cdecl]<IntPtr, nint> _setupCmdPipe;
    static delegate* unmanaged[Cdecl]<IntPtr, int> _obtainCookie;
    static delegate* unmanaged[Cdecl]<IntPtr, int> _makeCstp;
    static delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, int> _setupTun;
    static delegate* unmanaged[Cdecl]<IntPtr, int, int, int> _mainloop;
    static delegate* unmanaged[Cdecl]<IntPtr, byte*, int> _setOptionValue;
    static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _getPeerCertHash;
    static delegate* unmanaged[Cdecl]<IntPtr, byte*, int> _checkPeerCertHash;
    static delegate* unmanaged[Cdecl]<IntPtr, void> _vpninfoFree;
    static delegate* unmanaged[Cdecl]<IntPtr, int> _disableDtls;

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Ansi)]
    static extern IntPtr GetProcAddress(IntPtr h, string name);
    [DllImport("ws2_32")] static extern int WSAStartup(ushort ver, byte* data);
    [DllImport("ws2_32")] static extern int send(nint s, byte* buf, int len, int flags);

    static Request _req = new();
    static IntPtr _vpn;
    static bool _credsSent, _tokenNeeded, _authError, _tokenSent, _tokenBad, _cancelled;
    static string? _token;
    static readonly ManualResetEventSlim _tokenReady = new(false);
    static string _lastError = "";
    static readonly object _outLock = new();
    static Stream _out = Stream.Null;

    const int OC_FORM_OPT_TEXT = 1, OC_FORM_OPT_PASSWORD = 2, OC_FORM_OPT_HIDDEN = 4;
    const int OC_FORM_RESULT_OK = 0, OC_FORM_RESULT_CANCELLED = 1;

    static void Emit(object o)
    {
        byte[] b = JsonSerializer.SerializeToUtf8Bytes(o);
        lock (_outLock)
        {
            try { _out.Write(b); _out.WriteByte((byte)'\n'); _out.Flush(); } catch { }
        }
    }

    static void Log(string s) => Emit(new { ev = "log", msg = s });

    static IntPtr Fn(IntPtr lib, string name)
    {
        IntPtr f = GetProcAddress(lib, name);
        if (f == IntPtr.Zero) throw new InvalidOperationException($"OpenConnect kütüphanesinde {name} yok.");
        return f;
    }

    public static int Run()
    {
        _out = Console.OpenStandardOutput();
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        try
        {
            string? line = stdin.ReadLine();
            if (string.IsNullOrWhiteSpace(line)) { Emit(new { ev = "error", msg = "İstek alınamadı." }); return 2; }
            _req = JsonSerializer.Deserialize<Request>(line, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

            if (!OcPaths.Installed) { Emit(new { ev = "error", msg = "OpenConnect-GUI kurulu değil." }); return 2; }
            // OpenConnect ağ sürücüsü kütüphanesini (wintun.dll) programın kendi klasöründe arar: yanımıza koy ve önceden yükle
            string wintunSrc = Path.Combine(OcPaths.Dir, "wintun.dll");
            try
            {
                string wintunHere = Path.Combine(AppContext.BaseDirectory, "wintun.dll");
                if (File.Exists(wintunSrc) && !File.Exists(wintunHere)) File.Copy(wintunSrc, wintunHere);
            }
            catch { }
            LoadLibraryExW(wintunSrc, IntPtr.Zero, 0x8);

            IntPtr lib = LoadLibraryExW(OcPaths.Lib, IntPtr.Zero, 0x8 /* LOAD_WITH_ALTERED_SEARCH_PATH */);
            if (lib == IntPtr.Zero) { Emit(new { ev = "error", msg = $"OpenConnect kütüphanesi yüklenemedi (hata {Marshal.GetLastWin32Error()})." }); return 2; }

            _initSsl = (delegate* unmanaged[Cdecl]<void>)Fn(lib, "openconnect_init_ssl");
            _vpninfoNew = (delegate* unmanaged[Cdecl]<byte*, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)Fn(lib, "openconnect_vpninfo_new");
            _setLoglevel = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Fn(lib, "openconnect_set_loglevel");
            _setProtocol = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Fn(lib, "openconnect_set_protocol");
            _parseUrl = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Fn(lib, "openconnect_parse_url");
            _setupCmdPipe = (delegate* unmanaged[Cdecl]<IntPtr, nint>)Fn(lib, "openconnect_setup_cmd_pipe");
            _obtainCookie = (delegate* unmanaged[Cdecl]<IntPtr, int>)Fn(lib, "openconnect_obtain_cookie");
            _makeCstp = (delegate* unmanaged[Cdecl]<IntPtr, int>)Fn(lib, "openconnect_make_cstp_connection");
            _setupTun = (delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, int>)Fn(lib, "openconnect_setup_tun_device");
            _mainloop = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int>)Fn(lib, "openconnect_mainloop");
            _setOptionValue = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Fn(lib, "openconnect_set_option_value");
            _getPeerCertHash = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Fn(lib, "openconnect_get_peer_cert_hash");
            _checkPeerCertHash = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Fn(lib, "openconnect_check_peer_cert_hash");
            _vpninfoFree = (delegate* unmanaged[Cdecl]<IntPtr, void>)Fn(lib, "openconnect_vpninfo_free");
            _disableDtls = (delegate* unmanaged[Cdecl]<IntPtr, int>)Fn(lib, "openconnect_disable_dtls");

            byte* wsa = stackalloc byte[512];
            WSAStartup(0x0202, wsa);
            _initSsl();

            delegate* unmanaged[Cdecl]<IntPtr, byte*, int> validate = &OnValidateCert;
            delegate* unmanaged[Cdecl]<IntPtr, byte*, int, int> writeCfg = &OnWriteConfig;
            delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> form = &OnAuthForm;
            delegate* unmanaged[Cdecl]<IntPtr, int, byte*, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void> progress = &OnProgress;

            fixed (byte* ua = Z("Open AnyConnect VPN Agent"))
                _vpn = _vpninfoNew(ua, (IntPtr)validate, (IntPtr)writeCfg, (IntPtr)form, (IntPtr)progress, IntPtr.Zero);
            if (_vpn == IntPtr.Zero) { Emit(new { ev = "error", msg = "OpenConnect başlatılamadı." }); return 2; }
            _setLoglevel(_vpn, 1);

            fixed (byte* proto = Z("fortinet"))
                if (_setProtocol(_vpn, proto) != 0) { Emit(new { ev = "error", msg = "Fortinet desteği bulunamadı." }); return 2; }

            string url = _req.Gateway.Contains("://") ? _req.Gateway : "https://" + _req.Gateway;
            fixed (byte* u = Z(url))
                if (_parseUrl(_vpn, u) != 0) { Emit(new { ev = "error", msg = $"Sunucu adresi geçersiz: {_req.Gateway}" }); return 2; }

            // FortiGate'ler DTLS'i sık reddediyor (sürekli yeniden deneme döngüsü); doğrudan HTTPS tüneli kullan
            _disableDtls(_vpn);

            nint cmd = _setupCmdPipe(_vpn);
            // İptal: stdin'den "cancel" gelince OpenConnect'e kapatma komutu ('x') gönder
            // Token: stdin'den "token:<değer>" gelir (kullanıcı VPN Merkezi'de yazar)
            var cancelThread = new Thread(() =>
            {
                try
                {
                    while (stdin.ReadLine() is string l)
                    {
                        if (l.StartsWith("token:", StringComparison.Ordinal)) { _token = l[6..]; _tokenReady.Set(); continue; }
                        if (l.Trim() == "cancel") break;
                    }
                }
                catch { }
                _cancelled = true;
                _tokenReady.Set();
                if (cmd != -1) { byte x = (byte)'x'; send(cmd, &x, 1, 0); }
            }) { IsBackground = true };
            cancelThread.Start();

            Emit(new { ev = "stage", msg = "Kimlik doğrulanıyor" });
            int r = _obtainCookie(_vpn);
            _req.Pass = "";
            if (r != 0)
            {
                string msg = _cancelled ? "Bağlanma iptal edildi."
                    : _tokenBad ? "Token kodu kabul edilmedi."
                    : _tokenNeeded ? "Bu bağlantı ek doğrulama (token) istiyor."
                    : _authError ? "Kullanıcı adı veya şifre hatalı."
                    : _lastError.Length > 0 ? _lastError : "Sunucuya bağlanılamadı.";
                Emit(new { ev = "error", code = _cancelled ? "cancel" : _tokenNeeded ? "token" : _authError ? "auth" : "connect", msg });
                return 3;
            }

            Emit(new { ev = "stage", msg = "Tünel açılıyor" });
            if (_makeCstp(_vpn) != 0)
            {
                Emit(new { ev = "error", msg = _lastError.Length > 0 ? _lastError : "Tünel kurulamadı." });
                return 3;
            }

            fixed (byte* script = Z(OcPaths.Script))
            fixed (byte* ifn = Z(_req.IfName))
                if (_setupTun(_vpn, script, ifn) != 0)
                {
                    Emit(new { ev = "error", msg = "Ağ bağdaştırıcısı kurulamadı. " + _lastError });
                    return 3;
                }

            Emit(new { ev = "connected" });
            r = _mainloop(_vpn, 300, 10);
            Emit(new { ev = "ended", code = r, msg = _lastError });
            try { _vpninfoFree(_vpn); } catch { }
            return 0;
        }
        catch (Exception ex)
        {
            Emit(new { ev = "error", msg = ex.Message });
            return 4;
        }
    }

    static byte[] Z(string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        Array.Resize(ref b, b.Length + 1);
        return b;
    }

    static string? Str(IntPtr p) => p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);

    // ---- Geri çağırmalar ----

    /// <summary>Sistemin güvenmediği sertifika (FortiGate'lerde sık): ilk bağlantıda parmak izini kaydet, sonra yalnızca o izi kabul et.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int OnValidateCert(IntPtr priv, byte* reason)
    {
        try
        {
            string hash = Str(_getPeerCertHash(_vpn)) ?? "";
            if (string.IsNullOrEmpty(_req.Cert))
            {
                Emit(new { ev = "cert", hash });
                return 0;
            }
            fixed (byte* h = Z(_req.Cert))
                if (_checkPeerCertHash(_vpn, h) == 0) return 0;
            _lastError = "Sunucunun sertifikası değişmiş. Güvenlik için bağlanılmadı.";
            Emit(new { ev = "log", msg = $"Sertifika uyuşmadı: {hash}" });
            return 1;
        }
        catch { return 1; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int OnWriteConfig(IntPtr priv, byte* buf, int len) => 0;

    /// <summary>Giriş formu: kullanıcı adı / şifreyi doldurur. Ek alan (token) isterse ya da şifre reddedilirse iptal eder.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int OnAuthForm(IntPtr priv, IntPtr form)
    {
        try
        {
            string? error = Str(Marshal.ReadIntPtr(form, 16));
            if (!string.IsNullOrEmpty(error)) Log("Form hatası: " + error);
            var opts = new List<(IntPtr Opt, int Type, string Name)>();
            for (IntPtr o = Marshal.ReadIntPtr(form, 48); o != IntPtr.Zero; o = Marshal.ReadIntPtr(o, 0))
                opts.Add((o, Marshal.ReadInt32(o, 8), Str(Marshal.ReadIntPtr(o, 16)) ?? ""));

            bool hasPwd = opts.Exists(x => x.Type == OC_FORM_OPT_PASSWORD);
            if (!_credsSent && hasPwd)
            {
                foreach (var (o, type, _) in opts)
                {
                    if (type == OC_FORM_OPT_TEXT) Set(o, _req.User);
                    else if (type == OC_FORM_OPT_PASSWORD) Set(o, _req.Pass);
                }
                _credsSent = true;
                return OC_FORM_RESULT_OK;
            }

            var inputs = opts.FindAll(x => x.Type != OC_FORM_OPT_HIDDEN);
            if (inputs.Count == 0) return OC_FORM_RESULT_OK;
            if (_tokenSent) { _tokenBad = true; return OC_FORM_RESULT_CANCELLED; } // gönderdiğimiz kod reddedildi
            if (!string.IsNullOrEmpty(error) && !_credsSent) { _authError = true; return OC_FORM_RESULT_CANCELLED; }

            // Token formu: VPN Merkezi'den kullanıcıya sor, cevabı bekle (en çok 3 dk)
            string label = Str(Marshal.ReadIntPtr(inputs[0].Opt, 24)) ?? "";
            string message = Str(Marshal.ReadIntPtr(form, 8)) ?? "";
            _tokenReady.Reset();
            _token = null;
            Emit(new { ev = "need-token", label, message });
            if (!_tokenReady.Wait(TimeSpan.FromMinutes(3)) || _cancelled || string.IsNullOrEmpty(_token))
            {
                _tokenNeeded = true;
                return OC_FORM_RESULT_CANCELLED;
            }
            foreach (var (o, _, _) in inputs) Set(o, _token);
            _token = null;
            _tokenSent = true;
            return OC_FORM_RESULT_OK;
        }
        catch { return OC_FORM_RESULT_CANCELLED; }
    }

    static void Set(IntPtr opt, string value)
    {
        fixed (byte* v = Z(value)) _setOptionValue(opt, v);
    }

    /// <summary>Kütüphanenin printf biçimli günlük satırları (değişken argümanlı: ilk 6 argüman okunur).</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnProgress(IntPtr priv, int level, byte* fmt, IntPtr a1, IntPtr a2, IntPtr a3, IntPtr a4, IntPtr a5, IntPtr a6)
    {
        try
        {
            string text = Format(Str((IntPtr)fmt) ?? "", new[] { a1, a2, a3, a4, a5, a6 }).TrimEnd();
            if (text.Length == 0) return;
            if (level == 0) _lastError = text;
            Emit(new { ev = "log", level, msg = text });
        }
        catch { }
    }

    /// <summary>printf biçimini güvenli biçimde açar: yalnızca biçimin gerçekten istediği argümanlara dokunur.</summary>
    static string Format(string fmt, IntPtr[] args)
    {
        var sb = new StringBuilder();
        int ai = 0;
        IntPtr Next() => ai < args.Length ? args[ai++] : IntPtr.Zero;
        for (int i = 0; i < fmt.Length; i++)
        {
            char c = fmt[i];
            if (c != '%') { sb.Append(c); continue; }
            if (++i >= fmt.Length) break;
            if (fmt[i] == '%') { sb.Append('%'); continue; }
            int precision = -1;
            // bayraklar, genişlik, duyarlık
            while (i < fmt.Length && "-+ #0".IndexOf(fmt[i]) >= 0) i++;
            if (i < fmt.Length && fmt[i] == '*') { Next(); i++; }
            while (i < fmt.Length && char.IsDigit(fmt[i])) i++;
            if (i < fmt.Length && fmt[i] == '.')
            {
                i++;
                if (i < fmt.Length && fmt[i] == '*') { precision = (int)(long)Next(); i++; }
                else { int s = i; while (i < fmt.Length && char.IsDigit(fmt[i])) i++; if (i > s) precision = int.Parse(fmt[s..i]); }
            }
            bool isLong = false;
            while (i < fmt.Length && "hlLqjzt".IndexOf(fmt[i]) >= 0) { if (fmt[i] is 'l' or 'z' or 'j' or 't' or 'q' or 'L') isLong = true; i++; }
            if (i >= fmt.Length) break;
            char conv = fmt[i];
            switch (conv)
            {
                case 's':
                    {
                        IntPtr p = Next();
                        string s = p == IntPtr.Zero ? "(null)" : Marshal.PtrToStringUTF8(p) ?? "";
                        if (precision >= 0 && s.Length > precision) s = s[..precision];
                        sb.Append(s);
                        break;
                    }
                case 'd': case 'i':
                    { long v = (long)Next(); sb.Append(isLong ? v : (int)v); break; }
                case 'u':
                    { long v = (long)Next(); sb.Append(isLong ? (ulong)v : (uint)v); break; }
                case 'x': case 'X':
                    { long v = (long)Next(); sb.Append(isLong ? v.ToString(conv == 'x' ? "x" : "X") : ((uint)v).ToString(conv == 'x' ? "x" : "X")); break; }
                case 'p': sb.Append("0x").Append(((long)Next()).ToString("x")); break;
                case 'c': sb.Append((char)(byte)(long)Next()); break;
                default: Next(); sb.Append('?'); break;
            }
        }
        return sb.ToString();
    }
}
