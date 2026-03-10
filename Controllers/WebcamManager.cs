using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenCvSharp;
using OpenCvSharp.Extensions;
using OpenCvSharp.WpfExtensions;
using Microsoft.Extensions.Configuration; 
using Microsoft.Extensions.Logging;

namespace Project_FREAK.Controllers
{
    public class WebcamManager : IDisposable
    {
        private VideoCapture? _capture;
        private CancellationTokenSource? _cts;
        public event Action<BitmapSource>? FrameReceived;
        private readonly Dispatcher _dispatcher;
        public event Action<string>? CameraError;
        private VideoWriter? _videoWriter;
        public int FrameWidth { get; private set; }
        public int FrameHeight { get; private set; }
        public double Fps { get; private set; }

        private readonly IConfiguration _config;
        private readonly ILogger<WebcamManager> _logger;
        private readonly StateMachineController _stateMachine;

        public WebcamManager(Dispatcher dispatcher, IConfiguration config, ILogger<WebcamManager> logger, StateMachineController stateMachine)
        {
            _dispatcher = dispatcher;
            _config = config;
            _logger = logger;
            _stateMachine = stateMachine;
        }

        public async Task InitializeAsync(bool demoMode, string? rtspUrl = null)
        {
            try
            {
                await Task.Run(() =>
                {
                    if (demoMode)
                        _capture = new VideoCapture(0);
                    else if (!string.IsNullOrEmpty(rtspUrl))
                        _capture = new VideoCapture(rtspUrl);
                });

                if (_capture?.IsOpened() == true)
                {
                    FrameWidth = (int)_capture.Get(VideoCaptureProperties.FrameWidth);
                    FrameHeight = (int)_capture.Get(VideoCaptureProperties.FrameHeight);
                    Fps = _capture.Get(VideoCaptureProperties.Fps);
                    if (Fps <= 0 || Fps > 60)
                    {
                        Fps = _config.GetValue<double>("Webcam:FpsFallback", 30);
                    }
                    StartCaptureLoop();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Camera init failed.");
                CameraError?.Invoke($"Init error: {ex.Message}");
                throw;
            }
        }

        public async Task ReinitializeAsync(bool demoMode, string? rtspUrl = null)
        {
            Dispose();
            await InitializeAsync(demoMode, rtspUrl);
        }

        private void StartCaptureLoop()
        {
            _cts = new CancellationTokenSource();
            Task.Run(async () =>
            {
                var targetFrameTime = TimeSpan.FromSeconds(1 / Fps);
                var sw = new Stopwatch();
                while (!_cts.IsCancellationRequested && _capture?.IsOpened() == true)
                {
                    if (_stateMachine.CurrentState == AppState.IdleAbort || _stateMachine.CurrentState == AppState.IdleBad)
                    {
                        break;  // Stop on abort/bad states
                    }

                    sw.Restart();
                    try
                    {
                        using var frame = new Mat();
                        if (!_capture.Read(frame) || frame.Empty()) continue;
                        _videoWriter?.Write(frame);

                        var bitmap = frame.ToWriteableBitmap();
                        bitmap.Freeze();
                        _dispatcher.Invoke(() => FrameReceived?.Invoke(bitmap));

                        var processingTime = sw.Elapsed;
                        var delay = targetFrameTime - processingTime;
                        if (delay > TimeSpan.Zero) await Task.Delay(delay);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Frame capture error.");
                        CameraError?.Invoke($"Frame error: {ex.Message}");
                    }
                }
            }, _cts.Token);
        }

        public void StartRecording(string filePath)
        {
            if (_capture == null || !_capture.IsOpened())
                throw new InvalidOperationException("Camera not initialized.");

            int fourcc = VideoWriter.FourCC('a', 'v', 'c', '1');
            if (!IsFourccSupported(fourcc))
            {
                fourcc = VideoWriter.FourCC('m', 'p', '4', 'v');
            }

            _videoWriter = new VideoWriter(
                filePath,
                fourcc,
                Fps,
                new OpenCvSharp.Size(FrameWidth, FrameHeight)
            );

            if (!_videoWriter.IsOpened())
            {
                _logger.LogError("Video writer init failed.");
                throw new Exception("Failed to initialize video writer.");
            }
        }

        private static bool IsFourccSupported(int fourcc)
        {
            try
            {
                using var testWriter = new VideoWriter("test.mp4", fourcc, 30, new OpenCvSharp.Size(640, 480));
                return testWriter.IsOpened();
            }
            catch { return false; }
        }

        public void StopRecording()
        {
            _videoWriter?.Release();
            _videoWriter = null;
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _capture?.Dispose();
            _videoWriter?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}