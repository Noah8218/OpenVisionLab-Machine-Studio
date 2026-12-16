using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Builds the read-only settings rows for one run confirmation from its current document.</summary>
internal static class RunStartDetails
{
    internal static IEnumerable<RunStartDetailRow> RecipeChanges(MachineProjectDocument? saved, MachineProjectDocument current)
    {
        if (saved is null) yield break;
        var changes = RevisionChange.Compare(saved, current, forRunStart: true);
        if (changes.Count == 0) yield break;
        yield return new(T("Shell.Run.Dialog.RecipeChanges"), T("Shell.Run.Dialog.RecipeBasis"));
        foreach (var change in changes)
            yield return new(change.Item, $"{change.Before} → {change.Current}", change.Impact) { IsRecipeChange = true };
    }

    internal static IReadOnlyList<RunStartDetailRow> Build(MachineProjectDocument project, string? sequenceId,
        string revision, string saveState, IReadOnlyList<string> faults, bool automaticExternalSelected)
    {
        var rows = new List<RunStartDetailRow> { CaptureCondition(project) };
        var cameras = project.Devices.Where(device => device.Kind == DeviceKind.Camera).ToArray();
        // "이름 · 화면 태그". 같은 이름의 카메라는 태그(CAM-01 · CAM-02)로 구분하고 장치 ID는 보이지 않는다.
        string Label(DeviceDefinition camera) => ScreenNames.Device(project, camera.Id);

        foreach (var device in cameras)
        {
            var camera = device.Camera;
            var source = T(CameraImageSourceKindResolver.From(camera) switch
            {
                CameraImageSourceKind.FileExample => "Shell.Run.Dialog.DetailFileInput",
                CameraImageSourceKind.ImageSet => "Camera.SourceKind.Option.ImageSet",
                CameraImageSourceKind.PerCaptureGeneration => "Camera.SourceKind.Option.PerCapture",
                _ => "Camera.SourceKind.Option.Synthetic"
            });
            var dimension = camera?.NumericalInput?.InputKind switch
            {
                NumericalCameraInputKind.Image2D => T("Camera.TwoDImage"),
                NumericalCameraInputKind.HeightMap3D => T("Camera.HeightMap3D"),
                _ => null
            };
            var inspection = Format("Camera.InspectionSummary.Format", Inspection(camera?.Inspection));
            rows.Add(new(Label(device), dimension is null ? $"{source} · {inspection}" : $"{source} · {dimension} · {inspection}"));
        }

        rows.Add(new(T("Scene.RecipeState"), $"{revision} · {saveState}"));
        var targets = TargetCameraIds(project, sequenceId);
        foreach (var device in cameras.Where(camera => targets.Contains(camera.Id)))
        {
            var inspection = device.Camera?.Inspection;
            var value = Inspection(inspection);
            string? note = inspection?.Provider switch
            {
                null or CameraInspectionProvider.BuiltIn when !automaticExternalSelected => T("Vision.BuiltInRequestNotice"),
                CameraInspectionProvider.External2D or CameraInspectionProvider.External3D => inspection.Mode == CameraInspectionResultMode.Record
                    ? automaticExternalSelected ? null : T("IntegrationWizard.ResponseLimitRecord")
                    : Format("Shell.Run.Dialog.DetailConfiguredLimit", inspection.EffectiveTimeoutSeconds),
                _ => null
            };
            rows.Add(new(Format("Shell.Run.Dialog.DetailCameraResponse", Label(device)), value, note));
        }

        rows.Add(new(T("Verify.FaultTitle"), faults.Count == 0 ? T("Shell.Run.Dialog.CondNone") : string.Join(" · ", faults)));
        return rows.ToArray();
    }

    private static RunStartDetailRow CaptureCondition(MachineProjectDocument project)
    {
        var label = T("Shell.RunSettings.ConditionLabel");
        var conditions = project.Conditions;
        if (conditions is null || CaptureConditionDefinition.IsBaselineOnly(conditions))
            return new(label, $"{CaptureConditionDefinition.BaselineId} · {T("Shell.RunSettings.ConditionValue")}");

        var condition = conditions.FirstOrDefault(row => row.Id == project.MaterialFlow.CondId) ?? conditions[0];
        var name = condition.Id == CaptureConditionDefinition.BaselineId && condition.Name == CaptureConditionDefinition.BaselineName
            ? T("CondBatch.BaselineName") : condition.Name;
        var value = string.IsNullOrWhiteSpace(name) ? condition.Id : $"{condition.Id} · {name}";
        var baseline = new CaptureConditionValues();
        var changes = new List<string>();
        var ranges = new List<string>();
        foreach (var item in CaptureConditionItems.All)
        {
            var itemName = T("CaptureCond.Item." + item.Key);
            var unit = item.Key == "gain" ? "×" : item.Unit;
            double current = Value(condition.V, item.Key);
            if (double.IsFinite(current) && current != Value(baseline, item.Key))
                changes.Add($"{itemName} {Number(current)} {unit}");

            if (condition.SampleMode == "each" && condition.Ranges?.GetValueOrDefault(item.Key) is [var min, var max]
                && double.IsFinite(min) && double.IsFinite(max) && min <= max)
                ranges.Add($"{itemName} {Number(min)}–{Number(max)} {unit}");
        }
        var note = changes.Count == 0 ? T("CaptureCond.ModeFixed")
            : $"{T("CaptureCond.ModeFixed")} · {string.Join(" · ", changes)}";
        if (ranges.Count > 0)
            note += $"\n{T("Shell.Run.Dialog.DetailConfiguredRange")} · {string.Join(" · ", ranges)} · "
                + $"{T("CaptureCond.SeedLabel")} {condition.Seed ?? CaptureConditionDefinition.DefaultSeed}";
        return new(label, value, note);
    }

    private static double Value(CaptureConditionValues values, string key) => key switch
    {
        "wpDx" => values.WpDx, "wpDz" => values.WpDz, "yaw" => values.Yaw,
        "tilt" => values.Tilt, "axisErr" => values.AxisErr, "shake" => values.Shake,
        "gain" => values.Gain, "noise" => values.Noise, "blur" => values.Blur,
        _ => double.NaN
    };

    private static HashSet<string> TargetCameraIds(MachineProjectDocument project, string? sequenceId)
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(sequenceId)) return targets;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(sequenceId);
        while (pending.TryPop(out var id))
        {
            if (!visited.Add(id) || project.Sequences.FirstOrDefault(sequence => sequence.Id == id) is not { } sequence)
                continue;
            foreach (var step in sequence.Steps)
                switch (step.Action)
                {
                    case SequenceStepAction.TriggerCamera:
                    case SequenceStepAction.WaitVisionResult:
                        targets.Add(step.TargetId);
                        break;
                    case SequenceStepAction.CallSubsequence:
                        pending.Push(step.TargetId);
                        break;
                }
        }
        return targets;
    }

    private static string Inspection(CameraInspectionDefinition? inspection)
    {
        var provider = inspection?.Provider ?? CameraInspectionProvider.BuiltIn;
        var text = T("Camera.Inspection.Provider." + provider);
        if (provider is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D)
            text += T(inspection!.Mode == CameraInspectionResultMode.Record
                ? "Camera.InspectionSummary.RecordTail" : "Camera.InspectionSummary.BlockTail");
        return text;
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
    private static string T(string key) => OpenVisionLanguageService.T(key);
    private static string Format(string key, object arg) => string.Format(CultureInfo.CurrentCulture, T(key), arg);
}
