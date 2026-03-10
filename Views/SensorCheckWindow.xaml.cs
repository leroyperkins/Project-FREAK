using Project_FREAK.Controllers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;

namespace Project_FREAK.Views
{
    /// <summary>
    /// Interaction logic for SensorCheckWindow.xaml
    /// </summary>
    public partial class SensorCheckWindow : Window
    {
        private LabJackManager _labjackManager;

        public SensorCheckWindow()
        {
            InitializeComponent();
            var app = (App)Application.Current;
            _labjackManager = app.LabJackManager;
            //begin to subscribe to labjack data updates through action
            _labjackManager.DataUpdated += UpdateSensors;
            //check if a device is connected
            UpdateLabjackStatus();
        }
        private void UpdateLabjackStatus()
        {
            var app = (App)Application.Current;
            if (app.SettingsManager.AppliedSettings.DemoModeEnabled)
            {
                //in demo mode, update UI
                DemoModeStatus.Text = "❌";
                DemoModeStatus.Foreground = Brushes.Red;
                DemoModeEnabledDisabled.Text = "Disconnected";
                PressureTransducerStatus.Text = "❌";
                PressureTransducerStatus.Foreground = Brushes.Red;
                LoadCellStatus.Text = "❌";
                LoadCellStatus.Foreground = Brushes.Red;
            }
            else
            {
                DemoModeEnabledDisabled.Text = "Connected";
                DemoModeStatus.Foreground = Brushes.LimeGreen;
                DemoModeStatus.Text = "✔️";
                PressureTransducerStatus.Text = "✔️";
                PressureTransducerStatus.Foreground = Brushes.LimeGreen;
                LoadCellStatus.Text = "✔️";
                LoadCellStatus.Foreground = Brushes.LimeGreen;
            }
        }
        private void UpdateSensors(double thrustVoltage, double calibratedThrust, double pressureVoltage, double calibratedPressure)
        {
            //on an update, invoke ui thread to update with correct values. This will be replaced later with graphs of data.
            Dispatcher.Invoke(() => {
                LoadCellVoltage.Text = $"Voltage: {thrustVoltage:F6} V";
                PressureTransducerVoltage.Text = $"Voltage: {pressureVoltage:F2} V";
            });
        }
        private void ReconnectButton_Click(object sender, RoutedEventArgs e)
        {
            var app = (App)Application.Current;
            _labjackManager.DataUpdated -= UpdateSensors; // Unsubscribe to avoid duplicates
            _labjackManager.Dispose();

            var services = app.Host.Services;
            var logger = services.GetRequiredService<ILogger<LabJackManager>>();
            var config = services.GetRequiredService<IConfiguration>();
            var sensorChecker = services.GetRequiredService<ISensorChecker>();
            var stateMachineController = services.GetRequiredService<StateMachineController>();

            var newManager = LabJackManager.GetInstance(logger, config, sensorChecker, stateMachineController);
            app.LabJackManager = newManager;
            _labjackManager = newManager;
            _labjackManager.DataUpdated += UpdateSensors;
            UpdateLabjackStatus();
        }
    }
}