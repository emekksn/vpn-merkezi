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
        // OpenConnect yardımcı kipleri (pencere açılmaz)
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "--oc-run": Environment.Exit(OpenConnect.OcRunner.Run()); return;
                case "--oc-service" when args.Length > 1: Environment.Exit(OpenConnect.OcService.RunService(args[1])); return;
                case "--oc-install" when args.Length > 1: Environment.Exit(OpenConnect.OcInstaller.Install(args[1])); return;
            }
        }

        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
