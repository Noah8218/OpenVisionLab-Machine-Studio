using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record ProfileDifference(RevisionChange Change, bool CanSelect, string Group, (string Parent, string Item) Key)
{
    internal static IReadOnlyList<ProfileDifference> Compare(MachineProjectDocument project, ProductProfile before, ProductProfile after)
    {
        var left = Index(before);
        var right = Index(after);
        var result = new List<ProfileDifference>();
        foreach (var key in left.Keys.Union(right.Keys))
        {
            var old = left.GetValueOrDefault(key);
            var next = right.GetValueOrDefault(key);
            if (Equal(old, next)) continue;
            var label = Name(project, next ?? old!);
            var impact = old is null ? "Added" : next is null ? "Removed" : "Changed";
            var change = new RevisionChange($"{T("RecipeLib.Copy" + key.Group)} · {label}",
                Value(project, old, next), Value(project, next, old), T("RecipeLib." + impact));
            result.Add(new(change, next is not null, key.Group, key.Key));
        }
        return result;
    }

    internal static ProductProfile Select(ProductProfile source, IEnumerable<ProfileDifference> selected)
    {
        var entries = Index(source);
        var chosen = new HashSet<(string Group, (string Parent, string Item) Key)>();
        foreach (var row in selected)
        {
            if (!row.CanSelect) continue;
            var key = (row.Group, row.Key);
            if (!entries.ContainsKey(key) || !chosen.Add(key)) throw new InvalidDataException();
        }
        var values = entries.Where(pair => chosen.Contains(pair.Key)).Select(pair => pair.Value).ToList();
        return new(source.Name, values.OfType<ProductSize>().ToList(), values.OfType<ProfilePosition>().ToList(),
            values.OfType<ProfileStep>().ToList(), values.OfType<ProfileCamera>().ToList(),
            values.OfType<ProfileCylinder>().ToList(), values.OfType<ProfileMotion>().ToList())
        {
            Conveyors = values.OfType<ProfileConveyor>().ToList(),
            Sensors = values.OfType<ProfileSensor>().ToList()
        };
    }

    private static Dictionary<(string Group, (string Parent, string Item) Key), object> Index(ProductProfile profile)
    {
        var index = new Dictionary<(string, (string, string)), object>();
        void Add<T>(string group, List<T>? items, Func<T, (string Parent, string Item)> keyOf) where T : class
        {
            if (items is null) throw new InvalidDataException();
            foreach (var item in items)
            {
                if (item is null) throw new InvalidDataException();
                var key = keyOf(item);
                if (string.IsNullOrWhiteSpace(key.Parent) || string.IsNullOrWhiteSpace(key.Item) || !index.TryAdd((group, key), item))
                    throw new InvalidDataException();
            }
        }
        Add("Sizes", profile.Sizes, item => (item.Layout, item.Part));
        Add("Teaching", profile.Positions, item => (item.Axis, item.Name));
        Add("Steps", profile.Steps, item => (item.Sequence, item.Step));
        Add("Motion", profile.Motion, item => (item.Axis, item.Axis));
        Add("Cameras", profile.Cameras, item => (item.Device, item.Device));
        Add("Cylinders", profile.Cylinders, item => (item.Device, item.Device));
        Add("Conveyors", profile.Conveyors ?? [], item => (item.Device, item.Device));
        Add("Sensors", profile.Sensors ?? [], item => (item.Device, item.Device));
        return index;
    }

    // Older profiles lack compatibility metadata. It is checked before comparison, not applied as a setting.
    private static bool Equal(object? a, object? b)
    {
        if (Equals(a, b)) return true;
        object? Values(object? item) => item switch
        {
            ProfilePosition p => p with { AxisKind = null },
            ProfileMotion m => m with { AxisKind = null },
            ProfileStep s => s with { AxisKind = null, Unit = null },
            ProfileCamera c => c with { InputKind = null },
            _ => item
        };
        return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(Values(a)), JsonSerializer.SerializeToNode(Values(b)));
    }

    private static string Name(MachineProjectDocument project, object item)
    {
        switch (item)
        {
            case ProductSize size:
                var layout = project.Layouts.FirstOrDefault(l => l.Id == size.Layout);
                var part = layout?.Components.FirstOrDefault(c => c.Id == size.Part);
                return $"{Label(layout?.Name)} · {Label(part?.Name)}";
            case ProfilePosition p: return $"{Label(ScreenNames.AxisName(project, p.Axis))} · {p.Name}";
            case ProfileMotion m: return Label(ScreenNames.AxisName(project, m.Axis));
            case ProfileCamera c: return ScreenNames.Device(project, c.Device);
            case ProfileConveyor c: return ScreenNames.Device(project, c.Device);
            case ProfileSensor s: return ScreenNames.Device(project, s.Device);
            case ProfileCylinder c: return ScreenNames.Device(project, c.Device);
            case ProfileStep s: return $"{ScreenNames.Sequence(project, s.Sequence)} · {ScreenNames.Step(project, s.Sequence, s.Step)}";
            default: throw new InvalidDataException();
        }
    }

    private static string Value(MachineProjectDocument project, object? item, object? other) => item switch
    {
        null => T("RecipeLib.Unregistered"),
        ProductSize s => $"{s.Width} × {s.Height} mm",
        ProfilePosition p => $"{p.Position} {p.Unit}",
        ProfileStep s => Step(project, s),
        ProfileCylinder c => $"{T("Cylinder.Extend")} {c.Extend} ms · {T("Cylinder.Retract")} {c.Retract} ms",
        ProfileConveyor c => c.Speed is { } speed ? $"{speed} mm/s" : T("RecipeLib.DefaultSpeed"),
        ProfileSensor s => $"ON {s.On} ms · OFF {s.Off} ms · " +
            T(s.UseMillisecondDelays == true ? "RecipeLib.SensorMs" : "RecipeLib.SensorTicks"),
        ProfileMotion m => Motion(m, other as ProfileMotion),
        ProfileCamera c => Camera(project, c, other as ProfileCamera),
        _ => throw new InvalidDataException()
    };

    private static string Step(MachineProjectDocument project, ProfileStep step)
    {
        var target = ScreenNames.TryTarget(project, step.Target);
        var parameter = step.Action switch
        {
            SequenceStepAction.Delay => $"{step.Parameter} s",
            SequenceStepAction.MoveAxis => $"{step.Parameter} {project.Axes.FirstOrDefault(a => a.Id == step.Target)?.Unit}".TrimEnd(),
            _ => SequenceStepNameBuilder.Signal(step.Parameter) is bool signal ? T(signal ? "Shell.SignalOn" : "Shell.SignalOff") : null
        };
        var timeout = step.Timeout > 0 ? $"{T("Sequence.StepTimeout")} {step.Timeout} ms"
            : step.Action is SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone
                or SequenceStepAction.WaitVisionResult or SequenceStepAction.WaitAnalogRange
                ? $"{T("Sequence.StepTimeout")} {T("SimObservation.NoLimit")}" : null;
        return string.Join(" · ", new[] { ScreenNames.StepAction(step.Action), target, parameter, timeout }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    private static string Motion(ProfileMotion motion, ProfileMotion? other)
    {
        var parts = new List<string> { $"{motion.Speed} {motion.Unit}/s · {motion.Acceleration} {motion.Unit}/s²" };
        foreach (var (name, point) in motion.Teaching ?? [])
        {
            if (point is null) throw new InvalidDataException();
            if (other?.Teaching?.GetValueOrDefault(name) == point) continue;
            parts.Add($"{name} {point.Velocity} {motion.Unit}/s · {point.Acceleration} {motion.Unit}/s² · ±{point.Tolerance} {motion.Unit}");
        }
        return string.Join(" · ", parts);
    }

    private static string Camera(MachineProjectDocument project, ProfileCamera camera, ProfileCamera? other)
    {
        var parts = new List<string>();
        void Add(string key, object? value, object? previous, string unit = "")
        {
            if (!Equals(value, previous)) parts.Add($"{T(key)} {(value is null ? T("RecipeLib.Unregistered") : value + unit)}");
        }
        Add("Vision.CardLabelGain", camera.GainDb, other?.GainDb);
        Add("Properties.ExposureDelay", camera.Exposure, other?.Exposure, " ms");
        Add("Revision.Exposure", camera.Microseconds, other?.Microseconds, " µs");
        Add("Properties.TransferDelay", camera.Transfer, other?.Transfer, " ms");
        Add("RecipeLib.ProfileDeviation", camera.HeightLimit, other?.HeightLimit, " mm");
        var inspection = camera.Inspection;
        var prior = other?.Inspection;
        if (inspection?.Provider != prior?.Provider)
            parts.Add(inspection is null ? T("RecipeLib.Unregistered") : T("Camera.Inspection.Provider." + inspection.Provider));
        if (inspection is not null && inspection.Mode != prior?.Mode) parts.Add(T("Camera.Inspection.Mode." + inspection.Mode));
        Add("Camera.Inspection.Timeout", inspection?.TimeoutSeconds, prior?.TimeoutSeconds, " s");
        Add("Camera.CaptureRecipeVersionName", inspection?.ConfirmedVersion, prior?.ConfirmedVersion);
        Add("Camera.InspectionConnection", inspection?.MockTarget?.Name, prior?.MockTarget?.Name);

        var judgment = camera.Judgment;
        var previous = other?.Judgment;
        Add("RecipeLib.ProfileDefect", judgment?.MaxDefectAreaSquareMillimeters, previous?.MaxDefectAreaSquareMillimeters, " mm²");
        Add("RecipeLib.ProfileNominal", judgment?.HeightNominalMillimeters, previous?.HeightNominalMillimeters, " mm");
        Add("RecipeLib.ProfileTolerance", judgment?.HeightToleranceMillimeters, previous?.HeightToleranceMillimeters, " mm");
        Add("RecipeLib.ProfileInvalid", judgment?.MaxInvalidRatio, previous?.MaxInvalidRatio);
        if (judgment?.Roi2D != previous?.Roi2D)
            parts.Add(judgment?.Roi2D is { } roi ? $"ROI ({roi.X}, {roi.Y}) {roi.Width} × {roi.Height} / {roi.FrameWidth} × {roi.FrameHeight} px" : T("RecipeLib.Unregistered"));

        var pixel = camera.Pixel;
        var old = other?.Pixel;
        if (pixel?.Kind != old?.Kind) parts.Add(pixel is null ? T("RecipeLib.Unregistered") : T("Camera.Pixel." + pixel.Kind));
        Add("Camera.Pixel.Expected", pixel?.ExpectedText, old?.ExpectedText);
        Add("Camera.Pixel.XTolerance", pixel?.XToleranceMillimeters, old?.XToleranceMillimeters, " mm");
        Add("Camera.Pixel.ThetaTolerance", pixel?.ThetaToleranceDegrees, old?.ThetaToleranceDegrees, "°");
        Add("Camera.Pixel.MaxAge", pixel?.MaxAgeSeconds, old?.MaxAgeSeconds, " s");
        Add("Camera.Pixel.MaxX", pixel?.MaxAbsXMillimeters, old?.MaxAbsXMillimeters, " mm");
        Add("Camera.Pixel.MaxTheta", pixel?.MaxAbsThetaDegrees, old?.MaxAbsThetaDegrees, "°");
        Add("Camera.Pixel.XDirection", pixel?.XDirection, old?.XDirection);
        Add("Camera.Pixel.ThetaDirection", pixel?.ThetaDirection, old?.ThetaDirection);
        if (pixel is not null && pixel.XAxisId != old?.XAxisId) parts.Add($"{T("Camera.Pixel.XAxis")} {Label(ScreenNames.AxisName(project, pixel.XAxisId))}");
        if (pixel is not null && pixel.ThetaAxisId != old?.ThetaAxisId) parts.Add($"{T("Camera.Pixel.ThetaAxis")} {Label(ScreenNames.AxisName(project, pixel.ThetaAxisId))}");
        if (pixel?.CoordinateFrame != old?.CoordinateFrame) parts.Add(T("Camera.Pixel.Frame"));
        return parts.Count == 0 ? T("RecipeLib.Inspection") : string.Join(" · ", parts);
    }

    private static string Label(string? name) => string.IsNullOrWhiteSpace(name) ? T("Revision.Unnamed") : name;
    private static string T(string key) => OpenVisionLanguageService.T(key);
}
