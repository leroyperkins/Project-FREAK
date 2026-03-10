using System;
using System.Windows;
using LabJack;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Project_FREAK.Controllers;

namespace Project_FREAK
{
    public partial class App : Application
    {
        public SettingsManager SettingsManager { get; } = new SettingsManager();
        public LabJackManager LabJackManager { get; set; } = null!;
        public IHost Host { get; set; } = null!;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var env = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";

            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)  // Output dir
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
                .AddJsonFile($"appsettings.{env}.json", optional: true, reloadOnChange: true)
                .AddEnvironmentVariables()  // Overrides from env vars
                .Build();  // You can add SettingsManager as a source if it loads custom files

            // Now set up DI host with the built config
            Host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IConfiguration>(configuration);
                    services.AddLogging(logging => logging.AddConsole());  // Simple console; add file in Prod
                    services.AddSingleton<ISensorChecker, SensorChecker>();
                    services.AddSingleton<StateMachineController>();
                })
                .Build();

            // Resolve and create instances
            var logger = Host.Services.GetRequiredService<ILogger<LabJackManager>>();
            var config = Host.Services.GetRequiredService<IConfiguration>();
            var sensorChecker = Host.Services.GetRequiredService<ISensorChecker>();
            var stateMachineController = Host.Services.GetRequiredService<StateMachineController>();

            LabJackManager = LabJackManager.GetInstance(logger, config, sensorChecker, stateMachineController);

            SettingsManager.LoadAppliedSettings();  // If SettingsManager needs config, pass 'config' to it

            // Manually show the main window (assuming MainWindow.xaml exists)
            var mainWindow = new MainWindow();
            mainWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            LabJackManager?.Dispose();
            Host?.Dispose();
            base.OnExit(e);
        }
    }
}