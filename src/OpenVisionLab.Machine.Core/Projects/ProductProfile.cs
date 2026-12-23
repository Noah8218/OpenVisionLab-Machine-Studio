using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Projects;

public sealed record RecipeQualification(string Fingerprint, string RunId, DateTimeOffset VerifiedAt, bool IsBaseline)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? SingleImageHashes { get; init; }

    public static bool MatchesCapture(MachineRunRecord run, string cameraId, string relativePath, string hash)
    {
        bool captured = false;
        foreach (var frame in run.Captures)
        {
            if (frame.CameraId != cameraId) continue;
            if (!string.Equals(frame.SourceRelativePath?.Replace('\\', '/'), relativePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(frame.ContentSha256, hash, StringComparison.OrdinalIgnoreCase)) return false;
            captured = true;
        }
        return captured;
    }

    // Saving a revision or recording its review must not change the execution fingerprint.
    public static string FingerprintOf(MachineProjectDocument project)
    {
        var node = JsonNode.Parse(new ProjectDocumentStore().SerializeForSaveEvidence(project))!.AsObject();
        node.Remove("history");
        node.Remove("revision");
        node.Remove("qualification");
        node.Remove("productProfiles");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node.ToJsonString())));
    }

    public static RecipeQualification? Effective(MachineProjectDocument project) =>
        project.Qualification is { } state && state.Fingerprint == FingerprintOf(project) ? state : null;
}

public sealed record ProductSize(string Layout, string Part, double Width, double Height);
public sealed record ProfilePosition(string Axis, string Unit, string Name, double Position)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AxisKind { get; init; }
}

public sealed record ProfileMotion(string Axis, string Unit, double Speed, double Acceleration, Dictionary<string, TeachingMotionProfile>? Teaching)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AxisKind { get; init; }
}

public sealed record ProfileStep(string Sequence, string Step, SequenceStepAction Action, string Target, string Parameter, int Timeout)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Unit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AxisKind { get; init; }
}

public sealed record ProfileCamera(string Device, int Exposure, int? Microseconds, int Transfer, CameraInspectionDefinition? Inspection,
    CameraImageJudgmentDefinition? Judgment, CameraPixelInspectionDefinition? Pixel, double? HeightLimit)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GainDb { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InputKind { get; init; }
}

public sealed record ProfileCylinder(string Device, int Extend, int Retract);
public sealed record ProfileConveyor(string Device, double? Speed);
public sealed record ProfileSensor(string Device, int On, int Off, bool? UseMillisecondDelays);
public sealed record ProfileIssue(string Group, string Owner, string Item, string Reason);

/// <summary>One product's editable values, without equipment identities, wiring changes or image sources to import.</summary>
public sealed record ProductProfile(string Name, List<ProductSize> Sizes, List<ProfilePosition> Positions, List<ProfileStep> Steps,
    List<ProfileCamera> Cameras, List<ProfileCylinder> Cylinders, List<ProfileMotion> Motion)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ProfileConveyor>? Conveyors { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ProfileSensor>? Sensors { get; init; }

    public static ProductProfile Capture(MachineProjectDocument project, string name)
    {
        var profile = new ProductProfile(name,
            project.Layouts.SelectMany(l => l.Components.Where(c => c.Kind == LayoutComponentKind.Workpiece)
                .Select(c => new ProductSize(l.Id, c.Id, c.Size.Width, c.Size.Height))).ToList(),
            project.Axes.SelectMany(a => (a.TeachingPositions ?? []).Select(p => new ProfilePosition(a.Id, AxisUnit(a), p.Key, p.Value)
                { AxisKind = a.Kind.ToString() })).ToList(),
            project.Sequences.SelectMany(s => s.Steps.Where(step => step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.Delay
                    or SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone or SequenceStepAction.WaitVisionResult
                    or SequenceStepAction.WaitAnalogRange || step.TimeoutMs > 0)
                .Select(step =>
                {
                    var axis = step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone
                        ? project.Axes.FirstOrDefault(a => a.Id == step.TargetId) : null;
                    return new ProfileStep(s.Id, step.Id, step.Action, step.TargetId, step.Parameter, step.TimeoutMs)
                        { AxisKind = axis?.Kind.ToString(), Unit = axis is null ? null : AxisUnit(axis) };
                })).ToList(),
            project.Devices.Where(d => d.Camera is not null).Select(d =>
            {
                var c = d.Camera!;
                return new ProfileCamera(d.Id, c.ExposureDelayMilliseconds, c.ExposureMicroseconds, c.TransferDelayMilliseconds,
                    c.Inspection, c.ImageJudgment, c.PixelInspection, c.ApprovedHeightDeviationLimitMillimeters)
                    { GainDb = c.GainDb, InputKind = InputKind(c) };
            }).ToList(),
            project.Devices.Where(d => d.Cylinder is not null)
                .Select(d => new ProfileCylinder(d.Id, d.Cylinder!.ExtendDurationMilliseconds, d.Cylinder.RetractDurationMilliseconds)).ToList(),
            project.Axes.Select(a => new ProfileMotion(a.Id, AxisUnit(a), a.MaxVelocity, a.MaxAcceleration, a.TeachingProfiles)
                { AxisKind = a.Kind.ToString() }).ToList())
        {
            Conveyors = project.Devices.Where(d => d.Conveyor is not null)
                .Select(d => new ProfileConveyor(d.Id, d.Conveyor!.AuthoredSpeedUnitsPerSecond)).ToList(),
            Sensors = project.Devices.Where(d => d.Sensor is not null)
                .Select(d => new ProfileSensor(d.Id, d.Sensor!.OnDelayMilliseconds, d.Sensor.OffDelayMilliseconds, d.Sensor.UseMillisecondDelays)).ToList()
        };
        return profile.CloneValues();
    }

    private ProductProfile CloneValues() => JsonSerializer.Deserialize<ProductProfile>(JsonSerializer.SerializeToUtf8Bytes(this))!;

    public IReadOnlyList<ProfileIssue> Validate(MachineProjectDocument project) => Prepare(project, null);

    public bool TryApply(MachineProjectDocument project)
    {
        var writes = new List<Action>();
        if (Prepare(project, writes).Count != 0) return false;
        foreach (var write in writes) write();
        return true;
    }

    // Resolve each record once. Validation and application use the same target and checks.
    private IReadOnlyList<ProfileIssue> Prepare(MachineProjectDocument project, List<Action>? writes)
    {
        var issues = new List<ProfileIssue>();
        var tick = project.Simulation.FixedStepMilliseconds;
        bool Aligned(int milliseconds) => tick > 0 && milliseconds % tick == 0;
        IEnumerable<DeviceDefinition> Device(string id) => project.Devices.Where(d => d.Id == id);

        void Check<T, TTarget>(string group, List<T>? items, Func<T, (string Owner, string Item)> key,
            Func<T, IEnumerable<TTarget>> targets, Func<T, TTarget, string?> validate, Func<T, TTarget, Action> prepare) where T : class
        {
            if (items is null) { issues.Add(new(group, "", "", "Missing")); return; }
            var seen = new HashSet<(string, string)>();
            foreach (var row in items)
            {
                if (row is null) { issues.Add(new(group, "", "", "Missing")); continue; }
                var (owner, item) = key(row);
                if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(item))
                { issues.Add(new(group, owner ?? "", item ?? "", "Missing")); continue; }
                var matches = targets(row).Take(2).ToArray();
                string? reason = !seen.Add((owner, item)) || matches.Length > 1 ? "Duplicate" :
                    matches.Length == 0 ? "Missing" : validate(row, matches[0]);
                if (reason is not null) issues.Add(new(group, owner, item, reason));
                else writes?.Add(prepare(row, matches[0]));
            }
        }

        Check("Sizes", Sizes, p => (p.Layout, p.Part),
            p => project.Layouts.Where(l => l.Id == p.Layout).SelectMany(l => l.Components).Where(c => c.Id == p.Part),
            (p, part) => part.Kind != LayoutComponentKind.Workpiece ? "Incompatible" :
                !Positive(p.Width) || !Positive(p.Height) ? "Range" : null,
            (p, part) => () => (part.Size.Width, part.Size.Height) = (p.Width, p.Height));

        Check("Teaching", Positions, p => (p.Axis, p.Name), p => project.Axes.Where(a => a.Id == p.Axis),
            (p, axis) => AxisIssue(axis, p.Unit, p.AxisKind) ??
                (axis.TeachingPositions?.ContainsKey(p.Name) != true ? "Missing" : !InRange(axis, p.Position) ? "Range" : null),
            (p, axis) => () => axis.TeachingPositions![p.Name] = p.Position);

        Check("Motion", Motion, p => (p.Axis, p.Axis), p => project.Axes.Where(a => a.Id == p.Axis),
            (p, axis) => AxisIssue(axis, p.Unit, p.AxisKind) ??
                (!Positive(p.Speed) || !Positive(p.Acceleration) ? "Range" :
                    p.Teaching?.Keys.Any(k => axis.TeachingPositions?.ContainsKey(k) != true) == true ? "Missing" :
                    p.Teaching?.Values.Any(v => v?.IsValidFor(p.Speed, p.Acceleration) != true) == true ? "Range" : null),
            (p, axis) => () =>
            {
                axis.MaxVelocity = p.Speed;
                axis.MaxAcceleration = p.Acceleration;
                axis.TeachingProfiles = p.Teaching is null ? null : new(p.Teaching, StringComparer.Ordinal);
            });

        Check("Steps", Steps, p => (p.Sequence, p.Step),
            p => project.Sequences.Where(s => s.Id == p.Sequence).SelectMany(s => s.Steps).Where(step => step.Id == p.Step),
            (p, step) => StepIssue(project, p, step),
            (p, step) => () =>
            {
                if (step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.Delay) step.Parameter = p.Parameter;
                step.TimeoutMs = p.Timeout;
            });

        Check("Cameras", Cameras, p => (p.Device, p.Device), p => Device(p.Device),
            (p, d) => d.Kind != DeviceKind.Camera || d.Camera is null || p.InputKind is not null && p.InputKind != InputKind(d.Camera)
                ? "Incompatible" : CameraIssue(p) ?? (!Aligned(p.Transfer) || p.Microseconds is null && !Aligned(p.Exposure) ? "Incompatible" : null),
            (p, d) =>
            {
                var camera = d.Camera!;
                var copy = JsonSerializer.Deserialize<ProfileCamera>(JsonSerializer.SerializeToUtf8Bytes(p))!;
                return () =>
                {
                    camera.ExposureDelayMilliseconds = copy.Exposure;
                    camera.ExposureMicroseconds = copy.Microseconds;
                    camera.TransferDelayMilliseconds = copy.Transfer;
                    if (copy.GainDb is double gain) camera.GainDb = gain;
                    camera.Inspection = copy.Inspection;
                    camera.ImageJudgment = copy.Judgment;
                    camera.PixelInspection = copy.Pixel;
                    camera.ApprovedHeightDeviationLimitMillimeters = copy.HeightLimit;
                };
            });

        Check("Cylinders", Cylinders, p => (p.Device, p.Device), p => Device(p.Device),
            (p, d) => d.Kind != DeviceKind.Cylinder || d.Cylinder is null ? "Incompatible" :
                p.Extend <= 0 || p.Retract <= 0 ? "Range" : !Aligned(p.Extend) || !Aligned(p.Retract) ? "Incompatible" : null,
            (p, d) => () => (d.Cylinder!.ExtendDurationMilliseconds, d.Cylinder.RetractDurationMilliseconds) = (p.Extend, p.Retract));

        Check("Conveyors", Conveyors ?? [], p => (p.Device, p.Device), p => Device(p.Device),
            (p, d) => d.Kind != DeviceKind.Conveyor || d.Conveyor is null ? "Incompatible" :
                p.Speed is double speed && !Positive(speed) ? "Range" : null,
            (p, d) => () => d.Conveyor!.RestoreSpeed(p.Speed));

        Check("Sensors", Sensors ?? [], p => (p.Device, p.Device), p => Device(p.Device),
            (p, d) => d.Kind != DeviceKind.Sensor || d.Sensor is null ? "Incompatible" :
                p.On < 0 || p.Off < 0 ? "Range" : tick <= 0 || p.UseMillisecondDelays != true && (!Aligned(p.On) || !Aligned(p.Off)) ? "Incompatible" : null,
            (p, d) => () =>
            {
                d.Sensor!.OnDelayMilliseconds = p.On;
                d.Sensor.OffDelayMilliseconds = p.Off;
                d.Sensor.UseMillisecondDelays = p.UseMillisecondDelays;
            });
        return issues;
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;

    private static bool InRange(VirtualAxisDefinition axis, double value) => double.IsFinite(value) &&
        value >= (axis.SoftLimitMin ?? 0) && value <= (axis.SoftLimitMax ?? 300);

    private static string AxisUnit(VirtualAxisDefinition axis, string? savedUnit = null)
    {
        var unit = savedUnit ?? axis.Unit;
        return !string.IsNullOrWhiteSpace(unit) ? unit.Trim() : axis.Kind == AxisKind.Rotary ? "deg" : "mm";
    }

    private static string? AxisIssue(VirtualAxisDefinition axis, string unit, string? kind)
    {
        if (kind is not null && kind != axis.Kind.ToString()) return "Incompatible";
        return AxisUnit(axis) == AxisUnit(axis, unit) ? null : "Unit";
    }

    private static string? StepIssue(MachineProjectDocument project, ProfileStep p, SequenceStepDefinition step)
    {
        if (step.Action != p.Action || step.TargetId != p.Target) return "Incompatible";
        if (p.Timeout < 0) return "Range";
        static bool Number(string parameter, out double value) =>
            double.TryParse(parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        if (p.Action == SequenceStepAction.Delay)
            return p.Timeout != 0 || !Number(p.Parameter, out var duration) || duration is < 0 or > 86400 ? "Range" : null;
        if (p.Action is not (SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone)) return null;
        var axes = project.Axes.Where(a => a.Id == p.Target).Take(2).ToArray();
        if (axes.Length != 1) return axes.Length == 0 ? "Missing" : "Duplicate";
        var axis = axes[0];
        if (AxisIssue(axis, p.Unit ?? axis.Unit, p.AxisKind) is { } issue) return issue;
        if (p.Action == SequenceStepAction.WaitAxisDone) return null;
        if (!step.WaitForAxisCompletion && p.Timeout != 0) return "Incompatible";
        if (!string.IsNullOrWhiteSpace(step.MaterialPositionId)) return null;
        if (!Number(p.Parameter, out var position) || !InRange(axis, position)) return "Range";
        if (step.ArrayMove is not { } grid) return null;
        var loop = project.Sequences.First(s => s.Id == p.Sequence).Steps
            .FirstOrDefault(s => s.Id == grid.LoopId && s.Action == SequenceStepAction.Loop);
        if (grid.Columns is < 1 or > 1000 || !int.TryParse(loop?.Parameter, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count is < 1 or > 1000 || count % grid.Columns != 0) return "Incompatible";
        return InRange(axis, position + grid.Offset(count - 1)) ? null : "Range";
    }

    private static string InputKind(VirtualCameraDefinition camera) =>
        (camera.NumericalInput?.InputKind ?? NumericalCameraInputKind.Image2D).ToString();

    private static string? CameraIssue(ProfileCamera camera)
    {
        var judgment = camera.Judgment;
        if (camera.Pixel is { } pixel && (pixel.Validate() is not null || !double.IsFinite(pixel.MaxAbsXMillimeters) ||
            !double.IsFinite(pixel.MaxAbsThetaDegrees) || !double.IsFinite(pixel.XToleranceMillimeters) ||
            !double.IsFinite(pixel.ThetaToleranceDegrees))) return "Range";
        if (camera.Transfer <= 0 || camera.Microseconds is int us && !VirtualCameraDefinition.IsValidExposure(us) || camera.Microseconds is null && camera.Exposure <= 0 ||
            camera.GainDb is double gain && !VirtualCameraDefinition.IsValidGain(gain) ||
            camera.HeightLimit is double limit && !Positive(limit) ||
            judgment?.MaxDefectAreaSquareMillimeters is double area && !(area >= 0.1 && area <= 500) ||
            judgment?.HeightNominalMillimeters is double nominal && !double.IsFinite(nominal) ||
            judgment?.HeightToleranceMillimeters is double tolerance && !Positive(tolerance) ||
            judgment?.MaxInvalidRatio is double ratio && !(ratio >= 0 && ratio <= 1) ||
            judgment?.Roi2D?.IsValid() == false) return "Range";
        return null;
    }
}
