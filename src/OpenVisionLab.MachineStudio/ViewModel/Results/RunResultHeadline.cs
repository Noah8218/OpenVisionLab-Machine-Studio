using System.Globalization;
using System.Text.Json;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 결과 화면 두 곳(가운데 결과 분석 RunHistoryViewModel · 오른쪽 실행 결과 칸 RunResultSummaryViewModel)이 같이 쓰는 계산 한 곳.
///   요약 숫자 줄(제품 · OK · NG · 놓친 NG · 과검출 · 평균 택트, 사용자 결정 2026-12-05 시안 C), 상태 표식의 뜻, 고른 NG 제품의 "NG인 이유" 카드 내용과 원인 글.
/// 흐름: 기록(MachineRunRecord) 값만 읽고 다시 판정하지 않는다. 기록에 없는 값은 지어내지 않고 "—"와 이유 도움말을 돌려준다.
/// 상태: 없음(정적). 이름 규칙(카메라 이름)은 화면마다 달라 cameraName으로 받는다.
/// </summary>
public static class RunResultHeadline
{
    /// <summary>
    /// 요약 숫자. 제품 = 투입 제품(Instance) 수 + 고정 지그 판정 횟수. OK · NG = 기록된 제품 판정과 고정 지그 사이클 판정.
    /// 놓친 NG · 과검출 = 정답 대조(RunResultSummaryViewModel.CompareTruth, 실행 요약의 미검 · 과검과 같은 값; 정답이 있는 제품이 없으면 "—"),
    /// 평균 택트 = (마지막 배출 시각 − 첫 배출 시각) ÷ (배출 수 − 1). 배출 시각(RunProductRecord.ExitedSimulationSeconds)이 없는 옛 기록이나 배출이 2개 미만이면 "—".
    /// </summary>
    public static IReadOnlyList<RunResultKpi> Kpis(MachineRunRecord record, RunOutcomePresentation? outcome = null)
    {
        var (ok, ng) = outcome?.InspectionVerdictCounts ?? RunOutcomeEvidence.CountVerdicts(record);
        int products = Math.Max(ok + ng, record.Products.Count(p => p.IdentityKind == "Instance") + (record.FixedCycleOk ?? 0) + (record.FixedCycleNg ?? 0));
        var (known, _, overkill, miss) = RunResultSummaryViewModel.CompareTruth(record);
        static string Number(int value) => value.ToString(CultureInfo.CurrentCulture);
        var productsTip = T("RunResult.Kpi.ProductsTip");
        if (products > ok + ng) productsTip += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, T("RunResult.Kpi.ProductsOpenTip"), products - ok - ng);
        return
        [
            new("Products", T("RunResult.Kpi.Products"), Number(products), productsTip),
            new("Ok", T("RunResult.Kpi.Ok"), Number(ok), T("RunResult.Kpi.OkTip")),
            new("Ng", T("RunResult.Kpi.Ng"), Number(ng), T("RunResult.Kpi.NgTip"), ng > 0 ? RunResultKpiTone.Bad : RunResultKpiTone.Normal),
            known == 0
                ? new("Missed", T("RunResult.Kpi.Missed"), "—", T("RunResult.Kpi.NoTruthTip"), RunResultKpiTone.Muted)
                : new("Missed", T("RunResult.Kpi.Missed"), Number(miss), string.Format(CultureInfo.CurrentCulture, T("RunResult.Kpi.MissedTip"), known), miss > 0 ? RunResultKpiTone.Bad : RunResultKpiTone.Normal),
            known == 0
                ? new("Overkill", T("RunResult.Kpi.Overkill"), "—", T("RunResult.Kpi.NoTruthTip"), RunResultKpiTone.Muted)
                : new("Overkill", T("RunResult.Kpi.Overkill"), Number(overkill), string.Format(CultureInfo.CurrentCulture, T("RunResult.Kpi.OverkillTip"), known), overkill > 0 ? RunResultKpiTone.Warn : RunResultKpiTone.Normal),
            Tact(record),
        ];
    }

    internal static string VerdictLine(MachineRunRecord record, RunOutcomePresentation? outcome)
    {
        if (outcome?.IsInspectionNotApplicable == true) return outcome.InspectionText;
        var (ok, ng) = outcome?.InspectionVerdictCounts ?? RunOutcomeEvidence.CountVerdicts(record);
        return string.Format(CultureInfo.CurrentCulture, T("SimView.ProductCount"), ok, ng);
    }

    /// <summary>평균 택트 칸. 값은 초 두 자리까지("9.52 s"), 도움말은 계산 기준(배출 수 · 첫 배출 ~ 마지막 배출) 또는 값이 없는 이유다.</summary>
    internal static RunResultKpi Tact(MachineRunRecord record)
    {
        var label = T("RunResult.Kpi.Tact");
        var exits = record.Products.Where(product => product.ExitedSimulationSeconds is not null).Select(product => product.ExitedSimulationSeconds!.Value).Order().ToArray();
        if (exits.Length >= 2)
        {
            var tact = (exits[^1] - exits[0]) / (exits.Length - 1);
            static string Seconds(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
            return new("Tact", label, Seconds(tact) + " s",
                string.Format(CultureInfo.CurrentCulture, T("RunResult.Kpi.TactTip"), exits.Length, Seconds(exits[0]), Seconds(exits[^1])));
        }
        // 배출한 제품은 있는데 배출 시각이 하나도 없으면 이 칸이 생기기 전의 기록이다.
        var reason = exits.Length == 0 && record.Products.Any(product => product.State == "Exited") ? "RunResult.Kpi.TactOldRecord" : "RunResult.Kpi.TactFew";
        return new("Tact", label, "—", T(reason), RunResultKpiTone.Muted);
    }

    /// <summary>상태 표식의 뜻: 알람 정지 = Bad, 검증 목표 미달 · 사용자 정지 = Warn, 정상 완료 = Ok. 표식은 상태 글을 함께 보이므로 색만으로 알리지 않는다.</summary>
    public static OvlBadgeTone OutcomeTone(string? outcome, bool goalFail = false) =>
        outcome == "Faulted" ? OvlBadgeTone.Bad
        : goalFail || outcome == "Stopped" ? OvlBadgeTone.Warn
        : outcome == "Completed" ? OvlBadgeTone.Ok : OvlBadgeTone.Neutral;

    /// <summary>처음 고를 제품: 기록 순서에서 첫 NG 제품. 없으면 null.</summary>
    public static string? FirstNgProductId(MachineRunRecord record) => record.Products.FirstOrDefault(product => product.Verdict == "NG")?.Id;

    /// <summary>
    /// 고른 제품의 "NG인 이유" 카드 내용. NG 제품이 아니면 null.
    /// 줄 = NG로 판정한 촬영마다(기록 순서) 원인 글 · "카메라 · 촬영 · 스텝"(스텝은 기록 당시 레시피에 있을 때만), 사정 = NG 샘플 투입 · 정답과 같은지 · 촬영 조건.
    /// shownRecipe는 제품 번호 · 스텝 이름을 풀 레시피(적용 레시피, 없으면 지금 레시피), recordedRecipe는 3D 허용 편차를 읽을 기록 당시 레시피(없으면 기준을 말하지 않음).
    /// </summary>
    public static RunResultNgCause? NgCause(MachineRunRecord record, string? productId, int runNumber, MachineProjectDocument? shownRecipe,
        MachineProjectDocument? recordedRecipe, Func<string, string> cameraName)
    {
        if (productId is null || record.Products.FirstOrDefault(product => product.Id == productId) is not { Verdict: "NG" } product) return null;
        var title = OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.Title"), ScreenNames.Product(record, productId, runNumber, shownRecipe)));
        var captures = RunCaptureDisplay.InRecordedOrder(record.Captures.Where(capture => capture.ProductId == productId));
        var labels = RunCaptureDisplay.CameraLabels(captures, cameraName);
        var lines = new List<RunResultNgCauseLine>();
        RunCaptureRecord? first = null;
        foreach (var capture in captures.Where(capture => capture.Verdict == "NG"))
        {
            first ??= capture;
            var where = labels[capture];
            if (capture.SequenceLocation is { } location && shownRecipe?.Sequences.FirstOrDefault(sequence => sequence.Id == location.SequenceId) is { } sequence
                && sequence.Steps.Any(step => step.Id == location.StepId))
            {
                if (CapturePosition(shownRecipe, sequence, location.StepId, capture.CameraId) is { } position)
                    where += " · " + string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.Position"), position);
                where += " · " + ScreenNames.Step(sequence, location.StepId);
            }
            lines.Add(new(NgCauseText(capture, recordedRecipe), where));
        }
        if (lines.Count == 0) lines.Add(new(T("RunResult.Cause.NoNgCapture"), string.Empty));
        var notes = new List<string>();
        if (product.NgSample == true) notes.Add(T("RunResult.Cause.NgSample"));
        switch (RunResultSummaryViewModel.Truth(record, product))
        {
            case "NG": notes.Add(T("RunResult.Cause.TruthNg")); break;
            case "OK": notes.Add(T("RunResult.Cause.TruthOk")); break;
        }
        if (!string.IsNullOrWhiteSpace(record.CondName)) notes.Add(string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.Condition"), record.CondName));
        return new(title, lines, notes, first);
    }

    /// <summary>
    /// 촬영 스텝이 어느 티칭 위치에서 찍었는지(역할 검증 2회차 SPI: "1회 · #04 촬영"만으로는 위치를 다시 세어야 했다).
    /// 시퀀스 목록에서 그 촬영 스텝 앞의 가장 가까운 축 이동 가운데 카메라가 얹힌 축 · 유닛 고정 지그 축의 이동을 찾고,
    /// 그 목표가 티칭 위치(고른 이름 또는 같은 값)이면 위치 이름을 돌려준다. 축을 모르거나 위치가 아니면 null.
    /// </summary>
    internal static string? CapturePosition(MachineProjectDocument recipe, SequenceDefinition sequence, string stepId, string cameraId)
    {
        var camera = recipe.Devices.FirstOrDefault(device => device.Id == cameraId)?.Camera;
        var unit = recipe.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == sequence.UnitId);
        var axes = new[] { camera?.Geometry?.AxisId, camera?.NumericalInput?.AxisId, unit?.FixedJigAxisId }
            .Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
        if (axes.Count == 0) return null;
        var index = sequence.Steps.FindIndex(step => step.Id == stepId);
        for (var i = index - 1; i >= 0; i--)
        {
            var step = sequence.Steps[i];
            if (step.Action != SequenceStepAction.MoveAxis || !axes.Contains(step.TargetId)) continue;
            return SequenceStepNameBuilder.TeachingName(recipe.Axes.FirstOrDefault(axis => axis.Id == step.TargetId), step.Parameter, step.TeachingPositionName);
        }
        return null;
    }

    /// <summary>
    /// NG 촬영 하나의 원인 글(검사 항목 · 측정값 대 기준). 기록 ResultJson의 측정값을 그대로 쓰며 다시 판정하지 않는다.
    /// 2D: InspectionEvidence.Metrics의 결함 면적 · 불량 기준(둘 다 판정에 쓴 값). 3D: "최대 높이 편차 mm"와 허용 편차 —
    /// 등록 높이 기준은 기록의 HeightReference(Nominal · Tolerance), 수치 모의 높이는 기록에 기준이 없어 기록 당시 레시피(적용 레시피)의 카메라 판정 기준을 쓴다
    /// (비어 있으면 엔진과 같은 CameraImageJudgmentDefinition 기본값). 적용 레시피가 없는 옛 기록은 허용 편차를 말하지 않는다. 외부 검사 프로그램 판정은 근거가 기록에 없어 그 사실만 말한다.
    /// </summary>
    public static string NgCauseText(RunCaptureRecord capture, MachineProjectDocument? recordedRecipe)
    {
        if (PixelInspectionPresentation.Describe(capture) is { } pixelResult) return pixelResult;
        if (capture.VerdictSource == "external") return T("RunResult.Cause.External");
        if (capture.VerdictSource == "forced") return T("Study.ForcedNg");
        if (string.IsNullOrEmpty(capture.ResultJson)) return T(capture.VerdictSource == "placeholder" ? "RunResult.Cause.Placeholder" : "RunResult.Cause.Unknown");
        try
        {
            using var document = JsonDocument.Parse(capture.ResultJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return T("RunResult.Cause.Unknown");
            var hasEvidence = root.TryGetProperty("InspectionEvidence", out var evidence) && evidence.ValueKind == JsonValueKind.Object;
            var inspectionId = hasEvidence && evidence.TryGetProperty("InspectionId", out var idValue) && idValue.ValueKind == JsonValueKind.String ? idValue.GetString() ?? string.Empty : string.Empty;
            var numerical = inspectionId.StartsWith("numerical-mock/", StringComparison.Ordinal);
            double? Metric(string name) => hasEvidence && evidence.TryGetProperty("Metrics", out var metrics) && metrics.ValueKind == JsonValueKind.Object
                && metrics.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : null;
            static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

            if (Metric("defectAreaSquareMillimeters") is { } area && Metric("maxDefectAreaSquareMillimeters") is { } limit && area >= limit)
                return string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.Area2D"), area.ToString("0.##", CultureInfo.InvariantCulture), limit.ToString("0.##", CultureInfo.InvariantCulture));
            var coverage = Metric("coverage");
            if (coverage is <= 0) return T("RunResult.Cause.NoProduct");
            if (Metric("최대 높이 편차 mm") is { } deviation)
            {
                (double Nominal, double Tolerance)? rule = null;
                if (root.TryGetProperty("HeightReference", out var reference) && reference.ValueKind == JsonValueKind.Object
                    && reference.TryGetProperty("Nominal", out var nominalValue) && nominalValue.TryGetDouble(out var nominal)
                    && reference.TryGetProperty("Tolerance", out var toleranceValue) && toleranceValue.TryGetDouble(out var tolerance))
                    rule = (nominal, tolerance);
                else if (numerical && recordedRecipe?.Devices.FirstOrDefault(device => device.Id == capture.CameraId)?.Camera is { } camera)
                    rule = (camera.ImageJudgment?.HeightNominalMillimeters ?? CameraImageJudgmentDefinition.DefaultHeightNominalMillimeters,
                        camera.ImageJudgment?.HeightToleranceMillimeters ?? CameraImageJudgmentDefinition.DefaultHeightToleranceMillimeters);
                if (rule is null) return string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.HeightNoLimit"), Mm(deviation));
                if (deviation > rule.Value.Tolerance)
                    return string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.Height"), Mm(deviation), Mm(rule.Value.Tolerance), Mm(rule.Value.Nominal));
                // 수치 모의 높이는 제품이 시야에 차지하는 비율도 판정 조건이다(NumericalCameraInput: 1 ~ 90 %).
                if (numerical && coverage is { } share
                    && (share < NumericalCameraInput.MinJudgeableProductCoverage || share > NumericalCameraInput.MaxJudgeableProductCoverage))
                    return string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.Coverage"), (share * 100).ToString("0.#", CultureInfo.InvariantCulture),
                        (NumericalCameraInput.MinJudgeableProductCoverage * 100).ToString("0.#", CultureInfo.InvariantCulture), (NumericalCameraInput.MaxJudgeableProductCoverage * 100).ToString("0.#", CultureInfo.InvariantCulture));
            }
            // 수치 모의 입력은 조명 배율이 0.1 이하이면 판정하지 않고 NG로 둔다(NumericalCameraInput "settings.Light > .1").
            if (numerical && Metric("light") is { } light && light <= .1)
                return string.Format(CultureInfo.CurrentCulture, T("RunResult.Cause.Dark"), light.ToString("0.##", CultureInfo.InvariantCulture));
        }
        catch (JsonException) { }
        return T(capture.VerdictSource == "placeholder" ? "RunResult.Cause.Placeholder" : "RunResult.Cause.Unknown");
    }

    // 높이맵 촬영의 픽셀 형식(기록 RunCaptureRecord.PixelFormat). 이 형식이 아닌 촬영은 2D 촬영으로 센다.
    private const string HeightMapFormat = "HeightMapFloat32LE";

    /// <summary>
    /// 제품 표 [판정] 칸: OK = Ok 점, NG = Bad 점, 그 밖의 기록 값은 점 없이 글만, 기록이 없으면 "미기록".
    /// </summary>
    public static RunResultCell VerdictCell(string? verdict) => verdict switch
    {
        "OK" => new("OK", null, OvlBadgeTone.Ok),
        "NG" => new("NG", null, OvlBadgeTone.Bad),
        null or "" => new(T("RunHistory.Missing")),
        _ => new(verdict),
    };

    /// <summary>
    /// 제품 표 [정답] 칸(A안 2026-12-06, 오른쪽 칸의 제품별 정답 대조를 가운데로 옮김): 정답이 NG인데 OK로 판정했으면 "NG · 놓친 NG"(Bad),
    /// 정답이 OK인데 NG로 판정했으면 "OK · 과검출"(Warn), 같으면 정답만, 정답이 없으면 "—". 정답은 RunResultSummaryViewModel.Truth(제품 촬영의 기록 정답)다.
    /// </summary>
    public static RunResultCell TruthCell(string? truth, string? verdict) => truth switch
    {
        null => new("—"),
        "NG" when verdict == "OK" => new(string.Format(CultureInfo.CurrentCulture, T("RunResult.Truth.CellMissed"), truth), null, OvlBadgeTone.Bad),
        "OK" when verdict == "NG" => new(string.Format(CultureInfo.CurrentCulture, T("RunResult.Truth.CellOverkill"), truth), null, OvlBadgeTone.Warn),
        _ => new(truth),
    };

    /// <summary>
    /// 제품 표 [2D 검사] 칸(시안 C 4차, 카메라마다 한 줄 대신 한 줄 요약). 높이맵이 아닌 촬영 가운데 판정(OK · NG)이 기록된 것만 카메라별로 묶는다.
    /// 한 카메라라도 NG 촬영이 있으면 "NG · 태그, 태그"(Bad), 모두 OK면 "OK n대"(Ok), 판정이 기록된 2D 촬영이 없으면 "—".
    /// 카메라별 이름 · 판정(재촬영 회차 포함)은 칸 도움말(RunProductDisplay.CameraVerdicts)과 "NG인 이유" 카드가 보인다.
    /// </summary>
    /// <param name="failedCameraId">이 제품을 찍던 2D 촬영 스텝에서 실행이 알람으로 멈췄으면 그 카메라 ID(<see cref="FailedTwoDCaptureCamera"/>).
    /// 앞 촬영이 OK였어도 "촬영 실패 · 태그"(Bad)를 보인다(역할 실습 R1 2026-12-06: 알람과 "OK 1대"가 같은 행에 보였다).</param>
    public static RunResultCell Check2D(IEnumerable<RunCaptureRecord> captures, Func<string, string> cameraTag, string? failedCameraId = null)
    {
        if (failedCameraId is { Length: > 0 })
            return new(string.Format(CultureInfo.CurrentCulture, T("RunResult.Check2D.CaptureFailed"), cameraTag(failedCameraId)), T("RunResult.Check2D.CaptureFailedTip"), OvlBadgeTone.Bad);
        var judged = RunCaptureDisplay.InRecordedOrder(captures.Where(capture => capture.PixelFormat != HeightMapFormat && capture.Verdict is "OK" or "NG"));
        if (judged.Count == 0) return new("—");
        var cameras = judged.Select(capture => capture.CameraId).Distinct(StringComparer.Ordinal).ToArray();
        var ng = cameras.Where(id => judged.Any(capture => capture.CameraId == id && capture.Verdict == "NG")).ToArray();
        return ng.Length > 0
            ? new(string.Format(CultureInfo.CurrentCulture, T("RunResult.Check.Ng"), string.Join(", ", ng.Select(cameraTag))), null, OvlBadgeTone.Bad)
            : new(string.Format(CultureInfo.CurrentCulture, T("RunResult.Check2D.Ok"), cameras.Length), null, OvlBadgeTone.Ok);
    }

    /// <summary>
    /// 알람으로 멈춘 실행(Outcome "Faulted")의 멈춘 스텝이 2D 카메라 촬영(TriggerCamera, 높이맵 센서 제외)이고, 이 제품이 그 시퀀스 유닛에 남아 있으면(배출 전) 그 카메라 ID.
    /// 시야 밖 촬영처럼 촬영 자체가 실패하면 촬영 기록이 남지 않으므로 기록의 멈춘 스텝(FaultSequenceId · FaultStepId)과 기록 레시피로 판단한다. 아니면 null.
    /// shortcut: 같은 유닛에 배출 전 제품이 여럿이면 모두 표시한다(알람 순간 어느 제품을 찍었는지는 기록에 없다).
    /// </summary>
    public static string? FailedTwoDCaptureCamera(MachineRunRecord record, MachineProjectDocument? recipe, RunProductRecord product)
    {
        if (record.Outcome != "Faulted" || recipe is null || record.FaultStepId is not { Length: > 0 } stepId || product.State == "Exited") return null;
        var sequence = recipe.Sequences.FirstOrDefault(item => item.Id == record.FaultSequenceId && item.Steps.Any(step => step?.Id == stepId))
            ?? recipe.Sequences.FirstOrDefault(item => item.Steps.Any(step => step?.Id == stepId));
        if (sequence?.Steps.FirstOrDefault(step => step?.Id == stepId) is not { Action: SequenceStepAction.TriggerCamera, TargetId: { Length: > 0 } cameraId }) return null;
        var camera = recipe.Devices.FirstOrDefault(device => device.Id == cameraId && device.Kind == DeviceKind.Camera);
        if (camera is null || camera.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D) return null;
        return sequence.UnitId is { Length: > 0 } unitId && product.UnitId == unitId ? cameraId : null;
    }

    /// <summary>
    /// 제품 표 [높이 편차] 칸: 이 제품 높이맵 촬영에 기록된 "최대 높이 편차 mm"(기준 높이와의 차의 절댓값, NumericalCameraInput · RegisteredHeightReference가 기록) 중 가장 큰 값.
    /// 높이 촬영 하나라도 NG면 "NG · 0.80 mm"(Bad, 값이 없으면 "NG"), 아니면 값만(점 없음). 높이 촬영이 없거나 값이 기록되지 않았으면 "—". 다시 판정하지 않는다.
    /// </summary>
    public static RunResultCell HeightCheck(IEnumerable<RunCaptureRecord> captures)
    {
        var shots = captures.Where(capture => capture.PixelFormat == HeightMapFormat).ToArray();
        if (shots.Length == 0) return new("—");
        var deviations = shots.Select(capture => Metric(capture.ResultJson, "최대 높이 편차 mm")).OfType<double>().ToArray();
        string? value = deviations.Length == 0 ? null
            : string.Format(CultureInfo.CurrentCulture, T("RunResult.Height.Value"), deviations.Max().ToString("0.00", CultureInfo.InvariantCulture));
        if (shots.Any(capture => capture.Verdict == "NG"))
            return new(value is null ? "NG" : string.Format(CultureInfo.CurrentCulture, T("RunResult.Check.Ng"), value), null, OvlBadgeTone.Bad);
        return new(value ?? "—");
    }

    /// <summary>
    /// 제품 표 [택트] 칸: 배출 시각(RunProductRecord.ExitedSimulationSeconds) 순서로 바로 앞 제품 배출부터 이 제품 배출까지 걸린 시간.
    /// 간격들의 평균이 요약 줄 평균 택트(Tact)와 같다. 첫 배출 제품 · 배출하지 않은 제품 · 배출 시각이 없는 옛 기록은 "—"이고 도움말이 그 이유를 말한다.
    /// </summary>
    public static IReadOnlyDictionary<string, RunResultCell> ProductTacts(MachineRunRecord record)
    {
        static string Seconds(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
        var cells = new Dictionary<string, RunResultCell>(StringComparer.Ordinal);
        var exits = record.Products.Where(product => product.ExitedSimulationSeconds is not null).OrderBy(product => product.ExitedSimulationSeconds!.Value).ToArray();
        for (int index = 0; index < exits.Length; index++)
        {
            double at = exits[index].ExitedSimulationSeconds!.Value;
            cells.TryAdd(exits[index].Id, index == 0
                ? new("—", T("RunResult.Tact.First"))
                : new(Seconds(at - exits[index - 1].ExitedSimulationSeconds!.Value) + " s",
                    string.Format(CultureInfo.CurrentCulture, T("RunResult.Tact.Tip"), Seconds(exits[index - 1].ExitedSimulationSeconds!.Value), Seconds(at))));
        }
        foreach (var product in record.Products)
            cells.TryAdd(product.Id, new("—", T(product.State == "Exited" ? "RunResult.Kpi.TactOldRecord" : "RunResult.Tact.NotExited")));
        return cells;
    }

    /// <summary>제품 표 [2D 검사] 칸에 쓰는 카메라 화면 태그(CAM-02). 태그가 없으면 장치 이름, 레시피에 없으면 "레시피에 없는 장치".</summary>
    public static string CameraTag(IReadOnlyList<DeviceDefinition> devices, string cameraId) =>
        DeviceDisplayTag.ForDevices(devices).GetValueOrDefault(cameraId) is { Length: > 0 } tag ? tag : ScreenNames.DeviceName(devices, cameraId);

    private static double? Metric(string? resultJson, string name)
    {
        if (string.IsNullOrEmpty(resultJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(resultJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("InspectionEvidence", out var evidence) && evidence.ValueKind == JsonValueKind.Object
                && evidence.TryGetProperty("Metrics", out var metrics) && metrics.ValueKind == JsonValueKind.Object
                && metrics.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : null;
        }
        catch (JsonException) { return null; }
    }

    private static string T(string key) => OpenVisionLanguageService.T(key);
}

/// <summary>제품 표의 요약 칸 하나. Tone이 Neutral이 아니면 상태 점 + 글(OvlBadge Status), Neutral이면 글만. Tip은 칸 도움말(없으면 null).</summary>
public sealed record RunResultCell(string Text, string? Tip = null, OvlBadgeTone Tone = OvlBadgeTone.Neutral)
{
    public bool HasDot => Tone != OvlBadgeTone.Neutral;
}

/// <summary>"NG인 이유" 카드 내용(제목 · 줄 · 사정)과 카드 단추가 보낼 첫 NG 촬영(없으면 null).</summary>
public sealed record RunResultNgCause(string Title, IReadOnlyList<RunResultNgCauseLine> Lines, IReadOnlyList<string> Notes, RunCaptureRecord? Capture)
{
    /// <summary>카드에 한 줄로 이어 보이는 사정 글(문장 사이 공백).</summary>
    public string NoteText => string.Join(" ", Notes);
}

/// <summary>요약 숫자 묶음 하나(RunResultKpiStrip의 DataContext). 오른쪽 실행 결과 칸의 정답 대조 숫자(맞음 · 놓친 NG · 과검출)가 쓴다.</summary>
public sealed record RunResultKpiSet(IReadOnlyList<RunResultKpi> Kpis);

/// <summary>요약 숫자 줄 값 글자의 뜻. Bad(NG · 놓친 NG가 있음) · Warn(과검출이 있음) · Muted(값이 없어 "—").</summary>
public enum RunResultKpiTone { Normal, Bad, Warn, Muted }

/// <summary>요약 숫자 줄의 한 칸. Key는 자동화 ID 꼬리(RunResultKpi.{Key}), Tip은 뜻과 세는 기준(도움말 · 상태 줄 도움말).</summary>
public sealed record RunResultKpi(string Key, string Label, string Value, string Tip, RunResultKpiTone Tone = RunResultKpiTone.Normal)
{
    public string AutomationId => "RunResultKpi." + Key;
    public string AutomationName => Label + " " + Value;
}

/// <summary>"NG인 이유" 카드의 한 줄: 무엇이(검사 항목 · 측정값 대 기준) · 어디서(카메라 · 촬영 · 스텝). Where가 비면 그 줄은 표시하지 않는다.</summary>
public sealed record RunResultNgCauseLine(string What, string Where)
{
    public bool HasWhere => Where.Length > 0;
}
