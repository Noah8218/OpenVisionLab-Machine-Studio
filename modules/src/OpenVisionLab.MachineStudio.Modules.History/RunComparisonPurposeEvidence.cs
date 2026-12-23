using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class RunComparisonPurposeEvidence
{
    internal static string Summarize(string purpose, MachineRunRecord baseline, MachineRunRecord selected,
        RunCaptureRecord? baselineCapture, RunCaptureRecord? selectedCapture)
    {
        var before = ReadSettings(baseline.AppliedRecipeJson);
        var after = ReadSettings(selected.AppliedRecipeJson);
        var intended = purpose switch
        {
            "policy" => TimeoutChanges(before, after),
            "regression" => JudgmentChanges(before, after, baselineCapture, selectedCapture),
            _ => T($"RunHistory.Compare.Intended.{purpose}")
        };
        var controls = new List<bool?> { EqualSettings(ProjectControls(before, purpose), ProjectControls(after, purpose)) };
        if (purpose != "input")
        {
            controls.Add(EqualSettings(ReadSettings(baseline.RuntimeSettingsJson), ReadSettings(selected.RuntimeSettingsJson)));
            controls.Add(baselineCapture?.ContentSha256 is { Length: > 0 } baselineHash && selectedCapture?.ContentSha256 is { Length: > 0 } selectedHash
                ? string.Equals(baselineHash, selectedHash, StringComparison.OrdinalIgnoreCase) : null);
        }
        return string.Format(CultureInfo.CurrentCulture, T("RunHistory.Compare.PurposeEvidence"),
            intended.TrimEnd() + Environment.NewLine, controls.Count(control => control == false), controls.Count(control => control is null));
    }

    private static JsonObject? ReadSettings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static bool? EqualSettings(JsonObject? before, JsonObject? after) =>
        before is null || after is null ? null : JsonNode.DeepEquals(before, after);

    private static JsonObject? ProjectControls(JsonObject? settings, string purpose)
    {
        if (settings is null) return null;
        foreach (var field in new[] { "id", "name", "revision", "createdAt", "modifiedAt", "history" }) settings.Remove(field);
        if (purpose == "input")
        {
            settings.Remove("conditions");
            settings.Remove("imageSets");
        }
        foreach (var device in ReadDevices(settings))
        {
            if (device["camera"] is not JsonObject camera) continue;
            switch (purpose)
            {
                case "regression":
                    camera.Remove("imageJudgment");
                    camera.Remove("placeholderDecision");
                    if (camera["inspection"] is JsonObject inspection)
                    {
                        inspection.Remove("provider");
                        inspection.Remove("confirmedVersion");
                        inspection.Remove("mockTarget");
                    }
                    break;
                case "policy":
                    (camera["inspection"] as JsonObject)?.Remove("timeoutSeconds");
                    break;
                case "input":
                    camera.Remove("imageSetId");
                    camera.Remove("singleImageSource");
                    camera.Remove("numericalInput");
                    camera.Remove("generator");
                    break;
            }
        }
        return settings;
    }

    private static string JudgmentChanges(JsonObject? before, JsonObject? after, RunCaptureRecord? left, RunCaptureRecord? right)
    {
        if (left is null || right is null || string.IsNullOrWhiteSpace(left.CameraId) || left.CameraId != right.CameraId)
            return T("RunHistory.Compare.Unpaired");

        var input = string.IsNullOrWhiteSpace(left.ContentSha256) || string.IsNullOrWhiteSpace(right.ContentSha256)
            ? "InputUnknown" : string.Equals(left.ContentSha256, right.ContentSha256, StringComparison.OrdinalIgnoreCase)
                ? "InputSame" : "InputChanged";
        var changes = new List<string>
        {
            string.Format(CultureInfo.CurrentCulture, T("RunHistory.Compare.Verdicts"),
                T($"RunHistory.Compare.{input}"), Verdict(left), Verdict(right))
        };
        var a = Camera(before, left.CameraId);
        var b = Camera(after, right.CameraId);
        if (a is null || b is null)
            changes.Add(T("RunHistory.Compare.RulesUnknown"));
        else
        {
            var oldRule = a["imageJudgment"] as JsonObject;
            var newRule = b["imageJudgment"] as JsonObject;
            var leftArea = Area(left);
            var rightArea = Area(right);
            if (leftArea is not null || rightArea is not null)
                changes.Add(JsonNode.DeepEquals(leftArea, rightArea)
                    ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Compare.SameArea"), Number(leftArea))
                    : string.Format(CultureInfo.CurrentCulture, T("RunHistory.Compare.MeasuredArea"), Number(leftArea), Number(rightArea)));
            Add("maxDefectAreaSquareMillimeters", "AreaLimit");
            Add("heightNominalMillimeters", "Height");
            Add("heightToleranceMillimeters", "Tolerance");
            Add("maxInvalidRatio", "InvalidRatio");
            if (!JsonNode.DeepEquals(oldRule?["roi2D"], newRule?["roi2D"])) changes.Add(T("RunHistory.Compare.RoiChanged"));

            void Add(string field, string key)
            {
                var oldValue = oldRule?[field];
                var newValue = newRule?[field];
                if (JsonNode.DeepEquals(oldValue, newValue)) return;
                changes.Add(string.Format(CultureInfo.CurrentCulture, T($"RunHistory.Compare.{key}"), Number(oldValue), Number(newValue)));
            }
        }
        return string.Join(Environment.NewLine, changes);

        static JsonNode? Area(RunCaptureRecord capture) =>
            ReadSettings(capture.ResultJson)?["InspectionEvidence"] is JsonObject evidence &&
            evidence["Metrics"] is JsonObject metrics ? metrics["defectAreaSquareMillimeters"] : null;
        static string Verdict(RunCaptureRecord capture) => capture.Verdict is "OK" or "NG" ? capture.Verdict : T("RunHistory.Missing");
        static string Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number)
            ? number.ToString(CultureInfo.CurrentCulture) : T("RunHistory.Missing");
        static JsonObject? Camera(JsonObject? record, string id) =>
            ReadDevices(record).Where(device => device["id"]?.ToString() == id).Take(2).ToArray() is [var device]
                ? device["camera"] as JsonObject : null;
    }

    private static string TimeoutChanges(JsonObject? before, JsonObject? after)
    {
        var baseline = ReadDevices(before).ToLookup(device => device["id"]?.ToString(), StringComparer.Ordinal);
        var differences = new List<string>();
        foreach (var device in ReadDevices(after))
        {
            var id = device["id"]?.ToString();
            if (id is null || baseline[id].Count() != 1) continue;
            var oldLimit = TimeoutOf(baseline[id].Single());
            var newLimit = TimeoutOf(device);
            if (oldLimit == newLimit) continue;
            differences.Add($"{id} {oldLimit ?? T("RunHistory.Missing")} → {newLimit ?? T("RunHistory.Missing")}");
        }
        return differences.Count == 0 ? T("RunHistory.Compare.NoTimeoutChange")
            : string.Format(CultureInfo.CurrentCulture, T("RunHistory.Compare.TimeoutChanges"), string.Join(" · ", differences));
    }

    private static string? TimeoutOf(JsonObject device) => device["camera"] is JsonObject camera
        && camera["inspection"] is JsonObject inspection ? inspection["timeoutSeconds"]?.ToString() : null;

    private static IEnumerable<JsonObject> ReadDevices(JsonObject? settings) =>
        settings?["devices"] is JsonArray devices ? devices.OfType<JsonObject>() : [];

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
