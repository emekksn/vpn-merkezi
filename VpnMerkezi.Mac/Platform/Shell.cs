using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using VpnMerkezi.Models;

namespace VpnMerkezi.Mac.Platform;

/// <summary>Komut çalıştırma yardımcıları.</summary>
public static class Shell
{
    public static async Task<(int Code, string Out, string Err)> RunAsync(string exe, IEnumerable<string> args,
        string? stdin = null, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} başlatılamadı.");
        if (stdin != null) await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException($"{Path.GetFileName(exe)} yanıt vermedi.");
        }
        return (p.ExitCode, await o, await e);
    }

    /// <summary>Tek tırnaklı sh argümanı.</summary>
    public static string Q(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>Komutu yönetici olarak çalıştırır: macOS kendi şifre penceresini gösterir.</summary>
    public static async Task<(int Code, string Out, string Err)> RunAsAdminAsync(string shCommand, string prompt, TimeSpan timeout)
    {
        static string As(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        string script = $"do shell script \"{As(shCommand)}\" with prompt \"{As(prompt)}\" with administrator privileges";
        var r = await RunAsync("/usr/bin/osascript", new[] { "-e", script }, null, timeout);
        if (r.Code != 0 && r.Err.Contains("-128")) throw new OperationCanceledException("Yönetici izni verilmedi.");
        return r;
    }
}

/// <summary>Şifreler macOS Anahtar Zinciri'nde ("VPN Merkezi" hizmeti adıyla). Şifre komut satırına yazılmaz (stdin ile verilir).</summary>
public static class Keychain
{
    const string Service = "VPN Merkezi";
    const string Security = "/usr/bin/security";

    static string Esc(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public static bool Has(string id)
    {
        try { return Shell.RunAsync(Security, new[] { "find-generic-password", "-a", id, "-s", Service }).GetAwaiter().GetResult().Code == 0; }
        catch { return false; }
    }

    public static async Task<string?> ReadAsync(string id)
    {
        var r = await Shell.RunAsync(Security, new[] { "find-generic-password", "-a", id, "-s", Service, "-w" });
        return r.Code == 0 ? r.Out.TrimEnd('\n') : null;
    }

    public static async Task SaveAsync(string id, string password)
    {
        // "security -i" komutları stdin'den okur: şifre süreç listesinde görünmez
        var r = await Shell.RunAsync(Security, new[] { "-i" },
            $"add-generic-password -U -a {Esc(id)} -s {Esc(Service)} -w {Esc(password)}\n");
        if (r.Code != 0 || r.Err.Contains("error", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Şifre Anahtar Zinciri'ne kaydedilemedi. " + r.Err.Trim());
    }

    public static Task DeleteAsync(string id) =>
        Shell.RunAsync(Security, new[] { "delete-generic-password", "-a", id, "-s", Service });
}

/// <summary>Profiller ~/Library/Application Support/VpnMerkezi/profiles.json içinde (şifreler hariç).</summary>
public static class MacStorage
{
    public static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "VpnMerkezi");
    public static readonly string LogDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "VpnMerkezi");

    static string ProfilesPath => Path.Combine(Dir, "profiles.json");

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static List<VpnProfile> Load()
    {
        try { return File.Exists(ProfilesPath) ? JsonSerializer.Deserialize<List<VpnProfile>>(File.ReadAllText(ProfilesPath), Opts) ?? new() : new(); }
        catch { return new(); }
    }

    public static void Save(IEnumerable<VpnProfile> profiles)
    {
        Directory.CreateDirectory(Dir);
        string tmp = ProfilesPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(profiles, Opts));
        File.Move(tmp, ProfilesPath, true);
    }
}
