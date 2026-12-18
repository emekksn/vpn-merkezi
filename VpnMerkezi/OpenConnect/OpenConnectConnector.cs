using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using VpnMerkezi.Connectors;
using VpnMerkezi.Models;

namespace VpnMerkezi.OpenConnect;

/// <summary>Uygulama tarafı: yardımcı servisle isimli kanal (named pipe) üzerinden konuşur.</summary>
public static class OcClient
{
    static async Task<(NamedPipeClientStream Pipe, StreamReader R, StreamWriter W)> OpenAsync(int timeoutMs)
    {
        var pipe = new NamedPipeClientStream(".", OcService.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeoutMs);
        return (pipe, new StreamReader(pipe, new UTF8Encoding(false)),
            new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" });
    }

    static async Task<JsonNode?> RequestAsync(object req, int timeoutMs = 1500)
    {
        var (pipe, r, w) = await OpenAsync(timeoutMs);
        using (pipe)
        {
            await w.WriteLineAsync(JsonSerializer.Serialize(req));
            var read = r.ReadLineAsync();
            if (await Task.WhenAny(read, Task.Delay(15000)) != read) return null;
            string? line = await read;
            return line == null ? null : JsonNode.Parse(line);
        }
    }

    /// <summary>Servis çalışıyor ve bu sürümle uyumlu mu?</summary>
    public static async Task<bool> ReadyAsync()
    {
        try { return (string?)(await RequestAsync(new { cmd = "hello" }, 800))?["proto"] == OcService.Proto; }
        catch { return false; }
    }

    /// <summary>Servis yoksa ya da eskiyse kurar: Windows bir kez yönetici izni sorar.</summary>
    public static async Task EnsureServiceAsync()
    {
        if (await ReadyAsync()) return;
        string sid = WindowsIdentity.GetCurrent().User!.Value;
        int code = await ProcessRunner.RunElevatedAsync(Environment.ProcessPath!, new[] { "--oc-install", sid });
        if (code != 0) throw new InvalidOperationException("OpenConnect yardımcı servisi kurulamadı.");
        for (int i = 0; i < 20; i++)
        {
            if (await ReadyAsync()) return;
            await Task.Delay(500);
        }
        throw new InvalidOperationException(
            "OpenConnect yardımcı servisi başlatılamadı. Ayrıntılar: C:\\ProgramData\\VpnMerkezi\\openconnect.log");
    }

    static string[] _cache = Array.Empty<string>();
    static DateTime _cacheAt;
    static readonly SemaphoreSlim _statusLock = new(1, 1);

    public static async Task<string[]> ConnectedAsync()
    {
        await _statusLock.WaitAsync();
        try
        {
            if (DateTime.Now - _cacheAt < TimeSpan.FromMilliseconds(400)) return _cache;
            try
            {
                var res = await RequestAsync(new { cmd = "status" }, 500);
                _cache = res?["connected"]?.AsArray().Select(n => (string?)n ?? "").ToArray() ?? Array.Empty<string>();
            }
            catch { _cache = Array.Empty<string>(); } // servis yok: hiçbiri bağlı değil
            _cacheAt = DateTime.Now;
            return _cache;
        }
        finally { _statusLock.Release(); }
    }

    public static void Invalidate() => _cacheAt = DateTime.MinValue;

    public static async Task DisconnectAsync(string id)
    {
        try { await RequestAsync(new { cmd = "disconnect", id }, 1500); } catch { }
        Invalidate();
    }

    /// <summary>Bağlanır. Sonuç olayına (bağlandı/hata) dek bekler. İlk bağlantıda sunucu sertifikasının izi döner.</summary>
    public static async Task<string?> ConnectAsync(string id, string gateway, string user, string password, string cert,
        Func<string, Task<string?>>? askToken = null)
    {
        var (pipe, r, w) = await OpenAsync(3000);
        using (pipe)
        {
            await w.WriteLineAsync(JsonSerializer.Serialize(new { cmd = "connect", id, gateway, user, pass = password, cert }));
            string? newCert = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            while (true)
            {
                string? line;
                try { line = await r.ReadLineAsync(timeout.Token); }
                catch (OperationCanceledException) { throw new InvalidOperationException("Sunucudan 90 saniyede yanıt gelmedi."); }
                if (line == null) throw new InvalidOperationException("Yardımcı servisle bağlantı koptu.");
                var ev = JsonNode.Parse(line);
                switch ((string?)ev?["ev"])
                {
                    case "cert": newCert = (string?)ev?["hash"]; break;
                    case "need-token":
                        {
                            string prompt = (string?)ev?["message"] ?? "";
                            timeout.CancelAfter(Timeout.Infinite); // kullanıcı kodu yazarken süre işlemesin
                            string? token = askToken == null ? null : await askToken(prompt);
                            await w.WriteLineAsync(JsonSerializer.Serialize(new { token = token ?? "" }));
                            timeout.CancelAfter(TimeSpan.FromSeconds(90)); // kod girildi: sayaç yeniden başlasın
                            break;
                        }
                    case "connected": Invalidate(); return newCert;
                    case "error":
                    case "ended":
                        string msg = (string?)ev?["msg"] ?? "Bağlanılamadı.";
                        if ((string?)ev?["code"] == "cancel") throw new OperationCanceledException("Bağlanma iptal edildi.");
                        if ((string?)ev?["code"] == "token") msg = "Token kodu girilmedi.";
                        throw new InvalidOperationException(msg.Length > 0 ? msg : "Bağlantı kapandı.");
                }
            }
        }
    }
}

/// <summary>Forti bağlantısını FortiClient olmadan, OpenConnect ile kurar.</summary>
public sealed class OpenConnectConnector : IVpnConnector
{
    /// <summary>Token kodunu kullanıcıya soran pencere (arayüz atar). null dönerse iptal.</summary>
    public static Func<VpnProfile, string, Task<string?>>? AskToken { get; set; }

    public bool CanDisconnect => true;

    public async Task<VpnState> GetStateAsync(VpnProfile p, IReadOnlyList<NicInfo> nics) =>
        (await OcClient.ConnectedAsync()).Contains(p.Id) ? VpnState.Connected : VpnState.Disconnected;

    public static string GatewayOf(VpnProfile p) =>
        !string.IsNullOrWhiteSpace(p.Gateway) ? p.Gateway.Trim() : FortiTunnels.ServerOf(p.Target);

    public async Task<string?> ConnectAsync(VpnProfile p, string? password, AppSettings settings)
    {
        if (!OcPaths.Installed)
            throw new InvalidOperationException("OpenConnect-GUI kurulu değil. Kurun ya da bu bağlantıda \"FortiClient ile bağlan\" yöntemini seçin.");
        string gw = GatewayOf(p);
        if (gw.Length == 0)
            throw new InvalidOperationException("Sunucu adresi bilinmiyor. ⋯ → Düzenle'den sunucu adresini yazın.");
        if (string.IsNullOrEmpty(p.Username) || string.IsNullOrEmpty(password))
            throw new InvalidOperationException("OpenConnect için kullanıcı adı ve şifre kayıtlı olmalı (⋯ → Düzenle).");

        await OcClient.EnsureServiceAsync();
        string? cert = await OcClient.ConnectAsync(p.Id, gw, p.Username, password, p.ServerCert,
            AskToken == null ? null : msg => AskToken(p, msg));
        if (!string.IsNullOrEmpty(cert)) p.ServerCert = cert;
        return $"{p.DisplayName}: OpenConnect ile bağlandı.";
    }

    public Task DisconnectAsync(VpnProfile p) => OcClient.DisconnectAsync(p.Id);
}
