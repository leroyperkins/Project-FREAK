using System;
using Microsoft.Extensions.Logging;

namespace Project_FREAK.Controllers
{
    public enum AppState
    {
        BootUp,
        IdleBad,
        IdleReady,
        Armed,
        Firing,
        IdleAbort
    }

    public class StateMachineController
    {
        //Upon init, create app state, set current state to the boot up initial state. 
        public AppState CurrentState { get; private set; } = AppState.BootUp;

        //create action event for state changing
        public event Action<AppState>? StateChanged;

        //Logging for crumb trail and error checking
        private readonly ILogger<StateMachineController> _logger;

        //Sensor checker interface class
        private readonly ISensorChecker _sensorChecker;


        //Constructor for state machine controller
        //Init sensor checker and logger
        public StateMachineController(ILogger<StateMachineController> logger, ISensorChecker sensorChecker)
        {
            _logger = logger;
            _sensorChecker = sensorChecker;
        }

        //Try the transisiton function
        //Takes:
        //  - string trigger (command string for switching states)
        //  - double array, for sensor values to have sensor check values
        //    this can be null because we can do transitions that are not dependent
        //    on the sensor data, we can just do the state change
        public bool TryTransition(string trigger, double[]? sensorData = null)
        {

            //set previous state to whatever the current state is
            AppState previous = CurrentState;
            bool success = false;

            // Guard for data-dependent transitions
            bool dataValid = sensorData != null && _sensorChecker.PerformGoodCheck(sensorData);

            switch (CurrentState)
            {
                case AppState.BootUp:
                    if (trigger == "initial-good" && dataValid) { CurrentState = AppState.IdleReady; success = true; }
                    else if (trigger == "initial-bad" || !dataValid) { CurrentState = AppState.IdleBad; success = true; }
                    break;

                case AppState.IdleReady:
                    if (trigger == "arm-command" && dataValid) { CurrentState = AppState.Armed; success = true; }
                    else if (trigger == "bad-check" || !dataValid) { CurrentState = AppState.IdleBad; success = true; }
                    else if (trigger == "good-check") { success = true; }
                    break;

                case AppState.IdleBad:
                    if (trigger == "good-check" && dataValid) { CurrentState = AppState.IdleReady; success = true; }
                    else if (trigger == "bad-check") { success = true; }
                    break;

                case AppState.Armed:
                    if (trigger == "count-command" && dataValid) { CurrentState = AppState.Firing; success = true; }
                    else if (trigger == "disarm-command") { CurrentState = AppState.IdleReady; success = true; }
                    else if (trigger == "bad-check" || !dataValid) { CurrentState = AppState.IdleAbort; success = true; }
                    break;

                case AppState.Firing:
                    if (trigger == "exit-read" || trigger == "good-check" && dataValid) { CurrentState = AppState.IdleAbort; success = true; }
                    else if (trigger == "bad-check" || !dataValid) { CurrentState = AppState.IdleAbort; success = true; }
                    break;

                case AppState.IdleAbort:
                    if (trigger == "reset-command") { CurrentState = AppState.BootUp; success = true; }
                    break;
            }

            if (success)
            {
                _logger?.LogInformation($"State transition: {previous} --[{trigger}]--> {CurrentState}");
                StateChanged?.Invoke(CurrentState);
            }

            return success;
        }
    }
}