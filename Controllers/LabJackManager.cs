using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LabJack;
using System.Threading;
using System.Reflection.Metadata;
using System.Xml.Linq;
using System.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace Project_FREAK.Controllers
{
    public class LabJackManager : IDisposable
    {
        private int _handle = -1; //labjack handler, set to -1 for no connection, will update to + value when connected
        private bool _isIgniterArmed; //Bool for igniter armed
        private static LabJackManager? _instance;
        private bool _isReading;
        private CancellationTokenSource _cts = new(); //Cancellation tokens for async operations
        
        //Use this for raw and scaled values
        //Readers will enqueue data here
        //Consumers (GUI and logs) can dequeue without any locking
        private readonly ConcurrentQueue<(double ThrustVoltage, double CalibratedLoad, double PressureVoltage, double Pressure)> _dataBuffer = new();

        public event Action<double, double, double, double> DataUpdated = delegate { }; //Fire this when new data point(s) are read to have live update
        public event Action<AppState>? StateChanged;    //Want this for GUI updates, will subscribe to this to know what to change on UI

        
        private readonly ILogger<LabJackManager> _logger; //Injected via constructor
        private readonly IConfiguration _config;    //Loads settings from appsettings.json for env var's (sample rate, calibration factors, sensor addresses)
        private readonly ISensorChecker _sensorChecker; //For referencing validation for various sensors
        private readonly StateMachineController _stateMachineController;    //State manager
        private bool _isDemo;

        private LabJackManager(ILogger<LabJackManager> logger, IConfiguration config, ISensorChecker sensorChecker, StateMachineController stateMachineController)
        {
            _logger = logger;
            _config = config;
            _sensorChecker = sensorChecker;
            _stateMachineController = stateMachineController;
            _stateMachineController.StateChanged += state => StateChanged?.Invoke(state);  // Bubble up events

            InitializeLabJack();
            StartReading();
        }

        // Singleton instance property
        public static LabJackManager GetInstance(ILogger<LabJackManager> logger, IConfiguration config, ISensorChecker sensorChecker, StateMachineController stateMachineController)
        {
            return _instance ??= new LabJackManager(logger, config, sensorChecker, stateMachineController);
        }

        private void InitializeLabJack()
        {
            var app = (App)Application.Current;
            _isDemo = app.SettingsManager.AppliedSettings.DemoModeEnabled;  // Check settings early

            try
            {
                if (!_isDemo)
                {
                    LJM.OpenS("ANY", "ANY", "ANY", ref _handle);
                }
                else
                {
                    _handle = 1;  // Fake handle for demo - no real open
                    _logger.LogInformation("Demo mode: Bypassing hardware for UI rendering.");
                }

                // Rest of config (resolution/settling) - skip in demo if not needed
                if (!_isDemo)
                {
                    var aNames = new[] { "AIN0_RESOLUTION_INDEX", "AIN5_RESOLUTION_INDEX",
                                 "AIN0_SETTLING_US", "AIN5_SETTLING_US" };
                    var aValues = new[] { 0.0, 0.0, 0.0, 0.0 };
                    int errorAddress = -1;
                    LJM.eWriteNames(_handle, aNames.Length, aNames, aValues, ref errorAddress);
                }

                Task.Run(async () =>
                {
                    var initialData = await ReadSensorsAsync();
                    _stateMachineController.TryTransition(initialData != null ? "initial-good" : "initial-bad", initialData);
                });
            }
            catch (LJM.LJMException ex) when (ex.LJMError == LJM.LJMERROR.NO_DEVICES_FOUND)
            {
                _isDemo = true;  // Auto-fallback if no device, for easy bypass
                _handle = 1;  // Fake handle
                _logger.LogWarning(ex, "No LabJack found - entering demo mode for UI.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LabJack init failed.");
                throw;
            }
        }

        //Returns status of armed or not
        public bool GetArmedStatus() => _isIgniterArmed;

        //Takes true or false value (true to arm, false to disarm)
        public void ArmDisarmIgniter(bool arm)
        {
            //Set to true
            _isIgniterArmed = arm;

            //Trigger command, if yes, set to arm, if false, disarm-command
            string trigger = arm ? "arm-command" : "disarm-command";

            //Tell controller to try to transition to armed state
            _stateMachineController.TryTransition(trigger);

            //Log info
            _logger.LogInformation($"Igniter {trigger}: {arm}");
        }

        //Ignites motor, asynchronous task
        public async Task IgniteMotorAsync()
        {
            //Get data
            var data = await ReadSensorsAsync();

            //Check for blocks
            if (!_isIgniterArmed || !_stateMachineController.TryTransition("count-command", data))
            {
                _logger.LogWarning("Ignite blocked: Not armed or invalid state/data.");
                return;
            }

            //Write 5V to relay for motor ignition
            LJM.eWriteName(_handle, "DAC0", 5.0);
            await Task.Delay(2500, _cts.Token); //2.5s timer back to 0 (thank you ryan)
            LJM.eWriteName(_handle, "DAC0", 0.0);
    
            //TODO: Change this implementation
            _stateMachineController.TryTransition("exit-read");
        }

        // Function that handles the starting/stopping of reading data
        // While the reading flag is set and we do not request cancellation token
        // 1. Await the data process
        // 2. Delay our data process by 50ms
        private void StartReading()
        {
            _isReading = true;
            Task.Run(async () =>
            {
                while (_isReading && !_cts.IsCancellationRequested)
                {
                    await ReadAndProcessDataAsync();
                    await Task.Delay(_config.GetValue<int>("SampleIntervalMs", 50), _cts.Token);
                }
            });
        }

        // Function for reading and processing our data
        private async Task ReadAndProcessDataAsync()
        {
            var data = await ReadSensorsAsync(); //Wait for data
            if (data == null) //If bad return
            {
                _stateMachineController.TryTransition("bad-check"); //Bad check
                return;
            }

            double thrustVoltage = data[0], pressureVoltage = data[1], vExc = data[2]; // Set raw voltages

            double calibrationOffset = _config.GetValue<double>("Calibration:Offset", 1.25); //centers signal
            double calibrationGain = _config.GetValue<double>("Calibration:Gain", 201); //gain to get our correct scaled voltage

            double loadAdjVoltage = (thrustVoltage - calibrationOffset) / calibrationGain; 

            double calibrationFactor = _config.GetValue<double>("Calibration:Factor", 100387.5);
            double calibrationBias = _config.GetValue<double>("Calibration:Bias", 3.8069375);

            double calibratedLoad = calibrationFactor * loadAdjVoltage - calibrationBias;

            calibratedLoad *= 9.81; //Final thrust in N

            double pressure = (pressureVoltage - 0.5) * 400; //Linear scaling, subtracting min voltage 0-1600psi (0

            _dataBuffer.Enqueue((thrustVoltage, calibratedLoad, pressureVoltage, pressure));

            var checkData = new[] { calibratedLoad, pressure };

            if (_sensorChecker.PerformGoodCheck(checkData))
            {
                _stateMachineController.TryTransition("good-check", checkData);
                DataUpdated?.Invoke(thrustVoltage, calibratedLoad, pressureVoltage, pressure);
            }
            else
            {
                _stateMachineController.TryTransition("bad-check");
                _logger.LogWarning("Bad sensor data; skipping update.");
            }
        }

        private async Task<double[]?> ReadSensorsAsync()
        {
            if (_isDemo)
            {
                // Simple simulation: Static values or basic wave for graphs (efficient, no loops)
                double time = DateTime.Now.TimeOfDay.TotalSeconds;
                double simThrustVoltage = 2.5;  // Mid-range for load cell
                double simPressureVoltage = 2.5;  // Mid-range for transducer
                double simVExc = 5.0;  // Fixed excitation
                                       // Optional: Add wave for realism - double simThrustVoltage = 2.5 + Math.Sin(time) * 0.5;
                return new[] { simThrustVoltage, simPressureVoltage, simVExc };
            }
            //Get our sensor addresses from json config 
            string[] addresses = _config.GetSection("SensorAddresses").Get<string[]>() ?? new[] { "AIN5", "AIN0", "AIN6" };

            //If too many failed attempts, stop, but do at least once
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    //Create new array of values, length of addresses that we set
                    double[] values = new double[addresses.Length];
                    int errorAddress = -1;
                    int err = (int)LJM.eReadNames(_handle, addresses.Length, addresses, values, ref errorAddress); //Make sure we do not return any errors, read from LJM at these addresses
                    if (err == 0) //if bad read
                    {
                        double[] values2 = new double[addresses.Length]; //Create array for values we get back
                        LJM.eReadNames(_handle, addresses.Length, addresses, values2, ref errorAddress); //Read
                        if (_sensorChecker.PerformRedundantCheck(values, values2)) //Call sensor check routine
                            return values; //return if good
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Sensor read failed (ReadSensorsAsync).");
                }
                await Task.Delay(100);
            }
            return null;
        }



        // Disposes the LabJackManager and closes the device
        public void Dispose()
        {
            _isReading = false;
            _cts.Cancel();
            if (_handle > 0) LJM.Close(_handle);
            _instance = null;
            _handle = -1;
            _cts.Dispose();
            _logger.LogInformation("LabJack disposed.");
            GC.SuppressFinalize(this);
        }
    }
}

