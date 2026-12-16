using System;
using Velopack;

namespace VpnMerkezi;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Kurulum, kaldırma ve güncelleme sırasında Velopack'in kancaları burada çalışır
        // (gerekirse uygulamayı başlatmadan çıkar). Her zaman en başta olmalı.
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
