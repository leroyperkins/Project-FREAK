using System;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;  // For config intervals

namespace Project_FREAK.Controllers
{
    public class CountdownService : IDisposable
    {
        private readonly DispatcherTimer _timer;
        private int _remainingSeconds;
        public event Action<string>? CountdownUpdated;  // For GUI display 
        public event Action? CountdownFinished;  // For sequence complete 

        private readonly IConfiguration _config;
        private readonly StateMachineController _stateMachine;  // Inject for safety integration

        public CountdownService(Dispatcher dispatcher, IConfiguration config, StateMachineController stateMachine)
        {
            _config = config;
            _stateMachine = stateMachine;
            _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
            _timer.Tick += Timer_Tick;
            InitializeTimer();  // Load from config
        }

        // Initializes the timer interval from config (default 1s)
        public void InitializeTimer()
        {
            TimeSpan interval = _config.GetValue<TimeSpan>("Countdown:Interval", TimeSpan.FromSeconds(1));
            _timer.Interval = interval;
        }

        // Starts/stops countdown relies on FSM state for safety
        public void ToggleCountdown(int seconds)
        {
            if (_stateMachine.CurrentState != AppState.Armed)
            {
                // Safety: Only allow in Armed state
                return;
            }

            _remainingSeconds = seconds;
            if (_timer.IsEnabled)
            {
                _timer.Stop();
            }
            else
            {
                _timer.Start();
            }
            CountdownUpdated?.Invoke($"00:{_remainingSeconds:D2}");  // Formatted as 00:XX
        }

        // Handles tick: Decrement, update, check FSM for aborts
        private void Timer_Tick(object? sender, EventArgs e)
        {
            if (_stateMachine.CurrentState != AppState.Armed)  // Redundancy: Abort if state degraded
            {
                _timer.Stop();
                return;
            }

            _remainingSeconds--;
            CountdownUpdated?.Invoke($"00:{_remainingSeconds:D2}");
            if (_remainingSeconds <= 0)
            {
                _timer.Stop();
                CountdownFinished?.Invoke();  // trigger "count-command" in FSM
            }
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Tick -= Timer_Tick;  // Clean unsubscribe
        }
    }
}