using System;
using System.Collections.ObjectModel;
using System.Windows.Media;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Drawing;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.VisualElements;
using LiveChartsCore.SkiaSharpView.WPF;
using SkiaSharp;

namespace Project_FREAK.Controllers
{
    public class GraphManager
    {
        private readonly ObservableCollection<ObservableValue> _thrustData = new();
        private readonly ObservableCollection<ObservableValue> _pressureData = new();

        private readonly CartesianChart _thrustGraph;
        private readonly CartesianChart _pressureGraph;

        private const int WindowSize = 2500; // Rolling window for live view
        private DateTime _lastRefresh = DateTime.MinValue;
        private readonly TimeSpan _refreshThrottle = TimeSpan.FromMilliseconds(100); // Max 10Hz refresh

        public GraphManager(CartesianChart thrustGraph, CartesianChart pressureGraph)
        {
            _thrustGraph = thrustGraph;
            _pressureGraph = pressureGraph;

            // Initialize graphs with series and dark theme
            InitializeGraph(_thrustGraph, "Thrust Over Time", "Thrust (N)", _thrustData);
            InitializeGraph(_pressureGraph, "Pressure Over Time", "Pressure (PSI)", _pressureData);
        }

        private void InitializeGraph(CartesianChart graph, string title, string yLabel, ObservableCollection<ObservableValue> data)
        {
            // Create line series bound to observable data
            var lineSeries = new LineSeries<ObservableValue>
            {
                Values = data,
                Fill = null,  // No fill for line plot
                Stroke = new SolidColorPaint(SKColors.White) { StrokeThickness = 2 },  // Sharp white line
                GeometrySize = 0,  // No points, just line
                LineSmoothness = 0.5  // Slight smoothing for aesthetics
            };

            graph.Series = new ISeries[] { lineSeries };

            // Axes setup (auto-scale Y, fixed X window)
            graph.XAxes = new[]
            {
                new Axis
                {
                    Name = "Data Points",
                    NamePaint = new SolidColorPaint(SKColors.White),
                    LabelsPaint = new SolidColorPaint(SKColors.White) { FontFamily = "Segoe UI Semibold" },
                    SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#333333")) { StrokeThickness = 1 },  // Subtle grid
                    MinLimit = 0,
                    MaxLimit = WindowSize,
                    IsVisible = true  // Show X axis, but can hide ticks if needed
                }
            };

            graph.YAxes = new[]
            {
                new Axis
                {
                    Name = yLabel,
                    NamePaint = new SolidColorPaint(SKColors.White),
                    LabelsPaint = new SolidColorPaint(SKColors.White) { FontFamily = "Segoe UI Semibold" },
                    SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#333333")) { StrokeThickness = 1 }
                }
            };

            // Dark theme
            graph.Background = new SolidColorBrush(Color.FromArgb(255, 18, 18, 18));  // #121212

            // Title
            graph.Title = new LabelVisual
            {
                Text = title,
                TextSize = 18,
                Paint = new SolidColorPaint(SKColors.White) { SKTypeface = SKTypeface.FromFamilyName("Segoe UI Semibold") }
            };

            // Disable zoom/pan interactions
            graph.ZoomMode = LiveChartsCore.Measure.ZoomAndPanMode.None;
        }

        public void AddDataPoint(double time, double thrust, double pressure)
        {
            // Throttle updates to avoid overload (observable will auto-refresh graph)
            if ((DateTime.Now - _lastRefresh) < _refreshThrottle)
                return;

            // Add new points
            _thrustData.Add(new ObservableValue(thrust));
            _pressureData.Add(new ObservableValue(pressure));

            // Enforce rolling window
            if (_thrustData.Count > WindowSize)
            {
                _thrustData.RemoveAt(0);
                _pressureData.RemoveAt(0);
            }

            // Update X limits for scrolling effect
            var thrustXAxis = _thrustGraph.XAxes.First();
            thrustXAxis.MinLimit = Math.Max(0, _thrustData.Count - WindowSize);
            thrustXAxis.MaxLimit = _thrustData.Count;

            var pressureXAxis = _pressureGraph.XAxes.First();
            pressureXAxis.MinLimit = Math.Max(0, _pressureData.Count - WindowSize);
            pressureXAxis.MaxLimit = _pressureData.Count;

            _lastRefresh = DateTime.Now;
        }

        public void ClearGraphs()
        {
            _thrustData.Clear();
            _pressureData.Clear();
        }
    }
}