using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.Axes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Projects;

public sealed record RecipeQualification(string Fingerprint, string RunId, DateTimeOffset VerifiedAt, bool IsBaseline)
{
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
public sealed record ProfilePosition(string Axis, string Unit, string Name, double Position);
public sealed record ProfileMotion(string Axis, string Unit, double Speed, double Acceleration, Dictionary<string, TeachingMotionProfile>? Teaching);
public sealed record ProfileStep(string Sequence, string Step, SequenceStepAction Action, string Target, string Parameter, int Timeout);
public sealed record ProfileCamera(string Device, int Exposure, int? Microseconds, int Transfer, CameraInspectionDefinition? Inspection,
    CameraImageJudgmentDefinition? Judgment, CameraPixelInspectionDefinition? Pixel, double? HeightLimit);
public sealed record ProfileCylinder(string Device, int Extend, int Retract);

/// <summary>One product's editable values, without equipment identities, wiring changes or image sources to import.</summary>
public sealed record ProductProfile(string Name, List<ProductSize> Sizes, List<ProfilePosition> Positions, List<ProfileStep> Steps,
    List<ProfileCamera> Cameras, List<ProfileCylinder> Cylinders, List<ProfileMotion> Motion)
{
    public static ProductProfile Capture(MachineProjectDocument project, string name)
    {
        var profile = new ProductProfile(name,
            project.Layouts.SelectMany(l => l.Components.Where(c => c.Kind == LayoutComponentKind.Workpiece)
                .Select(c => new ProductSize(l.Id, c.Id, c.Size.Width, c.Size.Height))).ToList(),
            project.Axes.SelectMany(a => (a.TeachingPositions ?? []).Select(p => new ProfilePosition(a.Id, a.Unit, p.Key, p.Value))).ToList(),
            project.Sequences.SelectMany(s => s.Steps.Where(step => step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.Delay || step.TimeoutMs > 0)
                .Select(step => new ProfileStep(s.Id, step.Id, step.Action, step.TargetId, step.Parameter, step.TimeoutMs))).ToList(),
            project.Devices.Where(d => d.Camera is not null).Select(d =>
            {
                var c = d.Camera!;
                return new ProfileCamera(d.Id, c.ExposureDelayMilliseconds, c.ExposureMicroseconds, c.TransferDelayMilliseconds,
                    c.Inspection, c.ImageJudgment, c.PixelInspection, c.ApprovedHeightDeviationLimitMillimeters);
            }).ToList(),
            project.Devices.Where(d => d.Cylinder is not null)
                .Select(d => new ProfileCylinder(d.Id, d.Cylinder!.ExtendDurationMilliseconds, d.Cylinder.RetractDurationMilliseconds)).ToList(),
            project.Axes.Select(a => new ProfileMotion(a.Id, a.Unit, a.MaxVelocity, a.MaxAcceleration, a.TeachingProfiles)).ToList());
        return profile.CloneValues();
    }

    private ProductProfile CloneValues() => JsonSerializer.Deserialize<ProductProfile>(JsonSerializer.SerializeToUtf8Bytes(this))!;

    /// <summary>Resolve all destinations first. The caller reviews a detached candidate before applying to the original.</summary>
    public bool TryApply(MachineProjectDocument project)
    {
        if (Sizes is null || Positions is null || Steps is null || Cameras is null || Cylinders is null || Motion is null) return false;
        var writes = new List<Action>();
        foreach (var item in Sizes)
        {
            if (item is null || !(item.Width > 0 && item.Height > 0) ||
                project.Layouts.FirstOrDefault(l => l.Id == item.Layout)?.Components
                    .FirstOrDefault(c => c.Id == item.Part && c.Kind == LayoutComponentKind.Workpiece) is not { } part) return false;
            writes.Add(() => (part.Size.Width, part.Size.Height) = (item.Width, item.Height));
        }
        foreach (var position in Positions)
        {
            if (position is null || string.IsNullOrEmpty(position.Name) ||
                project.Axes.FirstOrDefault(a => a.Id == position.Axis && a.Unit == position.Unit) is not { } axis ||
                axis.TeachingPositions?.ContainsKey(position.Name) != true || position.Position < axis.SoftLimitMin || position.Position > axis.SoftLimitMax) return false;
            writes.Add(() => axis.TeachingPositions[position.Name] = position.Position);
        }
        foreach (var motion in Motion)
        {
            if (motion is null || motion.Speed <= 0 || motion.Acceleration <= 0 ||
                project.Axes.FirstOrDefault(a => a.Id == motion.Axis && a.Unit == motion.Unit) is not { } axis ||
                motion.Teaching?.Any(pair => axis.TeachingPositions?.ContainsKey(pair.Key) != true ||
                    pair.Value?.IsValidFor(motion.Speed, motion.Acceleration) != true) == true) return false;
            writes.Add(() =>
            {
                axis.MaxVelocity = motion.Speed;
                axis.MaxAcceleration = motion.Acceleration;
                axis.TeachingProfiles = motion.Teaching is null ? null : new(motion.Teaching, StringComparer.Ordinal);
            });
        }
        foreach (var setting in Steps)
        {
            if (setting is null || setting.Timeout < 0 ||
                project.Sequences.FirstOrDefault(s => s.Id == setting.Sequence)?.Steps
                    .FirstOrDefault(s => s.Id == setting.Step && s.Action == setting.Action && s.TargetId == setting.Target) is not { } step) return false;
            writes.Add(() =>
            {
                if (step.Action is SequenceStepAction.MoveAxis or SequenceStepAction.Delay) step.Parameter = setting.Parameter;
                step.TimeoutMs = setting.Timeout;
            });
        }
        foreach (var item in CloneValues().Cameras)
        {
            if (item is null || project.Devices.FirstOrDefault(d => d.Id == item.Device)?.Camera is not { } camera) return false;
            writes.Add(() =>
            {
                camera.ExposureDelayMilliseconds = item.Exposure;
                camera.ExposureMicroseconds = item.Microseconds;
                camera.TransferDelayMilliseconds = item.Transfer;
                camera.Inspection = item.Inspection;
                camera.ImageJudgment = item.Judgment;
                camera.PixelInspection = item.Pixel;
                camera.ApprovedHeightDeviationLimitMillimeters = item.HeightLimit;
            });
        }
        foreach (var item in Cylinders)
        {
            if (item is null || project.Devices.FirstOrDefault(d => d.Id == item.Device)?.Cylinder is not { } cylinder) return false;
            writes.Add(() => (cylinder.ExtendDurationMilliseconds, cylinder.RetractDurationMilliseconds) = (item.Extend, item.Retract));
        }
        foreach (var write in writes) write();
        return true;
    }
}
