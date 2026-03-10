using System.Collections.Generic;
using System.Text.Json;
using System.IO;
using System.IO.Compression;  // For GZip
using Microsoft.Extensions.Configuration;  // For config
using Microsoft.Extensions.Logging;  // For logging
using System.Threading.Tasks;  // For async
using System.Linq;  // For ToList

namespace Project_FREAK.Controllers
{
    public class DataRecorder : IDisposable  // Add IDisposable for auto-dispose
    {
        // Lists to store recorded data (redundancy: in-memory mirror)
        public List<double> TimeData { get; } = new();
        public List<double> ThrustData { get; } = new();
        public List<double> PressureData { get; } = new();
        public List<double> RawThrustVoltages { get; } = new();
        public List<double> RawPressureVoltages { get; } = new();

        private StreamWriter? _dataWriter;
        private readonly List<string> _batchBuffer = new();  // For batched writes
        private const int BatchSize = 10;  // Flush every 10 points for efficiency

        private string? _tempDataPath;

        private record DataPoint(
            double time,
            double thrust,
            double pressure,
            double thrustVoltage,
            double pressureVoltage
        );

        public event Action<string>? ExportCompleted;  // Event for GUI/FCM (e.g., on abort)

        private readonly IConfiguration _config;
        private readonly ILogger<DataRecorder> _logger;

        public DataRecorder(IConfiguration config, ILogger<DataRecorder> logger)
        {
            _config = config;
            _logger = logger;
        }

        // Adds a data point to the lists
        public void AddDataPoint(double time, double thrust, double pressure,
                               double thrustVoltage, double pressureVoltage)
        {
            var dataPoint = new
            {
                time,
                thrust,
                pressure,
                thrustVoltage,
                pressureVoltage
            };

            string json = JsonSerializer.Serialize(dataPoint);
            _batchBuffer.Add(json);
            TimeData.Add(time);  // Redundancy: Mirror to lists
            ThrustData.Add(thrust);
            PressureData.Add(pressure);
            RawThrustVoltages.Add(thrustVoltage);
            RawPressureVoltages.Add(pressureVoltage);

            // Batch flush for efficiency
            if (_batchBuffer.Count >= BatchSize)
            {
                FlushBatch();
            }
        }

        private void FlushBatch()
        {
            if (_dataWriter == null || _batchBuffer.Count == 0) return;
            try
            {
                foreach (var json in _batchBuffer)
                {
                    _dataWriter.WriteLine(json);
                }
                _dataWriter.Flush();
                _batchBuffer.Clear();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to flush data batch.");
                // Fallback: Export from in-memory on error
            }
        }

        // Exports the collected data to final JSON format
        public void ExportToJson(string finalPath)
        {
            try
            {
                FlushBatch();  // Ensure any pending data is written

                if (_tempDataPath == null || !File.Exists(_tempDataPath)) return;

                // Add retry logic for file access
                const int maxRetries = 5;
                for (int i = 0; i < maxRetries; i++)
                {
                    try
                    {
                        // Read and process data
                        var lines = File.ReadAllLines(_tempDataPath);
                        // Deserialize and organize data
                        var data = new
                        {
                            time_values_seconds = lines.Select(l => JsonSerializer.Deserialize<DataPoint>(l)!.time).ToList(),
                            thrust_values_N = lines.Select(l => JsonSerializer.Deserialize<DataPoint>(l)!.thrust).ToList(),
                            pressure_values_PSI = lines.Select(l => JsonSerializer.Deserialize<DataPoint>(l)!.pressure).ToList(),
                            load_cell_voltages_mv = lines.Select(l => JsonSerializer.Deserialize<DataPoint>(l)!.thrustVoltage).ToList(),
                            pressure_transducer_voltages_v = lines.Select(l => JsonSerializer.Deserialize<DataPoint>(l)!.pressureVoltage).ToList()
                        };

                        // Write final JSON (with optional compression)
                        string jsonContent = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                        bool compress = _config.GetValue<bool>("DataExport:Compress", false);
                        if (compress)
                        {
                            using var stream = File.Create(finalPath + ".gz");
                            using var gzip = new GZipStream(stream, CompressionMode.Compress);
                            using var writer = new StreamWriter(gzip);
                            writer.Write(jsonContent);
                        }
                        else
                        {
                            File.WriteAllText(finalPath, jsonContent);
                        }

                        // rest of export logic
                        break;
                    }
                    catch (IOException) when (i < maxRetries - 1)
                    {
                        Thread.Sleep(50); // Wait for file lock to release
                    }
                }
            }
            finally
            {
                try { File.Delete(_tempDataPath); } catch { /* Ignore cleanup errors */ }
                ExportCompleted?.Invoke(finalPath);  // Notify (e.g., for GUI update)
            }
        }

        // Creates a temporary data file and initializes the writer
        public void StartRecording(string sessionFolder)
        {
            StopRecording(); // Ensure any previous writer is closed
            _tempDataPath = Path.Combine(sessionFolder, $"temp_data_{Guid.NewGuid()}.jsonl");
            _dataWriter = new StreamWriter(_tempDataPath, append: false)
            {
                AutoFlush = true // Ensure automatic flushing
            };
            TimeData.Clear();  // Reset in-memory for new session
            // Clear other lists...
        }

        public void Dispose()
        {
            StopRecording();
            GC.SuppressFinalize(this);
        }

        public void StopRecording()
        {
            FlushBatch();  // Final flush
            _dataWriter?.Dispose();
            _dataWriter = null;
        }
    }
}