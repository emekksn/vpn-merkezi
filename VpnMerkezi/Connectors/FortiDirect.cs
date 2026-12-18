using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VpnMerkezi.Connectors;

/// <summary>
/// FortiClient'a PENCERE AÇMADAN, tıklama/klavye olmadan bağlanır.
/// FortiClient penceresi servise kendi yerel modülü (guimessenger64.node) üzerinden komut gönderiyor.
/// Aynı modülü FortiClient.exe'nin "Node olarak çalış" kipinde (ELECTRON_RUN_AS_NODE) görünmez şekilde yükleyip
/// ConnectTunnel / DisconnectTunnel çağrılır. Şifre yalnızca stdin borusundan geçer: komut satırına ya da diske yazılmaz.
/// Belgelenmemiş bir yol olduğu için başarısız olursa çağıran eski (pencere) yöntemine döner.
/// </summary>
public static class FortiDirect
{
    const string Script = """
        const gm = require(process.argv[2]);
        const out = o => process.stdout.write(JSON.stringify(o) + '\n');
        const state = () => { try { return JSON.parse(gm.getConnectionState() || '{}'); } catch (e) { return {}; } };
        let input = '';
        process.stdin.on('data', d => input += d);
        process.stdin.on('end', async () => {
          let req = {};
          try { req = JSON.parse(input); } catch (e) { out({ ok: false, error: 'bad input' }); return; }
          input = '';
          try {
            if (req.cmd === 'disconnect') { gm.DisconnectTunnel(); out({ ok: true }); return; }
            if (req.cmd === 'cancel') { try { gm.CancelTunnel(); } catch (e) {} out({ ok: true }); return; }
            if (req.cmd === 'state') { out({ ok: true, state: state() }); return; }
            let user = req.user || '';
            if (!user) { try { user = gm.getVPNUserName(req.name) || ''; } catch (e) {} }
            let idx = 0; try { idx = gm.getVpnServerIndex(req.name) || 0; } catch (e) {}
            const conn = { connection_name: req.name, connection_type: 'ssl', redundant_server_index: idx,
                           password: req.pass || '', username: user, save_username: '1', save_password: '1',
                           always_up: '0', auto_connect: '0' };
            req.pass = '';
            const r = gm.ConnectTunnel(JSON.stringify(conn));
            conn.password = '';
            out({ ok: true, ret: r === undefined ? null : r });
            // Durumu bir süre izle (bağlandı mı, ek doğrulama mı istiyor) — çağıran yalnızca durum kodlarını görür
            const until = Date.now() + (req.wait || 25000);
            let last = '';
            while (Date.now() < until) {
              const s = state(); const j = JSON.stringify(s);
              if (j !== last) { out({ state: s }); last = j; }
              await new Promise(r => setTimeout(r, 400));
            }
          } catch (e) { out({ ok: false, error: String(e && e.message || e) }); }
        });
        """;

    public static string? ModulePath
    {
        get
        {
            string? dir = Path.GetDirectoryName(KnownPaths.FortiExe);
            if (dir == null) return null;
            string p = Path.Combine(dir, "resources", "app.asar.unpacked", "assets", "js",
                Environment.Is64BitOperatingSystem ? "guimessenger64.node" : "guimessenger32.node");
            return File.Exists(p) ? p : null;
        }
    }

    public static bool Available => File.Exists(KnownPaths.FortiExe) && ModulePath != null;

    static string ScriptPath()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VpnMerkezi");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "forti-direct.js");
        if (!File.Exists(path) || File.ReadAllText(path) != Script) File.WriteAllText(path, Script);
        return path;
    }

    /// <summary>
    /// Yardımcıyı çalıştırır, isteği stdin'den verir; çıktıdaki her JSON satırı için <paramref name="onLine"/> çağrılır
    /// (true dönerse beklemeyi bırakır). Süre dolarsa yardımcı kapatılır.
    /// </summary>
    static async Task Run(object request, Func<JsonElement, bool> onLine, TimeSpan timeout, CancellationToken stop = default)
    {
        string exe = KnownPaths.FortiExe;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(ScriptPath());
        psi.ArgumentList.Add(ModulePath!);
        psi.Environment["ELECTRON_RUN_AS_NODE"] = "1";
        psi.Environment["PATH"] = psi.WorkingDirectory + ";" + Environment.GetEnvironmentVariable("PATH");

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("FortiClient başlatılamadı.");
        bool isConnect = request.GetType().GetProperty("cmd")?.GetValue(request) as string == "connect";
        if (isConnect) _current = p;
        await p.StandardInput.WriteAsync(JsonSerializer.Serialize(request));
        p.StandardInput.Close();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(timeout);
        try
        {
            while (!cts.IsCancellationRequested)
            {
                string? line = await p.StandardOutput.ReadLineAsync(cts.Token);
                if (line == null) break;
                JsonElement el;
                try { el = JsonDocument.Parse(line).RootElement.Clone(); } catch { continue; }
                if (onLine(el)) break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (isConnect) _current = null;
            try { if (!p.HasExited) p.Kill(); } catch { }
        }
    }

    static Process? _current;

    /// <summary>İptal edildi mi (son bağlanma denemesi). Çağıran pencere açmamak için bakar.</summary>
    public static bool Cancelled { get; private set; }

    /// <summary>Süren bağlanmayı durdurur: yardımcıyı kapatır ve FortiClient'a iptal gönderir.</summary>
    public static async Task CancelAsync()
    {
        Cancelled = true;
        try { _current?.Kill(); } catch { }
        await Run(new { cmd = "cancel" }, el => el.TryGetProperty("ok", out _), TimeSpan.FromSeconds(10));
    }

    /// <summary>Sonuç: Connected, NeedsInput (token vb. ek doğrulama), Failed. Ayrıntı günlüğe yazılır (şifresiz).</summary>
    public enum Result { Connected, NeedsInput, Failed }

    public static async Task<(Result Result, string Detail)> ConnectAsync(string tunnel, string? user, string password,
        Func<bool> isAdapterUp, TimeSpan wait)
    {
        Cancelled = false;
        var result = Result.Failed;
        string detail = "";
        var req = new { cmd = "connect", name = tunnel, user = user ?? "", pass = password, wait = (int)wait.TotalMilliseconds };

        // Bağdaştırıcıyı ayrıca 300 ms'de bir izle: FortiClient'ın durum çıktısı değişmediği için
        // yalnızca ona bakınca bağlantı geç fark ediliyordu. Açılır açılmaz beklemeyi bırak.
        using var upCts = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            while (!upCts.IsCancellationRequested)
            {
                if (isAdapterUp()) { result = Result.Connected; upCts.Cancel(); break; }
                try { await Task.Delay(300, upCts.Token); } catch { break; }
            }
        });

        await Run(req, el =>
        {
            if (el.TryGetProperty("error", out var err)) { detail = err.GetString() ?? ""; return true; }
            if (el.TryGetProperty("state", out var st))
            {
                detail = st.ToString();
                Log($"{tunnel}: durum {detail}");
                if (isAdapterUp()) { result = Result.Connected; return true; }
            }
            else if (isAdapterUp()) { result = Result.Connected; return true; }
            return false;
        }, wait + TimeSpan.FromSeconds(8), upCts.Token);
        upCts.Cancel();
        try { await watcher; } catch { }

        if (result != Result.Connected && isAdapterUp()) result = Result.Connected;
        if (result != Result.Connected && detail.Contains("token", StringComparison.OrdinalIgnoreCase)) result = Result.NeedsInput;
        return (result, detail);
    }

    /// <summary>Yalnızca durum sorar (bağlanma isteği göndermez). FortiClient servislerini uyandırmak için.</summary>
    public static Task PingAsync() =>
        Run(new { cmd = "state" }, el => el.TryGetProperty("ok", out _), TimeSpan.FromSeconds(10));

    public static Task DisconnectAsync() =>
        Run(new { cmd = "disconnect" }, el => el.TryGetProperty("ok", out _), TimeSpan.FromSeconds(15));

    static void Log(string line)
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VpnMerkezi", "forti-direct.log");
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch { }
    }
}
