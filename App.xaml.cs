using System.IO;
using System.Windows;
using SecondScreenAssistant.Services;

namespace SecondScreenAssistant;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--probe-atk", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            using var svc = new AtkMouseService();
            var status = await svc.QueryStatusAsync();
            string line = $"Connected={status.IsConnected}; Device={status.DeviceName}; Profile={status.CurrentProfileIndex}; Battery={status.BatteryPercent}; Charging={status.IsCharging}; Text={status.StatusText}\n{status.Diagnostics}";
            Console.WriteLine(line);
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "atk_probe.txt"), line);
            Shutdown(status.IsConnected ? 0 : 1);
            return;
        }

        base.OnStartup(e);
        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }
}
