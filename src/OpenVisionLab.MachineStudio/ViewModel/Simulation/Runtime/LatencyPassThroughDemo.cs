using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum LatencyDemoStage { Approaching, Waiting, WaitingPastPusher, Judged, Diverted, Escaped }
internal sealed record LatencyDemoFrame(double X, double Y, double Extension, int ProcessingMs, LatencyDemoStage Stage);

internal sealed record LatencyPassThroughDemo(double CameraX, double PusherX, double BeltY, double Speed, double Stroke,
    string? ConveyorId, string? PusherId, string? CameraId)
{
    internal const int DurationMs = 2200;
    internal int Distance => Math.Max(40, Round(PusherX - CameraX));
    internal int DeadlineMs => Round(Math.Max(40, PusherX - CameraX) / Speed * 1000);
    internal int LateExampleMs => Round(Distance / Speed * 1000) + 350;

    internal static LatencyPassThroughDemo From(MachineProjectDocument project, string? cameraId)
    {
        var layout = project.Layouts.Find(l => l.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        IReadOnlyList<LayoutComponentDefinition> parts = layout?.Components ?? [];
        var camera = parts.FirstOrDefault(p => p.Kind == LayoutComponentKind.Camera && (p.BehaviorBindingId == cameraId || p.Id == cameraId))
            ?? parts.FirstOrDefault(p => p.Kind == LayoutComponentKind.Camera);
        LayoutComponentDefinition? Find(LayoutComponentKind kind) => parts.FirstOrDefault(p => p.Kind == kind && p.UnitId == camera?.UnitId)
            ?? parts.FirstOrDefault(p => p.Kind == kind);
        DeviceDefinition? Device(LayoutComponentDefinition? part) => part is null ? null : project.Devices.Find(d => d.Id == part.BehaviorBindingId);
        var belt = Find(LayoutComponentKind.Conveyor);
        var pusher = Find(LayoutComponentKind.PneumaticCylinder);
        double x = camera?.Transform.X ?? 450;
        if (camera is not null && Device(camera)?.Camera is { } definition)
            x = LayoutMountResolver.ResolveCameraPosition(parts, LayoutMountResolver.AxisPositions(project.Axes, []), camera, definition, x).X;
        var speed = Device(belt)?.Conveyor?.SpeedUnitsPerSecond;
        var stroke = Device(pusher)?.Cylinder?.Stroke;
        return new(x, pusher?.Transform.X ?? 710, belt?.Transform.Y ?? 0, speed is > 0 ? speed.Value : 200,
            stroke is > 0 ? stroke.Value : 65, belt?.Id, pusher?.Id, camera?.Id);
    }

    internal LatencyDemoFrame At(double elapsedMs, int responseMs)
    {
        double x = CameraX - 160 + Math.Clamp(elapsedMs / DurationMs, 0, 1) * 620;
        int processing = Round(Math.Max(0, x - CameraX) / Speed * 1000);
        if (x < CameraX) return new(x, BeltY, 0, processing, LatencyDemoStage.Approaching);
        if (processing < responseMs) return new(x, BeltY, 0, processing,
            x > PusherX ? LatencyDemoStage.WaitingPastPusher : LatencyDemoStage.Waiting);
        if (responseMs > DeadlineMs) return new(x, BeltY, 1, processing, LatencyDemoStage.Escaped);
        if (x < PusherX - 15) return new(x, BeltY, 0, processing, LatencyDemoStage.Judged);
        double extension = Math.Clamp((x - PusherX + 15) / 70, 0, 1);
        return new(PusherX, BeltY + Stroke * extension * 1.45, extension, processing, LatencyDemoStage.Diverted);
    }

    private static int Round(double value) => (int)Math.Floor(value + .5);
}
