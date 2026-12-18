using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace VpnMerkezi.OpenConnect;

/// <summary>
/// Yönetici yetkisiyle çalışan küçük Windows servisi ("VpnMerkeziOC"). Yalnızca kurulumu yapan kullanıcının
/// hesabından gelen istekleri kabul eder; tek işi OpenConnect bağlantılarını başlatıp durdurmaktır.
/// </summary>
public sealed class OcService : ServiceBase
{
    public const string ServiceName_ = "VpnMerkeziOC";
    public const string PipeName = "VpnMerkezi.OpenConnect";
    /// <summary>Uygulama ile servis arasındaki konuşma biçiminin sürümü. Değişirse servis yeniden kurulur.</summary>
    public const string Proto = "6";

    sealed class Session
    {
        public Process Proc = null!;
        public volatile bool Connected;
    }

    readonly string _userSid;
    readonly ConcurrentDictionary<string, Session> _sessions = new();
    readonly CancellationTokenSource _stop = new();

    public OcService(string userSid)
    {
        ServiceName = ServiceName_;
        CanStop = true;
        _userSid = userSid;
    }

    public static int RunService(string userSid)
    {
        Run(new OcService(userSid));
        return 0;
    }

    static string LogFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VpnMerkezi", "openconnect.log");

    static readonly object _logLock = new();
    static void Log(string s)
    {
        try
        {
            lock (_logLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
                var fi = new FileInfo(LogFile);
                if (fi.Exists && fi.Length > 2_000_000) fi.Delete();
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s}{Environment.NewLine}");
            }
        }
        catch { }
    }

    protected override void OnStart(string[] args)
    {
        Log("Servis başladı.");
        _ = Task.Run(AcceptLoop);
    }

    protected override void OnStop()
    {
        _stop.Cancel();
        foreach (var id in _sessions.Keys.ToList()) StopSession(id, wait: true);
        Log("Servis durdu.");
    }

    PipeSecurity Security()
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(_userSid), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return ps;
    }

    async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, Security());
                await pipe.WaitForConnectionAsync(_stop.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log("Pipe hatası: " + ex.Message); await Task.Delay(1000); continue; }
            _ = Task.Run(() => Handle(pipe));
        }
    }

    async Task Handle(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false));
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            try
            {
                string? line = await reader.ReadLineAsync();
                if (line == null) return;
                var req = JsonNode.Parse(line)!.AsObject();
                string cmd = (string?)req["cmd"] ?? "";
                string id = (string?)req["id"] ?? "";
                switch (cmd)
                {
                    case "hello":
                        await writer.WriteLineAsync(Json(new { ok = true, proto = Proto }));
                        break;
                    case "status":
                        await writer.WriteLineAsync(Json(new { ok = true, connected = _sessions.Where(s => s.Value.Connected).Select(s => s.Key).ToArray() }));
                        break;
                    case "disconnect":
                        StopSession(id, wait: true);
                        await writer.WriteLineAsync(Json(new { ok = true }));
                        break;
                    case "connect":
                        await Connect(id, req, reader, writer);
                        break;
                    default:
                        await writer.WriteLineAsync(Json(new { ok = false, msg = "Bilinmeyen komut" }));
                        break;
                }
            }
            catch (Exception ex)
            {
                Log("İstek hatası: " + ex.Message);
                try { await writer.WriteLineAsync(Json(new { ev = "error", msg = ex.Message })); } catch { }
            }
        }
    }

    static string Json(object o) => JsonSerializer.Serialize(o);

    async Task Connect(string id, JsonObject req, StreamReader clientIn, StreamWriter client)
    {
        if (string.IsNullOrEmpty(id)) throw new InvalidOperationException("Bağlantı kimliği yok.");
        StopSession(id, wait: true);

        var psi = new ProcessStartInfo(Environment.ProcessPath!, "--oc-run")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Bağlantı süreci başlatılamadı.");
        var s = new Session { Proc = proc };
        _sessions[id] = s;

        var run = new JsonObject
        {
            ["gateway"] = (string?)req["gateway"] ?? "",
            ["user"] = (string?)req["user"] ?? "",
            ["pass"] = (string?)req["pass"] ?? "",
            ["cert"] = (string?)req["cert"] ?? "",
        };
        await proc.StandardInput.WriteLineAsync(run.ToJsonString());
        await proc.StandardInput.FlushAsync();
        run["pass"] = "";
        req["pass"] = "";
        Log($"[{id}] bağlanılıyor: {(string?)req["gateway"]}");

        bool clientOpen = true;
        string? line;
        while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
        {
            JsonNode? ev = null;
            try { ev = JsonNode.Parse(line); } catch { }
            string kind = (string?)ev?["ev"] ?? "";
            if (kind == "log") { Log($"[{id}] {(string?)ev?["msg"]}"); continue; }
            Log($"[{id}] {line}");
            if (kind == "connected") s.Connected = true;
            if (kind == "need-token")
            {
                // Kullanıcıya sorulsun; cevabı (token ya da iptal) bağlantı sürecine ilet. Kod günlüğe yazılmaz.
                string answer = "cancel";
                if (clientOpen)
                {
                    try
                    {
                        await client.WriteLineAsync(line);
                        using var t = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                        string? resp = await clientIn.ReadLineAsync(t.Token);
                        var tok = resp == null ? null : (string?)JsonNode.Parse(resp)?["token"];
                        if (!string.IsNullOrEmpty(tok)) answer = "token:" + tok.Replace("\r", "").Replace("\n", "");
                    }
                    catch { clientOpen = false; }
                }
                try { await proc.StandardInput.WriteLineAsync(answer); await proc.StandardInput.FlushAsync(); } catch { }
                continue;
            }
            if (clientOpen)
            {
                try { await client.WriteLineAsync(line); } catch { clientOpen = false; }
                if (kind is "connected" or "error" or "ended") clientOpen = false; // istemciye sonuç verildi
            }
            if (kind is "error" or "ended") s.Connected = false;
        }
        // Süreç bitti (bağlantı kapandı ya da kurulamadı)
        s.Connected = false;
        _sessions.TryRemove(new(id, s));
        Log($"[{id}] süreç bitti.");
        if (clientOpen)
        {
            try { await client.WriteLineAsync(Json(new { ev = "error", msg = "Bağlantı süreci beklenmedik biçimde kapandı." })); } catch { }
        }
    }

    void StopSession(string id, bool wait)
    {
        if (!_sessions.TryRemove(id, out var s)) return;
        try
        {
            if (!s.Proc.HasExited)
            {
                try { s.Proc.StandardInput.WriteLine("cancel"); s.Proc.StandardInput.Flush(); } catch { }
                if (wait && !s.Proc.WaitForExit(15000)) s.Proc.Kill(true);
            }
        }
        catch { }
        s.Connected = false;
        Log($"[{id}] kapatıldı.");
    }
}

/// <summary>Servisi kurar (yönetici olarak, bir kez). Uygulamanın kopyasını Program Files'a koyar ki kullanıcı değiştiremesin.</summary>
public static class OcInstaller
{
    public static string HelperDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VpnMerkezi");
    /// <summary>Uygulamanın tam kopyası (kurulu sürüm çok dosyalıdır: exe tek başına çalışmaz)</summary>
    public static string AppDir => Path.Combine(HelperDir, "app");
    public static string HelperExe => Path.Combine(AppDir, Path.GetFileName(Environment.ProcessPath!));

    public static int Install(string userSid)
    {
        try
        {
            new SecurityIdentifier(userSid); // geçerli bir SID mi
            Sc("stop", OcService.ServiceName_);
            for (int i = 0; i < 30 && ServiceState() is not (null or ServiceControllerStatus.Stopped); i++) Thread.Sleep(500);

            // Uygulama klasörünün tamamını kopyala (çalışma kütüphaneleri ve OpenConnect dosyaları dahil).
            // Kullanıcının yazabildiği klasörden değil, yalnızca yöneticinin yazabildiği Program Files'tan çalışır.
            string src = Path.GetDirectoryName(Environment.ProcessPath!)!;
            for (int i = 0; ; i++)
            {
                try
                {
                    if (Directory.Exists(AppDir)) Directory.Delete(AppDir, true);
                    CopyDir(src, AppDir);
                    break;
                }
                catch when (i < 20) { Thread.Sleep(500); }
            }
            try { File.Copy(Path.Combine(AppDir, "openconnect", "wintun.dll"), Path.Combine(AppDir, "wintun.dll"), true); } catch { }
            // Önceki sürümün tek dosyalık kopyasını temizle
            foreach (var old in new[] { "VpnMerkeziHelper.exe", "wintun.dll" })
                try { File.Delete(Path.Combine(HelperDir, old)); } catch { }
            try { Directory.Delete(Path.Combine(HelperDir, "openconnect"), true); } catch { }

            string bin = $"\"{HelperExe}\" --oc-service {userSid}";
            if (ServiceState() == null)
                Sc("create", OcService.ServiceName_, "binPath=", bin, "start=", "auto", "DisplayName=", "VPN Merkezi Yardımcısı");
            else
                Sc("config", OcService.ServiceName_, "binPath=", bin, "start=", "auto");
            Sc("description", OcService.ServiceName_, "VPN Merkezi'nin OpenConnect bağlantılarını penceresiz kurmasını sağlar.");
            Sc("start", OcService.ServiceName_);
            return 0;
        }
        catch { return 1; }
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    public static ServiceControllerStatus? ServiceState()
    {
        try
        {
            using var sc = new ServiceController(OcService.ServiceName_);
            return sc.Status;
        }
        catch { return null; }
    }

    static void Sc(params string[] args)
    {
        var psi = new ProcessStartInfo("sc.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
    }
}
