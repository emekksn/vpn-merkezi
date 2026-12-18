using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using VpnMerkezi.Mac.Connectors;
using VpnMerkezi.Mac.Views;
using VpnMerkezi.Models;

namespace VpnMerkezi.Mac;

public static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();
}

public sealed class App : Application
{
    public MacVpnManager Manager { get; } = new();
    MainWindow? _window;
    TrayIcon? _tray;
    DispatcherTimer? _timer;

    public static Bitmap Logo => new(AssetLoader.Open(new Uri("avares://VpnMerkezi/Assets/logo.png")));

    public override void Initialize()
    {
        Name = "VPN Merkezi";
        RequestedThemeVariant = ThemeVariant.Default; // sistemin açık/koyu temasını izler
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Manager.Load();
            OpenConnectConnector.AskToken = (p, msg) =>
                Dispatcher.UIThread.InvokeAsync(() => TokenWindow.AskAsync(_window, p.Name, msg));

            _window = new MainWindow(Manager);
            _window.Show();

            _tray = new TrayIcon { Icon = new WindowIcon(Logo), ToolTipText = "VPN Merkezi", Menu = new NativeMenu() };
            _tray.Clicked += (_, _) => ShowMain();
            TrayIcon.SetIcons(this, new TrayIcons { _tray });
            Manager.Refreshed += () => Dispatcher.UIThread.Post(RebuildTrayMenu);
            RebuildTrayMenu();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _timer.Tick += async (_, _) => await Manager.RefreshAsync();
            _timer.Start();
            _ = Manager.RefreshAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    void ShowMain()
    {
        if (_window == null) return;
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    void RebuildTrayMenu()
    {
        if (_tray?.Menu is not NativeMenu menu) return;
        menu.Items.Clear();
        var open = new NativeMenuItem("VPN Merkezi'ni aç");
        open.Click += (_, _) => ShowMain();
        menu.Items.Add(open);
        menu.Items.Add(new NativeMenuItemSeparator());

        foreach (var p in Manager.Profiles.Where(p => p.IsFavorite || p.IsConnected).Take(15))
        {
            string label = p.IsBusy ? $"İptal: {p.DisplayName}" : p.IsConnected ? $"Kes: {p.DisplayName}" : $"Bağlan: {p.DisplayName}";
            var item = new NativeMenuItem(label);
            var prof = p;
            item.Click += async (_, _) => await Manager.ToggleAsync(prof);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 2) menu.Items.Add(new NativeMenuItemSeparator());

        var quit = new NativeMenuItem("Çıkış");
        quit.Click += (_, _) =>
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
        };
        menu.Items.Add(quit);
    }
}
