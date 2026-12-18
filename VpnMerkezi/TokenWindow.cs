using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VpnMerkezi;

/// <summary>Bağlanırken sunucu ek doğrulama (token / SMS / e-posta kodu) isteyince kodu soran küçük pencere.</summary>
public sealed class TokenWindow : Window
{
    readonly TextBox _box = new() { FontSize = 18, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 12, 0, 0) };

    TokenWindow(string title, string message)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        Topmost = true;
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        var ok = new Button { Content = "Bağlan", IsDefault = true, MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) };
        ok.SetResourceReference(StyleProperty, "AccentButtonStyle");
        ok.Click += (_, _) => { if (_box.Text.Trim().Length > 0) DialogResult = true; };
        var cancel = new Button { Content = "İptal", IsCancel = true, MinWidth = 96 };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(new TextBlock { Text = "Doğrulama kodu", FontSize = 18, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(message) ? "Token uygulamanızdaki ya da size gönderilen kodu yazın." : message.Trim(),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(_box);
        panel.Children.Add(buttons);
        Content = panel;

        Loaded += (_, _) => { Activate(); _box.Focus(); Keyboard.Focus(_box); };
    }

    /// <summary>Kodu sorar; iptal edilirse null.</summary>
    public static string? Ask(Window? owner, string profileName, string message)
    {
        var w = new TokenWindow(profileName, message);
        if (owner is { IsVisible: true }) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return w.ShowDialog() == true ? w._box.Text.Trim() : null;
    }
}
