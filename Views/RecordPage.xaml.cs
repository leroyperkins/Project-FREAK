using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Project_FREAK.Controllers;
using Microsoft.Win32;
using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection; // Added for services
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration; // Added for ILoggerFactory

namespace Project_FREAK.Views
{
    public partial class RecordPage : Page
    {
        private WebcamManager _webcamManager = null!;
        private GraphManager _graphManager = null!;
        private LabJackManager _labjackManager = null!;
        private DataRecorder _dataRecorder = null!;
        private CountdownService _countdownService = null!;
        private readonly Stopwatch _stopwatch = new();
        private readonly Stopwatch _graphUpdateStopwatch = new();
        private readonly ConcurrentQueue<(double time, double thrust, double pressure, double thrustVoltage, double pressureVoltage)> _dataQueue = new();
        private bool _isSaving = false;
        private bool _isRecording = false;
        private const int graphFPS = 30;
        private string? _currentSessionFolder;
        private string? _currentVideoPath;
        public RecordPage()
        {
            InitializeComponent();
            Loaded += RecordPage_Loaded;
        }
        private void SetupTimer()
        {
            _countdownService.InitializeTimer(); //
        }
        private void SubscribeToSettingsChanges()
        {
            ((App)Application.Current).SettingsManager.AppliedSettingsChanged += SettingsChangedHandler;
        }
        private async void RecordPage_Loaded(object sender, RoutedEventArgs e)
        {
            await InitializeManagersAsync();
            _stopwatch.Start();
            SetupCameraEvents();
            await InitializeCamera();
        }
        private Task InitializeManagersAsync()
        {
            var app = (App)Application.Current;
            var services = app.Host.Services; // Assuming Host is now public in App.xaml.cs
            var config = services.GetRequiredService<IConfiguration>();
            var loggerFactory = services.GetRequiredService<ILoggerFactory>();
            var stateMachine = services.GetRequiredService<StateMachineController>();

            _graphManager = new GraphManager(ThrustGraph, PressureGraph);
            _labjackManager = app.LabJackManager; // Access from App DI property

            var webcamLogger = loggerFactory.CreateLogger<WebcamManager>();
            _webcamManager = new WebcamManager(Dispatcher.CurrentDispatcher, config, webcamLogger, stateMachine); // Full ctor

            var dataRecorderLogger = loggerFactory.CreateLogger<DataRecorder>();
            _dataRecorder = new DataRecorder(config, dataRecorderLogger); // Full ctor

            _countdownService = new CountdownService(Dispatcher.CurrentDispatcher, config, stateMachine); // Full ctor

            Unloaded += RecordPage_Unloaded;
            _labjackManager.DataUpdated += UpdateGraphs;
            _labjackManager.StateChanged += UpdateUIFromState; // New: Bind to FSM for dynamic enables
            _countdownService.CountdownUpdated += UpdateCountdownDisplay;
            _countdownService.CountdownFinished += HandleCountdownCompletion;
            SetupTimer();
            SubscribeToSettingsChanges();
            _graphUpdateStopwatch.Start();
            return Task.CompletedTask;
        }
        private void UpdateUIFromState(AppState state)
        {
            Dispatcher.Invoke(() =>
            {
                bool isArmed = state == AppState.Armed;
                ArmButton.Background = isArmed ? new SolidColorBrush(Colors.Red) : new SolidColorBrush(Colors.Green);
                ArmTextBlock.Text = isArmed ? "Disarm" : "Arm";
                IgniteButton.IsEnabled = isArmed; // Only enable ignite if armed
                AbortButton.IsEnabled = state == AppState.Firing || state == AppState.Armed; // Abort during active ops
                if (state == AppState.IdleAbort || state == AppState.IdleBad)
                {
                    _graphManager.ClearGraphs();
                    TerminalTextBlock.Text += "\n[ERROR] Operation Aborted\n"; // Log to terminal
                    // TerminalTextBlock.ScrollToEnd(); // Removed: TextBlock has no ScrollToEnd
                    // Suggestion: Wrap TextBlock in ScrollViewer in XAML, e.g., <ScrollViewer Name="TerminalScrollViewer">...</ScrollViewer>
                    // Then add: TerminalScrollViewer.ScrollToEnd();
                }
            });
        }
        private async Task InitializeCamera()
        {
            try
            {
                LoadingTextBlock.Visibility = Visibility.Visible;
                var settings = ((App)Application.Current).SettingsManager.AppliedSettings;
                await _webcamManager.InitializeAsync(settings.DemoModeEnabled, settings.RtspUrl);
                LoadingTextBlock.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                LoadingTextBlock.Text = $"Camera Error: {ex.Message}";
                LoadingTextBlock.Visibility = Visibility.Visible;
            }
        }
        private void SetupCameraEvents()
        {
            _webcamManager.FrameReceived += bitmap => WebcamImage.Source = bitmap;
            _webcamManager.CameraError += message => Dispatcher.Invoke(() => LoadingTextBlock.Text = message);
        }
        private void UpdateGraphs(double thrustVoltage, double thrust, double pressureVoltage, double pressure)
        {
            if (_isSaving) return;
            var elapsedTime = _stopwatch.Elapsed.TotalSeconds;
            _dataQueue.Enqueue((elapsedTime, thrust, pressure, thrustVoltage, pressureVoltage));
            if (_graphUpdateStopwatch.ElapsedMilliseconds >= 1000 / graphFPS)
            {
                Dispatcher.Invoke(() =>
                {
                    while (_dataQueue.TryDequeue(out var dataPoint))
                    {
                        if (_isRecording)
                        {
                            _dataRecorder.AddDataPoint(dataPoint.time, dataPoint.thrust, dataPoint.pressure, dataPoint.thrustVoltage, dataPoint.pressureVoltage);
                        }
                        _graphManager.AddDataPoint(dataPoint.time, dataPoint.thrust, dataPoint.pressure);
                    }
                    _graphUpdateStopwatch.Restart();
                });
            }
        }
        private void UpdateCountdownDisplay(string timeText)
        {
            CountdownTextBlock.Text = timeText;
        }
        private async void HandleCountdownCompletion() // Changed to async to await IgniteMotorAsync
        {
            Dispatcher.Invoke(() =>
            {
                CountdownTextBlock.Text = "Igniting!";
                StartVideoRecording();
            });
            await _labjackManager.IgniteMotorAsync(); // Added await to fix CS4014
        }
        private void ArmButton_Click(object sender, RoutedEventArgs e)
        {
            bool isArmed = !_labjackManager.GetArmedStatus(); // Toggle
            _labjackManager.ArmDisarmIgniter(isArmed);
            // UI updated via StateChanged event
        }
        private void IgniteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isRecording) // If recording, stop
            {
                StopTest();
            }
            else // Start countdown
            {
                _countdownService.ToggleCountdown(10); // e.g., 10s count
            }
        }
        private void AbortButton_Click(object sender, RoutedEventArgs e)
        {
            //_labjackManager.TryEmergencyAbort(); // To fix CS1061, add this method to LabJackManager.cs:
            // public void TryEmergencyAbort() { _stateMachineController.TryTransition("bad-check"); }
            StopTest();
            TerminalTextBlock.Text += "\n[ABORT] User-initiated abort\n";
            // TerminalTextBlock.ScrollToEnd(); // Removed: See note above
        }
        private void StopTest()
        {
            _webcamManager.StopRecording();
            _isRecording = false;
            _countdownService.ToggleCountdown(0); // Stop count
            CountdownTextBlock.Text = "00:00";
            IgniteButton.Content = new TextBlock { Text = "Ignite", FontSize = 16 }; // Reset button
            _dataRecorder.StopRecording();
            if (_currentSessionFolder != null)
            {
                SaveData();
            }
            _currentSessionFolder = null;
            _currentVideoPath = null;
        }
        private void SaveData()
        {
            try
            {
                _isSaving = true;
                var jsonFileName = $"data_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.json";
                var jsonPath = Path.Combine(_currentSessionFolder!, jsonFileName);
                _dataRecorder.ExportToJson(jsonPath);
                MessageBox.Show($"Data and video saved in:\n{_currentSessionFolder}", "Success",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving data: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isSaving = false;
            }
        }
        private void StartVideoRecording()
        {
            try
            {
                var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                _currentSessionFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RocketTests", timestamp);
                Directory.CreateDirectory(_currentSessionFolder);
                _dataRecorder.StartRecording(_currentSessionFolder);
                var videoFileName = $"test_{timestamp}.mp4";
                _currentVideoPath = Path.Combine(_currentSessionFolder, videoFileName);
                _webcamManager.StartRecording(_currentVideoPath);
                _isRecording = true;
                IgniteButton.Content = new TextBlock { Text = "Stop", FontSize = 14 };
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error starting recording: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void RecordPage_Unloaded(object sender, RoutedEventArgs e)
        {
            // Cleanup...
            _dataRecorder.Dispose();
            _stopwatch.Reset();
            _webcamManager.Dispose();
            _labjackManager.Dispose();
            _countdownService.Dispose();
            ((App)Application.Current).SettingsManager.AppliedSettingsChanged -= SettingsChangedHandler;
            _labjackManager.DataUpdated -= UpdateGraphs;
            _labjackManager.StateChanged -= UpdateUIFromState;
        }
        private async void SettingsChangedHandler(object? sender, EventArgs e)
        {
            // Reinit camera...
            try
            {
                LoadingTextBlock.Visibility = Visibility.Visible;
                var settings = ((App)Application.Current).SettingsManager.AppliedSettings;
                await _webcamManager.ReinitializeAsync(settings.DemoModeEnabled, settings.RtspUrl);
                LoadingTextBlock.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                LoadingTextBlock.Text = $"Camera Error: {ex.Message}";
                LoadingTextBlock.Visibility = Visibility.Visible;
            }
        }
    }
}