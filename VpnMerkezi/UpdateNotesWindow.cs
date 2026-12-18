using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace VpnMerkezi;

/// <summary>
/// Yeni sürümün güncelleme notlarını gösteren açılır pencere.
/// Notlar GitHub sürümündeki Markdown'dır; başlık (#), madde (- / *) ve **kalın** desteklenir.
/// </summary>
public sealed class UpdateNotesWindow : Window
{
    /// <summary>Kullanıcı "Yeniden başlat ve kur"a bastıysa true.</summary>
    public bool InstallNow { get; private set; }

    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));

    public UpdateNotesWindow(string version, string? notes)
    {
        Title = "Güncelleme notları";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 640;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush"); // koyu modda beyaz yazı

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };

        // Başlık
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(head, Dock.Top);
        head.Children.Add(new TextBlock { Text = "YENİ SÜRÜM HAZIR", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Green });
        head.Children.Add(new TextBlock { Text = $"VPN Merkezi {version}", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) });
        root.Children.Add(head);

        // Düğmeler
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var later = new Button { Content = "Sonra", MinWidth = 90, Height = 34, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        later.Click += (_, _) => Close();
        var install = new Button { Content = "Yeniden başlat ve kur", Height = 34, Padding = new Thickness(16, 0, 16, 0), IsDefault = true };
        if (Application.Current.TryFindResource("AccentButtonStyle") is Style accent) install.Style = accent;
        install.Click += (_, _) => { InstallNow = true; Close(); };
        buttons.Children.Add(later);
        buttons.Children.Add(install);
        root.Children.Add(buttons);
        root.Children.Add(new TextBlock
        {
            Text = "Kurulum birkaç saniye sürer; VPN bağlantılarınız etkilenmez. Sonra derseniz program kapanırken kendiliğinden kurulur.",
            FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
        }.Also(t => DockPanel.SetDock(t, Dock.Bottom)));

        // Notlar
        var body = new StackPanel();
        Render(body, notes);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) });

        Content = root;
    }

    static void Render(StackPanel body, string? md)
    {
        if (string.IsNullOrWhiteSpace(md))
        {
            body.Children.Add(new TextBlock { Text = "Bu sürüm için not eklenmemiş.", Opacity = 0.7 });
            return;
        }
        bool first = true;
        foreach (var raw in md.Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0) continue;
            var t = line.TrimStart();
            if (t.StartsWith("#"))
            {
                body.Children.Add(new TextBlock
                {
                    Text = t.TrimStart('#', ' '), FontSize = 15, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, first ? 0 : 14, 0, 6),
                });
            }
            else if (t.StartsWith("- ") || t.StartsWith("* "))
            {
                var row = new DockPanel { Margin = new Thickness(raw.Length - t.Length > 1 ? 18 : 2, 0, 0, 6) };
                var dot = new TextBlock { Text = "•", Foreground = Green, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(Inline(t[2..]));
                body.Children.Add(row);
            }
            else
            {
                var p = Inline(t);
                p.Margin = new Thickness(0, 0, 0, 8);
                if (first) { p.FontSize = 14; p.Opacity = 0.85; }
                body.Children.Add(p);
            }
            first = false;
        }
    }

    /// <summary>**kalın** parçaları ayırarak satırı TextBlock'a çevirir.</summary>
    static TextBlock Inline(string text)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        var parts = Regex.Split(text, @"(\*\*[^*]+\*\*)");
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (part.StartsWith("**") && part.EndsWith("**") && part.Length > 4)
                tb.Inlines.Add(new Run(part[2..^2]) { FontWeight = FontWeights.SemiBold });
            else
                tb.Inlines.Add(new Run(part));
        }
        return tb;
    }
}

static class ObjExt
{
    public static T Also<T>(this T o, Action<T> a) { a(o); return o; }
}
