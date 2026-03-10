using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Project_FREAK.Controllers
{
    public interface ISensorChecker
    {
        /* Boolean func that takes sensor data, return true or false for sensor check */
        bool PerformGoodCheck(double[] sensorData);

        /* Boolean func for redundant sensor check */
        bool PerformRedundantCheck(double[] primary, double[] secondary);
    }

    public class SensorChecker : ISensorChecker
    {
        private readonly IConfiguration _config;
        private readonly ILogger<SensorChecker>? _logger;  // Optional for redundancy logging

        public SensorChecker(IConfiguration config, ILogger<SensorChecker>? logger = null)
        {
            _config = config;
            _logger = logger;
        }

        public bool PerformGoodCheck(double[] sensorData)
        {
            if (sensorData == null || sensorData.Length < 2)  // Expect at least load and pressure
            {
                _logger?.LogWarning("Invalid sensor data for good check.");
                return false;
            }

            // Load thresholds from config (e.g., load: min 0, max 1000 N; pressure: min 0, max 1600 PSI)
            double loadMin = _config.GetValue<double>("SensorThresholds:Load:Min", 0);
            double loadMax = _config.GetValue<double>("SensorThresholds:Load:Max", 1000);
            double pressureMin = _config.GetValue<double>("SensorThresholds:Pressure:Min", 0);
            double pressureMax = _config.GetValue<double>("SensorThresholds:Pressure:Max", 1600);

            double load = sensorData[0];
            double pressure = sensorData[1];

            bool isLoadGood = (load >= loadMin && load <= loadMax); //check load range
            bool isPressureGood = pressure >= pressureMin && pressure <= pressureMax; //check pressure range

            if (!isLoadGood || !isPressureGood)
            {
                _logger?.LogWarning($"Good check failed: Load={load} (range {loadMin}-{loadMax}), Pressure={pressure} (range {pressureMin}-{pressureMax})");
                return false;
            }

            return true;
        }

        /* Takes two sensor reads and performs check with allowed diff ranges */
        public bool PerformRedundantCheck(double[] primary, double[] secondary)
        {
            if (primary == null || secondary == null || primary.Length != secondary.Length)
            {
                _logger?.LogWarning("Invalid data for redundant check.");
                return false;
            }

            double varianceThreshold = _config.GetValue<double>("SensorVarianceThreshold", 0.05);  // 5% default

            for (int i = 0; i < primary.Length; i++)
            {
                double diff = Math.Abs(primary[i] - secondary[i]);
                double allowed = Math.Abs(primary[i]) * varianceThreshold;
                if (diff > allowed)
                {
                    _logger?.LogWarning($"Redundant check failed at index {i}: Primary={primary[i]}, Secondary={secondary[i]}, Diff={diff} > Allowed={allowed}");
                    return false;
                }
            }

            return true;
        }
    }
}