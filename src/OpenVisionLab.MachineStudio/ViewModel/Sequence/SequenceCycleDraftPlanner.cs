using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record SequenceCycleDraftResult(IReadOnlyList<SequenceStepDefinition> Steps, UnitCycleDraftDefinition? Metadata, string Error);

/// <summary>Calculates the authored single-conveyor role draft from the chosen unit and capture condition.</summary>
internal static class SequenceCycleDraftPlanner
{
    internal static SequenceCycleDraftResult Build(MachineProjectDocument project, string unitId, IReadOnlyDictionary<string, string> roles)
    {
        var unitParts = SequenceDraftActions.Parts(project, unitId);
        LayoutComponentDefinition? Pick(string role, LayoutComponentKind kind) =>
            unitParts.FirstOrDefault(part => part.Kind == kind && part.Id == roles.GetValueOrDefault(role));
        var feeder = Pick("feeder", LayoutComponentKind.FeedPosition);
        var conveyor = Pick("conveyor", LayoutComponentKind.Conveyor);
        var sensor = Pick("sensor", LayoutComponentKind.DigitalSensor);
        var camera = Pick("camera", LayoutComponentKind.Camera);
        var exit = Pick("exit", LayoutComponentKind.ExitPosition);
        var stage = Pick("axis", LayoutComponentKind.LinearStage);
        var cylinder = Pick("cylinder", LayoutComponentKind.PneumaticCylinder);
        if (feeder is null || conveyor is null || sensor is null || camera is null || exit is null)
            return Failed("Seq.Draft.RolesRequired");
        if (feeder.MaterialConveyorId != conveyor.Id || exit.MaterialConveyorId is { } route && route != conveyor.Id)
            return Failed("Seq.Draft.ConveyorReference");

        var belt = SequenceDraftActions.Device(project, conveyor)?.Conveyor;
        var detection = SequenceDraftActions.Device(project, sensor)?.Sensor;
        var imaging = SequenceDraftActions.Device(project, camera)?.Camera;
        if (belt is null || detection is null || imaging is null || conveyor.Transform.RotationDegrees % 360 != 0)
            return Failed("Seq.Draft.StraightConveyor");
        if (imaging.Inspection?.Provider == CameraInspectionProvider.None)
            return Failed("Seq.Draft.InspectionRequired");
        if (imaging.ScanLength is > 0 || imaging.Geometry is not { } geometry)
            return Failed("Seq.Draft.CameraGeometry");
        if (imaging.SingleImageSource is { } image && string.IsNullOrWhiteSpace(image.SourceRelativePath))
            return Failed("Seq.Draft.CameraGeometry");

        var condition = project.MaterialFlow.CondId is { Length: > 0 } conditionId
            ? project.Conditions?.FirstOrDefault(item => item.Id == conditionId)
            : project.Conditions?.FirstOrDefault() ?? CaptureConditionDefinition.CreateBaseline();
        if (condition is null || condition.SampleMode == "each")
            return Failed("Seq.Draft.Condition");
        var variation = condition.V;
        double dt = project.Simulation.FixedStepMilliseconds / 1000d;
        double speed = belt.SpeedUnitsPerSecond;
        if (!double.IsFinite(speed) || !double.IsFinite(dt) || speed <= 0 || dt is <= 0 or > 0.01 ||
            detection.OnDelayMilliseconds < 0 || Math.Abs(variation.Yaw) > 0.000001 ||
            Math.Abs(variation.Tilt) > 0.000001 || Math.Abs(variation.Shake) > 0.000001)
            return Failed("Seq.Draft.Condition");

        double halfX = UnitCarrierAnchorRuntimeConfiguration.PieceLength / 2;
        double halfY = UnitCarrierAnchorRuntimeConfiguration.PieceWidth / 2;
        double startX = feeder.Transform.X + variation.WpDx;
        double productY = feeder.Transform.Y + variation.WpDz;
        double beltMin = conveyor.Transform.X - conveyor.Size.Width / 2 + halfX;
        double beltMax = conveyor.Transform.X + conveyor.Size.Width / 2 - halfX;
        if (startX < beltMin || startX > beltMax || Math.Abs(productY - conveyor.Transform.Y) + halfY > conveyor.Size.Height / 2)
            return Failed("Seq.Draft.StartOutside");
        double trigger = sensor.Transform.X - sensor.Size.Width / 2 - halfX;
        if (Math.Abs(productY - (detection.DetectionCenterY ?? sensor.Transform.Y)) + halfY > sensor.Size.Height / 2 || startX >= trigger)
            return Failed("Seq.Draft.SensorCoverage");
        double onDelay = detection.OnDelayMilliseconds / 1000d;
        double low = trigger + speed * Math.Max(0, onDelay - dt);
        double high = trigger + speed * (onDelay + 2 * dt);
        double stop = (low + high) / 2;
        double sensorDeadline = (high - startX) / speed + 1;
        if (low < beltMin || high > beltMax || sensorDeadline > 120)
            return Failed("Seq.Draft.StopRange");

        double? target = null;
        var notes = new List<string> { Format("Seq.Draft.StopNote", low, high) };
        if (Math.Abs(productY - geometry.CenterY) + halfY > geometry.FieldOfViewHeight / 2)
            return Failed("Seq.Draft.CameraGeometry");
        if (camera.MountedOnComponentId is not null || geometry.AxisId is not null)
        {
            if (stage is null || (camera.MountedOnComponentId is { } mounted && stage.Id != mounted) ||
                stage.MountedOnComponentId is not null || stage.Transform.RotationDegrees % 360 != 0 ||
                project.Axes.FirstOrDefault(axis => axis.Id == stage.BehaviorBindingId && axis.Id == geometry.AxisId) is not { } axis ||
                axis.SoftLimitMin is not { } min || axis.SoftLimitMax is not { } max || axis.HomePosition < min || axis.HomePosition > max || axis.MaxVelocity <= 0)
                return Failed("Seq.Draft.AxisReference");
            var baseX = stage.Transform.X + geometry.OffsetX + variation.AxisErr;
            var allowedMin = Math.Max(min, high - geometry.FieldOfViewWidth / 2 + halfX - baseX);
            var allowedMax = Math.Min(max, low + geometry.FieldOfViewWidth / 2 - halfX - baseX);
            if (allowedMin > allowedMax) return Failed("Seq.Draft.CameraGeometry");
            var taught = axis.TeachingPositions?.Where(item => item.Key.Contains("검사", StringComparison.Ordinal) ||
                    item.Key.Contains("촬영", StringComparison.Ordinal) || item.Key.Contains("inspect", StringComparison.OrdinalIgnoreCase) ||
                    item.Key.Contains("capture", StringComparison.OrdinalIgnoreCase))
                .Select(item => (double?)item.Value).FirstOrDefault(value => value >= allowedMin && value <= allowedMax);
            var middle = (min + max) / 2;
            target = taught ?? (middle >= allowedMin && middle <= allowedMax ? middle : (allowedMin + allowedMax) / 2);
            notes.Add(Format("Seq.Draft.AxisNote", target, allowedMin, allowedMax, axis.HomePosition));
        }
        else if (low - halfX < camera.Transform.X - geometry.FieldOfViewWidth / 2 ||
            high + halfX > camera.Transform.X + geometry.FieldOfViewWidth / 2)
            return Failed("Seq.Draft.CameraGeometry");

        double travel = (exit.Transform.X - stop) / speed;
        double arrivalLow = low + speed * Math.Max(0, travel - dt);
        double arrivalHigh = Math.Min(beltMax, high + speed * (travel + 2 * dt));
        if (!double.IsFinite(travel) || travel is < 0 or > 120 || Math.Abs(exit.Transform.Y - conveyor.Transform.Y) + halfY > conveyor.Size.Height / 2 ||
            arrivalLow < exit.Transform.X - exit.Size.Width / 2 || arrivalHigh > exit.Transform.X + exit.Size.Width / 2 ||
            exit.Transform.X - exit.Size.Width / 2 > beltMax || exit.Transform.X + exit.Size.Width / 2 < beltMin)
            return Failed("Seq.Draft.ExitRange");

        var steps = new List<SequenceStepDefinition>();
        bool targetsValid = true;
        void Add(LayoutComponentDefinition part, SequenceDraftAction action, double? position = null, int wait = 5000)
        {
            var built = SequenceDraftActions.Build(project, part, action, position, wait);
            targetsValid &= built.Count > 0;
            steps.AddRange(built);
        }
        Add(feeder, SequenceDraftAction.Feed);
        Add(conveyor, SequenceDraftAction.ConveyorOn);
        Add(sensor, SequenceDraftAction.DetectOn, wait: (int)Math.Max(5, Math.Ceiling(sensorDeadline)) * 1000);
        Add(conveyor, SequenceDraftAction.ConveyorOff);
        if (stage is not null && target.HasValue) Add(stage, SequenceDraftAction.MoveWait, target);
        Add(camera, SequenceDraftAction.CaptureInspect);
        if (stage is not null && target.HasValue) Add(stage, SequenceDraftAction.HomeWait);
        if (cylinder is not null) Add(cylinder, SequenceDraftAction.RetractWait);
        Add(conveyor, SequenceDraftAction.ConveyorOn);
        steps.Add(new()
        {
            Name = OpenVisionLanguageService.T("Seq.Draft.TimedTransfer"), NameMode = SequenceStepNameMode.Custom,
            Action = SequenceStepAction.Delay, Parameter = travel.ToString("0.######", CultureInfo.InvariantCulture)
        });
        Add(conveyor, SequenceDraftAction.ConveyorOff);
        Add(exit, SequenceDraftAction.Eject);
        if (!targetsValid) return Failed("Seq.Draft.RolesRequired");

        notes.Add(Format("Seq.Draft.TransferNote", travel, exit.Name));
        notes.Add(OpenVisionLanguageService.T("Seq.Draft.OneExit"));
        var actualRoles = roles.Where(pair => pair.Value.Length > 0 && (pair.Key != "axis" || target.HasValue))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return new(steps, new(actualRoles, condition.Id, low, high, target, travel, notes), string.Empty);
    }

    private static SequenceCycleDraftResult Failed(string key) => new([], null, OpenVisionLanguageService.T(key));
    private static string Format(string key, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), values);
}
