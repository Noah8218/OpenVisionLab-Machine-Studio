using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

public partial class LatencyPassThroughView : UserControl
{
    private readonly LatencyPassThroughDemo _demo;
    private readonly int _responseMs;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private readonly SceneSnapshotStore _snapshots = new();
    private readonly LayoutItem _product;
    private readonly LayoutItem? _conveyor;
    private readonly LayoutItem? _pusher;
    private long _tick;
    internal event Action? Closed;

    internal LatencyPassThroughView(MainViewModel main, LatencyPassThroughDemo demo)
    {
        InitializeComponent();
        _demo = demo;
        _responseMs = demo.LateExampleMs;
        var items = main.Layout.SceneItems.Where(item => item.Kind != LayoutItemKind.Workpiece && item.Component is not null)
            .Select(item => new LayoutItem(item.Component!, 1, false)).ToList();
        _conveyor = items.Find(item => item.Id == demo.ConveyorId);
        _pusher = items.Find(item => item.Id == demo.PusherId);
        var id = "NG-ESCAPE";
        while (items.Any(item => item.Id == id)) id += "-";
        _product = new(new LayoutComponentDefinition { Id = id, Name = id, Kind = LayoutComponentKind.Workpiece,
            Transform = new() { X = demo.CameraX - 160, Y = demo.BeltY }, Size = new() { Width = 48, Height = 32 } }, 1, false);
        items.Add(_product);
        DemoViewport.ItemsSource = items;
        DemoViewport.SnapshotSource = _snapshots;
        _timer.Tick += OnTick;
        Loaded += OnLoaded;
        Unloaded += (_, _) => Stop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _clock.Start();
        Draw(0);
        DemoViewport.ResetCamera();
        CloseDemoButton.Focus();
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var elapsed = _clock.Elapsed.TotalMilliseconds;
        Draw(elapsed);
        if (elapsed >= LatencyPassThroughDemo.DurationMs) _timer.Stop();
    }

    private void Draw(double elapsed)
    {
        var f = _demo.At(elapsed, _responseMs);
        var parts = new List<LayoutComponentSnapshot>
        {
            new(_product.Id, _product.Name, LayoutComponentKind.Workpiece, f.X, f.Y, 0, _product.Width, _product.Height, null, null,
                InspectionState: f.Stage is LatencyDemoStage.Approaching or LatencyDemoStage.Waiting or LatencyDemoStage.WaitingPastPusher
                    ? WorkpieceInspectionState.Pending : WorkpieceInspectionState.Failed, IsWorkpiecePresent: true)
        };
        if (_conveyor is { } belt) parts.Add(new(belt.Id, belt.Name, LayoutComponentKind.Conveyor, belt.CurrentX, belt.CurrentY, belt.RotationDegrees,
            belt.Width, belt.Height, null, null, ConveyorRunning: true, ConveyorSpeedUnitsPerSecond: _demo.Speed));
        if (_pusher is { } pusher) parts.Add(new(pusher.Id, pusher.Name, LayoutComponentKind.PneumaticCylinder, pusher.CurrentX, pusher.CurrentY, pusher.RotationDegrees,
            pusher.Width, pusher.Height, null, null, f.Extension == 0 ? PneumaticCylinderState.Retracted : f.Extension == 1 ? PneumaticCylinderState.Extended : PneumaticCylinderState.Extending, f.Extension));
        _snapshots.Publish(new SimulationSnapshot(TimeSpan.FromMilliseconds(Math.Min(elapsed, LatencyPassThroughDemo.DurationMs)), ++_tick,
            SimulationRunMode.SingleStep, SimulationControlOwner.Manual, 1, [], 0, [], [], [], AutomaticRunSnapshot.NotConfigured, parts));
        CameraFlash.Visibility = Visibility.Collapsed;
        if (f.Stage == LatencyDemoStage.Waiting && f.ProcessingMs < 180 && _demo.CameraId is { } id &&
            DemoViewport.Model.GetPartBounds(id) is { } bounds &&
            DemoViewport.ProjectToScreen(bounds.CenterX, bounds.CenterY, bounds.CenterZ) is { } point)
        {
            Canvas.SetLeft(CameraFlash, point.X - CameraFlash.Width / 2);
            Canvas.SetTop(CameraFlash, point.Y - CameraFlash.Height / 2);
            CameraFlash.Visibility = Visibility.Visible;
        }
        Status.Text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Vision.Latency." + f.Stage),
            _demo.Speed, _demo.CameraId ?? "CAM-01", f.ProcessingMs, _responseMs, f.X, _demo.DeadlineMs, _demo.PusherId ?? "CYL-01");
    }

    internal void Stop() { _timer.Stop(); _clock.Stop(); }
    private void CloseDemo(object sender, RoutedEventArgs e) { Stop(); Closed?.Invoke(); }
    private void OnDemoKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        CloseDemo(sender, e);
    }
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && IsLoaded) CloseDemo(sender, new RoutedEventArgs());
    }
}
