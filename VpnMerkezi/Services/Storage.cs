using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using VpnMerkezi.Models;

namespace VpnMerkezi.Services;

/// <summary>Profil ve ayarları %APPDATA%\VpnMerkezi altında JSON olarak tutar (şifreler hariç).</summary>
public static class Storage
{
    public static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VpnMerkezi");

    static string ProfilesPath => Path.Combine(Dir, "profiles.json");
    static string SettingsPath => Path.Combine(Dir, "settings.json");

    static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<VpnProfile> LoadProfiles() => Load<List<VpnProfile>>(ProfilesPath) ?? new();
    public static void SaveProfiles(IEnumerable<VpnProfile> profiles) => Save(ProfilesPath, profiles);
    public static AppSettings LoadSettings() => Load<AppSettings>(SettingsPath) ?? new();
    public static void SaveSettings(AppSettings s) => Save(SettingsPath, s);

    static T? Load<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Opts) : default; }
        catch { return default; }
    }

    static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Dir);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Opts));
        File.Move(tmp, path, overwrite: true);
    }
}

public static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "VpnMerkezi";

    public static bool IsEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(ValueName) is string; }
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
        else k.DeleteValue(ValueName, false);
    }
}
