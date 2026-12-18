using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace VpnMerkezi.Mac.Views;

static class Ui
{
    public static Button Accent(string text)
    {
        var b = new Button { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Classes.Add("accent");
        return b;
    }

    public static Button Plain(string text) =>
        new() { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };

    public static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 12, 0, 4) };

    public static TextBlock Hint(string text) =>
        new() { Text = text, FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };

    public static StackPanel Buttons(params Control[] items)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var i in items) sp.Children.Add(i);
        return sp;
    }
}

/// <summary>Basit bilgi / hata penceresi</summary>
public sealed class MessageWindow : Window
{
    MessageWindow(string title, string text)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var ok = Ui.Accent("Tamam");
        ok.IsDefault = true;
        ok.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(22, 18),
            Children =
            {
                new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) },
                Ui.Buttons(ok),
            },
        };
    }

    public static Task ShowAsync(Window? owner, string title, string text)
    {
        var w = new MessageWindow(title, text);
        if (owner is { IsVisible: true }) return w.ShowDialog(owner);
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.Show();
        return Task.CompletedTask;
    }
}

/// <summary>Bağlanırken sunucu doğrulama kodu (token) isteyince kodu sorar.</summary>
public sealed class TokenWindow : Window
{
    readonly TextBox _box = new() { FontSize = 18, Margin = new Thickness(0, 12, 0, 0) };
    string? _result;

    TokenWindow(string title, string message)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var ok = Ui.Accent("Bağlan");
        ok.IsDefault = true;
        ok.Click += (_, _) => { if ((_box.Text ?? "").Trim().Length > 0) { _result = _box.Text!.Trim(); Close(); } };
        var cancel = Ui.Plain("İptal");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(22, 18),
            Children =
            {
                new TextBlock { Text = "Doğrulama kodu", FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(message) ? "Token uygulamanızdaki ya da size gönderilen kodu yazın." : message.Trim(),
                    TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 6, 0, 0),
                },
                _box,
                Ui.Buttons(ok, cancel),
            },
        };
        Opened += (_, _) => { Activate(); _box.Focus(); };
    }

    /// <summary>Kodu sorar; iptal edilirse null.</summary>
    public static async Task<string?> AskAsync(Window? owner, string profileName, string message)
    {
        var w = new TokenWindow(profileName, message);
        if (owner is { IsVisible: true }) await w.ShowDialog(owner);
        else
        {
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var done = new TaskCompletionSource();
            w.Closed += (_, _) => done.TrySetResult();
            w.Show();
            await done.Task;
        }
        return w._result;
    }
}
