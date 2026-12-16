using System;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;
using VpnMerkezi;

namespace VpnMerkezi.Services;

/// <summary>
/// GitHub Releases'tan yeni sürümü denetler, arka planda indirir ve kullanıcı isteyince uygular.
/// Yalnızca kurulum dosyasıyla (VpnMerkezi-win-Setup.exe) yüklenmiş sürümde çalışır.
/// </summary>
public sealed class UpdateService
{
    readonly UpdateManager _um = new(new GithubSource(AppInfo.RepoUrl, null, false));
    bool _busy;

    public UpdateInfo? Pending { get; private set; }

    /// <summary>Son denetimin kısa sonucu (alt satırda gösterilir).</summary>
    public UpdateState State { get; private set; } = UpdateState.Unknown;
    public event Action? StateChanged;
    void Set(UpdateState s) { State = s; StateChanged?.Invoke(); }

    /// <summary>Yeni sürüm indirildi ve uygulanmaya hazır.</summary>
    public event Action<UpdateInfo>? UpdateReady;

    public bool IsInstalled => _um.IsInstalled;

    public string CurrentVersion =>
        _um.CurrentVersion?.ToString() ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "?";

    public string? PendingVersion => Pending?.TargetFullRelease.Version.ToString();
    public string? PendingNotes => Pending?.TargetFullRelease.NotesMarkdown;

    /// <summary>Denetler; varsa indirir. Kullanıcıya gösterilecek kısa bir sonuç metni döndürür.</summary>
    public async Task<string> CheckAsync()
    {
        if (!_um.IsInstalled) { Set(UpdateState.NotInstalled); return "Bu kopya kendini güncelleyemiyor. Otomatik güncelleme için uygulamayı kurulum dosyasıyla kurun."; }
        if (Pending != null) return $"Yeni sürüm ({PendingVersion}) hazır. Kurmak için Yeniden başlat'a basın.";
        if (_busy) return "Denetleniyor…";

        _busy = true;
        Set(UpdateState.Checking);
        try
        {
            var info = await _um.CheckForUpdatesAsync();
            if (info == null) { Set(UpdateState.UpToDate); return "Uygulamanız güncel."; }
            await _um.DownloadUpdatesAsync(info);
            Pending = info;
            Set(UpdateState.Ready);
            UpdateReady?.Invoke(info);
            return $"Yeni sürüm ({PendingVersion}) hazır. Kurmak için Yeniden başlat'a basın.";
        }
        catch (Exception)
        {
            Set(UpdateState.Failed);
            return "Şu anda güncelleme denetlenemedi. İnternet bağlantınızı kontrol edip tekrar deneyin.";
        }
        finally { _busy = false; }
    }

    /// <summary>İndirilen sürümü kurar ve uygulamayı yeniden başlatır.</summary>
    public void ApplyAndRestart()
    {
        if (Pending != null) _um.ApplyUpdatesAndRestart(Pending.TargetFullRelease);
    }

    /// <summary>Kullanıcı yeniden başlatmadan çıkarsa güncelleme çıkışta sessizce kurulur.</summary>
    public void ApplyOnExit()
    {
        if (Pending == null) return;
        try { _um.WaitExitThenApplyUpdates(Pending.TargetFullRelease, silent: true, restart: false); } catch { }
    }
}

public enum UpdateState { Unknown, Checking, UpToDate, Ready, NotInstalled, Failed }