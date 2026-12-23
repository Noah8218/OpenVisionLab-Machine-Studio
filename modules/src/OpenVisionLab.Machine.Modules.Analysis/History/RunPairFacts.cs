using System.Text;
using System.Text.Json;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using static OpenVisionLab.Machine.Modules.Analysis.History.RunPairReportFile;

using OpenVisionLab.Machine.Persistence.History;

namespace OpenVisionLab.Machine.Modules.Analysis.History;

internal static class RunPairFacts
{
    private static readonly string[] Identity = Words("recipeName buildIdentity cameraRecipeId runtimeGeneration acquisitionOrdinal productId imageSetId imageSetItemIndex imageSetGenId captureOrigin recordedByteLength recordedSha256 appliedRecipeSha256 archiveFileSha256");
    private static readonly string[] Timing = Words("startedAtUtc endedAtUtc startedSimulationSeconds endedSimulationSeconds captureTick firstObservedTick lastObservedTick fixedStepMilliseconds frameReadyEventTick exitEventTick runStartTick");
    private static readonly string[] Disposition = Words("captureVerdict verdictSource productVerdict productState exitRoute exitPositionId pusherId truth ngSample inspectionId recordedDecision defectAreaSquareMillimeters defectPixels measuredAreaLimitMm2 heightMeasurement externalStatus externalOutcome resultDocumentSha256");
    private static readonly string[] LegacyAcquisition = Words("conditionId conditionName batchId ngSampleInjected totalFeedCount ngSampleRule exposureUs gainDb exposureDelayMilliseconds transferDelayMilliseconds trigger scanLength scanSpeed numericalInput captureContext conditionSettings");
    private static readonly string[] Acquisition = [.. LegacyAcquisition, "targetFeedCount", "actualFeedCount"];
    private static readonly string[] Inspection = Words("provider mode method version confirmedVersion roi2D maxDefectAreaSquareMillimeters heightNominalMillimeters heightToleranceMillimeters maxInvalidRatio algorithmId algorithmVersion");
    private static readonly string[] Availability = Words("captureContext inspectionEvidence appliedRecipe productMatch");
    private static readonly string[] Height = Words("millimetersPerPixelX millimetersPerPixelY validSampleCount invalidSampleCount peakMillimeters notMeasurableReason");
    private static readonly string[] Numerical = Words("inputKind resolutionWidth resolutionHeight fieldOfView fieldOfViewHeight cameraOffsetX cameraCenterY offsetX offsetY yaw tilt shake light noiseSigma blurRadius seed defect version confirmedVersion generationDelayMilliseconds responseDelayMilliseconds");
    private static readonly string[] Context = Words("mode relativeX relativeY cameraX cameraY productLength productWidth workpieceInstanceId");
    private static readonly string[] Roi = Words("x y width height frameWidth frameHeight pixelFormat");
    private static readonly string[] Condition = Words("v ranges sampleMode seed");
    private static readonly string[] ConditionValues = Words("wpDx wpDz yaw tilt axisErr shake gain noise blur");

    internal static IReadOnlyDictionary<string, JsonElement> Create(MachineRunRecord run, RunCaptureRecord capture)
    {
        using var recipeDocument = Parse(run.AppliedRecipeJson, out string recipeState);
        using var captureContextDocument = Parse(capture.CaptureContextJson, out string contextState);
        using var resultDocument = Parse(capture.ResultJson, out string evidenceState);
        var recipe = recipeDocument?.RootElement ?? default;
        var captureContext = captureContextDocument?.RootElement ?? default;
        var result = resultDocument?.RootElement ?? default;

        JsonElement camera = default;
        if (recipe.ValueKind == JsonValueKind.Object)
        {
            if (Conflicts(recipe, "id", run.RecipeId))
            {
                recipe = default;
                recipeState = "ambiguous";
            }
            else
            {
                var cameras = Find(Field(recipe, "devices"), capture.CameraId);
                if (cameras.Length == 1) camera = Field(cameras[0], "camera");
                recipeState = cameras.Length > 1 ? "ambiguous" : IsObject(camera) ? "recorded" : "notRecorded";
            }
        }
        if (Conflicts(captureContext, "workpieceInstanceId", capture.ProductId))
        {
            captureContext = default;
            contextState = "ambiguous";
        }

        var matchedProducts = string.IsNullOrWhiteSpace(capture.ProductId)
            ? []
            : run.Products.Where(product => product.Id == capture.ProductId).Take(2).ToArray();
        var product = matchedProducts.Length == 1 ? matchedProducts[0] : null;
        var productState = matchedProducts.Length switch { 1 => "recorded", 2 => "ambiguous", _ => "notRecorded" };

        var builtin = Field(result, "inspectionEvidence");
        var external = Field(result, "externalResultEvidence");
        if (IsObject(builtin) && (IsObject(external) ||
            Conflicts(builtin, "recipeId", capture.CameraRecipeId) || ConflictingCapture(builtin, capture)))
        {
            builtin = default;
            external = default;
            evidenceState = "ambiguous";
        }
        else if (IsObject(external))
        {
            var correlation = Field(external, "correlation");
            if (!IsObject(correlation) || ConflictingCapture(external, capture) ||
                Conflicts(correlation, "projectId", run.RecipeId) || ConflictingCapture(correlation, capture) ||
                Conflicts(correlation, "inputSha256", capture.ContentSha256, StringComparison.OrdinalIgnoreCase))
            {
                external = default;
                evidenceState = "ambiguous";
            }
        }
        if (evidenceState == "recorded" && !IsObject(builtin) && !IsObject(external)) evidenceState = "notRecorded";

        var flow = Field(recipe, "materialFlow");
        var settings = Field(camera, "inspection");
        var imageJudgment = Field(camera, "imageJudgment");
        var evidenceMetrics = Field(builtin, "metrics");
        var conditionSets = Find(Field(recipe, "conditions"), run.CondId);
        var condition = conditionSets.Length == 1 ? conditionSets[0] : default;
        object? conditionSettings = IsObject(condition) ? new Dictionary<string, object?>
        {
            ["v"] = Project(Field(condition, "v"), ConditionValues),
            ["ranges"] = ProjectRanges(Field(condition, "ranges")),
            ["sampleMode"] = Scalar(condition, "sampleMode"),
            ["seed"] = Scalar(condition, "seed")
        } : null;

        var inspection = Group(Inspection,
            ("provider", Scalar(settings, "provider")), ("mode", Scalar(settings, "mode")),
            ("method", Scalar(settings, "method")), ("version", Scalar(settings, "version")),
            ("confirmedVersion", Scalar(settings, "confirmedVersion")),
            ("roi2D", Project(JudgmentField(imageJudgment, settings, capture.VerdictSource, "roi2D"), Roi)),
            ("maxDefectAreaSquareMillimeters", Scalar(JudgmentField(imageJudgment, settings, capture.VerdictSource, "maxDefectAreaSquareMillimeters"))),
            ("heightNominalMillimeters", Scalar(JudgmentField(imageJudgment, settings, capture.VerdictSource, "heightNominalMillimeters"))),
            ("heightToleranceMillimeters", Scalar(JudgmentField(imageJudgment, settings, capture.VerdictSource, "heightToleranceMillimeters"))),
            ("maxInvalidRatio", Scalar(JudgmentField(imageJudgment, settings, capture.VerdictSource, "maxInvalidRatio"))),
            ("algorithmId", Text(external, "algorithmId")), ("algorithmVersion", Text(external, "algorithmVersion")));

        return new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["identity"] = Group(Identity,
                ("recipeName", Known(run.RecipeName)), ("buildIdentity", Known(run.BuildIdentity)),
                ("cameraRecipeId", Known(capture.CameraRecipeId)), ("runtimeGeneration", capture.RuntimeGeneration),
                ("acquisitionOrdinal", capture.AcquisitionOrdinal), ("productId", Known(capture.ProductId)),
                ("imageSetId", Known(capture.ImageSetId)), ("imageSetItemIndex", capture.ImageSetItemIndex),
                ("imageSetGenId", Known(capture.ImageSetGenId)), ("captureOrigin", Known(capture.CaptureOrigin)),
                ("recordedByteLength", capture.ContentLength), ("recordedSha256", capture.ContentSha256),
                ("appliedRecipeSha256", string.IsNullOrWhiteSpace(run.AppliedRecipeJson) ? null : Sha(Encoding.UTF8.GetBytes(run.AppliedRecipeJson)))),
            ["timing"] = Group(Timing,
                ("startedAtUtc", run.StartedAtUtc == default ? null : run.StartedAtUtc.ToUniversalTime().ToString("O")),
                ("endedAtUtc", run.EndedAtUtc == default ? null : run.EndedAtUtc.ToUniversalTime().ToString("O")),
                ("startedSimulationSeconds", run.StartedAtUtc == default ? null : Finite(run.StartedSimulationSeconds)),
                ("endedSimulationSeconds", run.EndedAtUtc == default ? null : Finite(run.EndedSimulationSeconds)),
                ("captureTick", capture.Tick),
                ("firstObservedTick", product?.FirstObservedTick), ("lastObservedTick", product?.LastObservedTick),
                ("fixedStepMilliseconds", Scalar(Field(recipe, "simulation"), "fixedStepMilliseconds"))),
            ["disposition"] = Group(Disposition,
                ("captureVerdict", Known(capture.Verdict)), ("verdictSource", Known(capture.VerdictSource)),
                ("productVerdict", Known(product?.Verdict)), ("productState", Known(product?.State)),
                ("exitRoute", Known(product?.ExitRoute)), ("exitPositionId", Known(product?.ExitPositionId)),
                ("pusherId", Known(product?.PusherId)), ("truth", Known(capture.Truth)), ("ngSample", product?.NgSample),
                ("inspectionId", Text(builtin, "inspectionId")),
                ("recordedDecision", Scalar(IsObject(external) ? external : builtin, "decision")),
                ("defectAreaSquareMillimeters", Numeric(evidenceMetrics, "defectAreaSquareMillimeters")),
                ("defectPixels", Numeric(evidenceMetrics, "defectPixels")),
                ("measuredAreaLimitMm2", Numeric(evidenceMetrics, "maxDefectAreaSquareMillimeters")),
                ("heightMeasurement", capture.HeightMapMeasurement is { } measurement ? new
                {
                    millimetersPerPixelX = Finite(measurement.MillimetersPerPixelX),
                    millimetersPerPixelY = Finite(measurement.MillimetersPerPixelY),
                    validSampleCount = measurement.ValidSampleCount,
                    invalidSampleCount = measurement.InvalidSampleCount,
                    peakMillimeters = Finite(measurement.PeakMillimeters),
                    notMeasurableReason = measurement.NotMeasurableReason?.ToString()
                } : null),
                ("externalStatus", Scalar(external, "status")), ("externalOutcome", Scalar(external, "outcome")),
                ("resultDocumentSha256", Text(external, "resultDocumentSha256") is { } digest && IsSha(digest) ? digest : null)),
            ["acquisition"] = Group(Acquisition,
                ("conditionId", Known(run.CondId)), ("conditionName", Known(run.CondName)), ("batchId", Known(run.BatchId)),
                ("ngSampleInjected", run.NgSampleInjected), ("totalFeedCount", FeedCount(Field(flow, "totalFeedCount"))),
                ("targetFeedCount", run.TargetFeedCount), ("actualFeedCount", run.ActualFeedCount),
                ("ngSampleRule", RecordedSamplingRule(Field(flow, "ngSampleRule"))),
                ("exposureUs", Scalar(camera, "exposureUs")), ("gainDb", Scalar(camera, "gainDb")),
                ("exposureDelayMilliseconds", Scalar(camera, "exposureDelayMilliseconds")),
                ("transferDelayMilliseconds", Scalar(camera, "transferDelayMilliseconds")),
                ("trigger", Scalar(camera, "trigger")), ("scanLength", Scalar(camera, "scanLength")),
                ("scanSpeed", Scalar(camera, "scanSpeed")),
                ("numericalInput", Project(Field(camera, "numericalInput"), Numerical)),
                ("captureContext", Project(captureContext, Context)), ("conditionSettings", conditionSettings)),
            ["inspection"] = inspection,
            ["availability"] = Group(Availability,
                ("captureContext", contextState), ("inspectionEvidence", evidenceState),
                ("appliedRecipe", recipeState), ("productMatch", productState))
        };
    }

    internal static bool HasFeedCounts(IReadOnlyDictionary<string, JsonElement> facts) =>
        facts.TryGetValue("acquisition", out var group) && IsObject(group) &&
        (group.TryGetProperty("targetFeedCount", out _) || group.TryGetProperty("actualFeedCount", out _));

    internal static void Validate(IReadOnlyDictionary<string, JsonElement> facts, RunPairOriginal original, string role, bool hasFeedCounts)
    {
        if (facts.Count != 6) throw Error("invalidPackage", role);
        ValidateGroup(Require("identity"), Identity, role);
        ValidateGroup(Require("timing"), Timing, role);
        ValidateGroup(Require("disposition"), Disposition, role);
        var acquisition = Require("acquisition");
        ValidateGroup(acquisition, hasFeedCounts ? Acquisition : LegacyAcquisition, role);
        if (hasFeedCounts && (!IsFeedCount(acquisition.GetProperty("totalFeedCount")) ||
                              !IsFeedCount(acquisition.GetProperty("targetFeedCount")) ||
                              !IsFeedCount(acquisition.GetProperty("actualFeedCount"))))
            throw Error("invalidPackage", role);
        ValidateGroup(Require("inspection"), Inspection, role);
        ValidateGroup(Require("availability"), Availability, role);

        var identity = Require("identity");
        var recordedSha = Field(identity, "recordedSha256");
        if (recordedSha.ValueKind != JsonValueKind.String ||
            !string.Equals(recordedSha.GetString(), original.Sha256, StringComparison.OrdinalIgnoreCase))
            throw Error("hashMismatch", role);
        var recordedLength = Field(identity, "recordedByteLength");
        if (recordedLength.ValueKind != JsonValueKind.Null &&
            (recordedLength.ValueKind != JsonValueKind.Number || !recordedLength.TryGetInt64(out long length) || length != original.Bytes.Length))
            throw Error("invalidPackage", role);

        foreach (var property in Require("availability").EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String ||
                property.Value.GetString() is not ("recorded" or "notRecorded" or "ambiguous" or "unreadable"))
                throw Error("invalidPackage", role);
        }

        JsonElement Require(string name) => facts.TryGetValue(name, out var value) ? value : throw Error("invalidPackage", role);
    }

    private static void ValidateGroup(JsonElement group, string[] keys, string role)
    {
        if (!IsObject(group)) throw Error("invalidPackage", role);
        var remaining = new HashSet<string>(keys, StringComparer.Ordinal);
        foreach (var property in group.EnumerateObject())
        {
            if (!remaining.Remove(property.Name)) throw Error("invalidPackage", role);
            var value = property.Value;
            if (value.ValueKind == JsonValueKind.Null) continue;
            var fields = ReferenceEquals(keys, Availability) ? null : property.Name switch
            {
                "heightMeasurement" => Height, "numericalInput" => Numerical, "captureContext" => Context,
                "roi2D" => Roi, "conditionSettings" => Condition, "v" => ConditionValues, _ => null
            };
            if (fields is not null)
                ValidateGroup(value, fields, role);
            else if (property.Name == "ranges")
                ValidateRanges(value, role);
            else if (!IsScalar(value))
                throw Error("invalidPackage", role);
        }
        if (remaining.Count > 0) throw Error("invalidPackage", role);
    }

    private static void ValidateRanges(JsonElement value, string role)
    {
        if (!IsObject(value)) throw Error("invalidPackage", role);
        var remaining = new HashSet<string>(ConditionValues, StringComparer.Ordinal);
        foreach (var range in value.EnumerateObject())
        {
            if (!remaining.Remove(range.Name) || !IsRange(range.Value)) throw Error("invalidPackage", role);
        }
    }

    private static JsonElement JudgmentField(JsonElement image, JsonElement settings, string? verdictSource, string key)
    {
        var own = Field(image, key);
        var inspection = Field(settings, key);
        if (verdictSource == "external") return inspection;
        return own.ValueKind != JsonValueKind.Undefined ? own : inspection;
    }

    private static bool ConflictingCapture(JsonElement value, RunCaptureRecord capture) =>
        Conflicts(value, "cameraId", capture.CameraId) || Conflicts(value, "acquisitionId", capture.AcquisitionId)
        || Conflicts(value, "frameId", capture.FrameId) || Conflicts(value, "productId", capture.ProductId);

    private static bool Conflicts(JsonElement value, string key, string? expected, StringComparison comparison = StringComparison.Ordinal)
    {
        var recorded = Field(value, key);
        return !string.IsNullOrWhiteSpace(expected) && recorded.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            && (recorded.ValueKind != JsonValueKind.String || !string.Equals(expected, recorded.GetString(), comparison));
    }

    private static JsonDocument? Parse(string? json, out string availability)
    {
        availability = "notRecorded";
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            if (IsObject(document.RootElement) && HasUniquePropertyNames(document.RootElement))
            {
                availability = "recorded";
                return document;
            }

            document.Dispose();
        }
        catch (JsonException) { }
        availability = "unreadable";
        return null;
    }

    private static bool HasUniquePropertyNames(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().All(HasUniquePropertyNames);
        if (!IsObject(value)) return true;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return value.EnumerateObject().All(property =>
            names.Add(property.Name) && HasUniquePropertyNames(property.Value));
    }

    private static JsonElement[] Find(JsonElement array, string? id) =>
        array.ValueKind == JsonValueKind.Array && !string.IsNullOrWhiteSpace(id)
            ? array.EnumerateArray().Where(item => Text(item, "id") == id).Take(2).ToArray()
            : [];

    private static object? Project(JsonElement value, string[] fields) =>
        IsObject(value) ? fields.ToDictionary(key => key, key => Scalar(value, key), StringComparer.Ordinal) : null;

    private static object? ProjectRanges(JsonElement value)
    {
        if (!IsObject(value)) return null;
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var key in ConditionValues)
        {
            var range = Field(value, key);
            if (IsRange(range)) result.Add(key, range);
        }
        return result;
    }

    private static bool IsRange(JsonElement value) => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2
        && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Number && IsScalar(item));

    private static JsonElement Group(string[] keys, params (string Key, object? Value)[] fields)
    {
        var group = keys.ToDictionary(key => key, _ => (object?)null, StringComparer.Ordinal);
        foreach (var (key, value) in fields) group[key] = value;
        return JsonSerializer.SerializeToElement(group);
    }

    private static object? RecordedSamplingRule(JsonElement field)
    {
        if (field.ValueKind == JsonValueKind.String && field.GetString() is "None" or "Every3" or "Random20") return field;
        if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out int number) && Enum.IsDefined((NgSampleRule)number)) return field;
        return null;
    }

    private static string? Known(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static string? Text(JsonElement value, string key) =>
        Field(value, key) is { ValueKind: JsonValueKind.String } property ? Known(property.GetString()) : null;

    private static object? Numeric(JsonElement value, string key) => Field(value, key) is { ValueKind: JsonValueKind.Number } number
        ? Scalar(number) : null;
    private static int? FeedCount(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int count) ? count : null;
    private static bool IsFeedCount(JsonElement value) => value.ValueKind == JsonValueKind.Null || FeedCount(value) is not null;
    private static object? Scalar(JsonElement value, string key) => Scalar(Field(value, key));
    private static object? Scalar(JsonElement value) => IsScalar(value) ? value : null;
    private static double? Finite(double? value) => value is double number && double.IsFinite(number) ? number : null;
    private static bool IsObject(JsonElement value) => value.ValueKind == JsonValueKind.Object;
    private static bool IsScalar(JsonElement value) => value.ValueKind is JsonValueKind.String or JsonValueKind.True or JsonValueKind.False
        || value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && double.IsFinite(number);

    private static JsonElement Field(JsonElement value, string key)
    {
        JsonElement found = default;
        if (!IsObject(value)) return found;
        foreach (var property in value.EnumerateObject())
        {
            if (!property.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (found.ValueKind != JsonValueKind.Undefined) return default;
            found = property.Value;
        }
        return found;
    }

    private static string[] Words(string names) => names.Split(' ');
}
